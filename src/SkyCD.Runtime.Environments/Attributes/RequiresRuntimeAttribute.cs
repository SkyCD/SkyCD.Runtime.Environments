using System;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Attributes;

/// <summary>Declares a runtime that the host must resolve before activating this assembly.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class RequiresRuntimeAttribute(
    RuntimeKind runtime, string? minimumVersion = null) : Attribute
{
    /// <summary>The required runtime.</summary>
    public RuntimeKind Runtime { get; } = runtime;

    /// <summary>The optional inclusive lower version bound.</summary>
    public string? MinimumVersion { get; } = minimumVersion;
}
