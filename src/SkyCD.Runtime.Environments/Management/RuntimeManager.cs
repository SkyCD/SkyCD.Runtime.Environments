using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Exceptions;
using SkyCD.Runtime.Environments.Discovery;
using SkyCD.Runtime.Environments.Execution;
using SkyCD.Runtime.Environments.Models;
using SkyCD.Runtime.Environments.Providers;
using SkyCD.Runtime.Environments.Providers.NodeJs;
using SkyCD.Runtime.Environments.Providers.Python;

namespace SkyCD.Runtime.Environments.Management;

public sealed class RuntimeManager : IRuntimeManager
{
    private static readonly HttpClient Http = new() { MaxResponseContentBufferSize = 8 * 1024 * 1024 };
    private readonly string root;
    private readonly HttpClient http;
    private readonly IReadOnlyDictionary<RuntimeKind, IRuntimeProvider> providers;
    private readonly Func<RuntimeKind, RuntimePreference> preferences;
    private readonly SemaphoreSlim operations = new(1);

    static RuntimeManager() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("SkyCD.Runtime.Environments");

    /// <summary>Creates a manager for the supplied installation directory, preferences and optional provider collection.</summary>
    public RuntimeManager(string root, HttpClient? http = null,
        Func<RuntimeKind, RuntimePreference>? preferences = null,
        IEnumerable<IRuntimeProvider>? providers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.GetFullPath(root);
        this.http = http ?? Http;
        this.preferences = preferences ?? (_ => new RuntimePreference());
        this.providers = (providers ?? DefaultProviders(new RuntimeSystemSearch())).ToDictionary(provider => provider.Kind);

        var directoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in this.providers.Values)
        {
            var name = provider.StorageDirectoryName;
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." or ".lock" ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.Contains('/') || name.Contains('\\') || !directoryNames.Add(name))
                throw new ArgumentException($"Invalid or duplicate provider storage directory: {name}.", nameof(providers));
        }
    }

    internal RuntimeManager(string root, HttpClient http,
        Func<RuntimeKind, RuntimePreference>? preferences = null, Func<IEnumerable<string>>? systemDirectories = null,
        Func<string, bool>? isNativeExecutable = null)
        : this(root, http, preferences, DefaultProviders(new RuntimeSystemSearch(systemDirectories, isNativeExecutable)))
    {
    }

    /// <summary>The environments registered with this manager.</summary>
    public IReadOnlyCollection<RuntimeKind> SupportedKinds => providers.Keys.ToArray();

    private static IRuntimeProvider[] DefaultProviders(RuntimeSystemSearch search) =>
        [new NodeJsRuntimeProvider(search), new PythonRuntimeProvider(search)];

    private IRuntimeProvider GetProvider(RuntimeKind kind) =>
        providers.TryGetValue(kind, out var provider) ? provider : throw new ArgumentOutOfRangeException(nameof(kind));

    private sealed record InstalledRuntime(Version Version, string?[] Paths, DateTimeOffset Installed);

    public Task<string?> ResolveRuntimePathAsync(RuntimeKind kind, Version? minimumVersion = null,
        CancellationToken cancellationToken = default) =>
        ResolvePathAsync(kind, minimumVersion, cancellationToken);

    public async Task<string?> ResolveManagerPathAsync(RuntimeKind kind, string runtimePath,
        CancellationToken cancellationToken = default) =>
        (await ResolveManagerLaunchAsync(kind, runtimePath, cancellationToken))?.ExecutablePath;

    public async Task<IReadOnlyList<string>?> ResolveManagerArgsAsync(RuntimeKind kind, string runtimePath,
        CancellationToken cancellationToken = default) =>
        (await ResolveManagerLaunchAsync(kind, runtimePath, cancellationToken))?.PrefixArguments;

    public async Task<RuntimeLaunch?> ResolveManagerLaunchAsync(RuntimeKind kind, string runtimePath,
        CancellationToken cancellationToken = default)
    {
        var installation = await FindInstallationAsync(kind, runtimePath, cancellationToken);
        return installation is null ? null : GetProvider(kind).CreateManagerLaunch(installation, KindRoot(kind));
    }

    public async Task<RuntimeLaunch?> ResolveRuntimeLaunchAsync(RuntimeKind kind, string runtimePath,
        CancellationToken cancellationToken = default)
    {
        var installation = await FindInstallationAsync(kind, runtimePath, cancellationToken);
        return installation is null ? null : GetProvider(kind).CreateRuntimeLaunch(installation);
    }

    public async Task<int?> RunRuntimeAsync(RuntimeKind kind, string runtimePath, IReadOnlyList<string> arguments,
        string workingDirectory, IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var launch = await ResolveRuntimeLaunchAsync(kind, runtimePath, cancellationToken);
        return launch is null ? null : await RuntimeProcess.RunLaunchAsync(launch.ExecutablePath, launch.PrefixArguments.Concat(arguments),
            workingDirectory, launch.Environment, environment, cancellationToken);
    }

    public async Task<int?> RunManagerAsync(RuntimeKind kind, string runtimePath, IReadOnlyList<string> arguments,
        string workingDirectory, IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var launch = await ResolveManagerLaunchAsync(kind, runtimePath, cancellationToken);
        return launch is null ? null : await RuntimeProcess.RunLaunchAsync(launch.ExecutablePath, launch.PrefixArguments.Concat(arguments),
            workingDirectory, launch.Environment, environment, cancellationToken);
    }

    private Task<RuntimeInstallation?> FindInstallationAsync(RuntimeKind kind, string runtimePath,
        CancellationToken cancellationToken) =>
        WithLockAsync(() => FindInstallationCoreAsync(kind, runtimePath, cancellationToken), cancellationToken);

    private async Task<RuntimeInstallation?> FindInstallationCoreAsync(RuntimeKind kind, string runtimePath,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(runtimePath)) return null;
        var local = ReadManaged(kind).FirstOrDefault(item => RuntimeSystemSearch.PathComparer.Equals(item.ExecutablePath, runtimePath));
        if (local is not null) return local;
        await foreach (var system in FindSystemInstallationsAsync(kind, cancellationToken))
        {
            if (SameSystemPath(kind, system.ExecutablePath, runtimePath)) return system;
        }

        return null;
    }

    /// <summary>Resolves or installs a compatible environment, throwing if the selected version is too old.</summary>
    public Task<RuntimeInstallation> EnsureRuntimeAsync(RuntimeKind kind, Version? minimumVersion = null,
        CancellationToken cancellationToken = default) =>
        WithLockAsync(() => ResolveCoreAsync(kind, minimumVersion, cancellationToken), cancellationToken);

    private async Task<string?> ResolvePathAsync(RuntimeKind kind, Version? minimum,
        CancellationToken cancellationToken)
    {
        try { return (await EnsureRuntimeAsync(kind, minimum, cancellationToken)).ExecutablePath; }
        catch (RuntimeVersionTooOldException) { return null; }
    }

    private async Task<RuntimeInstallation> ResolveCoreAsync(RuntimeKind kind, Version? minimum,
        CancellationToken cancellationToken)
    {
        var provider = GetProvider(kind);
        if (provider.MinimumSupportedVersion is { } supported && (minimum is null || minimum < supported))
            minimum = supported;

        bool Matches(Version version) => RuntimeVersion.MeetsMinimum(version, minimum);
        var preference = preferences(kind);
        var local = ReadManaged(kind).FirstOrDefault();
        if (preference.PreferLocal)
        {
            if (local is null) return await InstallAsync(kind, minimum, cancellationToken);
            EnsureMinimum(kind, local.Version, minimum);
            return local;
        }

        RuntimeInstallation? latestSystem = null;
        await foreach (var system in FindSystemInstallationsAsync(kind, cancellationToken))
        {
            if (!preference.PreferLocal && preference.PreferredSystemPath is { } path && SameSystemPath(kind, system.ExecutablePath, path))
            {
                EnsureMinimum(kind, system.Version, minimum);
                return system;
            }

            if (Matches(system.Version) && (latestSystem is null || system.Version > latestSystem.Version))
                latestSystem = system;
        }

        return latestSystem ?? (local is not null && Matches(local.Version) ? local : null)
            ?? await InstallAsync(kind, minimum, cancellationToken);
    }

    public async Task<RuntimeStatus> InspectAsync(RuntimeKind kind, CancellationToken cancellationToken = default)
    {
        var local = ReadManaged(kind).FirstOrDefault();
        var systems = new List<RuntimeSystemInstallation>();
        await foreach (var system in FindSystemInstallationsAsync(kind, cancellationToken))
        {
            systems.Add(new RuntimeSystemInstallation(system, await ProbeManagerAsync(kind, system, cancellationToken)));
        }

        var preference = preferences(kind);
        var preferred = preference.PreferredSystemPath is { } path
            ? systems.FirstOrDefault(system => SameSystemPath(kind, system.Installation.ExecutablePath, path)) : null;
        var active = preferred ?? systems.MaxBy(system => system.Installation.Version);
        return new RuntimeStatus(local, systems, active?.Installation.ExecutablePath, preference.PreferLocal,
            await ProbeManagerAsync(kind, local, cancellationToken), preference.PreferredSystemPath);
    }

    /// <summary>Installs or updates a managed environment independently of the current selection preference.</summary>
    public Task<RuntimeInstallation> InstallOrUpdateAsync(RuntimeKind kind, CancellationToken cancellationToken = default) =>
        WithLockAsync(() => InstallAsync(kind, null, cancellationToken), cancellationToken);

    /// <summary>Removes managed installations for the requested environment.</summary>
    public Task RemoveAsync(RuntimeKind kind, CancellationToken cancellationToken = default) =>
        WithLockAsync(() =>
        {
            var directory = KindRoot(kind);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            return Task.FromResult(true);
        }, cancellationToken);

    private async Task<T> WithLockAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken);
        try
        {
            using var lease = await LockInstallationAsync(cancellationToken);
            return await action();
        }
        finally
        {
            operations.Release();
        }
    }

    private Task<Version?> ProbeManagerAsync(RuntimeKind kind, RuntimeInstallation? installation,
        CancellationToken cancellationToken) => installation?.PackageManagerPath is { } manager
        ? GetProvider(kind).ProbeManagerVersionAsync(manager, cancellationToken)
        : Task.FromResult<Version?>(null);

    private async Task<FileStream> LockInstallationAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(root);
        var lockPath = Path.Combine(root, ".lock");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 11 or 32 or 33 or 35)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150), timeout.Token);
            }
        }
    }

    private async Task<RuntimeInstallation> InstallAsync(RuntimeKind kind, Version? minimum,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var provider = GetProvider(kind);
        if (provider.MinimumSupportedVersion is { } supported && (minimum is null || minimum < supported))
            minimum = supported;
        var previous = ReadManaged(kind).FirstOrDefault(item => RuntimeVersion.MeetsMinimum(item.Version, minimum));
        var directory = Directory.CreateDirectory(Path.Combine(KindRoot(kind), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var paths = await provider.InstallAsync(directory, minimum, previous?.Version, http, timeout.Token);
            if (paths is null && previous is not null)
            {
                Directory.Delete(directory, recursive: true);
                return previous;
            }
            if (paths is null) throw new RuntimeUnavailableException(kind);

            var executable = ResolveChild(directory, paths.ExecutablePath);
            var manager = paths.PackageManagerPath is { } managerPath ? ResolveChild(directory, managerPath) : null;
            if (executable is null || (paths.PackageManagerPath is not null && manager is null) ||
                await provider.ProbeRuntimeVersionAsync(executable, timeout.Token) is not { } found)
                throw new RuntimeUnavailableException(kind);
            EnsureMinimum(kind, found, minimum ?? provider.MinimumSupportedVersion);

            var installation = new RuntimeInstallation(executable, found, manager);
            if (previous is not null && (previous.Version > found || previous.Version == found &&
                !await HasNewerManagerAsync(kind, previous, installation, timeout.Token)))
            {
                Directory.Delete(directory, recursive: true);
                return previous;
            }

            var manifest = new InstalledRuntime(found, [paths.ExecutablePath, paths.PackageManagerPath], DateTimeOffset.UtcNow);
            var staging = Path.Combine(directory, "runtime.pending");
            await File.WriteAllTextAsync(staging, JsonSerializer.Serialize(manifest), timeout.Token);
            File.Move(staging, Path.Combine(directory, "runtime.json"));
            return installation;
        }
        catch
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private async Task<bool> HasNewerManagerAsync(RuntimeKind kind, RuntimeInstallation previous,
        RuntimeInstallation candidate, CancellationToken cancellationToken)
    {
        if (candidate.PackageManagerPath is null) return false;
        if (previous.PackageManagerPath is null) return true;
        var current = await ProbeManagerAsync(kind, previous, cancellationToken);
        var next = await ProbeManagerAsync(kind, candidate, cancellationToken);
        return next is not null && (current is null || next > current);
    }

    private string KindRoot(RuntimeKind kind) => Path.Combine(root, GetProvider(kind).StorageDirectoryName);

    private IEnumerable<RuntimeInstallation> ReadManaged(RuntimeKind kind)
    {
        var directory = KindRoot(kind);
        if (!Directory.Exists(directory)) return [];

        return Directory.EnumerateDirectories(directory)
            .Select(path => (Path: path, Manifest: ReadManifest(path)))
            .Where(item => item.Manifest is not null)
            .OrderByDescending(item => item.Manifest!.Version)
            .ThenByDescending(item => item.Manifest!.Installed)
            .Select(item => ReadInstallation(item.Path, item.Manifest!))
            .OfType<RuntimeInstallation>();
    }

    private static InstalledRuntime? ReadManifest(string directory)
    {
        var path = Path.Combine(directory, "runtime.json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<InstalledRuntime>(File.ReadAllText(path)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static RuntimeInstallation? ReadInstallation(string directory, InstalledRuntime manifest)
    {
        if (manifest.Paths is not [var executablePath, var managerPath] || manifest.Version is null ||
            ResolveChild(directory, executablePath) is not { } executable)
            return null;

        var manager = managerPath is null ? null : ResolveChild(directory, managerPath);
        return managerPath is null || manager is not null
            ? new RuntimeInstallation(executable, manifest.Version, manager)
            : null;
    }

    private static string? ResolveChild(string directory, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
        var path = Path.GetFullPath(relative, directory);
        return path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(path)
            ? path
            : null;
    }

    private async IAsyncEnumerable<RuntimeInstallation> FindSystemInstallationsAsync(RuntimeKind kind,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var provider = GetProvider(kind);
        var seen = new HashSet<string>(RuntimeSystemSearch.PathComparer);
        await foreach (var installation in provider.DiscoverSystemAsync(cancellationToken))
        {
            if (RuntimeVersion.MeetsMinimum(installation.Version, provider.MinimumSupportedVersion) &&
                seen.Add(provider.GetSystemIdentity(installation.ExecutablePath)))
                yield return installation;
        }
    }

    private bool SameSystemPath(RuntimeKind kind, string first, string second)
    {
        var provider = GetProvider(kind);
        return RuntimeSystemSearch.PathComparer.Equals(provider.GetSystemIdentity(first), provider.GetSystemIdentity(second));
    }

    private static void EnsureMinimum(RuntimeKind kind, Version found, Version? minimum)
    {
        if (minimum is not null && !RuntimeVersion.MeetsMinimum(found, minimum))
            throw new RuntimeVersionTooOldException(kind, found, minimum);
    }
}
