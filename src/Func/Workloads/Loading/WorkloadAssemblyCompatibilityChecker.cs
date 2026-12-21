// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Workloads.Loading;

/// <summary>
/// Verifies a workload assembly's <c>Azure.Functions.Cli.Abstractions</c> reference can be satisfied by the
/// copy bundled with the CLI, reading metadata only so the workload is never loaded.
/// </summary>
internal sealed class WorkloadAssemblyCompatibilityChecker(IFileSystem fileSystem, Version bundledAbstractionsVersion)
{
    private const string AbstractionsAssemblyName = "Azure.Functions.Cli.Abstractions";

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    private readonly Version _bundledAbstractionsVersion = bundledAbstractionsVersion
        ?? throw new ArgumentNullException(nameof(bundledAbstractionsVersion));

    public WorkloadAssemblyCompatibilityChecker(IFileSystem fileSystem)
        : this(fileSystem, typeof(Workload).Assembly.GetName().Version!)
    {
    }

    /// <summary>
    /// Throws when <paramref name="assemblyPath"/> references a newer major or minor version of Abstractions than the CLI provides.
    /// </summary>
    /// <exception cref="InvalidWorkloadException">
    /// The assembly metadata is invalid or missing, or the referenced Abstractions version is newer than the bundled version.
    /// </exception>
    public void Validate(string packageId, string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);

        Version? referencedVersion = ReadAbstractionsReference(packageId, assemblyPath);
        if (referencedVersion is null || IsCompatible(referencedVersion, _bundledAbstractionsVersion))
        {
            return;
        }

        throw new InvalidWorkloadException(
            $"[{packageId}] Could not load workload: '{Path.GetFileName(assemblyPath)}' requires {AbstractionsAssemblyName} " +
            $"{referencedVersion.Major}.{referencedVersion.Minor}, but this CLI provides " +
            $"{_bundledAbstractionsVersion.Major}.{_bundledAbstractionsVersion.Minor}. " +
            "Update the CLI or install a workload version compatible with this CLI.");
    }

    internal static bool IsCompatible(Version referenced, Version bundled)
        => referenced.Major < bundled.Major || (referenced.Major == bundled.Major && referenced.Minor <= bundled.Minor);

    private Version? ReadAbstractionsReference(string packageId, string assemblyPath)
    {
        try
        {
            using Stream stream = _fileSystem.GetFile(assemblyPath).OpenRead();
            using PEReader peReader = new(stream);
            if (!peReader.HasMetadata)
            {
                throw new InvalidWorkloadException($"[{packageId}] Could not load workload: '{assemblyPath}' does not contain assembly metadata.");
            }

            MetadataReader metadata = peReader.GetMetadataReader();
            foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
            {
                AssemblyReference reference = metadata.GetAssemblyReference(handle);
                if (metadata.StringComparer.Equals(reference.Name, AbstractionsAssemblyName, ignoreCase: true))
                {
                    return reference.Version;
                }
            }

            return null;
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidWorkloadException($"[{packageId}] Could not load workload: '{assemblyPath}' has invalid assembly metadata. {ex.Message}", ex);
        }
    }
}
