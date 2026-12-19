using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Management;

/// <summary>Resolves external runtimes for application subprocesses.</summary>
public interface IRuntimeManager
{
    /// <summary>
    /// Resolves the selected runtime or provisions the latest compatible stable release in the configured storage directory.
    /// </summary>
    /// <param name="providerType">The concrete runtime provider type.</param>
    /// <param name="minimumVersion">Optional inclusive minimum version.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The absolute executable path, or null if the selected runtime is below the minimum version.</returns>
    Task<string?> ResolveRuntimePathAsync(Type providerType, Version? minimumVersion = null, CancellationToken cancellationToken = default);

    /// <summary>Gets the package manager executable for a path returned by <see cref="ResolveRuntimePathAsync"/>.</summary>
    /// <returns>The absolute executable path, or null if the package manager is unavailable.</returns>
    Task<string?> ResolveManagerPathAsync(Type providerType, string runtimePath, CancellationToken cancellationToken = default);

    /// <summary>Gets the arguments to place before the caller's package manager arguments.</summary>
    /// <returns>The prefix arguments, or null if the package manager is unavailable.</returns>
    Task<IReadOnlyList<string>?> ResolveManagerArgsAsync(Type providerType, string runtimePath, CancellationToken cancellationToken = default);

    /// <summary>Gets the executable, prefix arguments, and environment for a custom package manager launch.</summary>
    /// <returns>The launch settings, or null if the package manager is unavailable.</returns>
    Task<RuntimeLaunch?> ResolveManagerLaunchAsync(
        Type providerType, string runtimePath, CancellationToken cancellationToken = default);

    /// <summary>Gets the launch settings for a runtime executable.</summary>
    Task<RuntimeLaunch?> ResolveRuntimeLaunchAsync(Type providerType, string runtimePath, CancellationToken cancellationToken = default);

    /// <summary>Runs the resolved runtime executable with the configured runtime defaults.</summary>
    /// <param name="providerType">The concrete runtime provider type.</param>
    /// <param name="runtimePath">A path returned by <see cref="ResolveRuntimePathAsync"/>.</param>
    /// <param name="arguments">Arguments to pass directly to the runtime executable.</param>
    /// <param name="workingDirectory">The working directory for the process.</param>
    /// <param name="environment">Additional environment entries. Runtime settings take precedence and null removes an inherited entry.</param>
    /// <param name="cancellationToken">Cancels the process and its descendants.</param>
    /// <returns>The process exit code, or null if the runtime is unavailable or could not start.</returns>
    Task<int?> RunRuntimeAsync(
        Type providerType, string runtimePath, IReadOnlyList<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string?>? environment = null, CancellationToken cancellationToken = default);

    /// <summary>Runs a package manager with the configured runtime defaults.</summary>
    /// <param name="providerType">The concrete runtime provider type whose package manager should run.</param>
    /// <param name="runtimePath">A path returned by <see cref="ResolveRuntimePathAsync"/>.</param>
    /// <param name="arguments">Arguments to append after the configured prefix arguments.</param>
    /// <param name="workingDirectory">The working directory for the process.</param>
    /// <param name="environment">Additional environment entries. Runtime settings take precedence and null removes an inherited entry.</param>
    /// <param name="cancellationToken">Cancels the process and its descendants.</param>
    /// <returns>The process exit code, or null if the package manager is unavailable or could not start.</returns>
    Task<int?> RunManagerAsync(
        Type providerType, string runtimePath, IReadOnlyList<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string?>? environment = null, CancellationToken cancellationToken = default);
}
