// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Coordinates installing and uninstalling workloads on disk and in the
/// global workload registry. Newly acquired archives are verified before inspection or extraction.
/// </summary>
internal interface IWorkloadInstaller
{
    /// <summary>
    /// Installs a workload from the <c>.nupkg</c> at <paramref name="nupkgPath"/>.
    /// The package is extracted into <see cref="IWorkloadPaths.GetInstallDirectory"/>
    /// and recorded in the global registry; the source <c>.nupkg</c> is left untouched.
    /// </summary>
    /// <param name="nupkgPath">Path to a <c>.nupkg</c> on disk.</param>
    /// <param name="allowUntrusted">Explicitly bypass publisher trust checks, but not workload format or identity checks.</param>
    /// <param name="force">
    /// When <c>true</c>, an existing install of the same id+version is removed
    /// before extraction.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the install.</param>
    /// <returns>
    /// The registry entry plus a flag indicating whether the install was a
    /// no-op because the same <c>(packageId, version)</c> was already present.
    /// </returns>
    /// <exception cref="FileNotFoundException">The <c>.nupkg</c> does not exist.</exception>
    /// <exception cref="Discovery.InvalidWorkloadException">
    /// The package is unreadable, missing the <c>FuncCliWorkload</c> package
    /// type, or its <c>workload.json</c> is missing or malformed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The install directory exists without a matching registry entry and
    /// <paramref name="force"/> is <c>false</c>.
    /// </exception>
    public Task<WorkloadInstallResult> InstallFromPackageAsync(string nupkgPath, bool force = false,
        IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves <paramref name="packageId"/> against the configured catalog,
    /// downloads and verifies each newly acquired archive, and deploys it.
    /// Compatible installed-content reuse does not retroactively verify historical content.
    /// </summary>
    /// <param name="packageId">
    /// User-supplied package id or alias; case-insensitive. Treated as a
    /// literal package id when <paramref name="exact"/> is <c>true</c>;
    /// otherwise the catalog's <c>alias:&lt;name&gt;</c> tag is consulted
    /// first (spec §6.1 step 2).
    /// </param>
    /// <param name="version">
    /// Optional explicit version. When non-null the catalog must have an
    /// exact match; when null the highest available version under
    /// <paramref name="includePrerelease"/> is selected.
    /// </param>
    /// <param name="source">Optional <c>--source</c> override forwarded to the catalog.</param>
    /// <param name="includePrerelease">
    /// <c>true</c> to allow prerelease versions; <c>false</c> to forbid them;
    /// <c>null</c> to use the catalog's configured default.
    /// </param>
    /// <param name="exact">
    /// <c>true</c> to disable alias matching and treat
    /// <paramref name="packageId"/> as a literal package id.
    /// </param>
    /// <param name="force">Forwarded to <see cref="InstallFromPackageAsync"/>.</param>
    /// <param name="allowUntrusted">Explicitly bypass publisher trust checks for newly acquired archives only.</param>
    /// <param name="requiredStack">Stack the package must provide before it can be deployed or reused.</param>
    /// <param name="cancellationToken">Token to cancel resolve, download, and install.</param>
    /// <exception cref="WorkloadPackageNotFoundException">
    /// No version matched on any configured source.
    /// </exception>
    /// <exception cref="AmbiguousPackageMatchException">
    /// The alias matches multiple packages and <paramref name="exact"/> is
    /// <c>false</c>.
    /// </exception>
    public Task<WorkloadInstallResult> InstallFromCatalogAsync(string packageId, NuGetVersion? version, string? source,
        bool? includePrerelease, bool exact, bool force, IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false,
        WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Installs the newest version older than <paramref name="newestVersion"/> that <paramref name="isCandidate"/> accepts and this CLI
    /// can use. Call it after installing <paramref name="newestVersion"/> failed with <paramref name="newestFailure"/>, when that
    /// version was the newest available rather than a user pin (host and worker auto-install, <c>func setup</c>). Lists the
    /// catalog's versions, then downloads and inspects candidates newest first; changes nothing until a compatible one is found.
    /// </summary>
    /// <param name="packageId">Literal package id.</param>
    /// <param name="newestVersion">The refused version; only older versions are tried.</param>
    /// <param name="isCandidate">Limits fallback versions, for example to a profile range or a setup channel.</param>
    /// <param name="newestFailure">Why <paramref name="newestVersion"/> was refused; reported in the result, or rethrown.</param>
    /// <param name="source">Optional <c>--source</c> override forwarded to the catalog.</param>
    /// <param name="includePrerelease">Prerelease policy for listing versions; <c>null</c> uses the configured default.</param>
    /// <param name="force">Forwarded to the deployment.</param>
    /// <param name="progress">Optional progress sink.</param>
    /// <param name="requiredStack">Stack the package must provide before it can be deployed or reused.</param>
    /// <param name="cancellationToken">Token to cancel listing, download, and install.</param>
    /// <returns>The install result; <see cref="WorkloadInstallResult.SkippedIncompatibleVersion"/> describes the refused version.</returns>
    /// <exception cref="Compatibility.IncompatibleWorkloadException">No accepted older version is compatible; <paramref name="newestFailure"/> is rethrown.</exception>
    public Task<WorkloadInstallResult> InstallOlderCompatibleAsync(string packageId, NuGetVersion newestVersion, Func<NuGetVersion, bool> isCandidate,
        Compatibility.IncompatibleWorkloadException newestFailure, string? source, bool? includePrerelease, bool force, IProgress<WorkloadInstallProgress>? progress = null,
        WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the latest catalog version of <paramref name="packageId"/> when it is newer than
    /// <paramref name="version"/>, including later majors; <c>null</c> when none is newer or the catalog is unavailable.
    /// </summary>
    /// <param name="packageId">Resolved package id to look up.</param>
    /// <param name="version">Version to compare against.</param>
    /// <param name="source">Optional <c>--source</c> override forwarded to the catalog.</param>
    /// <param name="includePrerelease">
    /// <c>true</c> to allow prerelease versions; <c>false</c> to forbid them;
    /// <c>null</c> to use the catalog's configured default.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the lookup.</param>
    public Task<string?> FindNewerVersionAsync(string packageId, NuGetVersion version, string? source,
        bool? includePrerelease, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds, without installing anything, the older version an unpinned request would take because the newest version needs a
    /// newer CLI, so a command can ask before installing it. Resolves the newest version (or uses <paramref name="newestVersion"/>),
    /// then downloads it and older candidates that <paramref name="isCandidate"/> accepts, newest first, to read their
    /// <c>.nuspec</c> and <c>workload.json</c>. Runs no trust check and no workload code, and changes nothing on disk.
    /// </summary>
    /// <param name="packageId">Package id or alias, as the install would resolve it.</param>
    /// <param name="newestVersion">Version the caller picked as the newest; <see langword="null"/> resolves the newest version.</param>
    /// <param name="isCandidate">Limits older versions, for example to a setup range or channel.</param>
    /// <param name="source">Optional <c>--source</c> override forwarded to the catalog.</param>
    /// <param name="includePrerelease">Prerelease policy; <c>null</c> uses the configured default.</param>
    /// <param name="exact">Disables alias matching.</param>
    /// <param name="cancellationToken">Token to cancel resolution and downloads.</param>
    /// <returns>The older version and the refused newest version; <see langword="null"/> when the newest version works, its
    /// refusal isn't about the CLI version, or no older version works.</returns>
    public Task<WorkloadFallback?> FindOlderCompatibleAsync(string packageId, NuGetVersion? newestVersion, Func<NuGetVersion, bool> isCandidate,
        string? source, bool? includePrerelease, bool exact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Same as <see cref="FindOlderCompatibleAsync"/> for <c>func workload update</c>: resolves the same target and newest version
    /// as <see cref="UpdateAsync(string, NuGetVersion?, string?, bool?, bool, WorkloadOwnershipKind, IProgress{WorkloadInstallProgress}?, bool, CancellationToken)"/>,
    /// and considers only versions above the installed one.
    /// </summary>
    /// <returns>The older version and the refused newest version; <see langword="null"/> when no update would skip a version this CLI can't use.</returns>
    public Task<WorkloadFallback?> FindUpdateFallbackAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default);
    /// <summary>
    /// In-place version swap for an installed workload (spec §6.4). Stages
    /// and validates a new version before touching the existing install;
    /// on failure the existing version remains live.
    /// </summary>
    /// <param name="packageId">Installed workload id; case-insensitive.</param>
    /// <param name="targetInstalledVersion">
    /// Optional installed version to replace. When null the highest
    /// installed semver is targeted.
    /// </param>
    /// <param name="source">Optional <c>--source</c> override.</param>
    /// <param name="includePrerelease">
    /// <c>true</c> to allow prerelease versions; <c>false</c> to forbid them;
    /// <c>null</c> to use the catalog's configured default.
    /// </param>
    /// <param name="allowMajor">
    /// <c>true</c> to allow the new version to cross a major boundary.
    /// Default is <c>false</c> per spec; <c>--major</c> on the command sets
    /// it to <c>true</c>.
    /// </param>
    /// <param name="allowUntrusted">Explicitly bypass publisher trust checks for newly acquired archives only.</param>
    /// <param name="cancellationToken">Token propagated to catalog + I/O.</param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="packageId"/> is not installed, or
    /// <paramref name="targetInstalledVersion"/> is not present.
    /// </exception>
    public Task<WorkloadUpdateResult> UpdateAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, IProgress<WorkloadInstallProgress>? progress = null, bool allowUntrusted = false,
        CancellationToken cancellationToken = default);

    public Task<WorkloadUpdateResult> UpdateAsync(string packageId, NuGetVersion? targetInstalledVersion, string? source,
        bool? includePrerelease, bool allowMajor, WorkloadOwnershipKind ownership, IProgress<WorkloadInstallProgress>? progress = null,
        bool allowUntrusted = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the install directory and registry entry for
    /// (<paramref name="packageId"/>, <paramref name="version"/>). Returns
    /// <c>true</c> when an entry was removed, <c>false</c> when none existed.
    /// </summary>
    /// <exception cref="Storage.WorkloadBusyException">
    /// Another CLI process held the registry lock longer than the CLI waits, or another program has a file in the install
    /// directory open; the workload stays installed.
    /// </exception>
    public Task<bool> UninstallAsync(string packageId, string version, CancellationToken cancellationToken = default);

    public Task<bool> UninstallAsync(string packageId, string version,
        WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes an older side-by-side version for <c>func workload prune</c>, only if a newer version with the same
    /// ownership is still installed when the registry lock is held.
    /// </summary>
    /// <returns><c>true</c> when the version was removed; <c>false</c> when no newer version remains or none existed.</returns>
    /// <exception cref="Storage.WorkloadBusyException">
    /// Another CLI process held the registry lock longer than the CLI waits, or another program has a file in the install
    /// directory open; the version stays installed.
    /// </exception>
    public Task<bool> UninstallIfSupersededAsync(string packageId, string version, WorkloadOwnershipKind ownership,
        CancellationToken cancellationToken = default);
}
