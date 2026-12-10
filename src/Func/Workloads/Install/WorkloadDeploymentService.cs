// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

internal sealed class WorkloadDeploymentService(IWorkloadPaths paths, IWorkloadStore store, IWorkloadMetadataReader metadataReader,
    IWorkloadRegistryLock registryLock, IWorkloadUsageLeases usageLeases) : IWorkloadDeploymentService
{
    // Staging older than this is assumed abandoned by a process that stopped before committing it.
    private static readonly TimeSpan _stagingRetention = TimeSpan.FromDays(1);

    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IWorkloadStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IWorkloadMetadataReader _metadataReader =
        metadataReader ?? throw new ArgumentNullException(nameof(metadataReader));
    private readonly IWorkloadRegistryLock _registryLock = registryLock ?? throw new ArgumentNullException(nameof(registryLock));
    private readonly IWorkloadUsageLeases _usageLeases = usageLeases ?? throw new ArgumentNullException(nameof(usageLeases));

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

        requiredStack?.ValidateInstalled(existing, _metadataReader.Read(packageRoot));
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
        string packageDirectory = GetPackageDirectory(packageId, version);

        if (!force)
        {
            WorkloadInstallResult? reused = await MutateAsync(
                cleanup => TryAttachValidInstallAsync(package, ownership, logicalPackage, cleanup, cancellationToken), cancellationToken);
            if (reused is not null)
            {
                return reused;
            }
        }

        string stagingPath = await ExtractToStagingAsync(package, packageDirectory, progress, cancellationToken);
        try
        {
            progress?.Report(new WorkloadInstallProgress(
                WorkloadInstallPhase.Registering,
                $"Registering workload '{packageId}' {version}"));

            return await MutateAsync(async cleanup =>
            {
                // Another process may have installed this version while the package was extracted.
                if (!force
                    && await TryAttachValidInstallAsync(package, ownership, logicalPackage, cleanup, cancellationToken) is { } attached)
                {
                    return attached;
                }

                IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
                WorkloadEntry? existing = FindEntry(installed, packageId, version);
                WorkloadEntry? currentLogicalOwner = ResolveCurrentLogicalOwner(installed, ownership, logicalPackage);
                string installPath = PlaceStagedInstall(stagingPath, packageDirectory, version, installed);
                WorkloadEntry incoming = CreateEntry(package, source, ownership, logicalPackage, installPath);
                WorkloadEntry entry = existing is null
                    ? incoming
                    : MergeForReinstall(existing, incoming, ownership);

                WorkloadInstallResult committed;
                bool ownerMoves = LogicalOwnerMoves(currentLogicalOwner, packageId, version);
                MarkBeforeCommit(cleanup, existing, ownerMoves ? currentLogicalOwner : null);
                try
                {
                    if (ownerMoves)
                    {
                        WorkloadOwnershipMoveResult moved =
                            await _store.MoveLogicalOwnershipAsync(currentLogicalOwner!.PackageId, currentLogicalOwner.PackageVersion, entry, cancellationToken);
                        cleanup.Retire(GetPackageRoot(currentLogicalOwner));
                        committed = new WorkloadInstallResult(moved.Entry, false);
                    }
                    else
                    {
                        await _store.SaveWorkloadAsync(entry, cancellationToken);
                        committed = new WorkloadInstallResult(entry, false);
                    }
                }
                catch
                {
                    // The registry still references the previous install, so the new directory is unreferenced.
                    DeleteUncommittedInstall(installPath);
                    DiscardPreparedMarkers(cleanup);
                    _usageLeases.DeleteStaleLeases(packageDirectory);
                    throw;
                }

                cleanup.Keep(installPath);
                cleanup.Collect(packageDirectory);
                if (existing is not null)
                {
                    cleanup.Retire(GetPackageRoot(existing));
                }

                return committed;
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

        string packageDirectory = GetPackageDirectory(package.Identity.PackageId, package.Identity.Version);
        string stagingPath = await ExtractToStagingAsync(package, packageDirectory, progress: null, cancellationToken);
        try
        {
            return await MutateAsync(async cleanup =>
            {
                IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
                string installPath = PlaceStagedInstall(stagingPath, packageDirectory, package.Identity.Version, installed);
                WorkloadEntry incoming = CreateEntry(package, source, ownership, logicalPackage, installPath);
                WorkloadEntry? latestSource = FindEntry(installed, currentEntry.PackageId, currentEntry.PackageVersion);
                WorkloadEntry? previousTarget = FindEntry(installed, package.Identity.PackageId, package.Identity.Version);
                MarkBeforeCommit(cleanup, currentEntry, latestSource, previousTarget);

                WorkloadOwnershipMoveResult moved;
                try
                {
                    // The store revalidates that the current ownership still exists before committing.
                    moved = ownership == WorkloadOwnershipKind.Logical
                        ? await _store.MoveLogicalOwnershipAsync(currentEntry.PackageId, currentEntry.PackageVersion, incoming, cancellationToken)
                        : await _store.MoveExplicitOwnershipAsync(currentEntry.PackageId, currentEntry.PackageVersion, incoming, cancellationToken);
                }
                catch
                {
                    DeleteUncommittedInstall(installPath);
                    DiscardPreparedMarkers(cleanup);
                    _usageLeases.DeleteStaleLeases(packageDirectory);
                    throw;
                }

                cleanup.Keep(installPath);
                cleanup.Collect(packageDirectory);
                cleanup.Retire(GetPackageRoot(currentEntry));

                // The caller read currentEntry before taking the lock; another process may have reinstalled it since.
                if (latestSource is not null && !string.IsNullOrEmpty(latestSource.PackageRoot))
                {
                    cleanup.Retire(latestSource.PackageRoot);
                }

                // Updating to a version that is already installed replaces that version's payload too.
                if (previousTarget is not null && !string.IsNullOrEmpty(previousTarget.PackageRoot))
                {
                    cleanup.Retire(previousTarget.PackageRoot);
                }

                return moved.Entry;
            }, cancellationToken);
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

        return MutateAsync(async cleanup =>
        {
            IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
            string physicalPackageId = packageId;
            string physicalVersion = version;
            if (ownership == WorkloadOwnershipKind.Logical)
            {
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

            WorkloadOwnershipRemovalResult result;
            MarkBeforeCommit(cleanup, FindEntry(installed, physicalPackageId, physicalVersion));
            try
            {
                result = await _store.RemoveOwnershipAsync(physicalPackageId, physicalVersion, ownership, cancellationToken);
            }
            catch
            {
                DiscardPreparedMarkers(cleanup);
                throw;
            }

            if (!result.OwnershipRemoved)
            {
                return false;
            }

            if (result.EntryRemoved)
            {
                WorkloadEntry removedEntry = result.Entry
                    ?? throw new InvalidOperationException("The workload store did not return the removed entry.");
                cleanup.Retire(GetPackageRoot(removedEntry));
            }

            return true;
        }, cancellationToken);
    }

    private Task<WorkloadInstallResult?> TryReuseImplementationCoreAsync(string packageId, string version, string runtimeIdentifier,
        LogicalPackage logicalPackage, WorkloadEntry? currentLogicalOwner, WorkloadStackRequirement? requiredStack, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ArgumentNullException.ThrowIfNull(logicalPackage);

        return MutateAsync<WorkloadInstallResult?>(async cleanup =>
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
            return await AttachOwnershipAsync(existing, WorkloadOwnershipKind.Logical, logicalPackage, logicalOwner, cleanup, cancellationToken);
        }, cancellationToken);
    }

    private async Task<WorkloadInstallResult?> TryAttachValidInstallAsync(InspectedWorkloadPackage package, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, PackageCleanup cleanup, CancellationToken cancellationToken)
    {
        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        WorkloadEntry? existing = FindEntry(installed, package.Identity.PackageId, package.Identity.Version);
        if (existing is null || !IsExistingInstallationValid(existing, package.Metadata))
        {
            return null;
        }

        WorkloadEntry? currentLogicalOwner = ResolveCurrentLogicalOwner(installed, ownership, logicalPackage);
        return await AttachOwnershipAsync(existing, ownership, logicalPackage, currentLogicalOwner, cleanup, cancellationToken);
    }

    private async Task<WorkloadInstallResult> AttachOwnershipAsync(WorkloadEntry existing, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, WorkloadEntry? currentLogicalOwner, PackageCleanup cleanup, CancellationToken cancellationToken)
    {
        if (LogicalOwnerMoves(currentLogicalOwner, existing.PackageId, existing.PackageVersion))
        {
            WorkloadEntry incoming = CopyForOwnership(existing, WorkloadOwnershipKind.Logical, logicalPackage);
            MarkBeforeCommit(cleanup, currentLogicalOwner);
            WorkloadOwnershipMoveResult moved;
            try
            {
                moved = await _store.MoveLogicalOwnershipAsync(currentLogicalOwner!.PackageId, currentLogicalOwner.PackageVersion, incoming, cancellationToken);
            }
            catch
            {
                DiscardPreparedMarkers(cleanup);
                throw;
            }

            cleanup.Keep(GetPackageRoot(existing));
            cleanup.Retire(GetPackageRoot(currentLogicalOwner));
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
    /// Runs a registry mutation under the registry lock, then retires install directories it left unreferenced.
    /// </summary>
    /// <remarks>
    /// Installed directories are never modified: a replacement is a new directory, and the registry write that points
    /// at it is the only commit point. A directory is retired only when this CLI owns it, the registry no longer
    /// references it, and no process leases it; it is renamed to trash under the lock and deleted after the lock is
    /// released. A leased directory stays in place and is retired by a later change once released.
    /// </remarks>
    private async Task<T> MutateAsync<T>(Func<PackageCleanup, Task<T>> mutation, CancellationToken cancellationToken)
    {
        PackageCleanup cleanup = new();
        T result = await _registryLock.RunAsync(async () =>
        {
            T value = await mutation(cleanup);
            await RetireUnreferencedAsync(cleanup);
            return value;
        }, cancellationToken);

        foreach (string packageDirectory in cleanup.PackageDirectories)
        {
            foreach (string trash in EnumerateDirectoriesOrEmpty(packageDirectory, WorkloadInstallDirectory.TrashPrefix + "*")
                .Where(trash => WorkloadInstallDirectory.IsTrashName(Path.GetFileName(trash))))
            {
                TryDeleteDirectory(trash);
            }
        }

        return result;
    }

    private async Task RetireUnreferencedAsync(PackageCleanup cleanup)
    {
        if (cleanup.PackageDirectories.Count == 0)
        {
            return;
        }

        IReadOnlyList<WorkloadEntry> installed;
        try
        {
            // The mutation has committed, so cancellation no longer applies to cleanup.
            installed = await _store.GetWorkloadsAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        HashSet<string> referenced = new(cleanup.KeptPaths, StringComparer.OrdinalIgnoreCase);
        referenced.UnionWith(installed.Where(entry => !string.IsNullOrEmpty(entry.PackageRoot)).Select(entry => Path.GetFullPath(entry.PackageRoot)));

        // An entry whose directory is missing may have lost installDirectory to an older CLI's registry write. Its unique
        // directories are kept so the payload survives until a reinstall repairs the entry.
        HashSet<string> unresolvedVersionPaths = new(
            referenced.Where(path => !Directory.Exists(path)), StringComparer.OrdinalIgnoreCase);

        HashSet<string> candidates = new(cleanup.RetiredPaths, StringComparer.OrdinalIgnoreCase);
        foreach (string packageDirectory in cleanup.PackageDirectories)
        {
            candidates.UnionWith(EnumerateDirectoriesOrEmpty(packageDirectory, "*")
                .Where(directory => IsOwnedLeftover(directory) && !unresolvedVersionPaths.Contains(GetVersionPath(directory)))
                .Select(Path.GetFullPath));
        }

        foreach (string directory in candidates.Where(candidate => !referenced.Contains(candidate)))
        {
            string packageDirectory = Path.GetDirectoryName(directory)!;
            string name = Path.GetFileName(directory);
            if (WorkloadInstallDirectory.IsStagingName(name))
            {
                TryMoveToTrash(packageDirectory, directory);
            }
            else if (_usageLeases.TryRetire(directory, Path.Combine(packageDirectory, WorkloadInstallDirectory.CreateTrashName())))
            {
                TryDeleteFile(GetRetireMarkerPath(directory));
            }
            else if (!WorkloadInstallDirectory.IsUniqueInstallDirectoryName(name))
            {
                // A unique directory keeps its lease file, which marks it as a leftover; a version directory needs its
                // ownership recorded so a later change can retire it once no process uses it.
                MarkForRetirement(directory);
            }
        }

        foreach (string packageDirectory in cleanup.PackageDirectories)
        {
            _usageLeases.DeleteStaleLeases(packageDirectory);
            DeleteStaleRetireMarkers(packageDirectory);
        }

        // New installs, and installs from an older CLI, get a lease file once a committed change to their package succeeds.
        foreach (string directory in referenced.Where(path => cleanup.PackageDirectories.Contains(Path.GetDirectoryName(path)!) && Directory.Exists(path)))
        {
            _usageLeases.EnableLeases(directory);
            TryDeleteFile(GetRetireMarkerPath(directory));
        }
    }

    // Staging must have the exact generated name. A unique install directory is owned when it has the lease file created
    // before it was placed, so a user directory with the same name shape is kept. A plain version directory could belong
    // to an older CLI's install in progress, so it is retired only when the registry recorded it or it has a marker.
    private static bool IsOwnedLeftover(string directory)
    {
        string name = Path.GetFileName(directory);
        if (WorkloadInstallDirectory.IsStagingName(name))
        {
            try
            {
                return DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) > _stagingRetention;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return (WorkloadInstallDirectory.IsUniqueInstallDirectoryName(name) && File.Exists(FileWorkloadUsageLeases.GetLeasePath(directory)))
            || File.Exists(GetRetireMarkerPath(directory));
    }

    // The plain version directory a unique install directory belongs to; other names map to themselves.
    private static string GetVersionPath(string directory)
    {
        string name = Path.GetFileName(directory);
        int separator = name.IndexOf('_', StringComparison.Ordinal);
        return Path.GetFullPath(separator < 0 ? directory : Path.Combine(Path.GetDirectoryName(directory)!, name[..separator]));
    }

    private static string GetRetireMarkerPath(string installDirectory)
        => Path.Combine(Path.GetDirectoryName(installDirectory)!, WorkloadInstallDirectory.RetireMarkerPrefix + Path.GetFileName(installDirectory));

    private static void DeleteUncommittedInstall(string installPath)
    {
        TryDeleteDirectory(installPath);
        TryDeleteFile(GetRetireMarkerPath(installPath));
    }

    private static void MarkForRetirement(string installDirectory)
    {
        try
        {
            using FileStream marker = new(GetRetireMarkerPath(installDirectory), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the marker the directory is left in place rather than risk deleting one the CLI can't prove it owns.
        }
    }

    // Records ownership of the version directories a change will stop referencing before the registry commit, so a crash
    // after the commit still leaves them reclaimable. Unique directories are proven by their lease files.
    private static void MarkBeforeCommit(PackageCleanup cleanup, params ReadOnlySpan<WorkloadEntry?> entries)
    {
        foreach (WorkloadEntry? entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.PackageRoot))
            {
                continue;
            }

            string path = Path.GetFullPath(entry.PackageRoot);
            if (WorkloadInstallDirectory.IsUniqueInstallDirectoryName(Path.GetFileName(path)) || !Directory.Exists(path))
            {
                continue;
            }

            // Cleanup removes the marker if the directory is still referenced after the commit.
            cleanup.Collect(Path.GetDirectoryName(path)!);
            try
            {
                using FileStream marker = new(GetRetireMarkerPath(path), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                cleanup.AddPreparedMarker(GetRetireMarkerPath(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Already marked, or the workload home is read-only; only a marker this change created is undone.
            }
        }
    }

    private static void DiscardPreparedMarkers(PackageCleanup cleanup)
    {
        foreach (string marker in cleanup.PreparedMarkers)
        {
            TryDeleteFile(marker);
        }
    }

    private static void DeleteStaleRetireMarkers(string packageDirectory)
    {
        IEnumerable<string> markers;
        try
        {
            markers = Directory.Exists(packageDirectory)
                ? [.. Directory.EnumerateFiles(packageDirectory, WorkloadInstallDirectory.RetireMarkerPrefix + "*")]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string marker in markers)
        {
            if (!Directory.Exists(Path.Combine(packageDirectory, Path.GetFileName(marker)[WorkloadInstallDirectory.RetireMarkerPrefix.Length..])))
            {
                TryDeleteFile(marker);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover marker is removed by a later change.
        }
    }

    /// <summary>
    /// Moves a validated staging directory to a new install directory. Call only while holding the registry lock.
    /// </summary>
    /// <remarks>
    /// Uses the version directory when it is missing, or when no registry entry references it, it carries the CLI's
    /// retirement marker, and no process leases it. Otherwise, such as for a forced reinstall of a loaded version or a
    /// directory the CLI can't prove it created, uses a unique directory name and leaves the existing directory alone.
    /// </remarks>
    private string PlaceStagedInstall(string stagingPath, string packageDirectory, string version, IReadOnlyList<WorkloadEntry> installed)
    {
        string versionPath = Path.Combine(packageDirectory, version);
        bool versionReferenced = installed.Any(entry => !string.IsNullOrEmpty(entry.PackageRoot)
            && string.Equals(Path.GetFullPath(entry.PackageRoot), Path.GetFullPath(versionPath), StringComparison.OrdinalIgnoreCase));
        bool versionReusable = !Directory.Exists(versionPath)
            || (File.Exists(GetRetireMarkerPath(versionPath))
                && _usageLeases.TryRetire(versionPath, Path.Combine(packageDirectory, WorkloadInstallDirectory.CreateTrashName())));
        string installPath = versionReferenced || !versionReusable
            ? CreateUnusedPath(packageDirectory, () => WorkloadInstallDirectory.CreateUniqueName(version))
            : versionPath;

        // A version directory needs ownership proof that survives a crash before the commit, so a later change can reclaim
        // it; cleanup removes the marker once the registry references the directory. A unique directory's lease file is
        // its proof, so it is created before the move; it also lets a reader that sees the new entry lease it.
        if (string.Equals(installPath, versionPath, StringComparison.Ordinal))
        {
            MarkForRetirement(versionPath);
        }

        _usageLeases.EnableLeases(installPath);
        try
        {
            MoveDirectory(stagingPath, installPath);
        }
        catch
        {
            // A move that fell back to copying may have left a partial, unregistered directory.
            DeleteUncommittedInstall(installPath);
            throw;
        }

        return installPath;
    }

    private async Task<string> ExtractToStagingAsync(InspectedWorkloadPackage package, string packageDirectory,
        IProgress<WorkloadInstallProgress>? progress, CancellationToken cancellationToken)
    {
        string packageId = package.Identity.PackageId;
        string stagingPath = CreateUnusedPath(packageDirectory, WorkloadInstallDirectory.CreateStagingName);
        try
        {
            progress?.Report(new WorkloadInstallProgress(
                WorkloadInstallPhase.Extracting,
                $"Extracting workload '{packageId}' {package.Identity.Version}"));
            Directory.CreateDirectory(stagingPath);
            using (PackageArchiveReader reader = OpenPackage(package.Path))
            {
                await ExtractPackageAsync(reader, stagingPath, cancellationToken);
            }

            WorkloadMetadata metadata = _metadataReader.Read(stagingPath);
            EnsureMetadataMatchesInspection(package.Metadata, metadata, packageId);
            EnsureHostExecutableBit(stagingPath, packageId, metadata.RuntimeIdentifier);
            return stagingPath;
        }
        catch
        {
            TryDeleteDirectory(stagingPath);
            throw;
        }
    }

    // Generated names are short, so check they aren't in use. Skipping names that still have a lease file also keeps a
    // unique name from ever being reused.
    private static string CreateUnusedPath(string packageDirectory, Func<string> createName)
    {
        while (true)
        {
            string path = Path.Combine(packageDirectory, createName());
            if (!Directory.Exists(path) && !File.Exists(FileWorkloadUsageLeases.GetLeasePath(path)))
            {
                return path;
            }
        }
    }

    private string GetPackageDirectory(string packageId, string version)
        => Path.GetDirectoryName(_paths.GetInstallDirectory(packageId, version))!;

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
        return metadata.Kind is WorkloadKind.Workload or WorkloadKind.Content
            && string.Equals(metadata.RuntimeIdentifier, runtimeIdentifier, StringComparison.Ordinal)
            ? existing
            : null;
    }

    private static WorkloadEntry CreateEntry(InspectedWorkloadPackage package, string source, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, string installPath)
    {
        string installDirectory = Path.GetFileName(installPath);
        return new()
        {
            PackageId = package.Identity.PackageId,
            PackageVersion = package.Identity.Version,
            PackageRoot = installPath,
            InstallDirectory = string.Equals(installDirectory, package.Identity.Version, StringComparison.Ordinal) ? null : installDirectory,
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
    }

    private static WorkloadEntry CopyForOwnership(WorkloadEntry entry, WorkloadOwnershipKind ownership, LogicalPackage? logicalPackage)
        => new()
        {
            PackageId = entry.PackageId,
            PackageVersion = entry.PackageVersion,
            PackageRoot = entry.PackageRoot,
            InstallDirectory = entry.InstallDirectory,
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
            InstallDirectory = incoming.InstallDirectory,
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
                && string.Equals(actual.RuntimeIdentifier, expectedMetadata.RuntimeIdentifier, StringComparison.Ordinal);
        }
        catch (InvalidWorkloadException)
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

    // Moving staging aside before deleting it keeps a partially deleted directory out of view.
    private static void TryMoveToTrash(string packageDirectory, string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Move(path, Path.Combine(packageDirectory, WorkloadInstallDirectory.CreateTrashName()));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A later change retries.
        }
    }

    // Cleanup is opportunistic and retried by later changes, so a listing failure must not fail a committed change.
    private static IReadOnlyList<string> EnumerateDirectoriesOrEmpty(string directory, string searchPattern)
    {
        try
        {
            return Directory.Exists(directory) ? [.. Directory.EnumerateDirectories(directory, searchPattern)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void MoveDirectory(string source, string destination)
    {
        try
        {
            Directory.Move(source, destination);
        }
        catch (IOException)
        {
            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
            }

            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, overwrite: true);
            }

            Directory.Delete(source, recursive: true);
        }
    }

    /// <summary>
    /// Package directories a mutation affected, install directories it stopped referencing, and install directories it
    /// must keep even if a stale registry read doesn't reference them yet.
    /// </summary>
    private sealed class PackageCleanup
    {
        private readonly HashSet<string> _packageDirectories = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly HashSet<string> _retiredPaths = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly HashSet<string> _keptPaths = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly List<string> _preparedMarkers = [];

        public IReadOnlyCollection<string> PackageDirectories => _packageDirectories;

        public IReadOnlyList<string> PreparedMarkers => _preparedMarkers;

        public void AddPreparedMarker(string markerPath) => _preparedMarkers.Add(markerPath);

        public IReadOnlyCollection<string> RetiredPaths => _retiredPaths;

        public IReadOnlyCollection<string> KeptPaths => _keptPaths;

        public void Collect(string packageDirectory) => _packageDirectories.Add(Path.GetFullPath(packageDirectory));

        public void Retire(string installPath)
        {
            string path = Path.GetFullPath(installPath);
            _retiredPaths.Add(path);
            Collect(Path.GetDirectoryName(path)!);
        }

        public void Keep(string installPath) => _keptPaths.Add(Path.GetFullPath(installPath));
    }
}
