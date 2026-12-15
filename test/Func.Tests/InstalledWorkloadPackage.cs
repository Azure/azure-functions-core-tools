// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests;

/// <summary>
/// Writes the files install leaves at a package root: a v1 <c>workload.json</c> that matches the registry entry's kind and
/// entry point, and a <c>.nuspec</c> that declares contract <c>1.0</c>. Startup's recheck skips a registered package without
/// them as damaged.
/// </summary>
internal static class InstalledWorkloadPackage
{
    public static void WriteMetadata(string packageRoot, WorkloadEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Directory.CreateDirectory(packageRoot);
        string entryPoint = entry.EntryPoint is null ? string.Empty : $$""", "entryPoint": { "assemblyPath": "{{entry.EntryPoint.AssemblyPath}}", "type": "{{entry.EntryPoint.Type}}" }""";
        File.WriteAllText(Path.Combine(packageRoot, WorkloadMetadataReader.MetadataFileName), $$"""{ "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}", "kind": "{{entry.Kind.ToWireValue()}}"{{entryPoint}} }""");
        File.WriteAllText(Path.Combine(packageRoot, $"{entry.PackageId}.nuspec"), $"""<package><metadata><id>{entry.PackageId}</id><version>{entry.PackageVersion}</version><packageTypes><packageType name="{WorkloadPackageTypes.Workload}" version="1.0" /></packageTypes></metadata></package>""");
    }
}
