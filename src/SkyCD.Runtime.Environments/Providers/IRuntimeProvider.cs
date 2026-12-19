using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Providers;

/// <summary>Defines the environment-specific operations used by the runtime manager.</summary>
public interface IRuntimeProvider
{
    /// <summary>A unique, stable identifier for persisted application settings.</summary>
    string Id { get; }

    /// <summary>A unique directory name for managed installations.</summary>
    string StorageDirectoryName { get; }

    /// <summary>The oldest runtime version supported by this provider, if any.</summary>
    Version? MinimumSupportedVersion { get; }

    /// <summary>Discovers available system installations and their versions.</summary>
    IAsyncEnumerable<RuntimeInstallation> DiscoverSystemAsync(CancellationToken cancellationToken);

    /// <summary>Returns the identity used to compare system executable paths.</summary>
    string GetSystemIdentity(string executablePath);

    Task<Version?> ProbeRuntimeVersionAsync(string executablePath, CancellationToken cancellationToken);

    Task<Version?> ProbeManagerVersionAsync(string managerPath, CancellationToken cancellationToken);

    /// <summary>
    /// Installs into the supplied staging directory and returns paths relative to it.
    /// Returns null if the current managed installation is already up to date.
    /// </summary>
    Task<RuntimeInstallPaths?> InstallAsync(string directory, Version? minimumVersion, Version? currentVersion,
        HttpClient http, CancellationToken cancellationToken);

    RuntimeLaunch CreateRuntimeLaunch(RuntimeInstallation installation);

    /// <summary>Returns launch settings when the environment has a package manager.</summary>
    RuntimeLaunch? CreateManagerLaunch(RuntimeInstallation installation, string storageDirectory);
}
