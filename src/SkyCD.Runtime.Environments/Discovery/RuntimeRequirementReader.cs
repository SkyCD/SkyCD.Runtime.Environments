using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using SkyCD.Runtime.Environments.Attributes;
using SkyCD.Runtime.Environments.Exceptions;
using SkyCD.Runtime.Environments.Models;
using SkyCD.Runtime.Environments.Providers;

namespace SkyCD.Runtime.Environments.Discovery;

/// <summary>Reads runtime requirements from an assembly file without loading or executing it.</summary>
public static class RuntimeRequirementReader
{
    private static readonly string RuntimeAttributeName = typeof(RequiresRuntimeAttribute).FullName!;

    /// <summary>Resolves metadata against provider types already registered with the host.</summary>
    public static IReadOnlyList<RuntimeRequirement> Read(string fullPath, IEnumerable<Type> registeredProviderTypes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        ArgumentNullException.ThrowIfNull(registeredProviderTypes);
        var providerTypes = registeredProviderTypes.Distinct().ToArray();
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var peReader = new PEReader(stream);
        if (!peReader.HasMetadata)
        {
            return [];
        }

        var reader = peReader.GetMetadataReader();
        if (!reader.IsAssembly)
        {
            return [];
        }

        var declaringAssemblyName = reader.GetString(reader.GetAssemblyDefinition().Name);
        var requirements = new List<RuntimeRequirement>();
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (string.Equals(ResolveAttributeTypeName(reader, attribute), RuntimeAttributeName,
                    StringComparison.Ordinal))
            {
                requirements.Add(ReadRuntimeRequirement(reader, attribute, providerTypes, declaringAssemblyName));
            }
        }

        return requirements;
    }

    private static RuntimeRequirement ReadRuntimeRequirement(MetadataReader reader, CustomAttribute attribute,
        IReadOnlyList<Type> registeredProviderTypes, string declaringAssemblyName)
    {
        var blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1)
        {
            throw new BadImageFormatException("Invalid runtime requirement attribute.");
        }

        var typeName = blob.ReadSerializedString();
        if (string.IsNullOrWhiteSpace(typeName))
            throw new BadImageFormatException("Invalid runtime provider type in requirement.");

        var minimum = ReadVersion(ref blob);
        var matches = registeredProviderTypes.Where(type =>
            typeof(IRuntimeProvider).IsAssignableFrom(type) && !type.IsAbstract && !type.IsInterface &&
            !type.ContainsGenericParameters && MatchesProviderReference(type, typeName, declaringAssemblyName)).ToArray();
        if (matches.Length == 0)
            throw new RuntimeProviderNotRegisteredException(typeName);
        if (matches.Length > 1)
            throw new BadImageFormatException($"Ambiguous runtime provider reference: {typeName}.");

        return new RuntimeRequirement(matches[0], minimum);
    }

    private static bool MatchesProviderReference(Type providerType, string serializedTypeName, string declaringAssemblyName)
    {
        if (providerType.FullName is not { } fullName) return false;
        var actualAssembly = providerType.Assembly.GetName();

        // The metadata encoding can omit the assembly qualification for types defined by the declaring assembly.
        if (string.Equals(serializedTypeName, fullName, StringComparison.Ordinal))
            return string.Equals(actualAssembly.Name, declaringAssemblyName, StringComparison.OrdinalIgnoreCase);

        if (!serializedTypeName.StartsWith(fullName + ",", StringComparison.Ordinal))
            return false;

        AssemblyName reference;
        try { reference = new AssemblyName(serializedTypeName[(fullName.Length + 1)..].Trim()); }
        catch (Exception exception) when (exception is ArgumentException or FileLoadException)
        {
            throw new BadImageFormatException("Invalid runtime provider assembly reference.", exception);
        }

        // Match the assembly identity without requiring its exact version: hosts can share a newer version.
        return string.Equals(reference.Name, actualAssembly.Name, StringComparison.OrdinalIgnoreCase) &&
            (reference.CultureName is null || string.Equals(reference.CultureName, actualAssembly.CultureName,
                StringComparison.OrdinalIgnoreCase)) &&
            (reference.GetPublicKeyToken() is not { } token || token.SequenceEqual(actualAssembly.GetPublicKeyToken() ?? []));
    }

    private static Version? ReadVersion(ref BlobReader blob)
    {
        var value = blob.ReadSerializedString();
        if (value is null)
        {
            return null;
        }

        return Version.TryParse(value, out var version)
            ? version
            : throw new BadImageFormatException("Invalid minimum runtime version.");
    }

    private static string? ResolveAttributeTypeName(MetadataReader reader, CustomAttribute attribute)
    {
        try
        {
            var constructor = attribute.Constructor;
            EntityHandle typeHandle = constructor.Kind switch
            {
                HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
                HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor)
                    .GetDeclaringType(),
                _ => default
            };

            StringHandle namespaceHandle;
            StringHandle nameHandle;
            switch (typeHandle.Kind)
            {
                case HandleKind.TypeReference:
                    var typeReference = reader.GetTypeReference((TypeReferenceHandle)typeHandle);
                    namespaceHandle = typeReference.Namespace;
                    nameHandle = typeReference.Name;
                    break;
                case HandleKind.TypeDefinition:
                    var typeDefinition = reader.GetTypeDefinition((TypeDefinitionHandle)typeHandle);
                    namespaceHandle = typeDefinition.Namespace;
                    nameHandle = typeDefinition.Name;
                    break;
                default:
                    return null;
            }

            var name = reader.GetString(nameHandle);
            var @namespace = namespaceHandle.IsNil ? string.Empty : reader.GetString(namespaceHandle);
            return string.IsNullOrEmpty(@namespace) ? name : @namespace + "." + name;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }
}
