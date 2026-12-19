using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using SkyCD.Runtime.Environments.Models;

namespace SkyCD.Runtime.Environments.Discovery;

/// <summary>Reads runtime requirements from an assembly file without loading or executing it.</summary>
public static class RuntimeRequirementReader
{
    private const string RuntimeAttributeName = "SkyCD.Runtime.Environments.Attributes.RequiresRuntimeAttribute";

    public static IReadOnlyList<RuntimeRequirement> Read(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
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

        var requirements = new List<RuntimeRequirement>();
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (string.Equals(ResolveAttributeTypeName(reader, attribute), RuntimeAttributeName,
                    StringComparison.Ordinal))
            {
                requirements.Add(ReadRuntimeRequirement(reader, attribute));
            }
        }

        return requirements;
    }

    private static RuntimeRequirement ReadRuntimeRequirement(MetadataReader reader, CustomAttribute attribute)
    {
        var blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1)
        {
            throw new BadImageFormatException("Invalid runtime requirement attribute.");
        }

        var kind = (RuntimeKind)blob.ReadInt32();
        if (!Enum.IsDefined(kind))
        {
            throw new BadImageFormatException("Unknown runtime requirement.");
        }

        return new RuntimeRequirement(kind, ReadVersion(ref blob));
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
