namespace SkyCD.Runtime.Environments.Models;

/// <summary>Application-provided selection preferences for an execution environment.</summary>
/// <param name="PreferLocal">Prefer a managed installation when one exists.</param>
/// <param name="PreferredSystemPath">An optional absolute path to the preferred system installation.</param>
public sealed record RuntimePreference(bool PreferLocal = false, string? PreferredSystemPath = null);
