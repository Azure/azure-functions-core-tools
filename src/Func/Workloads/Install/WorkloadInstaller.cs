// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

internal sealed class WorkloadInstaller(IWorkloadPackageSource packageSource, IWorkloadPackageInspector packageInspector,
    WorkloadRidPackageSelector ridPackageSelector, IWorkloadDeploymentService deploymentService, IWorkloadPackageTrust packageTrust,
    WorkloadCompatibilityChecker compatibility) : IWorkloadInstaller
{
    private readonly IWorkloadPackageSource _packageSource =
        packageSource ?? throw new ArgumentNullException(nameof(packageSource));
    private readonly IWorkloadPackageInspector _packageInspector =
        packageInspector ?? throw new ArgumentNullException(nameof(packageInspector));
    private readonly WorkloadRidPackageSelector _ridPackageSelector =
        ridPackageSelector ?? throw new ArgumentNullException(nameof(ridPackageSelector));
    private readonly IWorkloadDeploymentService _deploymentService =
        deploymentService ?? throw new ArgumentNullException(nameof(deploymentService));
    private readonly IWorkloadPackageTrust _packageTrust =
        packageTrust ?? throw new ArgumentNullException(nameof(packageTrust));
    private readonly WorkloadCompatibilityChecker _compatibility =
        compatibility ?? throw new ArgumentNullException(nameof(compatibility));

    public async Task<WorkloadInstallResult> InstallFromPackageAsync(string nupkgPath, bool force = false,
        IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nupkgPath);

        if (!File.Exists(nupkgPath))
        {
            throw new FileNotFoundException($"Package file '{nupkgPath}' does not exist.", nupkgPath);
        }

        string fullPath = Path.GetFullPath(nupkgPath);
        using WorkloadPackageSnapshot snapshot = await _packageTrust.AcquireAsync(fullPath, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage package = await InspectCompatibleAsync(snapshot.Path, resolved: null, cancellationToken);

        if (package.Role != WorkloadPackageRole.Pointer)
        {
            return await _deploymentService.InstallAsync(
                package, fullPath, WorkloadOwnershipKind.Explicit, logicalPackage: null, force, progress, cancellationToken);
        }

        WorkloadPointerSelection selection = _ridPackageSelector.SelectImplementation(package);
        LogicalPackage logicalPackage = CreateLogicalPackage(package, fullPath);
        string implementationPath = _packageSource.FindLocalImplementation(fullPath, selection.PackageId, package.Identity.Version, selection.RuntimeIdentifier);
        using WorkloadPackageSnapshot implementationSnapshot = await _packageTrust.AcquireAsync(implementationPath, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage implementation = await InspectCompatibleAsync(implementationSnapshot.Path, resolved: null, cancellationToken);
        _ridPackageSelector.ValidateImplementation(package, selection, implementation);

        return await _deploymentService.InstallAsync(implementation, implementationPath, WorkloadOwnershipKind.Logical, logicalPackage, force, progress, cancellationToken);
    }

    public async Task<WorkloadInstallResult> InstallFromCatalogAsync(string packageId, NuGetVersion? version, string? source,
        bool? includePrerelease, bool exact, bool force, IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false,
        WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        progress?.Report(new WorkloadInstallProgress(
            WorkloadInstallPhase.Resolving, $"Resolving workload '{packageId}'"));

        ResolvedPackage resolved = await _packageSource.ResolveAsync(packageId, version, source, includePrerelease, exact, cancellationToken);
        try
        {
            return await InstallResolvedAsync(resolved, force, progress, allowUntrusted, requiredStack, cancellationToken);
        }
        catch (IncompatibleWorkloadException newest) when (version is null)
        {
            return await InstallOlderCompatibleCoreAsync(
                resolved.PackageId, resolved.Version, static _ => true, newest, source, includePrerelease, force, progress, allowUntrusted, requiredStack, cancellationToken);
        }
    }

    public async Task<WorkloadInstallResult> InstallOlderCompatibleAsync(string packageId, NuGetVersion newestVersion, Func<NuGetVersion, bool> isCandidate,
        IncompatibleWorkloadException newestFailure, string? source, bool? includePrerelease, bool force, IProgress<WorkloadInstallProgress>? progress = null,
        WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(newestVersion);
        ArgumentNullException.ThrowIfNull(isCandidate);
        ArgumentNullException.ThrowIfNull(newestFailure);
        return await InstallOlderCompatibleCoreAsync(packageId, newestVersion, isCandidate, newestFailure, source, includePrerelease, force, progress, allowUntrusted: false, requiredStack, cancellationToken);
    }

    /// <summary>
    /// Installs the newest version older than <paramref name="newestVersion"/> that <paramref name="isCandidate"/> accepts and
    /// this CLI can use. Explicit version requests never reach here: a pinned version is exact.
    /// </summary>
    /// <exception cref="IncompatibleWorkloadException">No candidate is compatible; <paramref name="newestFailure"/> is rethrown.</exception>
    private async Task<WorkloadInstallResult> InstallOlderCompatibleCoreAsync(string packageId, NuGetVersion newestVersion, Func<NuGetVersion, bool> isCandidate,
        IncompatibleWorkloadException newestFailure, string? source, bool? includePrerelease, bool force, IProgress<WorkloadInstallProgress>? progress,
        bool allowUntrusted, WorkloadStackRequirement? requiredStack, CancellationToken cancellationToken)
    {
        WorkloadInstallResult? result = await TryOlderCompatibleAsync(packageId, newestVersion, isCandidate, source, includePrerelease,
            resolved => InstallResolvedAsync(resolved, force, progress, allowUntrusted, requiredStack, cancellationToken), cancellationToken);
        return result is null
            ? throw newestFailure.WithNoCompatibleVersion()
            : result with { SkippedIncompatibleVersion = DescribeSkipped(newestFailure, result.Entry, result.AlreadyInstalled) };
    }

    /// <summary>
    /// Shared fallback for install and update: tries versions below <paramref name="newestVersion"/> that
    /// <paramref name="isCandidate"/> accepts, newest first, and returns the first that <paramref name="apply"/> accepts,
    /// or <see langword="null"/> when every candidate is incompatible. Each candidate is downloaded to read its manifest.
    /// </summary>
    private async Task<T?> TryOlderCompatibleAsync<T>(string packageId, NuGetVersion newestVersion, Func<NuGetVersion, bool> isCandidate,
        string? source, bool? includePrerelease, Func<ResolvedPackage, Task<T>> apply, CancellationToken cancellationToken)
        where T : class
    {
        IReadOnlyList<NuGetVersion> candidates = await _packageSource.ListVersionsAsync(packageId, source, includePrerelease, cancellationToken);
        foreach (NuGetVersion candidate in candidates.Where(v => v < newestVersion && isCandidate(v)).OrderByDescending(v => v))
        {
            ResolvedPackage resolved = await _packageSource.ResolveAsync(packageId, candidate, source, includePrerelease, exact: true, cancellationToken);
            try
            {
                return await apply(resolved);
            }
            catch (IncompatibleWorkloadException)
            {
                // Expected until a candidate predates the requirement; the newest failure is what gets reported.
            }
        }

        return null;
    }

    public async Task<string?> FindNewerVersionAsync(string packageId, NuGetVersion version, string? source,
        bool? includePrerelease, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(version);

        try
        {
            ResolvedPackage? latest = await _packageSource.ResolveLatestVersionAsync(
                packageId, includePrerelease, version, allowMajor: true, source, cancellationToken);
            return latest is not null && latest.Version > version ? latest.Version.ToNormalizedString() : null;
        }
        catch (WorkloadCatalogException)
        {
            // The lookup only feeds an informational hint, so a catalog failure drops the hint.
            return null;
        }
    }

    public async Task<WorkloadFallback?> FindOlderCompatibleAsync(string packageId, NuGetVersion? newestVersion, Func<NuGetVersion, bool> isCandidate,
        string? source, bool? includePrerelease, bool exact, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(isCandidate);

        ResolvedPackage newest = await _packageSource.ResolveAsync(packageId, newestVersion, source, includePrerelease, exact, cancellationToken);
        return await FindFallbackAsync(newest, isCandidate, source, includePrerelease, cancellationToken);
    }

    public async Task<WorkloadFallback?> FindUpdateFallbackAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);

        // Mirrors UpdateExplicitAsync and UpdateLogicalAsync: the same target, the same source, and only versions above the installed one.
        WorkloadEntry currentEntry = await _deploymentService.GetUpdateTargetAsync(packageId, targetInstalledVersion, ownership, cancellationToken);
        LogicalPackage? logical = ownership == WorkloadOwnershipKind.Logical ? currentEntry.LogicalPackage : null;
        if (logical is not null && source is null && _packageSource.IsLocal(logical.Source))
        {
            return null;
        }

        string? effectiveSource = source ?? (string.IsNullOrWhiteSpace(logical?.Source) ? null : logical.Source);
        var currentVersion = NuGetVersion.Parse(logical?.PackageVersion ?? currentEntry.PackageVersion);
        ResolvedPackage? newest = await _packageSource.ResolveLatestVersionAsync(logical?.PackageId ?? currentEntry.PackageId, includePrerelease, currentVersion, allowMajor, effectiveSource, cancellationToken);
        return newest is null || newest.Version <= currentVersion
            ? null
            : await FindFallbackAsync(newest, v => IsUpdateCandidate(v, currentVersion, allowMajor), effectiveSource, includePrerelease, cancellationToken);
    }

    // Reads the newest version's .nuspec and manifest, then older candidates newest first, without trust checks or deployment.
    // A pointer is checked together with the RID package it selects, as the install checks it.
    private async Task<WorkloadFallback?> FindFallbackAsync(ResolvedPackage newest, Func<NuGetVersion, bool> isCandidate, string? source,
        bool? includePrerelease, CancellationToken cancellationToken)
    {
        IncompatibleWorkloadException? newestFailure;
        try
        {
            newestFailure = await TryInspectCompatibleAsync(newest, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidWorkloadException or WorkloadPackageNotFoundException)
        {
            // A damaged or partly published newest version isn't a compatibility question; the install reports it.
            return null;
        }

        if (newestFailure?.Incompatibility.Kind != WorkloadIncompatibilityKind.NeedsNewerCli)
        {
            return null;
        }

        IReadOnlyList<NuGetVersion> candidates = await _packageSource.ListVersionsAsync(newest.PackageId, source, includePrerelease, cancellationToken);
        foreach (NuGetVersion candidate in candidates.Where(v => v < newest.Version && isCandidate(v)).OrderByDescending(v => v))
        {
            ResolvedPackage resolved = await _packageSource.ResolveAsync(newest.PackageId, candidate, source, includePrerelease, exact: true, cancellationToken);
            try
            {
                if (await TryInspectCompatibleAsync(resolved, cancellationToken) is null)
                {
                    return new WorkloadFallback(newestFailure.DisplayName, newest.PackageId, newestFailure.PackageVersion, candidate.ToNormalizedString());
                }
            }
            catch (Exception ex) when (ex is InvalidWorkloadException or WorkloadPackageNotFoundException)
            {
                // The install stops at this candidate and reports it, so there is nothing to offer.
                return null;
            }
        }

        return null;
    }

    private async Task<IncompatibleWorkloadException?> TryInspectCompatibleAsync(ResolvedPackage resolved, CancellationToken cancellationToken)
    {
        InspectedWorkloadPackage package;
        using (TemporaryWorkloadPackageFile download = await _packageSource.DownloadAsync(resolved, progress: null, cancellationToken))
        {
            try
            {
                package = await InspectCompatibleAsync(download.Path, resolved, cancellationToken);
            }
            catch (IncompatibleWorkloadException ex)
            {
                return ex;
            }
        }

        if (package.Role != WorkloadPackageRole.Pointer)
        {
            return null;
        }

        WorkloadPointerSelection selection = _ridPackageSelector.SelectImplementation(package);
        ResolvedPackage implementationResolved = await _packageSource.ResolveImplementationAsync(package, selection, resolved.Source.Source, cancellationToken);
        using TemporaryWorkloadPackageFile implementationDownload = await _packageSource.DownloadAsync(implementationResolved, progress: null, cancellationToken);
        try
        {
            await InspectImplementationCompatibleAsync(package, implementationDownload.Path, implementationResolved, cancellationToken);
            return null;
        }
        catch (IncompatibleWorkloadException ex)
        {
            return ex;
        }
    }

    private async Task<WorkloadInstallResult> InstallResolvedAsync(ResolvedPackage resolved, bool force,
        IProgress<WorkloadInstallProgress>? progress, bool allowUntrusted, WorkloadStackRequirement? requiredStack, CancellationToken cancellationToken)
    {
        WorkloadInstallResult? reused = force
            ? null
            : await _deploymentService.TryReuseExplicitAsync(resolved.PackageId, resolved.Version.ToNormalizedString(), requiredStack, cancellationToken);

        if (reused is not null)
        {
            return reused;
        }

        using TemporaryWorkloadPackageFile packageDownload = await _packageSource.DownloadAsync(resolved, progress, cancellationToken);
        using WorkloadPackageSnapshot snapshot = await _packageTrust.AcquireAsync(packageDownload.Path, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage package = await InspectCompatibleAsync(snapshot.Path, resolved, cancellationToken);
        ValidateResolvedIdentity(resolved, package.Identity);
        requiredStack?.ValidateManifest(package.Identity.PackageId, package.Metadata);

        if (package.Role != WorkloadPackageRole.Pointer)
        {
            return await _deploymentService.InstallAsync(
                package, resolved.Source.Source, WorkloadOwnershipKind.Explicit, logicalPackage: null, force, progress, cancellationToken);
        }

        WorkloadPointerSelection selection = _ridPackageSelector.SelectImplementation(package);
        LogicalPackage logicalPackage = CreateLogicalPackage(package, resolved.Source.Source);
        WorkloadInstallResult? existingImplementation = force
            ? null
            : await _deploymentService.TryReuseImplementationAsync(
                selection.PackageId, package.Identity.Version, selection.RuntimeIdentifier, logicalPackage, requiredStack, cancellationToken);

        if (existingImplementation is not null)
        {
            return existingImplementation;
        }

        ResolvedPackage implementationResolved = await _packageSource.ResolveImplementationAsync(package, selection, resolved.Source.Source, cancellationToken);
        using TemporaryWorkloadPackageFile implementationDownload = await _packageSource.DownloadAsync(implementationResolved, progress, cancellationToken);
        using WorkloadPackageSnapshot implementationSnapshot = await _packageTrust.AcquireAsync(implementationDownload.Path, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage implementation = await InspectImplementationCompatibleAsync(package, implementationSnapshot.Path, implementationResolved, cancellationToken);

        ValidateResolvedIdentity(implementationResolved, implementation.Identity);

        _ridPackageSelector.ValidateImplementation(package, selection, implementation);
        requiredStack?.ValidateManifest(implementation.Identity.PackageId, implementation.Metadata);

        return await _deploymentService.InstallAsync(implementation, implementationResolved.Source.Source, WorkloadOwnershipKind.Logical, logicalPackage, force, progress, cancellationToken);
    }

    public async Task<WorkloadUpdateResult> UpdateAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false,
        CancellationToken cancellationToken = default)
        => await UpdateAsync(packageId, targetInstalledVersion, source, includePrerelease, allowMajor, WorkloadOwnershipKind.Explicit, progress, allowUntrusted, cancellationToken);

    public async Task<WorkloadUpdateResult> UpdateAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, WorkloadOwnershipKind ownership,
        IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);

        return ownership == WorkloadOwnershipKind.Logical
            ? await UpdateLogicalAsync(
                packageId, targetInstalledVersion, source, includePrerelease, allowMajor, progress, allowUntrusted, cancellationToken)
            : await UpdateExplicitAsync(
                packageId, targetInstalledVersion, source, includePrerelease, allowMajor, progress, allowUntrusted, cancellationToken);
    }

    public async Task<bool> UninstallAsync(string packageId, string version, CancellationToken cancellationToken = default)
        => await UninstallAsync(packageId, version, WorkloadOwnershipKind.Explicit, cancellationToken);

    public async Task<bool> UninstallAsync(string packageId, string version,
        WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        return await _deploymentService.UninstallAsync(packageId, version, ownership, cancellationToken);
    }

    private async Task<WorkloadUpdateResult> UpdateExplicitAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, IProgress<WorkloadInstallProgress>? progress, bool allowUntrusted, CancellationToken cancellationToken)
    {
        WorkloadEntry currentEntry = await _deploymentService.GetUpdateTargetAsync(packageId, targetInstalledVersion, WorkloadOwnershipKind.Explicit, cancellationToken);
        var currentVersion = NuGetVersion.Parse(currentEntry.PackageVersion);
        ResolvedPackage? resolved = await _packageSource.ResolveLatestVersionAsync(currentEntry.PackageId, includePrerelease, currentVersion, allowMajor, source, cancellationToken);

        if (resolved is null)
        {
            return new WorkloadUpdateResult(currentEntry, currentEntry.PackageVersion, true, true);
        }

        if (resolved.Version <= currentVersion)
        {
            return new WorkloadUpdateResult(currentEntry, currentEntry.PackageVersion, true);
        }

        try
        {
            return await UpdateExplicitToAsync(currentEntry, resolved, progress, allowUntrusted, cancellationToken);
        }
        catch (IncompatibleWorkloadException newest)
        {
            // Never downgrade: only versions above the installed one; otherwise keep it and say why nothing newer was taken.
            WorkloadUpdateResult result = await TryOlderCompatibleAsync(currentEntry.PackageId, resolved.Version, v => IsUpdateCandidate(v, currentVersion, allowMajor), source, includePrerelease,
                older => UpdateExplicitToAsync(currentEntry, older, progress, allowUntrusted, cancellationToken), cancellationToken)
                ?? new WorkloadUpdateResult(currentEntry, currentEntry.PackageVersion, true);
            return result with { SkippedIncompatibleVersion = DescribeSkipped(newest, result.Entry, result.NoUpdateAvailable) };
        }
    }

    private static bool IsUpdateCandidate(NuGetVersion version, NuGetVersion currentVersion, bool allowMajor)
        => version > currentVersion && (allowMajor || version.Major == currentVersion.Major);

    private async Task<WorkloadUpdateResult> UpdateExplicitToAsync(WorkloadEntry currentEntry, ResolvedPackage resolved,
        IProgress<WorkloadInstallProgress>? progress, bool allowUntrusted, CancellationToken cancellationToken)
    {
        using TemporaryWorkloadPackageFile download = await _packageSource.DownloadAsync(resolved, progress, cancellationToken);
        using WorkloadPackageSnapshot snapshot = await _packageTrust.AcquireAsync(download.Path, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage package = await InspectCompatibleAsync(snapshot.Path, resolved, cancellationToken);
        ValidateResolvedIdentity(resolved, package.Identity);
        WorkloadEntry newEntry = await _deploymentService.UpdateAsync(currentEntry, package, resolved.Source.Source, WorkloadOwnershipKind.Explicit, logicalPackage: null, progress, cancellationToken);

        return new WorkloadUpdateResult(newEntry, currentEntry.PackageVersion, false);
    }

    private async Task<WorkloadUpdateResult> UpdateLogicalAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, IProgress<WorkloadInstallProgress>? progress, bool allowUntrusted, CancellationToken cancellationToken)
    {
        WorkloadEntry currentEntry = await _deploymentService.GetUpdateTargetAsync(packageId, targetInstalledVersion, WorkloadOwnershipKind.Logical, cancellationToken);
        LogicalPackage currentLogical = currentEntry.LogicalPackage!;

        if (source is null && _packageSource.IsLocal(currentLogical.Source))
        {
            throw new InvalidOperationException(
                $"Logical workload '{currentLogical.PackageId}' was installed from a local package and has no automatic update source. " +
                "Install a newer local pointer package explicitly or pass --source.");
        }

        var currentVersion = NuGetVersion.Parse(currentLogical.PackageVersion);
        string? effectiveSource = source
            ?? (string.IsNullOrWhiteSpace(currentLogical.Source) ? null : currentLogical.Source);
        ResolvedPackage? pointerResolved = await _packageSource.ResolveLatestVersionAsync(currentLogical.PackageId, includePrerelease, currentVersion, allowMajor, effectiveSource, cancellationToken);

        if (pointerResolved is null)
        {
            return new WorkloadUpdateResult(currentEntry, currentLogical.PackageVersion, true, true);
        }

        if (pointerResolved.Version < currentVersion)
        {
            return new WorkloadUpdateResult(currentEntry, currentLogical.PackageVersion, true);
        }

        try
        {
            return await UpdateLogicalToAsync(currentEntry, currentVersion, pointerResolved, progress, allowUntrusted, cancellationToken);
        }
        catch (IncompatibleWorkloadException newest) when (pointerResolved.Version > currentVersion)
        {
            // Same rule as explicit updates: take the newest compatible pointer newer than the installed one, never downgrade.
            WorkloadUpdateResult result = await TryOlderCompatibleAsync(currentLogical.PackageId, pointerResolved.Version, v => IsUpdateCandidate(v, currentVersion, allowMajor), effectiveSource, includePrerelease,
                older => UpdateLogicalToAsync(currentEntry, currentVersion, older, progress, allowUntrusted, cancellationToken), cancellationToken)
                ?? new WorkloadUpdateResult(currentEntry, currentLogical.PackageVersion, true);
            return result with { SkippedIncompatibleVersion = DescribeSkipped(newest, result.Entry, result.NoUpdateAvailable) };
        }
    }

    private async Task<WorkloadUpdateResult> UpdateLogicalToAsync(WorkloadEntry currentEntry, NuGetVersion currentVersion, ResolvedPackage pointerResolved,
        IProgress<WorkloadInstallProgress>? progress, bool allowUntrusted, CancellationToken cancellationToken)
    {
        LogicalPackage currentLogical = currentEntry.LogicalPackage!;
        using TemporaryWorkloadPackageFile pointerDownload = await _packageSource.DownloadAsync(pointerResolved, progress, cancellationToken);
        using WorkloadPackageSnapshot pointerSnapshot = await _packageTrust.AcquireAsync(pointerDownload.Path, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage pointer = await InspectCompatibleAsync(pointerSnapshot.Path, pointerResolved, cancellationToken);

        ValidateResolvedIdentity(pointerResolved, pointer.Identity);

        if (pointer.Role != WorkloadPackageRole.Pointer)
        {
            throw new InvalidWorkloadException(
                $"Package '{pointer.Identity.PackageId}' {pointer.Identity.Version} is not a rid-pointer workload.");
        }

        WorkloadPointerSelection selection = _ridPackageSelector.SelectImplementation(pointer);
        bool ridPivot = !string.Equals(
            currentEntry.RuntimeIdentifier, selection.RuntimeIdentifier, StringComparison.Ordinal);

        if (pointerResolved.Version == currentVersion && !ridPivot)
        {
            return new WorkloadUpdateResult(currentEntry, currentLogical.PackageVersion, true);
        }

        LogicalPackage newLogical = CreateLogicalPackage(pointer, pointerResolved.Source.Source);
        WorkloadInstallResult? reusable = await _deploymentService.TryReuseImplementationForUpdateAsync(
            currentEntry, selection.PackageId, pointer.Identity.Version, selection.RuntimeIdentifier, newLogical, cancellationToken);

        if (reusable is not null)
        {
            return new WorkloadUpdateResult(reusable.Entry, currentLogical.PackageVersion, false);
        }

        ResolvedPackage implementationResolved = await _packageSource.ResolveImplementationAsync(pointer, selection, pointerResolved.Source.Source, cancellationToken);
        using TemporaryWorkloadPackageFile implementationDownload = await _packageSource.DownloadAsync(implementationResolved, progress, cancellationToken);
        using WorkloadPackageSnapshot implementationSnapshot = await _packageTrust.AcquireAsync(implementationDownload.Path, allowUntrusted, cancellationToken);
        InspectedWorkloadPackage implementation = await InspectImplementationCompatibleAsync(pointer, implementationSnapshot.Path, implementationResolved, cancellationToken);
        ValidateResolvedIdentity(implementationResolved, implementation.Identity);
        _ridPackageSelector.ValidateImplementation(pointer, selection, implementation);
        WorkloadEntry newEntry = await _deploymentService.UpdateAsync(currentEntry, implementation, implementationResolved.Source.Source, WorkloadOwnershipKind.Logical, newLogical, progress, cancellationToken);

        return new WorkloadUpdateResult(newEntry, currentLogical.PackageVersion, false);
    }

    private static LogicalPackage CreateLogicalPackage(InspectedWorkloadPackage pointer, string source)
        => new()
        {
            PackageId = pointer.Identity.PackageId,
            PackageVersion = pointer.Identity.Version,
            Aliases = pointer.Identity.Aliases,
            DisplayName = GetDisplayName(pointer.Metadata, pointer.Identity.Title, pointer.Identity.PackageId),
            Description = GetDescription(pointer.Metadata, pointer.Identity.Description),
            Source = source,
        };

    private void ValidateResolvedIdentity(ResolvedPackage resolved, WorkloadPackageIdentity identity)
        => _packageInspector.ValidateIdentity(identity, resolved.PackageId, resolved.Version.ToNormalizedString());

    /// <summary>
    /// Inspects a package and rejects it before deployment when this CLI can't use it. For a package that came from a
    /// package source (<paramref name="resolved"/> is set), an unknown manifest schema is reported as incompatible too, so
    /// implicit selection skips it like any other candidate this CLI can't use; a local file keeps the schema error.
    /// </summary>
    /// <exception cref="IncompatibleWorkloadException">The package requires a newer CLI, or a
    /// package-source candidate uses a manifest schema this CLI doesn't support.</exception>
    private async Task<InspectedWorkloadPackage> InspectCompatibleAsync(string path, ResolvedPackage? resolved, CancellationToken cancellationToken)
    {
        InspectedWorkloadPackage package;
        try
        {
            package = await _packageInspector.InspectAsync(path, cancellationToken);
        }
        catch (UnsupportedWorkloadSchemaException ex) when (resolved is not null)
        {
            // A manifest schema this CLI doesn't know was written for a newer CLI.
            throw new IncompatibleWorkloadException(resolved.PackageId, resolved.Version.ToNormalizedString(), displayName: null,
                new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason), ex);
        }

        _compatibility.EnsureCompatible(package.Identity.PackageId, package.Identity.Version,
            GetDisplayName(package.Metadata, package.Identity.Title, package.Identity.PackageId), package.Metadata);
        return package;
    }

    /// <summary>
    /// Inspects the RID package a pointer selected. A refusal is reported for the pointer, the workload the person asked for,
    /// so messages and the older-version question name the workload and its version rather than the RID package.
    /// </summary>
    /// <exception cref="IncompatibleWorkloadException">The RID package can't be used by this CLI.</exception>
    private async Task<InspectedWorkloadPackage> InspectImplementationCompatibleAsync(InspectedWorkloadPackage pointer, string path, ResolvedPackage resolved,
        CancellationToken cancellationToken)
    {
        try
        {
            return await InspectCompatibleAsync(path, resolved, cancellationToken);
        }
        catch (IncompatibleWorkloadException ex)
        {
            throw new IncompatibleWorkloadException(pointer.Identity.PackageId, pointer.Identity.Version,
                GetDisplayName(pointer.Metadata, pointer.Identity.Title, pointer.Identity.PackageId), ex.Incompatibility, ex);
        }
    }

    // The note after an unpinned request skipped the newest version: either it installed an older one, or the newest
    // compatible version was already installed.
    private static string DescribeSkipped(IncompatibleWorkloadException newest, WorkloadEntry entry, bool alreadyInstalled)
    {
        string version = entry.LogicalPackage?.PackageVersion ?? entry.PackageVersion;
        return alreadyInstalled
            ? WorkloadCompatibilityMessages.AlreadyLatestCompatible(newest, version)
            : WorkloadCompatibilityMessages.InstalledOlder(newest, version);
    }

    private static string GetDisplayName(WorkloadMetadata metadata, string? nuspecTitle, string packageId)
        => !string.IsNullOrWhiteSpace(metadata.DisplayName)
            ? metadata.DisplayName
            : string.IsNullOrWhiteSpace(nuspecTitle) ? packageId : nuspecTitle;

    private static string GetDescription(WorkloadMetadata metadata, string? nuspecDescription)
        => !string.IsNullOrWhiteSpace(metadata.Description)
            ? metadata.Description
            : string.IsNullOrWhiteSpace(nuspecDescription) ? string.Empty : nuspecDescription;
}
