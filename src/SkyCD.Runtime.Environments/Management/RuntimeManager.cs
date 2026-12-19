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
    private readonly IReadOnlyDictionary<Type, IRuntimeProvider> providers;
    private readonly Func<IRuntimeProvider, RuntimePreference> preferences;
    private readonly SemaphoreSlim operations = new(1);

    static RuntimeManager() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("SkyCD.Runtime.Environments");

    /// <summary>Creates a manager for the supplied installation directory, preferences and optional provider collection.</summary>
    public RuntimeManager(string root, HttpClient? http = null,
        Func<IRuntimeProvider, RuntimePreference>? preferences = null,
        IEnumerable<IRuntimeProvider>? providers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.GetFullPath(root);
        this.http = http ?? Http;
        this.preferences = preferences ?? (_ => new RuntimePreference());
        this.providers = (providers ?? DefaultProviders(new RuntimeSystemSearch())).ToDictionary(provider => provider.GetType());

        var directoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in this.providers.Values)
        {
            if (string.IsNullOrWhiteSpace(provider.Id) || !ids.Add(provider.Id))
                throw new ArgumentException($"Invalid or duplicate provider ID: {provider.Id}.", nameof(providers));

            var name = provider.StorageDirectoryName;
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." or ".lock" ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.Contains('/') || name.Contains('\\') || !directoryNames.Add(name))
                throw new ArgumentException($"Invalid or duplicate provider storage directory: {name}.", nameof(providers));
        }
    }

    internal RuntimeManager(string root, HttpClient http,
        Func<IRuntimeProvider, RuntimePreference>? preferences = null, Func<IEnumerable<string>>? systemDirectories = null,
        Func<string, bool>? isNativeExecutable = null)
        : this(root, http, preferences, DefaultProviders(new RuntimeSystemSearch(systemDirectories, isNativeExecutable)))
    {
    }

    /// <summary>The environments registered with this manager.</summary>
    public IReadOnlyCollection<Type> SupportedProviderTypes => providers.Keys.ToArray();

    private static IRuntimeProvider[] DefaultProviders(RuntimeSystemSearch search) =>
        [new NodeJsRuntimeProvider(search), new PythonRuntimeProvider(search)];

    /// <summary>Returns the registered provider for the supplied concrete type.</summary>
    public IRuntimeProvider GetProvider(Type providerType)
    {
        ArgumentNullException.ThrowIfNull(providerType);
        return providers.TryGetValue(providerType, out var provider)
            ? provider
            : throw new RuntimeProviderNotRegisteredException(providerType.FullName ?? providerType.Name);
    }

    private sealed record InstalledRuntime(Version Version, string?[] Paths, DateTimeOffset Installed);

    public Task<string?> ResolveRuntimePathAsync(Type providerType, Version? minimumVersion = null,
        CancellationToken cancellationToken = default) =>
        ResolvePathAsync(providerType, minimumVersion, cancellationToken);

    public async Task<string?> ResolveManagerPathAsync(Type providerType, string runtimePath,
        CancellationToken cancellationToken = default) =>
        (await ResolveManagerLaunchAsync(providerType, runtimePath, cancellationToken))?.ExecutablePath;

    public async Task<IReadOnlyList<string>?> ResolveManagerArgsAsync(Type providerType, string runtimePath,
        CancellationToken cancellationToken = default) =>
        (await ResolveManagerLaunchAsync(providerType, runtimePath, cancellationToken))?.PrefixArguments;

    public async Task<RuntimeLaunch?> ResolveManagerLaunchAsync(Type providerType, string runtimePath,
        CancellationToken cancellationToken = default)
    {
        var installation = await FindInstallationAsync(providerType, runtimePath, cancellationToken);
        return installation is null ? null : GetProvider(providerType).CreateManagerLaunch(installation, ProviderRoot(providerType));
    }

    public async Task<RuntimeLaunch?> ResolveRuntimeLaunchAsync(Type providerType, string runtimePath,
        CancellationToken cancellationToken = default)
    {
        var installation = await FindInstallationAsync(providerType, runtimePath, cancellationToken);
        return installation is null ? null : GetProvider(providerType).CreateRuntimeLaunch(installation);
    }

    public async Task<int?> RunRuntimeAsync(Type providerType, string runtimePath, IReadOnlyList<string> arguments,
        string workingDirectory, IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var launch = await ResolveRuntimeLaunchAsync(providerType, runtimePath, cancellationToken);
        return launch is null ? null : await RuntimeProcess.RunLaunchAsync(launch.ExecutablePath, launch.PrefixArguments.Concat(arguments),
            workingDirectory, launch.Environment, environment, cancellationToken);
    }

    public async Task<int?> RunManagerAsync(Type providerType, string runtimePath, IReadOnlyList<string> arguments,
        string workingDirectory, IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken cancellationToken = default)
    {
        var launch = await ResolveManagerLaunchAsync(providerType, runtimePath, cancellationToken);
        return launch is null ? null : await RuntimeProcess.RunLaunchAsync(launch.ExecutablePath, launch.PrefixArguments.Concat(arguments),
            workingDirectory, launch.Environment, environment, cancellationToken);
    }

    private Task<RuntimeInstallation?> FindInstallationAsync(Type providerType, string runtimePath,
        CancellationToken cancellationToken) =>
        WithLockAsync(() => FindInstallationCoreAsync(providerType, runtimePath, cancellationToken), cancellationToken);

    private async Task<RuntimeInstallation?> FindInstallationCoreAsync(Type providerType, string runtimePath,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(runtimePath)) return null;
        var local = ReadManaged(providerType).FirstOrDefault(item => RuntimeSystemSearch.PathComparer.Equals(item.ExecutablePath, runtimePath));
        if (local is not null) return local;
        await foreach (var system in FindSystemInstallationsAsync(providerType, cancellationToken))
        {
            if (SameSystemPath(providerType, system.ExecutablePath, runtimePath)) return system;
        }

        return null;
    }

    /// <summary>Resolves or installs a compatible environment, throwing if the selected version is too old.</summary>
    public Task<RuntimeInstallation> EnsureRuntimeAsync(Type providerType, Version? minimumVersion = null,
        CancellationToken cancellationToken = default) =>
        WithLockAsync(() => ResolveCoreAsync(providerType, minimumVersion, cancellationToken), cancellationToken);

    private async Task<string?> ResolvePathAsync(Type providerType, Version? minimum,
        CancellationToken cancellationToken)
    {
        try { return (await EnsureRuntimeAsync(providerType, minimum, cancellationToken)).ExecutablePath; }
        catch (RuntimeVersionTooOldException) { return null; }
    }

    private async Task<RuntimeInstallation> ResolveCoreAsync(Type providerType, Version? minimum,
        CancellationToken cancellationToken)
    {
        var provider = GetProvider(providerType);
        if (provider.MinimumSupportedVersion is { } supported && (minimum is null || minimum < supported))
            minimum = supported;

        bool Matches(Version version) => RuntimeVersion.MeetsMinimum(version, minimum);
        var preference = preferences(provider);
        var local = ReadManaged(providerType).FirstOrDefault();
        if (preference.PreferLocal)
        {
            if (local is null) return await InstallAsync(providerType, minimum, cancellationToken);
            EnsureMinimum(providerType, local.Version, minimum);
            return local;
        }

        RuntimeInstallation? latestSystem = null;
        await foreach (var system in FindSystemInstallationsAsync(providerType, cancellationToken))
        {
            if (!preference.PreferLocal && preference.PreferredSystemPath is { } path && SameSystemPath(providerType, system.ExecutablePath, path))
            {
                EnsureMinimum(providerType, system.Version, minimum);
                return system;
            }

            if (Matches(system.Version) && (latestSystem is null || system.Version > latestSystem.Version))
                latestSystem = system;
        }

        return latestSystem ?? (local is not null && Matches(local.Version) ? local : null)
            ?? await InstallAsync(providerType, minimum, cancellationToken);
    }

    public async Task<RuntimeStatus> InspectAsync(Type providerType, CancellationToken cancellationToken = default)
    {
        var local = ReadManaged(providerType).FirstOrDefault();
        var systems = new List<RuntimeSystemInstallation>();
        await foreach (var system in FindSystemInstallationsAsync(providerType, cancellationToken))
        {
            systems.Add(new RuntimeSystemInstallation(system, await ProbeManagerAsync(providerType, system, cancellationToken)));
        }

        var preference = preferences(GetProvider(providerType));
        var preferred = preference.PreferredSystemPath is { } path
            ? systems.FirstOrDefault(system => SameSystemPath(providerType, system.Installation.ExecutablePath, path)) : null;
        var active = preferred ?? systems.MaxBy(system => system.Installation.Version);
        return new RuntimeStatus(local, systems, active?.Installation.ExecutablePath, preference.PreferLocal,
            await ProbeManagerAsync(providerType, local, cancellationToken), preference.PreferredSystemPath);
    }

    /// <summary>Installs or updates a managed environment independently of the current selection preference.</summary>
    public Task<RuntimeInstallation> InstallOrUpdateAsync(Type providerType, CancellationToken cancellationToken = default) =>
        WithLockAsync(() => InstallAsync(providerType, null, cancellationToken), cancellationToken);

    /// <summary>Removes managed installations for the requested environment.</summary>
    public Task RemoveAsync(Type providerType, CancellationToken cancellationToken = default) =>
        WithLockAsync(() =>
        {
            var directory = ProviderRoot(providerType);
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

    private Task<Version?> ProbeManagerAsync(Type providerType, RuntimeInstallation? installation,
        CancellationToken cancellationToken) => installation?.PackageManagerPath is { } manager
        ? GetProvider(providerType).ProbeManagerVersionAsync(manager, cancellationToken)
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

    private async Task<RuntimeInstallation> InstallAsync(Type providerType, Version? minimum,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var provider = GetProvider(providerType);
        if (provider.MinimumSupportedVersion is { } supported && (minimum is null || minimum < supported))
            minimum = supported;
        var previous = ReadManaged(providerType).FirstOrDefault(item => RuntimeVersion.MeetsMinimum(item.Version, minimum));
        var directory = Directory.CreateDirectory(Path.Combine(ProviderRoot(providerType), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var paths = await provider.InstallAsync(directory, minimum, previous?.Version, http, timeout.Token);
            if (paths is null && previous is not null)
            {
                Directory.Delete(directory, recursive: true);
                return previous;
            }
            if (paths is null) throw new RuntimeUnavailableException(provider.Id);

            var executable = ResolveChild(directory, paths.ExecutablePath);
            var manager = paths.PackageManagerPath is { } managerPath ? ResolveChild(directory, managerPath) : null;
            if (executable is null || (paths.PackageManagerPath is not null && manager is null) ||
                await provider.ProbeRuntimeVersionAsync(executable, timeout.Token) is not { } found)
                throw new RuntimeUnavailableException(provider.Id);
            EnsureMinimum(providerType, found, minimum ?? provider.MinimumSupportedVersion);

            var installation = new RuntimeInstallation(executable, found, manager);
            if (previous is not null && (previous.Version > found || previous.Version == found &&
                !await HasNewerManagerAsync(providerType, previous, installation, timeout.Token)))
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

    private async Task<bool> HasNewerManagerAsync(Type providerType, RuntimeInstallation previous,
        RuntimeInstallation candidate, CancellationToken cancellationToken)
    {
        if (candidate.PackageManagerPath is null) return false;
        if (previous.PackageManagerPath is null) return true;
        var current = await ProbeManagerAsync(providerType, previous, cancellationToken);
        var next = await ProbeManagerAsync(providerType, candidate, cancellationToken);
        return next is not null && (current is null || next > current);
    }

    private string ProviderRoot(Type providerType) => Path.Combine(root, GetProvider(providerType).StorageDirectoryName);

    private IEnumerable<RuntimeInstallation> ReadManaged(Type providerType)
    {
        var directory = ProviderRoot(providerType);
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

    private async IAsyncEnumerable<RuntimeInstallation> FindSystemInstallationsAsync(Type providerType,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var provider = GetProvider(providerType);
        var seen = new HashSet<string>(RuntimeSystemSearch.PathComparer);
        await foreach (var installation in provider.DiscoverSystemAsync(cancellationToken))
        {
            if (RuntimeVersion.MeetsMinimum(installation.Version, provider.MinimumSupportedVersion) &&
                seen.Add(provider.GetSystemIdentity(installation.ExecutablePath)))
                yield return installation;
        }
    }

    private bool SameSystemPath(Type providerType, string first, string second)
    {
        var provider = GetProvider(providerType);
        return RuntimeSystemSearch.PathComparer.Equals(provider.GetSystemIdentity(first), provider.GetSystemIdentity(second));
    }

    private void EnsureMinimum(Type providerType, Version found, Version? minimum)
    {
        if (minimum is not null && !RuntimeVersion.MeetsMinimum(found, minimum))
            throw new RuntimeVersionTooOldException(GetProvider(providerType).Id, found, minimum);
    }
}
