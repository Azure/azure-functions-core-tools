// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

internal interface IWorkloadDeploymentService
{
    public Task<WorkloadEntry> GetUpdateTargetAsync(string packageId, NuGetVersion? targetInstalledVersion,
        WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default);

    public Task<WorkloadInstallResult?> TryReuseExplicitAsync(string packageId, string version, WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default);

    public Task<WorkloadInstallResult?> TryReuseImplementationAsync(string packageId, string version, string runtimeIdentifier,
        LogicalPackage logicalPackage, WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default);

    public Task<WorkloadInstallResult?> TryReuseImplementationForUpdateAsync(WorkloadEntry currentEntry, string packageId, string version,
        string runtimeIdentifier, LogicalPackage logicalPackage, CancellationToken cancellationToken = default);

    public Task<WorkloadInstallResult> InstallAsync(InspectedWorkloadPackage package, string source, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, bool force, IProgress<WorkloadInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    public Task<WorkloadEntry> UpdateAsync(WorkloadEntry currentEntry, InspectedWorkloadPackage package, string source,
        WorkloadOwnershipKind ownership, LogicalPackage? logicalPackage, IProgress<WorkloadInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);

    public Task<bool> UninstallAsync(string packageId, string version, WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the ownership of (<paramref name="packageId"/>, <paramref name="version"/>) only if a newer version with
    /// the same ownership is still installed, checking and removing under the registry lock.
    /// </summary>
    /// <returns><c>true</c> when the ownership was removed; <c>false</c> when no newer version remains or none existed.</returns>
    public Task<bool> UninstallIfSupersededAsync(string packageId, string version, WorkloadOwnershipKind ownership,
        CancellationToken cancellationToken = default);
}
