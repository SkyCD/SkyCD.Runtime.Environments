using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Exceptions;
using SkyCD.Runtime.Environments.Execution;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Installation;

internal sealed class RuntimeDownloads(HttpClient http)
{
    internal async Task<string[]?> InstallNodeAsync(string directory, Func<Version, bool> matches,
        Version? currentVersion, CancellationToken cancellationToken)
    {
        var os = OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsMacOS() ? "darwin"
            : OperatingSystem.IsLinux() ? "linux"
            : throw new RuntimeUnavailableException(RuntimeKind.NodeJs);
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new RuntimeUnavailableException(RuntimeKind.NodeJs)
        };
        var zip = OperatingSystem.IsWindows();
        var platform = $"{os}-{arch}";
        if (os == "linux" && RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal))
            platform += "-musl";
        var releaseFile = os switch
        {
            "win" => platform + "-zip",
            "darwin" => $"osx-{arch}-tar",
            _ => platform
        };
        const string origin = "https://nodejs.org/dist/";
        using var releases = JsonDocument.Parse(await http.GetStringAsync(origin + "index.json", cancellationToken));
        foreach (var release in releases.RootElement.EnumerateArray())
        {
            var version = release.GetProperty("version").GetString();
            if (version is null || !Version.TryParse(version.AsSpan(1), out var number) || !matches(number) ||
                !release.GetProperty("files").EnumerateArray().Any(file => file.GetString() == releaseFile))
                continue;

            if (currentVersion is not null && currentVersion >= number) return null;

            var folder = $"node-v{number}-{platform}";
            var archive = folder + (zip ? ".zip" : ".tar.gz");
            var releaseUrl = $"{origin}v{number}/";
            var sums = await http.GetStringAsync(releaseUrl + "SHASUMS256.txt", cancellationToken);
            var digest = sums.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .FirstOrDefault(fields => fields is [_, var file] && file == archive)?[0];
            await ExtractAsync(releaseUrl + archive, digest, directory, zip, cancellationToken);
            return
            [
                zip ? Path.Combine(folder, "node.exe") : Path.Combine(folder, "bin", "node"),
                zip ? Path.Combine(folder, "node_modules", "npm", "bin", "npm-cli.js")
                    : Path.Combine(folder, "lib", "node_modules", "npm", "bin", "npm-cli.js")
            ];
        }

        throw new RuntimeUnavailableException(RuntimeKind.NodeJs);
    }

    internal async Task<string[]> InstallPythonAsync(string directory, Version? minimum,
        CancellationToken cancellationToken)
    {
        var target = (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
        {
            (true, _, Architecture.X64) => "x86_64-pc-windows-msvc",
            (true, _, Architecture.Arm64) => "aarch64-pc-windows-msvc",
            (_, true, Architecture.X64) => "x86_64-apple-darwin",
            (_, true, Architecture.Arm64) => "aarch64-apple-darwin",
            (_, _, Architecture.X64) when OperatingSystem.IsLinux() => "x86_64-unknown-linux-musl",
            (_, _, Architecture.Arm64) when OperatingSystem.IsLinux() => "aarch64-unknown-linux-musl",
            _ => throw new RuntimeUnavailableException(RuntimeKind.Python)
        };
        var zip = OperatingSystem.IsWindows();
        var archive = $"uv-{target}" + (zip ? ".zip" : ".tar.gz");
        using var release = JsonDocument.Parse(await http.GetStringAsync(
            "https://api.github.com/repos/astral-sh/uv/releases/latest", cancellationToken));
        var tag = release.RootElement.GetProperty("tag_name").GetString();
        if (!Version.TryParse(tag, out var version) || tag != version.ToString())
            throw new RuntimeUnavailableException(RuntimeKind.Python);

        var asset = release.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(item => item.GetProperty("name").GetString() == archive);
        var digest = asset.ValueKind == JsonValueKind.Object ? asset.GetProperty("digest").GetString() : null;
        await ExtractAsync($"https://github.com/astral-sh/uv/releases/download/{version}/{archive}",
            digest?.StartsWith("sha256:", StringComparison.Ordinal) == true ? digest[7..] : null,
            directory, zip, cancellationToken);

        var uv = zip ? "uv.exe" : Path.Combine($"uv-{target}", "uv");
        var executable = Path.Combine(directory, uv);
        var pythonRoot = Path.Combine(directory, "python");
        var request = minimum is null ? "3" : $">={minimum}";
        if (await RuntimeProcess.RunAsync(executable,
                ["--no-config", "python", "install", "--no-bin", request], cancellationToken, pythonRoot) is null)
            throw new RuntimeUnavailableException(RuntimeKind.Python);
        var python = await RuntimeProcess.RunAsync(executable,
            ["--no-config", "python", "find", "--managed-python", "--no-project", request],
            cancellationToken, pythonRoot);
        if (python is null || !Path.IsPathFullyQualified(python))
            throw new RuntimeUnavailableException(RuntimeKind.Python);

        return [Path.GetRelativePath(directory, python), uv];
    }

    private async Task ExtractAsync(string url, string? digest, string directory, bool zip,
        CancellationToken cancellationToken)
    {
        if (digest is not { Length: 64 } || !digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("The runtime archive has no valid SHA-256 checksum.");

        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var archive = Path.Combine(directory, "download");
        await using var file = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            bufferSize: 64 * 1024, FileOptions.Asynchronous);
        await response.Content.CopyToAsync(file, cancellationToken);
        file.Position = 0;
        var checksum = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
        if (!string.Equals(checksum, digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The runtime archive checksum does not match.");
        file.Position = 0;

        if (zip)
            await ZipFile.ExtractToDirectoryAsync(file, directory, cancellationToken);
        else
        {
            await using var decompressed = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
            await TarFile.ExtractToDirectoryAsync(decompressed, directory, overwriteFiles: false, cancellationToken);
        }

        await file.DisposeAsync();
        File.Delete(archive);
    }
}
