// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Reads the workload contract that the Workload SDK writes into a workload's assembly, from the same property as its package
/// type version: <c>[assembly: AssemblyMetadata("FuncCliWorkload", "1.0")]</c>, or <c>FuncCliWorkloadRidPackage</c> for a
/// runtime-specific implementation package. Reads metadata with System.Reflection.Metadata only; never loads the assembly or
/// runs workload code.
/// </summary>
internal static class WorkloadAssemblyContract
{
    /// <summary>
    /// The attribute name for a package's assembly, the same as its package type: <see cref="WorkloadPackageTypes.RuntimeIdentifierPackage"/>
    /// for a runtime-specific implementation package, otherwise <see cref="WorkloadPackageTypes.Workload"/>.
    /// </summary>
    public static string GetName(bool runtimeIdentifierPackage) => runtimeIdentifierPackage ? WorkloadPackageTypes.RuntimeIdentifierPackage : WorkloadPackageTypes.Workload;

    /// <summary>
    /// Reads the contract from the assembly file at <paramref name="assemblyPath"/>, reading only its metadata and closing the
    /// file before it returns.
    /// </summary>
    /// <returns>The contract version, or <see langword="null"/> when the assembly has no attribute named <paramref name="name"/>,
    /// as for a workload built before the SDK wrote one.</returns>
    /// <exception cref="InvalidWorkloadException">The file isn't a .NET assembly, or the attribute's value isn't a version.</exception>
    /// <exception cref="IOException">The file is missing (<see cref="FileNotFoundException"/>, <see cref="DirectoryNotFoundException"/>)
    /// or can't be read right now.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    public static Version? Read(string assemblyPath, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        using FileStream stream = new(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Read(stream, name, assemblyPath);
    }

    /// <summary>
    /// Reads the contract from an assembly image in <paramref name="assembly"/>, which must be seekable.
    /// </summary>
    /// <param name="assembly">The assembly image; left open.</param>
    /// <param name="name">The attribute name, from <see cref="GetName"/>.</param>
    /// <param name="displayPath">Path named in errors.</param>
    /// <returns>The contract version, or <see langword="null"/> when the assembly has no attribute named <paramref name="name"/>.</returns>
    /// <exception cref="InvalidWorkloadException">The image isn't a .NET assembly, or the attribute's value isn't a version.</exception>
    public static Version? Read(Stream assembly, string name, string displayPath)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        try
        {
            using var pe = new PEReader(assembly, PEStreamOptions.LeaveOpen | PEStreamOptions.PrefetchMetadata);
            if (!pe.HasMetadata)
            {
                throw new InvalidWorkloadException($"'{displayPath}' isn't a .NET assembly.");
            }

            MetadataReader metadata = pe.GetMetadataReader();
            if (!metadata.IsAssembly)
            {
                throw new InvalidWorkloadException($"'{displayPath}' isn't a .NET assembly.");
            }

            foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = metadata.GetCustomAttribute(handle);
                if (!IsAssemblyMetadataAttribute(metadata, attribute))
                {
                    continue;
                }

                // AssemblyMetadataAttribute(string key, string value): the prolog, then both arguments as serialized strings.
                BlobReader value = metadata.GetBlobReader(attribute.Value);
                if (value.ReadUInt16() != 1 || !string.Equals(value.ReadSerializedString(), name, StringComparison.Ordinal))
                {
                    continue;
                }

                string? contract = value.ReadSerializedString();
                return Version.TryParse(contract, out Version? version)
                    ? version
                    : throw new InvalidWorkloadException($"'{displayPath}' declares an invalid {name} contract version '{contract}'.");
            }

            return null;
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidWorkloadException($"'{displayPath}' isn't a .NET assembly: {ex.Message.TrimEnd('.')}.", ex);
        }
    }

    /// <summary>
    /// Describes how a workload's assembly contract differs from its package's (the package type version in its
    /// <c>.nuspec</c>), or returns <see langword="null"/> when they're the same version. A package without one reads as 0.0.
    /// </summary>
    public static string? DescribeMismatch(Version assemblyContract, Version? packageContract)
    {
        ArgumentNullException.ThrowIfNull(assemblyContract);
        Version package = packageContract ?? WorkloadContract.Undeclared;
        return WorkloadContract.Normalize(assemblyContract) == WorkloadContract.Normalize(package)
            ? null
            : WorkloadCompatibilityMessages.AssemblyContractMismatch(assemblyContract, package);
    }

    private static bool IsAssemblyMetadataAttribute(MetadataReader metadata, CustomAttribute attribute)
    {
        EntityHandle type = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            _ => default,
        };

        (StringHandle Namespace, StringHandle Name) typeName;
        if (type.Kind == HandleKind.TypeReference)
        {
            TypeReference reference = metadata.GetTypeReference((TypeReferenceHandle)type);
            typeName = (reference.Namespace, reference.Name);
        }
        else if (type.Kind == HandleKind.TypeDefinition)
        {
            TypeDefinition definition = metadata.GetTypeDefinition((TypeDefinitionHandle)type);
            typeName = (definition.Namespace, definition.Name);
        }
        else
        {
            return false;
        }

        return metadata.StringComparer.Equals(typeName.Name, nameof(System.Reflection.AssemblyMetadataAttribute))
            && metadata.StringComparer.Equals(typeName.Namespace, "System.Reflection");
    }
}
