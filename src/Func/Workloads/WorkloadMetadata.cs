// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads;

/// <summary>
/// Contents of a workload's <c>workload.json</c> manifest. Every workload
/// package must ship one at its root; packages without it are not valid
/// workloads and are rejected at install time.
/// </summary>
internal sealed class WorkloadMetadata
{
    /// <summary>
    /// JSON Schema URL identifying the manifest format.
    /// </summary>
    [JsonPropertyName("$schema")]
    [JsonPropertyOrder(-1)]
    public required string Schema { get; init; }

    /// <summary>
    /// Package shape. Defaults to <see cref="WorkloadKind.Workload"/>.
    /// </summary>
    public WorkloadKind Kind { get; init; } = WorkloadKind.Workload;

    /// <summary>
    /// Stack supplied by this package. Executable workloads need not provide a stack.
    /// </summary>
    public StackDescriptor? Stack { get; init; }

    /// <summary>
    /// Entry-point assembly and type. Required for
    /// <see cref="WorkloadKind.Workload"/>; otherwise null.
    /// </summary>
    public EntryPointSpec? EntryPoint { get; init; }

    /// <summary>
    /// Maps normalized runtime identifiers to exact implementation package ids.
    /// Required only for <see cref="WorkloadKind.RidPointer"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Packages { get; init; }

    /// <summary>
    /// Runtime identifier of a RID-specific workload or content implementation.
    /// </summary>
    public string? RuntimeIdentifier { get; init; }

    /// <summary>
    /// Optional template directory relative to the physical package root.
    /// Only runtime workloads may declare it.
    /// </summary>
    public string? TemplateRoot { get; set; }

    /// <summary>
    /// Human-readable name for inventory and list output.
    /// </summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>
    /// One-line workload description for inventory and list output.
    /// </summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// CLI capabilities this package needs; an unknown identifier is unmet. Only allowed by the v2 package schema.
    /// </summary>
    public IReadOnlyList<string>? RequiredCapabilities { get; init; }

    /// <summary>
    /// Workload contract version: the version of the <c>FuncCliWorkload</c> or <c>FuncCliWorkloadRidPackage</c> package type in
    /// the <c>.nuspec</c> beside <c>workload.json</c>, set by <see cref="Discovery.WorkloadMetadataReader"/>. 0.0 when the
    /// package type has no version or is absent; <see langword="null"/> when the directory has no <c>.nuspec</c>.
    /// Never read from <c>workload.json</c>.
    /// </summary>
    [JsonIgnore]
    public Version? ContractVersion { get; set; }
}
