// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Leases each install an <see cref="IWorkloadInstaller"/> returns, so its directory stays in place while this process
/// uses it, for example when <c>func start</c> runs the host or a worker it just installed.
/// </summary>
/// <remarks>
/// After leasing, the registry is read again: another process can replace the install and reuse its directory before the
/// lease is taken, so the result uses the entry the registry holds for the leased directory.
/// </remarks>
internal sealed class LeasingWorkloadInstaller(IWorkloadInstaller inner, IWorkloadUsageLeases usageLeases, IWorkloadStore store) : IWorkloadInstaller
{
    private readonly IWorkloadInstaller _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly IWorkloadUsageLeases _usageLeases = usageLeases ?? throw new ArgumentNullException(nameof(usageLeases));
    private readonly IWorkloadStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<WorkloadInstallResult> InstallFromPackageAsync(string nupkgPath, bool force = false,
        IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false, CancellationToken cancellationToken = default)
    {
        WorkloadInstallResult result = await _inner.InstallFromPackageAsync(nupkgPath, force, progress, allowUntrusted, cancellationToken);
        return result with { Entry = await LeaseAsync(result.Entry, cancellationToken) };
    }

    public async Task<WorkloadInstallResult> InstallFromCatalogAsync(string packageId, NuGetVersion? version, string? source,
        bool? includePrerelease, bool exact, bool force, IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false,
        WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default)
    {
        WorkloadInstallResult result = await _inner.InstallFromCatalogAsync(
            packageId, version, source, includePrerelease, exact, force, progress, allowUntrusted, requiredStack, cancellationToken);
        return result with { Entry = await LeaseAsync(result.Entry, cancellationToken) };
    }

    public Task<string?> FindNewerVersionAsync(string packageId, NuGetVersion version, string? source,
        bool? includePrerelease, CancellationToken cancellationToken = default)
        => _inner.FindNewerVersionAsync(packageId, version, source, includePrerelease, cancellationToken);

    public async Task<WorkloadUpdateResult> UpdateAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false,
        CancellationToken cancellationToken = default)
    {
        WorkloadUpdateResult result = await _inner.UpdateAsync(
            packageId, targetInstalledVersion, source, includePrerelease, allowMajor, progress, allowUntrusted, cancellationToken);
        return result with { Entry = await LeaseAsync(result.Entry, cancellationToken) };
    }

    public async Task<WorkloadUpdateResult> UpdateAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, WorkloadOwnershipKind ownership, IProgress<WorkloadInstallProgress>? progress = null,
        bool allowUntrusted = false, CancellationToken cancellationToken = default)
    {
        WorkloadUpdateResult result = await _inner.UpdateAsync(
            packageId, targetInstalledVersion, source, includePrerelease, allowMajor, ownership, progress, allowUntrusted, cancellationToken);
        return result with { Entry = await LeaseAsync(result.Entry, cancellationToken) };
    }

    public Task<bool> UninstallAsync(string packageId, string version, CancellationToken cancellationToken = default)
        => _inner.UninstallAsync(packageId, version, cancellationToken);

    public Task<bool> UninstallAsync(string packageId, string version, WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default)
        => _inner.UninstallAsync(packageId, version, ownership, cancellationToken);

    private async Task<WorkloadEntry> LeaseAsync(WorkloadEntry entry, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entry.PackageRoot))
        {
            return entry;
        }

        if (await _usageLeases.AcquireAsync(entry.PackageRoot, cancellationToken)
            && (await _store.GetWorkloadsAsync(cancellationToken)).FirstOrDefault(current => IsSameInstall(current, entry)) is { } confirmed)
        {
            return confirmed;
        }

        throw new WorkloadBusyException(
            $"Workload '{entry.PackageId}' version '{entry.PackageVersion}' was changed by another Azure Functions CLI process. Run the command again.");
    }

    private static bool IsSameInstall(WorkloadEntry current, WorkloadEntry leased)
        => string.Equals(current.PackageId, leased.PackageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.PackageVersion, leased.PackageVersion, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(current.PackageRoot)
            && string.Equals(Path.GetFullPath(current.PackageRoot), Path.GetFullPath(leased.PackageRoot), StringComparison.OrdinalIgnoreCase);
}