using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Discovery;
using SkyCD.Runtime.Environments.Exceptions;
using SkyCD.Runtime.Environments.Execution;
using SkyCD.Runtime.Environments.Installation;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Providers.NodeJs;

public sealed class NodeJsRuntimeProvider : IRuntimeProvider
{
    private readonly RuntimeSystemSearch search;

    public NodeJsRuntimeProvider() : this(new RuntimeSystemSearch()) { }

    internal NodeJsRuntimeProvider(RuntimeSystemSearch search) => this.search = search;

    public RuntimeKind Kind => RuntimeKind.NodeJs;
    public string StorageDirectoryName => "node";
    public Version? MinimumSupportedVersion => null;

    public async IAsyncEnumerable<RuntimeInstallation> DiscoverSystemAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(RuntimeSystemSearch.PathComparer);
        var windowsDirectories = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified)
            .Select(path => Path.Combine(path, "nodejs"));
        await foreach (var executable in search.FindAsync("node", search.Directories, windowsDirectories, cancellationToken))
        {
            var identity = GetSystemIdentity(executable);
            if (seen.Contains(identity) || !search.IsNativeExecutable(executable)) continue;
            var manager = NpmInstallation.FindCli(Path.GetDirectoryName(executable)!);
            if (manager is not null &&
                await ProbeRuntimeVersionAsync(executable, cancellationToken) is { } version)
            {
                seen.Add(identity);
                yield return new RuntimeInstallation(executable, version, manager);
            }
        }
    }

    public string GetSystemIdentity(string executablePath) => RuntimeSystemSearch.ResolveIdentity(executablePath);

    public Task<Version?> ProbeRuntimeVersionAsync(string executablePath, CancellationToken cancellationToken) =>
        RuntimeProbe.VersionAsync(executablePath, ["-p", "process.release.name + ':' + process.versions.node"],
            "node:", RuntimeEnvironment(executablePath), cancellationToken);

    public Task<Version?> ProbeManagerVersionAsync(string managerPath, CancellationToken cancellationToken) =>
        Task.FromResult(NpmInstallation.ReadVersion(managerPath));

    public RuntimeLaunch CreateRuntimeLaunch(RuntimeInstallation installation) =>
        new(installation.ExecutablePath, [], RuntimeEnvironment(installation.ExecutablePath));

    public RuntimeLaunch? CreateManagerLaunch(RuntimeInstallation installation, string storageDirectory) =>
        installation.PackageManagerPath is { } manager
            ? new RuntimeLaunch(installation.ExecutablePath, [manager], RuntimeEnvironment(installation.ExecutablePath))
            : null;

    private static Dictionary<string, string?> RuntimeEnvironment(string executablePath)
    {
        var environment = RuntimeProbe.EnvironmentFor(executablePath);
        environment["NODE_OPTIONS"] = null;
        environment["NODE_PATH"] = null;
        return environment;
    }

    public async Task<RuntimeInstallPaths?> InstallAsync(string directory, Version? minimumVersion,
        Version? currentVersion, HttpClient http, CancellationToken cancellationToken)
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
            if (version is null || !Version.TryParse(version.AsSpan(1), out var number) || !RuntimeVersion.MeetsMinimum(number, minimumVersion) ||
                !release.GetProperty("files").EnumerateArray().Any(file => file.GetString() == releaseFile))
                continue;

            if (currentVersion is not null && currentVersion >= number) return null;

            var folder = $"node-v{number}-{platform}";
            var archive = folder + (zip ? ".zip" : ".tar.gz");
            var releaseUrl = $"{origin}v{number}/";
            var sums = await http.GetStringAsync(releaseUrl + "SHASUMS256.txt", cancellationToken);
            var digest = sums.Split('\n').Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .FirstOrDefault(fields => fields is [_, var file] && file == archive)?[0];
            await new RuntimeDownloads(http).ExtractAsync(releaseUrl + archive, digest, directory, zip, cancellationToken);
            return new RuntimeInstallPaths(
                zip ? Path.Combine(folder, "node.exe") : Path.Combine(folder, "bin", "node"),
                zip ? Path.Combine(folder, "node_modules", "npm", "bin", "npm-cli.js")
                    : Path.Combine(folder, "lib", "node_modules", "npm", "bin", "npm-cli.js")
            );
        }

        throw new RuntimeUnavailableException(RuntimeKind.NodeJs);
    }
}
