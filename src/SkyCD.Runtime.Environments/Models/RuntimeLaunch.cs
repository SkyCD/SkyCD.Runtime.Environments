using System.Collections.Generic;

namespace SkyCD.Runtime.Environments.Models;

/// <summary>Settings for launching a runtime or its package manager.</summary>
/// <param name="ExecutablePath">The absolute executable path.</param>
/// <param name="PrefixArguments">Arguments to add before caller arguments.</param>
/// <param name="Environment">Environment entries to set. A null value removes an inherited entry.</param>
public sealed record RuntimeLaunch(
    string ExecutablePath,
    IReadOnlyList<string> PrefixArguments,
    IReadOnlyDictionary<string, string?> Environment);
