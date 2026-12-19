namespace SkyCD.Runtime.Environments.Models;

/// <summary>Paths relative to the staging directory of a new managed installation.</summary>
public sealed record RuntimeInstallPaths(string ExecutablePath, string? PackageManagerPath = null);
