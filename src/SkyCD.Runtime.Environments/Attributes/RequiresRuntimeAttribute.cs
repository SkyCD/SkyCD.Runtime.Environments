using System;
using SkyCD.Runtime.Environments.Providers;

namespace SkyCD.Runtime.Environments.Attributes;

/// <summary>Declares a runtime that the host must resolve before activating this assembly.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class RequiresRuntimeAttribute : Attribute
{
    public RequiresRuntimeAttribute(Type providerType, string? minimumVersion = null)
    {
        ArgumentNullException.ThrowIfNull(providerType);
        if (!typeof(IRuntimeProvider).IsAssignableFrom(providerType) ||
            providerType.IsAbstract || providerType.IsInterface || providerType.ContainsGenericParameters)
            throw new ArgumentException("The runtime requirement must reference a concrete runtime provider.", nameof(providerType));

        ProviderType = providerType;
        MinimumVersion = minimumVersion;
    }

    /// <summary>The required provider's concrete type.</summary>
    public Type ProviderType { get; }

    /// <summary>The optional inclusive lower version bound.</summary>
    public string? MinimumVersion { get; }
}
