// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Commands.Setup;

internal interface ISetupDependencyInstaller
{
    public Task<SetupDependencyResult> EnsureDependencyAsync(
        SetupCommandOptions options,
        SetupDependency dependency,
        CancellationToken cancellationToken);

    /// <summary>
    /// Finds, without installing anything, the older version <see cref="EnsureDependencyAsync"/> would install because the
    /// newest version in the dependency's range and channel needs a newer CLI. Downloads the newest version and older
    /// candidates to read their <c>.nuspec</c>.
    /// </summary>
    /// <returns>The older version; <see langword="null"/> when setup would install nothing, the newest version works, no older
    /// version works, or the older version is already installed.</returns>
    public Task<WorkloadFallback?> FindFallbackAsync(
        SetupCommandOptions options,
        SetupDependency dependency,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves a single setup dependency against the workload catalog and installs
/// it when needed, honouring the check and install-policy switches. Installed
/// versions that startup skipped (<see cref="IncompatibleWorkloads"/>) and packages
/// for another runtime identifier stay in the registry but don't satisfy a dependency.
/// </summary>
internal sealed class SetupDependencyInstaller(
    IInteractionService interaction,
    IWorkloadStore workloadStore,
    IWorkloadCatalog workloadCatalog,
    IWorkloadInstaller workloadInstaller,
    IWorkloadRuntimeIdentifierProvider runtimeIdentifierProvider,
    IncompatibleWorkloads? incompatibleWorkloads = null) : ISetupDependencyInstaller
{
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
    private readonly IWorkloadStore _workloadStore = workloadStore ?? throw new ArgumentNullException(nameof(workloadStore));
    private readonly IWorkloadCatalog _workloadCatalog = workloadCatalog ?? throw new ArgumentNullException(nameof(workloadCatalog));
    private readonly IWorkloadInstaller _workloadInstaller = workloadInstaller ?? throw new ArgumentNullException(nameof(workloadInstaller));
    private readonly IWorkloadRuntimeIdentifierProvider _runtimeIdentifierProvider = runtimeIdentifierProvider ?? throw new ArgumentNullException(nameof(runtimeIdentifierProvider));
    private readonly IncompatibleWorkloads _incompatibleWorkloads = incompatibleWorkloads ?? IncompatibleWorkloads.None;

    public async Task<SetupDependencyResult> EnsureDependencyAsync(
        SetupCommandOptions options,
        SetupDependency dependency,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dependency);

        (SetupDependencyResult? decided, PreparedInstall? prepared) = await PrepareAsync(options, dependency, cancellationToken);
        if (decided is not null)
        {
            return decided;
        }

        dependency = prepared!.Dependency;
        ResolvedPackage package = prepared.Package;
        string? channelWarning = prepared.ChannelWarning;
        string targetVersion = package.Version.ToNormalizedString();

        try
        {
            WorkloadStackRequirement? requiredStack = dependency.Kind == SetupDependencyKind.Stack ? new(dependency.Name, _runtimeIdentifierProvider.Current) : null;
            Func<IProgress<WorkloadInstallProgress>?, CancellationToken, Task<WorkloadInstallResult>> installNewest = (progress, ct) => _workloadInstaller.InstallFromCatalogAsync(
                package.PackageId,
                package.Version,
                options.Source,
                includePrerelease: options.IncludePrerelease,
                exact: true,
                force: false,
                progress,
                requiredStack: requiredStack,
                cancellationToken: ct);
            WorkloadInstallResult installResult;
            try
            {
                installResult = await InstallWithProgressAsync(dependency, targetVersion, options, installNewest, cancellationToken);
            }
            catch (IncompatibleWorkloadException ex)
            {
                // Setup picked the newest version itself; an older one from the same range and channel is acceptable.
                Func<NuGetVersion, bool> isCandidate = CreateOlderVersionFilter(dependency, package.Version, options.IncludePrerelease);
                installResult = await InstallWithProgressAsync(dependency, targetVersion, options, (progress, ct) => _workloadInstaller.InstallOlderCompatibleAsync(
                    package.PackageId, package.Version, isCandidate, ex, options.Source, options.IncludePrerelease, force: false, progress, requiredStack, ct), cancellationToken);
            }

            channelWarning = JoinWarnings(channelWarning, installResult.SkippedIncompatibleVersion);
            string installedVersion = installResult.Entry.PackageVersion;
            return installResult.AlreadyInstalled
                ? SetupDependencyResult.Satisfied(
                    dependency,
                    installResult.Entry.PackageId,
                    installedVersion,
                    $"{dependency.DisplayName} {installedVersion} is already installed.") with { Warning = channelWarning }
                : SetupDependencyResult.Installed(
                    dependency,
                    installResult.Entry.PackageId,
                    installedVersion,
                    $"Installed {dependency.DisplayName} {installedVersion}.") with { Warning = channelWarning };
        }
        catch (WorkloadPackageNotFoundException ex)
        {
            return SetupDependencyResult.Failed(dependency, ex.Message);
        }
        catch (AmbiguousPackageMatchException ex)
        {
            return SetupDependencyResult.Failed(dependency, ex.Message);
        }
        catch (InvalidWorkloadException ex)
        {
            return SetupDependencyResult.Failed(dependency, ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return SetupDependencyResult.Failed(dependency, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return SetupDependencyResult.Failed(dependency, ex.Message);
        }
    }

    public async Task<WorkloadFallback?> FindFallbackAsync(
        SetupCommandOptions options,
        SetupDependency dependency,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(dependency);

        (_, PreparedInstall? prepared) = await PrepareAsync(options, dependency, cancellationToken);
        if (prepared is null)
        {
            return null;
        }

        ResolvedPackage package = prepared.Package;
        WorkloadFallback? fallback = await _workloadInstaller.FindOlderCompatibleAsync(
            package.PackageId,
            package.Version,
            CreateOlderVersionFilter(prepared.Dependency, package.Version, options.IncludePrerelease),
            options.Source,
            options.IncludePrerelease,
            exact: true,
            cancellationToken);
        return fallback is not null && !WorkloadFallbackPrompt.IsInstalled(WithoutSkipped(await _workloadStore.GetWorkloadsAsync(cancellationToken)), fallback) ? fallback : null;
    }

    // Everything EnsureDependencyAsync decides before installing: the result when nothing needs to be installed, or the
    // newest version to install. Shared with FindFallbackAsync so the question before setup matches what setup installs.
    private async Task<(SetupDependencyResult? Decided, PreparedInstall? Install)> PrepareAsync(
        SetupCommandOptions options,
        SetupDependency dependency,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<WorkloadEntry> registered = await _workloadStore.GetWorkloadsAsync(cancellationToken);

        // A version startup skipped, or a package for another runtime identifier, stays registered but can't satisfy the dependency.
        IReadOnlyList<WorkloadEntry> installed = WithoutSkipped(registered);
        if (dependency.Kind == SetupDependencyKind.Stack)
        {
            NuGetVersion target = dependency.VersionRange?.MinVersion ?? throw new InvalidOperationException("Stack setup requires a version selected from stack metadata.");
            string rid = _runtimeIdentifierProvider.Current;
            IReadOnlyList<WorkloadEntry> live = WorkloadActivation.SelectLiveRuntimeEntries(installed.Where(e => WorkloadActivation.IsCompatible(e.RuntimeIdentifier, rid)));
            InstalledCandidate? active = live.Where(e => MatchesPackageId(e, dependency.PackageId))
                .Select(e => new InstalledCandidate(e, WorkloadActivation.ParseVersionOrZero(e.LogicalPackage?.PackageVersion ?? e.PackageVersion)))
                .MaxBy(candidate => candidate.Version);
            bool providesStack = string.Equals(active?.Entry.Stack?.Identifier, dependency.Name, StringComparison.OrdinalIgnoreCase);
            if (active is not null && (active.Version > target || (active.Version == target && !providesStack)))
            {
                return (SetupDependencyResult.Failed(dependency, $"Installing {dependency.PackageId} {target} would not activate stack '{dependency.Name}': version {active.Version} is active for {rid}. Run 'func workload list' to review installed versions."), null);
            }

            // An older side-by-side copy or a package for another RID cannot satisfy the requested stack.
            installed = active is not null && providesStack ? [active.Entry] : [];
        }

        IReadOnlyList<InstalledCandidate> compatibleInstalled = GetInstalledCandidates(installed, dependency, options.IncludePrerelease)
            .Where(candidate => dependency.VersionRange is null || WorkloadVersionRanges.SatisfiesRange(dependency.VersionRange, candidate.Version, options.IncludePrerelease))
            .OrderByDescending(static candidate => candidate.Version)
            .ToArray();

        if (options.InstallPolicy == SetupInstallPolicy.IfNeeded && compatibleInstalled.Count > 0)
        {
            InstalledCandidate selected = compatibleInstalled[0];
            return (SetupDependencyResult.Satisfied(
                dependency,
                selected.Entry.PackageId,
                selected.Version.ToNormalizedString(),
                $"{dependency.DisplayName} is already installed."), null);
        }

        CatalogResolution resolution = await ResolveLatestFromCatalogAsync(dependency, options.Source, options.IncludePrerelease, cancellationToken);
        if (resolution.FailureMessage is not null)
        {
            if (compatibleInstalled.Count > 0)
            {
                InstalledCandidate selected = compatibleInstalled[0];
                return (SetupDependencyResult.SatisfiedFallback(
                    dependency,
                    selected.Entry.PackageId,
                    selected.Version.ToNormalizedString(),
                    $"{dependency.DisplayName} is satisfied by installed version {selected.Version.ToNormalizedString()} because catalog resolution failed: {resolution.FailureMessage}"), null);
            }

            if (resolution.PackageMissing && dependency.Optional)
            {
                return (SetupDependencyResult.Skipped(
                    dependency,
                    $"Skipped {dependency.DisplayName}: no workload package published for this runtime."), null);
            }

            if (resolution.PackageMissing && dependency.Kind == SetupDependencyKind.Worker)
            {
                return (SetupDependencyResult.Failed(
                    dependency,
                    $"Cannot resolve setup feature '{dependency.Name}': {resolution.FailureMessage} "
                    + "Check the feature name or use '--source' to select a catalog containing its worker workload."), null);
            }

            return (SetupDependencyResult.Failed(dependency, resolution.FailureMessage), null);
        }

        ResolvedPackage package = resolution.Package!;
        string? channelWarning = resolution.Warning;
        dependency = dependency with { ResolvedPackageId = package.PackageId };

        // Match the exact resolved version directly: the version string already
        // encodes the channel, so this stays correct when a channeled dependency
        // fell back to the stable channel (where the installed version's channel
        // no longer equals dependency.Channel).
        bool exactInstalled = IsExactVersionInstalled(installed, dependency, package.Version);

        string targetVersion = package.Version.ToNormalizedString();
        if (exactInstalled)
        {
            return (SetupDependencyResult.Satisfied(
                dependency,
                package.PackageId,
                targetVersion,
                $"{dependency.DisplayName} {targetVersion} is already installed.") with { Warning = channelWarning }, null);
        }

        if (options.Check)
        {
            string? skippedReason = registered
                .Where(entry => IsVersion(entry, dependency, package.Version))
                .Select(entry => _incompatibleWorkloads.FindReason(entry.PackageId, entry.PackageVersion))
                .FirstOrDefault(reason => reason is not null);
            return (SetupDependencyResult.Failed(
                dependency,
                skippedReason is null
                    ? $"{dependency.DisplayName} {targetVersion} is not installed."
                    : $"{dependency.DisplayName} {targetVersion} is installed but not used: {skippedReason}.") with { Warning = channelWarning }, null);
        }

        return (null, new PreparedInstall(dependency, package, channelWarning));
    }

    private IReadOnlyList<WorkloadEntry> WithoutSkipped(IReadOnlyList<WorkloadEntry> registered)
    {
        // Startup never activates a package built for another runtime identifier, so it can't satisfy a dependency either.
        string rid = _runtimeIdentifierProvider.Current;
        return [.. registered.Where(e => WorkloadActivation.IsCompatible(e.RuntimeIdentifier, rid) && _incompatibleWorkloads.FindReason(e.PackageId, e.PackageVersion) is null)];
    }

    private Task<WorkloadInstallResult> InstallWithProgressAsync(SetupDependency dependency, string targetVersion, SetupCommandOptions options,
        Func<IProgress<WorkloadInstallProgress>?, CancellationToken, Task<WorkloadInstallResult>> install, CancellationToken cancellationToken)
        => options.OutputMode == SetupOutputMode.Json
            ? install(null, cancellationToken)
            : _interaction.RunWithProgressAsync(
                $"Installing {dependency.DisplayName} {targetVersion}",
                async (ctx, ct) => await install(new WorkloadInstallProgressAdapter(ctx), ct),
                cancellationToken,
                writeCompletion: false);

    // Only versions in the dependency's range and on the resolved version's channel (stable after a channel fallback).
    private static Func<NuGetVersion, bool> CreateOlderVersionFilter(SetupDependency dependency, NuGetVersion resolvedVersion, bool includePrerelease)
    {
        BundleChannel? channel = dependency.Channel is { } requested
            ? (BundleHelpers.MatchesChannel(resolvedVersion, requested, includePrerelease) ? requested : BundleChannel.Stable)
            : null;
        // A stack's range is the newest version setup discovered, not a constraint, so any older version of the stack can
        // stand in; the install still requires it to provide the same stack.
        VersionRange? range = dependency.Kind == SetupDependencyKind.Stack ? null : dependency.VersionRange;
        return version => (range is null || WorkloadVersionRanges.SatisfiesRange(range, version, includePrerelease))
            && (channel is null || BundleHelpers.MatchesChannel(version, channel.Value, includePrerelease));
    }

    private static string? JoinWarnings(string? first, string? second)
        => first is null ? second : second is null ? first : $"{first} {second}";

    private async Task<CatalogResolution> ResolveLatestFromCatalogAsync(
        SetupDependency dependency,
        string? source,
        bool includePrerelease,
        CancellationToken cancellationToken)
    {
        try
        {
            if (dependency.Channel is { } channel)
            {
                return await ResolveChannelFromCatalogAsync(dependency, channel, source, includePrerelease, cancellationToken);
            }

            ResolvedPackage? package = dependency.VersionRange is null
                ? await _workloadCatalog.ResolveLatestVersionAsync(
                    dependency.PackageId,
                    includePrerelease,
                    currentVersion: null,
                    allowMajor: true,
                    source,
                    cancellationToken)
                : await _workloadCatalog.ResolveLatestVersionInRangeAsync(
                    dependency.PackageId,
                    dependency.VersionRange,
                    includePrerelease,
                    source,
                    cancellationToken);

            if (package is null)
            {
                return CatalogResolution.Missing(NoVersionMessage(dependency));
            }

            return CatalogResolution.Resolved(package);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is SetupConfigurationException
            or ArgumentException
            or InvalidOperationException
            or IOException
            or HttpRequestException
            or FatalProtocolException)
        {
            return CatalogResolution.Failed(ex.Message);
        }
    }

    // Resolves a bundle dependency on its declared channel. When the
    // requested channel has nothing published we fall back to the stable channel
    // (with a warning) so setup still provisions a working workload rather than failing.
    // includePrerelease admits prerelease builds of the stable channel (e.g. nightly '-ci' builds).
    private async Task<CatalogResolution> ResolveChannelFromCatalogAsync(
        SetupDependency dependency,
        BundleChannel channel,
        string? source,
        bool includePrerelease,
        CancellationToken cancellationToken)
    {
        ResolvedPackage? package = await _workloadCatalog.ResolveLatestVersionOnChannelAsync(
            dependency.PackageId,
            version => BundleHelpers.MatchesChannel(version, channel, includePrerelease),
            dependency.VersionRange,
            source,
            cancellationToken);

        if (package is not null)
        {
            return CatalogResolution.Resolved(package);
        }

        if (channel != BundleChannel.Stable)
        {
            ResolvedPackage? stable = await _workloadCatalog.ResolveLatestVersionOnChannelAsync(
                dependency.PackageId,
                version => BundleHelpers.MatchesChannel(version, BundleChannel.Stable, includePrerelease),
                dependency.VersionRange,
                source,
                cancellationToken);

            if (stable is not null)
            {
                return CatalogResolution.Resolved(stable, ChannelFallbackWarning(dependency, channel));
            }
        }

        return CatalogResolution.Missing(NoVersionMessage(dependency));
    }

    private static string ChannelFallbackWarning(SetupDependency dependency, BundleChannel channel)
    {
        string suggestion = dependency.SearchAlias is { } alias
            ? $" Find a matching workload with: func workload search {alias} --prerelease"
            : string.Empty;
        return $"No '{channel.ToDisplayString()}' {dependency.DisplayName} is available; using stable instead.{suggestion}";
    }

    private static string NoVersionMessage(SetupDependency dependency)
    {
        string range = dependency.RangeText is null ? string.Empty : $" in range '{dependency.RangeText}'";
        return $"No {dependency.DisplayName} workload version{range} is available from the configured workload catalog.";
    }

    private static IReadOnlyList<InstalledCandidate> GetInstalledCandidates(
        IReadOnlyList<WorkloadEntry> installed,
        SetupDependency dependency,
        bool includePrerelease)
    {
        List<InstalledCandidate> candidates = [];
        foreach (WorkloadEntry entry in installed)
        {
            if (!MatchesDependency(entry, dependency)
                || !NuGetVersion.TryParse(entry.PackageVersion, out NuGetVersion? version))
            {
                continue;
            }

            // A channeled dependency only counts an installed version that belongs
            // to the same channel; the prerelease toggle governs prerelease builds within it.
            if (dependency.Channel is { } channel)
            {
                if (!BundleHelpers.MatchesChannel(version, channel, includePrerelease))
                {
                    continue;
                }
            }
            else if (!includePrerelease && version.IsPrerelease)
            {
                continue;
            }

            candidates.Add(new InstalledCandidate(entry, version));
        }

        return candidates;
    }

    private static bool IsExactVersionInstalled(IReadOnlyList<WorkloadEntry> installed, SetupDependency dependency, NuGetVersion version)
        => installed.Any(entry => IsVersion(entry, dependency, version));

    private static bool IsVersion(WorkloadEntry entry, SetupDependency dependency, NuGetVersion version)
        => MatchesDependency(entry, dependency)
            && NuGetVersion.TryParse(entry.PackageVersion, out NuGetVersion? installedVersion)
            && installedVersion.Equals(version);

    private static bool MatchesDependency(WorkloadEntry entry, SetupDependency dependency)
    {
        if (dependency.ResolvedPackageId is { } resolvedPackageId
            && MatchesPackageId(entry, resolvedPackageId))
        {
            return true;
        }

        return MatchesPackageId(entry, dependency.PackageId);
    }

    private static bool MatchesPackageId(WorkloadEntry entry, string packageId)
        => string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            || (entry.LogicalPackage is { } logical
                && string.Equals(logical.PackageId, packageId, StringComparison.OrdinalIgnoreCase));

    private sealed record CatalogResolution(ResolvedPackage? Package, string? FailureMessage, bool PackageMissing, string? Warning = null)
    {
        public static CatalogResolution Resolved(ResolvedPackage package, string? warning = null) => new(package, FailureMessage: null, PackageMissing: false, warning);

        public static CatalogResolution Failed(string failureMessage) => new(Package: null, failureMessage, PackageMissing: false);

        public static CatalogResolution Missing(string failureMessage) => new(Package: null, failureMessage, PackageMissing: true);
    }

    private sealed record InstalledCandidate(WorkloadEntry Entry, NuGetVersion Version);

    private sealed record PreparedInstall(SetupDependency Dependency, ResolvedPackage Package, string? ChannelWarning);
}
