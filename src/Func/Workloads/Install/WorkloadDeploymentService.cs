// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Loading;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Installs, replaces, and removes workload payloads and records them in the registry.
/// </summary>
/// <remarks>
/// Every change runs under the registry lock. A replacement renames the existing install directory aside, which works on
/// Windows even while a process has its assemblies loaded, moves the new payload into the same path, and then writes the
/// registry; a failure before the write puts the old directory back. Directories the registry no longer references are
/// renamed aside under the lock and deleted after it is released, so a file another process holds open never leaves a
/// partly deleted install behind.
/// </remarks>
internal sealed class WorkloadDeploymentService(IWorkloadPaths paths, IWorkloadStore store, IWorkloadMetadataReader metadataReader,
    WorkloadCompatibilityChecker compatibility, IWorkloadRegistryLock registryLock, WorkloadDirectoryReplacer replacer) : IWorkloadDeploymentService
{
    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IWorkloadStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IWorkloadMetadataReader _metadataReader =
        metadataReader ?? throw new ArgumentNullException(nameof(metadataReader));
    private readonly WorkloadCompatibilityChecker _compatibility =
        compatibility ?? throw new ArgumentNullException(nameof(compatibility));
    private readonly IWorkloadRegistryLock _registryLock = registryLock ?? throw new ArgumentNullException(nameof(registryLock));
    private readonly WorkloadDirectoryReplacer _replacer = replacer ?? throw new ArgumentNullException(nameof(replacer));

    public async Task<WorkloadEntry> GetUpdateTargetAsync(string packageId, NuGetVersion? targetInstalledVersion,
        WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);

        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        if (ownership == WorkloadOwnershipKind.Logical)
        {
            List<WorkloadEntry> matches = [.. installed.Where(entry =>
                entry.LogicalPackage is not null
                && string.Equals(entry.LogicalPackage.PackageId, packageId, StringComparison.OrdinalIgnoreCase))];
            if (matches.Count == 0)
            {
                throw new InvalidOperationException($"Logical workload '{packageId}' is not installed.");
            }

            return ResolveLogicalUpdateTarget(packageId, targetInstalledVersion, matches);
        }

        List<WorkloadEntry> explicitMatches = [.. installed.Where(entry =>
            !entry.IsImplicitlyInstalled
            && string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase))];
        if (explicitMatches.Count == 0)
        {
            throw new InvalidOperationException($"Explicit ownership for workload '{packageId}' is not installed.");
        }

        return ResolveUpdateTarget(packageId, targetInstalledVersion, explicitMatches);
    }

    public async Task<WorkloadInstallResult?> TryReuseExplicitAsync(string packageId, string version, WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        WorkloadEntry? existing = installed.FirstOrDefault(entry =>
            string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.PackageVersion, version, StringComparison.Ordinal));
        if (existing is null || existing.IsImplicitlyInstalled)
        {
            return null;
        }

        string packageRoot = GetPackageRoot(existing);
        if (!Directory.Exists(packageRoot))
        {
            return null;
        }

        WorkloadMetadata metadata;
        try
        {
            metadata = _metadataReader.Read(packageRoot);
        }
        catch (InvalidWorkloadException) when (requiredStack is null)
        {
            // A damaged copy isn't reused; the download path validates the package again and replaces it.
            return null;
        }

        requiredStack?.ValidateInstalled(existing, metadata);
        _compatibility.EnsureCompatible(existing.PackageId, existing.PackageVersion, existing.DisplayName, metadata);
        if (!HasUsableAssemblyContract(packageRoot, existing.PackageId, metadata))
        {
            // Packed before the Workload SDK wrote the contract into the assembly, or changed since: the download path checks the
            // package and replaces this copy, or refuses it.
            return null;
        }

        return new WorkloadInstallResult(existing, true);
    }

    public Task<WorkloadInstallResult?> TryReuseImplementationAsync(string packageId, string version, string runtimeIdentifier, LogicalPackage logicalPackage,
        WorkloadStackRequirement? requiredStack = null, CancellationToken cancellationToken = default)
        => TryReuseImplementationCoreAsync(packageId, version, runtimeIdentifier, logicalPackage, currentLogicalOwner: null, requiredStack, cancellationToken);

    public Task<WorkloadInstallResult?> TryReuseImplementationForUpdateAsync(WorkloadEntry currentEntry, string packageId, string version,
        string runtimeIdentifier, LogicalPackage logicalPackage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentEntry);
        return TryReuseImplementationCoreAsync(packageId, version, runtimeIdentifier, logicalPackage, currentEntry, requiredStack: null, cancellationToken);
    }

    public async Task<WorkloadInstallResult> InstallAsync(InspectedWorkloadPackage package, string source, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, bool force, IProgress<WorkloadInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        string packageId = package.Identity.PackageId;
        string version = package.Identity.Version;
        string installPath = _paths.GetInstallDirectory(packageId, version);

        if (!force)
        {
            WorkloadInstallResult? reused = await MutateAsync(
                leftovers => TryAttachValidInstallAsync(package, ownership, logicalPackage, leftovers, cancellationToken), cancellationToken);
            if (reused is not null)
            {
                return reused;
            }
        }

        string stagingPath = installPath + WorkloadDirectoryReplacer.StagingSeparator + Guid.NewGuid().ToString("N");
        try
        {
            progress?.Report(new WorkloadInstallProgress(
                WorkloadInstallPhase.Extracting,
                $"Extracting workload '{packageId}' {version}"));
            Directory.CreateDirectory(stagingPath);
            using (PackageArchiveReader reader = OpenPackage(package.Path))
            {
                await ExtractPackageAsync(reader, stagingPath, cancellationToken);
            }

            WorkloadMetadata metadata = _metadataReader.Read(stagingPath);
            EnsureMetadataMatchesInspection(package.Metadata, metadata, packageId);
            EnsureHostExecutableBit(stagingPath, packageId, metadata.RuntimeIdentifier);
            WorkloadEntry incoming = CreateEntry(package, source, ownership, logicalPackage);
            progress?.Report(new WorkloadInstallProgress(
                WorkloadInstallPhase.Registering,
                $"Registering workload '{packageId}' {version}"));

            return await MutateAsync( async leftovers =>
            {
                // Another process may have installed this version while the package was extracted.
                if (!force
                    && await TryAttachValidInstallAsync(package, ownership, logicalPackage, leftovers, cancellationToken) is { } attached)
                {
                    return attached;
                }

                IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
                WorkloadEntry? existing = FindEntry(installed, packageId, version);
                WorkloadEntry? currentLogicalOwner = ResolveCurrentLogicalOwner(installed, ownership, logicalPackage);
                WorkloadEntry entry = existing is null ? incoming : MergeForReinstall(existing, incoming, ownership);

                return await ReplaceAsync(stagingPath, installPath, leftovers, async () =>
                {
                    if (LogicalOwnerMoves(currentLogicalOwner, packageId, version))
                    {
                        WorkloadOwnershipMoveResult moved = await _store.MoveLogicalOwnershipAsync(
                            currentLogicalOwner!.PackageId, currentLogicalOwner.PackageVersion, entry, cancellationToken);
                        if (moved.PreviousEntryRemoved)
                        {
                            DiscardDirectory(GetPackageRoot(currentLogicalOwner), leftovers);
                        }

                        return new WorkloadInstallResult(moved.Entry, false);
                    }

                    await _store.SaveWorkloadAsync(entry, cancellationToken);
                    return new WorkloadInstallResult(entry, false);
                }, cancellationToken);
            }, cancellationToken);
        }
        finally
        {
            TryDeleteDirectory(stagingPath);
        }
    }

    public async Task<WorkloadEntry> UpdateAsync(WorkloadEntry currentEntry, InspectedWorkloadPackage package, string source,
        WorkloadOwnershipKind ownership, LogicalPackage? logicalPackage, IProgress<WorkloadInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentEntry);
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        if (package.Role == WorkloadPackageRole.Pointer)
        {
            throw new InvalidWorkloadException(
                $"Pointer package '{package.Identity.PackageId}' cannot be installed as a physical workload.");
        }

        string finalPath = _paths.GetInstallDirectory(package.Identity.PackageId, package.Identity.Version);
        string stagingPath = finalPath + WorkloadDirectoryReplacer.StagingSeparator + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(stagingPath);
            using (PackageArchiveReader reader = OpenPackage(package.Path))
            {
                await ExtractPackageAsync(reader, stagingPath, cancellationToken);
            }

            WorkloadMetadata metadata = _metadataReader.Read(stagingPath);
            EnsureMetadataMatchesInspection(package.Metadata, metadata, package.Identity.PackageId);
            EnsureHostExecutableBit(stagingPath, package.Identity.PackageId, metadata.RuntimeIdentifier);
            WorkloadEntry incoming = CreateEntry(package, source, ownership, logicalPackage);

            return await MutateAsync(leftovers =>
                ReplaceAsync(stagingPath, finalPath, leftovers, async () =>
                {
                    // The store revalidates that the current ownership still exists before committing.
                    WorkloadOwnershipMoveResult moved = ownership == WorkloadOwnershipKind.Logical
                        ? await _store.MoveLogicalOwnershipAsync(currentEntry.PackageId, currentEntry.PackageVersion, incoming, cancellationToken)
                        : await _store.MoveExplicitOwnershipAsync(currentEntry.PackageId, currentEntry.PackageVersion, incoming, cancellationToken);

                    if (moved.PreviousEntryRemoved)
                    {
                        string oldPath = GetPackageRoot(currentEntry);
                        if (!string.Equals(oldPath, finalPath, StringComparison.Ordinal))
                        {
                            DiscardDirectory(oldPath, leftovers);
                        }
                    }

                    return moved.Entry;
                }, cancellationToken), cancellationToken);
        }
        finally
        {
            TryDeleteDirectory(stagingPath);
        }
    }

    public Task<bool> UninstallAsync(string packageId, string version,
        WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        return MutateAsync(leftovers => UninstallCoreAsync(packageId, version, ownership, leftovers, cancellationToken), cancellationToken);
    }

    public Task<bool> UninstallIfSupersededAsync(string packageId, string version, WorkloadOwnershipKind ownership,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        return MutateAsync(async leftovers =>
        {
            // The caller chose this version from an earlier read; another process may have removed the newer one since.
            IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
            return IsSuperseded(installed, packageId, version, ownership)
                && await UninstallCoreAsync(packageId, version, ownership, leftovers, cancellationToken);
        }, cancellationToken);
    }

    private static bool IsSuperseded(IReadOnlyList<WorkloadEntry> installed, string packageId, string version, WorkloadOwnershipKind ownership)
    {
        if (!NuGetVersion.TryParse(version, out NuGetVersion? current))
        {
            return false;
        }

        IEnumerable<string> versions = ownership == WorkloadOwnershipKind.Logical
            ? installed
                .Where(entry => entry.LogicalPackage is not null
                    && string.Equals(entry.LogicalPackage.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.LogicalPackage!.PackageVersion)
            : installed
                .Where(entry => !entry.IsImplicitlyInstalled
                    && string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.PackageVersion);
        return versions.Any(other => NuGetVersion.TryParse(other, out NuGetVersion? parsed) && parsed > current);
    }

    private async Task<bool> UninstallCoreAsync(string packageId, string version, WorkloadOwnershipKind ownership,
        List<string> leftovers, CancellationToken cancellationToken)
    {
        string physicalPackageId = packageId;
        string physicalVersion = version;
        if (ownership == WorkloadOwnershipKind.Logical)
        {
            IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
            WorkloadEntry[] logicalMatches = [.. installed.Where(entry =>
                entry.LogicalPackage is not null
                && string.Equals(entry.LogicalPackage.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.LogicalPackage.PackageVersion, version, StringComparison.Ordinal))];
            if (logicalMatches.Length == 0)
            {
                return false;
            }

            if (logicalMatches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Logical workload '{packageId}' version '{version}' is attached to multiple physical packages.");
            }

            physicalPackageId = logicalMatches[0].PackageId;
            physicalVersion = logicalMatches[0].PackageVersion;
        }

        WorkloadOwnershipRemovalResult result = await _store.RemoveOwnershipAsync(physicalPackageId, physicalVersion, ownership, cancellationToken);
        if (!result.OwnershipRemoved)
        {
            return false;
        }

        if (result.EntryRemoved)
        {
            WorkloadEntry removedEntry = result.Entry
                ?? throw new InvalidOperationException("The workload store did not return the removed entry.");
            string packageRoot = GetPackageRoot(removedEntry);
            DiscardDirectory(packageRoot, leftovers);
            if (Directory.Exists(packageRoot))
            {
                // Sweeps only delete generated names, so a directory left at its install path would never be cleaned up.
                // Restoring the entry keeps the uninstall all-or-nothing; the rollback isn't canceled halfway.
                await _store.SaveWorkloadAsync(removedEntry, CancellationToken.None);
                throw new WorkloadBusyException(
                    $"Workload '{packageId}' version '{version}' can't be uninstalled because another program has one of its files " +
                    $"open in '{packageRoot}'. Close programs that use files in that folder, then try again.");
            }
        }

        return true;
    }

    private Task<WorkloadInstallResult?> TryReuseImplementationCoreAsync(string packageId, string version, string runtimeIdentifier,
        LogicalPackage logicalPackage, WorkloadEntry? currentLogicalOwner, WorkloadStackRequirement? requiredStack, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ArgumentNullException.ThrowIfNull(logicalPackage);

        return MutateAsync<WorkloadInstallResult?>(async leftovers =>
        {
            IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
            WorkloadEntry? existing = FindReusableImplementation(installed, packageId, version, runtimeIdentifier, requiredStack);
            if (existing is null)
            {
                return null;
            }

            // The caller read currentLogicalOwner before taking the lock; use the registry's current row for it.
            WorkloadEntry? logicalOwner = currentLogicalOwner is null
                ? ResolveCurrentLogicalOwner(installed, WorkloadOwnershipKind.Logical, logicalPackage)
                : FindEntry(installed, currentLogicalOwner.PackageId, currentLogicalOwner.PackageVersion) ?? currentLogicalOwner;
            return await AttachOwnershipAsync(existing, WorkloadOwnershipKind.Logical, logicalPackage, logicalOwner, leftovers, cancellationToken);
        }, cancellationToken);
    }

    private async Task<WorkloadInstallResult?> TryAttachValidInstallAsync(InspectedWorkloadPackage package, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, List<string> leftovers, CancellationToken cancellationToken)
    {
        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        WorkloadEntry? existing = FindEntry(installed, package.Identity.PackageId, package.Identity.Version);
        if (existing is null || !IsExistingInstallationValid(existing, package.Metadata))
        {
            return null;
        }

        WorkloadEntry? currentLogicalOwner = ResolveCurrentLogicalOwner(installed, ownership, logicalPackage);
        return await AttachOwnershipAsync(existing, ownership, logicalPackage, currentLogicalOwner, leftovers, cancellationToken);
    }

    private async Task<WorkloadInstallResult> AttachOwnershipAsync(WorkloadEntry existing, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, WorkloadEntry? currentLogicalOwner, List<string> leftovers, CancellationToken cancellationToken)
    {
        if (LogicalOwnerMoves(currentLogicalOwner, existing.PackageId, existing.PackageVersion))
        {
            WorkloadEntry incoming = CopyForOwnership(existing, WorkloadOwnershipKind.Logical, logicalPackage);
            WorkloadOwnershipMoveResult moved =
                await _store.MoveLogicalOwnershipAsync(currentLogicalOwner!.PackageId, currentLogicalOwner.PackageVersion, incoming, cancellationToken);
            if (moved.PreviousEntryRemoved)
            {
                DiscardDirectory(GetPackageRoot(currentLogicalOwner), leftovers);
            }

            return new WorkloadInstallResult(moved.Entry, false);
        }

        if (HasOwnership(existing, ownership))
        {
            return new WorkloadInstallResult(existing, true);
        }

        WorkloadEntry attached =
            await _store.AddOwnershipAsync(CopyForOwnership(existing, ownership, logicalPackage), ownership, cancellationToken);
        return new WorkloadInstallResult(attached, false);
    }

    /// <summary>
    /// Runs a registry change under the registry lock, after recovering interrupted replacements in every package, then
    /// deletes the directories it left behind once the lock is released.
    /// </summary>
    private async Task<T> MutateAsync<T>(Func<List<string>, Task<T>> mutation, CancellationToken cancellationToken)
    {
        List<string> leftovers = [];
        try
        {
            return await _registryLock.RunAsync(async () =>
            {
                leftovers.AddRange(_replacer.RecoverAll());
                return await mutation(leftovers);
            }, cancellationToken);
        }
        finally
        {
            // Leftovers are unregistered whether or not the change succeeded.
            foreach (string leftover in leftovers.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                TryDeleteDirectory(leftover);
            }
        }
    }

    /// <summary>
    /// Moves a validated staging directory into <paramref name="installPath"/>, renaming any existing directory aside,
    /// and runs <paramref name="commit"/> to record it. Restores the previous directory if anything fails before the
    /// registry changes.
    /// </summary>
    private async Task<T> ReplaceAsync<T>(string stagingPath, string installPath, List<string> leftovers, Func<Task<T>> commit,
        CancellationToken cancellationToken)
    {
        string? asidePath = _replacer.MoveAside(installPath);
        bool placed = false;
        T result;
        try
        {
            await _replacer.MoveIntoPlaceAsync(stagingPath, installPath, cancellationToken);
            placed = true;
            result = await commit();
        }
        catch
        {
            if (asidePath is not null)
            {
                leftovers.AddRange(_replacer.Restore(installPath, asidePath));
            }
            else if (placed)
            {
                // Nothing was registered at this path, so the new payload is removed rather than left half-registered. A
                // startup check may have read it while it was in place, so the next command checks again.
                DiscardDirectory(installPath, leftovers);
                _replacer.InvalidateStartupCheck();
            }

            throw;
        }

        if (asidePath is not null)
        {
            _replacer.Complete(installPath);
            leftovers.Add(asidePath);
        }

        return result;
    }

    private void DiscardDirectory(string directory, List<string> leftovers)
    {
        if (_replacer.Discard(directory) is { } discarded)
        {
            leftovers.Add(discarded);
        }
    }

    private static WorkloadEntry? FindEntry(IReadOnlyList<WorkloadEntry> installed, string packageId, string version)
        => installed.FirstOrDefault(entry =>
            string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.PackageVersion, version, StringComparison.Ordinal));

    private static WorkloadEntry? ResolveCurrentLogicalOwner(IReadOnlyList<WorkloadEntry> installed, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage)
    {
        if (ownership != WorkloadOwnershipKind.Logical || logicalPackage is null)
        {
            return null;
        }

        WorkloadEntry[] logicalOwners = [.. installed.Where(entry =>
            entry.LogicalPackage is not null
            && string.Equals(entry.LogicalPackage.PackageId, logicalPackage.PackageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.LogicalPackage.PackageVersion, logicalPackage.PackageVersion, StringComparison.Ordinal))];
        if (logicalOwners.Length > 1)
        {
            throw new InvalidOperationException(
                $"Logical workload '{logicalPackage.PackageId}' version '{logicalPackage.PackageVersion}' " +
                "is attached to multiple physical packages.");
        }

        return logicalOwners.FirstOrDefault();
    }

    private static bool LogicalOwnerMoves(WorkloadEntry? currentLogicalOwner, string packageId, string version)
        => currentLogicalOwner is not null
            && (!string.Equals(currentLogicalOwner.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(currentLogicalOwner.PackageVersion, version, StringComparison.Ordinal));

    private WorkloadEntry? FindReusableImplementation(IReadOnlyList<WorkloadEntry> installed, string packageId, string version,
        string runtimeIdentifier, WorkloadStackRequirement? requiredStack)
    {
        WorkloadEntry? existing = installed.FirstOrDefault(entry =>
            string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.PackageVersion, version, StringComparison.Ordinal)
            && string.Equals(entry.RuntimeIdentifier, runtimeIdentifier, StringComparison.Ordinal));
        if (existing is null)
        {
            return null;
        }

        string installPath = GetPackageRoot(existing);
        if (!Directory.Exists(installPath))
        {
            return null;
        }

        WorkloadMetadata metadata;
        try
        {
            metadata = _metadataReader.Read(installPath);
        }
        catch (InvalidWorkloadException)
        {
            return null;
        }

        requiredStack?.ValidateInstalled(existing, metadata);
        if (metadata.Kind is not (WorkloadKind.Workload or WorkloadKind.Content)
            || !string.Equals(metadata.RuntimeIdentifier, runtimeIdentifier, StringComparison.Ordinal))
        {
            return null;
        }

        // Same package and version means the same manifest, so a download wouldn't help; fail before ownership changes.
        _compatibility.EnsureCompatible(existing.PackageId, existing.PackageVersion, existing.DisplayName, metadata);
        return HasUsableAssemblyContract(installPath, existing.PackageId, metadata) ? existing : null;
    }

    private static WorkloadEntry CreateEntry(InspectedWorkloadPackage package, string source, WorkloadOwnershipKind ownership, LogicalPackage? logicalPackage)
        => new()
        {
            PackageId = package.Identity.PackageId,
            PackageVersion = package.Identity.Version,
            Aliases = package.Identity.Aliases,
            DisplayName = package.Metadata.Stack?.DisplayName ?? GetDisplayName(package.Metadata, package.Identity.Title, package.Identity.PackageId),
            Description = package.Metadata.Stack is { } stack ? stack.Description ?? string.Empty : GetDescription(package.Metadata, package.Identity.Description),
            EntryPoint = package.Metadata.EntryPoint,
            Stack = package.Metadata.Stack,
            Kind = package.Metadata.Kind,
            Source = source,
            RuntimeIdentifier = package.Metadata.RuntimeIdentifier,
            TemplateRoot = package.Metadata.TemplateRoot,
            IsImplicitlyInstalled = ownership != WorkloadOwnershipKind.Explicit,
            LogicalPackage = logicalPackage,
            InstallRefCount = 1,
        };

    private static WorkloadEntry CopyForOwnership(WorkloadEntry entry, WorkloadOwnershipKind ownership, LogicalPackage? logicalPackage)
        => new()
        {
            PackageId = entry.PackageId,
            PackageVersion = entry.PackageVersion,
            PackageRoot = entry.PackageRoot,
            Aliases = entry.Aliases,
            DisplayName = entry.DisplayName,
            Description = entry.Description,
            EntryPoint = entry.EntryPoint,
            Stack = entry.Stack,
            Kind = entry.Kind,
            Source = entry.Source,
            RuntimeIdentifier = entry.RuntimeIdentifier,
            TemplateRoot = entry.TemplateRoot,
            IsImplicitlyInstalled = ownership != WorkloadOwnershipKind.Explicit && entry.IsImplicitlyInstalled,
            LogicalPackage = entry.LogicalPackage ?? logicalPackage,
            InstallRefCount = entry.InstallRefCount,
        };

    private static WorkloadEntry MergeForReinstall(WorkloadEntry existing, WorkloadEntry incoming, WorkloadOwnershipKind ownership)
    {
        bool addExplicit = ownership == WorkloadOwnershipKind.Explicit && existing.IsImplicitlyInstalled;
        bool addLogical = ownership == WorkloadOwnershipKind.Logical && existing.LogicalPackage is null;
        return new WorkloadEntry
        {
            PackageId = incoming.PackageId,
            PackageVersion = incoming.PackageVersion,
            PackageRoot = incoming.PackageRoot,
            Aliases = incoming.Aliases,
            DisplayName = incoming.DisplayName,
            Description = incoming.Description,
            EntryPoint = incoming.EntryPoint,
            Stack = incoming.Stack,
            Kind = incoming.Kind,
            Source = incoming.Source,
            RuntimeIdentifier = incoming.RuntimeIdentifier,
            TemplateRoot = incoming.TemplateRoot,
            IsImplicitlyInstalled = existing.IsImplicitlyInstalled && incoming.IsImplicitlyInstalled,
            LogicalPackage = existing.LogicalPackage ?? incoming.LogicalPackage,
            InstallRefCount = existing.InstallRefCount + (addExplicit ? 1 : 0) + (addLogical ? 1 : 0),
        };
    }

    private bool IsExistingInstallationValid(WorkloadEntry entry, WorkloadMetadata expectedMetadata)
    {
        string installPath = GetPackageRoot(entry);
        if (!Directory.Exists(installPath))
        {
            return false;
        }

        try
        {
            WorkloadMetadata actual = _metadataReader.Read(installPath);
            return actual.Kind == expectedMetadata.Kind
                && (expectedMetadata.Stack is null || (entry.Kind == WorkloadKind.Workload && string.Equals(actual.RuntimeIdentifier, entry.RuntimeIdentifier, StringComparison.Ordinal)))
                && SameStackDeclaration(actual.Stack, expectedMetadata.Stack)
                && SameStackDeclaration(actual.Stack, entry.Stack)
                && string.Equals(actual.TemplateRoot, expectedMetadata.TemplateRoot, StringComparison.Ordinal)
                && string.Equals(actual.RuntimeIdentifier, expectedMetadata.RuntimeIdentifier, StringComparison.Ordinal)
                && _compatibility.GetIncompatibilityReason(actual) is null
                && HasUsableAssemblyContract(installPath, entry.PackageId, actual);
        }
        catch (InvalidWorkloadException)
        {
            return false;
        }
    }

    // The runtime check (D10) for an installed copy about to be reused: a workload that loads code must carry, in its entry
    // assembly, a contract this CLI accepts and the same one its .nuspec declares. Reads metadata only; a copy that can't be
    // read, or fails, isn't reused. Other kinds don't load code into the CLI and pass.
    private bool HasUsableAssemblyContract(string packageRoot, string packageId, WorkloadMetadata metadata)
    {
        if (metadata.Kind != WorkloadKind.Workload || metadata.EntryPoint is not { } entryPoint)
        {
            return true;
        }

        try
        {
            string assemblyPath = WorkloadLoader.ResolveAssemblyPath(packageRoot, entryPoint.AssemblyPath, packageId);
            Version? contract = WorkloadAssemblyContract.Read(assemblyPath, WorkloadAssemblyContract.GetName(metadata.RuntimeIdentifier is not null));
            return _compatibility.GetAssemblyIncompatibility(contract) is null && WorkloadAssemblyContract.DescribeMismatch(contract!, metadata.ContractVersion) is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidWorkloadException)
        {
            return false;
        }
    }

    private static bool HasOwnership(WorkloadEntry entry, WorkloadOwnershipKind ownership)
        => ownership == WorkloadOwnershipKind.Explicit
            ? !entry.IsImplicitlyInstalled
            : entry.LogicalPackage is not null;

    private static WorkloadEntry ResolveUpdateTarget(string packageId, NuGetVersion? targetInstalledVersion,
        IReadOnlyList<WorkloadEntry> matches)
    {
        if (targetInstalledVersion is null)
        {
            return matches.OrderByDescending(entry => NuGetVersion.Parse(entry.PackageVersion)).First();
        }

        string requested = targetInstalledVersion.ToNormalizedString();
        WorkloadEntry? exact = matches.FirstOrDefault(entry =>
            string.Equals(entry.PackageVersion, requested, StringComparison.Ordinal));
        if (exact is null)
        {
            string available = string.Join(", ", matches.Select(match => match.PackageVersion));
            throw new InvalidOperationException(
                $"Workload '{packageId}' version '{requested}' is not installed. Installed versions: {available}.");
        }

        return exact;
    }

    private static WorkloadEntry ResolveLogicalUpdateTarget(string packageId, NuGetVersion? targetInstalledVersion,
        IReadOnlyList<WorkloadEntry> matches)
    {
        if (targetInstalledVersion is null)
        {
            return matches
                .OrderByDescending(entry => NuGetVersion.Parse(entry.LogicalPackage!.PackageVersion))
                .First();
        }

        string requested = targetInstalledVersion.ToNormalizedString();
        WorkloadEntry? exact = matches.FirstOrDefault(entry =>
            string.Equals(entry.LogicalPackage!.PackageVersion, requested, StringComparison.Ordinal));
        if (exact is null)
        {
            string available = string.Join(", ", matches.Select(entry => entry.LogicalPackage!.PackageVersion));
            throw new InvalidOperationException(
                $"Logical workload '{packageId}' version '{requested}' is not installed. Installed versions: {available}.");
        }

        return exact;
    }

    private static void EnsureMetadataMatchesInspection(WorkloadMetadata expected, WorkloadMetadata actual, string packageId)
    {
        if (expected.Kind != actual.Kind
            || !SameStackDeclaration(expected.Stack, actual.Stack)
            || !string.Equals(expected.TemplateRoot, actual.TemplateRoot, StringComparison.Ordinal)
            || !string.Equals(expected.RuntimeIdentifier, actual.RuntimeIdentifier, StringComparison.Ordinal))
        {
            throw new InvalidWorkloadException(
                $"Package '{packageId}' workload.json changed while the package was being installed.");
        }
    }

    // StackDescriptor equality compares stable identifiers, not a package version's declaration.
    private static bool SameStackDeclaration(StackDescriptor? left, StackDescriptor? right)
        => left?.Identifier == right?.Identifier && left?.WorkerRuntime == right?.WorkerRuntime
            && left?.DisplayName == right?.DisplayName && left?.Description == right?.Description;

    private static PackageArchiveReader OpenPackage(string nupkgPath)
    {
        Stream stream = File.OpenRead(nupkgPath);
        try
        {
            return new PackageArchiveReader(stream);
        }
        catch (Exception ex) when (ex is InvalidDataException or PackagingException)
        {
            stream.Dispose();
            throw new InvalidWorkloadException(
                $"Failed to read package at '{nupkgPath}': {ex.Message}",
                ex);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static async Task ExtractPackageAsync(PackageArchiveReader reader, string destination, CancellationToken cancellationToken)
    {
        string destinationPrefix = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string packageFile in await reader.GetFilesAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativePath = packageFile.Replace('\\', '/');
            string targetPath = Path.GetFullPath(Path.Combine(destination, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!targetPath.StartsWith(destinationPrefix, comparison))
            {
                throw new InvalidWorkloadException($"Package entry '{packageFile}' resolves outside the workload install directory.");
            }

            string normalizedPath = Path.GetRelativePath(destination, targetPath).Replace('\\', '/');
            if (IgnorePackageFile(normalizedPath))
            {
                continue;
            }

            if (relativePath.EndsWith('/'))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            using Stream entryStream = await reader.GetStreamAsync(packageFile, cancellationToken);
            using FileStream output = File.Create(targetPath);
            await entryStream.CopyToAsync(output, cancellationToken);
        }
    }

    private static bool IgnorePackageFile(string packageFile)
    {
        // Verify trust against the original archive; these root files are not runtime payload.
        if (string.Equals(packageFile, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase)
            || string.Equals(packageFile, ".signature.p7s", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Exclude the entire package relationship subtree, not similarly named payload directories.
        if (string.Equals(packageFile, "_rels", StringComparison.OrdinalIgnoreCase)
            || packageFile.StartsWith("_rels/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Preserve other payload files in this directory; only NuGet core-property documents are bookkeeping.
        if (packageFile.StartsWith("package/services/metadata/core-properties/", StringComparison.OrdinalIgnoreCase)
            && packageFile.EndsWith(".psmdcp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static void EnsureHostExecutableBit(string installPath, string packageId, string? runtimeIdentifier)
    {
        if (OperatingSystem.IsWindows()
            || !packageId.StartsWith(HostWorkloadPackage.PackageIdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string hostBinary = Path.Combine(
            WorkloadPackageLayout.GetContentRoot(installPath, runtimeIdentifier), HostProcessStartInfoFactory.ExecutableBaseName);
        if (!File.Exists(hostBinary))
        {
            return;
        }

        UnixFileMode mode = File.GetUnixFileMode(hostBinary);
        File.SetUnixFileMode(hostBinary, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static string GetDisplayName(WorkloadMetadata metadata, string? nuspecTitle, string packageId)
        => !string.IsNullOrWhiteSpace(metadata.DisplayName)
            ? metadata.DisplayName
            : string.IsNullOrWhiteSpace(nuspecTitle) ? packageId : nuspecTitle;

    private static string GetDescription(WorkloadMetadata metadata, string? nuspecDescription)
        => !string.IsNullOrWhiteSpace(metadata.Description)
            ? metadata.Description
            : string.IsNullOrWhiteSpace(nuspecDescription) ? string.Empty : nuspecDescription;

    private static string GetPackageRoot(WorkloadEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.PackageRoot))
        {
            return entry.PackageRoot;
        }

        throw new InvalidOperationException(
            $"Workload '{entry.PackageId}' version '{entry.PackageVersion}' has no package root.");
    }

    private static void TryDeleteDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup leaves registry ownership intact.
        }
    }
}
