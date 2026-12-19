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

namespace SkyCD.Runtime.Environments.Providers.Python;

public sealed class PythonRuntimeProvider : IRuntimeProvider
{
    private readonly RuntimeSystemSearch search;

    public PythonRuntimeProvider() : this(new RuntimeSystemSearch()) { }

    internal PythonRuntimeProvider(RuntimeSystemSearch search) => this.search = search;

    public RuntimeKind Kind => RuntimeKind.Python;
    public string StorageDirectoryName => "python";
    public Version? MinimumSupportedVersion => new Version(3, 0);

    public async IAsyncEnumerable<RuntimeInstallation> DiscoverSystemAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var directories = search.Directories;
        var uv = await FindSystemUvAsync(directories, cancellationToken);
        if (uv is null) yield break;

        var seen = new HashSet<string>(RuntimeSystemSearch.PathComparer);
        await foreach (var executable in FindRuntimePathsAsync(directories, cancellationToken))
        {
            var identity = GetSystemIdentity(executable);
            if (!seen.Contains(identity) && search.IsNativeExecutable(executable) &&
                await ProbeRuntimeVersionAsync(executable, cancellationToken) is { } version)
            {
                seen.Add(identity);
                yield return new RuntimeInstallation(executable, version, uv);
            }
        }
    }

    private async IAsyncEnumerable<string> FindRuntimePathsAsync(string[] directories,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var windowsDirectories = WindowsPythonDirectories();
        foreach (var name in new[] { "python3", "python" })
        {
            await foreach (var executable in search.FindAsync(name, directories, windowsDirectories, cancellationToken))
                yield return executable;
        }

        foreach (var executable in FindVersionedPython(directories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return executable;
        }
    }

    private async Task<string?> FindSystemUvAsync(string[] directories, CancellationToken cancellationToken)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] windowsDirectories = Path.IsPathFullyQualified(local) ? [Path.Combine(local, "Programs", "uv")] : [];
        await foreach (var executable in search.FindAsync("uv", directories, windowsDirectories, cancellationToken))
        {
            if (search.IsNativeExecutable(executable) &&
                await ProbeManagerVersionAsync(executable, cancellationToken) is not null)
                return executable;
        }

        return null;
    }

    private static string[] WindowsPythonDirectories()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) return [];
        var python = Path.Combine(local, "Programs", "Python");
        try { return Directory.Exists(python) ? Directory.GetDirectories(python, "Python3*") : []; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private IEnumerable<string> FindVersionedPython(string[] directories)
    {
        if (OperatingSystem.IsWindows()) yield break;
        var locations = search.UseStandardLocations ? directories.Concat(RuntimeExecutableSearch.StandardDirectories([])) : directories;
        foreach (var directory in locations.Distinct(StringComparer.Ordinal))
        {
            string[] candidates;
            try { candidates = Directory.GetFiles(directory, "python3.*"); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var path in candidates.OrderBy(static candidate => candidate, StringComparer.Ordinal))
            {
                if (Version.TryParse(Path.GetFileName(path).AsSpan("python".Length), out _) && RuntimeExecutableSearch.IsCandidate(path))
                    yield return path;
            }
        }
    }

    public string GetSystemIdentity(string executablePath)
    {
        try
        {
            var path = RuntimeSystemSearch.ResolveDirectory(executablePath);
            // Virtual environments can share the same executable but contain different libraries.
            if (Path.GetDirectoryName(path) is { } bin &&
                (File.Exists(Path.Combine(bin, "pyvenv.cfg")) || File.Exists(Path.Combine(bin, "..", "pyvenv.cfg"))))
                return path;
            return File.ResolveLinkTarget(path, true)?.FullName ?? path;
        }
        catch (IOException) { return executablePath; }
        catch (UnauthorizedAccessException) { return executablePath; }
    }

    public Task<Version?> ProbeRuntimeVersionAsync(string executablePath, CancellationToken cancellationToken) =>
        RuntimeProbe.VersionAsync(executablePath, ["-I", "-S", "-c",
            "import sys; v=sys.version_info; print('python:%d.%d.%d' % v[:3] if v.releaselevel == 'final' else '')"],
            "python:", RuntimeEnvironment(executablePath), cancellationToken);

    public Task<Version?> ProbeManagerVersionAsync(string managerPath, CancellationToken cancellationToken) =>
        RuntimeProbe.VersionAsync(managerPath, ["--version"], "uv ", RuntimeEnvironment(managerPath), cancellationToken);

    public RuntimeLaunch CreateRuntimeLaunch(RuntimeInstallation installation) =>
        new(installation.ExecutablePath, [], RuntimeEnvironment(installation.ExecutablePath));

    public RuntimeLaunch? CreateManagerLaunch(RuntimeInstallation installation, string storageDirectory)
    {
        if (installation.PackageManagerPath is not { } manager) return null;

        return new RuntimeLaunch(manager, ["--no-config"], new Dictionary<string, string?>
        {
            ["UV_PYTHON"] = installation.ExecutablePath,
            ["UV_PYTHON_DOWNLOADS"] = "never",
            ["UV_PYTHON_INSTALL_BIN"] = "false",
            ["UV_PYTHON_NO_REGISTRY"] = "true",
            ["UV_MANAGED_PYTHON"] = null,
            ["UV_NO_MANAGED_PYTHON"] = null,
            ["UV_CACHE_DIR"] = Path.Combine(storageDirectory, ".cache")
        });
    }

    private static Dictionary<string, string?> RuntimeEnvironment(string executablePath)
    {
        var environment = RuntimeProbe.EnvironmentFor(executablePath);
        environment["PYTHONHOME"] = null;
        environment["PYTHONPATH"] = null;
        return environment;
    }

    private static Dictionary<string, string?> InstallEnvironment(string pythonRoot)
    {
        var environment = new Dictionary<string, string?>();
        foreach (var name in new[] { "UV_PYTHON", "UV_PYTHON_INSTALL_MIRROR", "UV_PYTHON_DOWNLOADS_JSON_URL",
                     "UV_PYTHON_INSTALL_BIN", "UV_NO_MANAGED_PYTHON", "UV_PYTHON_PREFERENCE", "VIRTUAL_ENV",
                     "CONDA_PREFIX", "PYTHONHOME", "PYTHONPATH" })
            environment[name] = null;
        environment["UV_PYTHON_INSTALL_DIR"] = pythonRoot;
        environment["UV_PYTHON_NO_REGISTRY"] = "true";
        environment["UV_PYTHON_DOWNLOADS"] = "automatic";
        environment["UV_CACHE_DIR"] = Path.Combine(pythonRoot, ".cache");
        return environment;
    }

    public async Task<RuntimeInstallPaths?> InstallAsync(string directory, Version? minimumVersion,
        Version? currentVersion, HttpClient http, CancellationToken cancellationToken)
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
        await new RuntimeDownloads(http).ExtractAsync($"https://github.com/astral-sh/uv/releases/download/{version}/{archive}",
            digest?.StartsWith("sha256:", StringComparison.Ordinal) == true ? digest[7..] : null,
            directory, zip, cancellationToken);

        var uv = zip ? "uv.exe" : Path.Combine($"uv-{target}", "uv");
        var executable = Path.Combine(directory, uv);
        var pythonRoot = Path.Combine(directory, "python");
        var request = minimumVersion is null ? "3" : $">={minimumVersion}";
        var environment = InstallEnvironment(pythonRoot);
        if (await RuntimeProcess.RunAsync(executable,
                ["--no-config", "python", "install", "--no-bin", request], cancellationToken, environment) is null)
            throw new RuntimeUnavailableException(RuntimeKind.Python);
        var python = await RuntimeProcess.RunAsync(executable,
            ["--no-config", "python", "find", "--managed-python", "--no-project", request],
            cancellationToken, environment);
        if (python is null || !Path.IsPathFullyQualified(python))
            throw new RuntimeUnavailableException(RuntimeKind.Python);

        return new RuntimeInstallPaths(Path.GetRelativePath(directory, python), uv);
    }
}
