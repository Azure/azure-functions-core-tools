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
    IWorkloadPackageLock packageLock) : IWorkloadDeploymentService
{
    // Version directories and their staging siblings start with a digit, so these prefixes can't match them.
    private const string ReplacedDirectoryPrefix = ".replaced-";

    // Holds the previous install, as ".replacing-<guid>-<directory name>", until its replacement is in place.
    // Replacement and recovery run under the package lock, so a copy found while holding the lock was left by a
    // process that stopped before the registry changed and is restored.
    private const string ReplacingDirectoryPrefix = ".replacing-";

    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IWorkloadStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IWorkloadMetadataReader _metadataReader =
        metadataReader ?? throw new ArgumentNullException(nameof(metadataReader));
    private readonly IWorkloadPackageLock _packageLock = packageLock ?? throw new ArgumentNullException(nameof(packageLock));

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
        string installPath = _paths.GetInstallDirectory(packageId, version);
        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        WorkloadEntry? existing = installed.FirstOrDefault(entry =>
            string.Equals(entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.PackageVersion, version, StringComparison.Ordinal));
        WorkloadEntry? currentLogicalOwner = ResolveCurrentLogicalOwner(installed, ownership, logicalPackage);
        bool logicalOwnerMoves = LogicalOwnerMoves(currentLogicalOwner, packageId, version);

        if (!force && existing is not null && IsExistingInstallationValid(existing, package.Metadata))
        {
            return await AttachOwnershipAsync(existing, ownership, logicalPackage, currentLogicalOwner, cancellationToken);
        }

        string stagingPath = installPath + ".staging-" + Guid.NewGuid().ToString("N");
        bool movedToFinal = false;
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
            WorkloadEntry entry = existing is null
                ? incoming
                : MergeForReinstall(existing, incoming, ownership);

            await ReplaceInstallDirectoryAsync(stagingPath, installPath, cancellationToken);
            movedToFinal = true;
            progress?.Report(new WorkloadInstallProgress(
                WorkloadInstallPhase.Registering,
                $"Registering workload '{packageId}' {version}"));

            if (logicalOwnerMoves)
            {
                WorkloadOwnershipMoveResult moved =
                    await _store.MoveLogicalOwnershipAsync(currentLogicalOwner!.PackageId, currentLogicalOwner.PackageVersion, entry, cancellationToken);
                if (moved.PreviousEntryRemoved)
                {
                    DiscardDirectory(GetPackageRoot(currentLogicalOwner));
                }

                return new WorkloadInstallResult(moved.Entry, false);
            }

            await _store.SaveWorkloadAsync(entry, cancellationToken);
            return new WorkloadInstallResult(entry, false);
        }
        catch
        {
            TryDeleteDirectory(stagingPath);
            if (movedToFinal && existing is null)
            {
                TryDeleteDirectory(installPath);
            }

            throw;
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
        string stagingPath = finalPath + ".staging-" + Guid.NewGuid().ToString("N");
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

            await ReplaceInstallDirectoryAsync(stagingPath, finalPath, cancellationToken);
            WorkloadOwnershipMoveResult moved = ownership == WorkloadOwnershipKind.Logical
                ? await _store.MoveLogicalOwnershipAsync(currentEntry.PackageId, currentEntry.PackageVersion, incoming, cancellationToken)
                : await _store.MoveExplicitOwnershipAsync(currentEntry.PackageId, currentEntry.PackageVersion, incoming, cancellationToken);

            if (moved.PreviousEntryRemoved)
            {
                string oldPath = GetPackageRoot(currentEntry);
                if (!string.Equals(oldPath, finalPath, StringComparison.Ordinal))
                {
                    DiscardDirectory(oldPath);
                }
            }

            return moved.Entry;
        }
        catch
        {
            TryDeleteDirectory(stagingPath);
            throw;
        }
    }

    public async Task<bool> UninstallAsync(string packageId, string version,
        WorkloadOwnershipKind ownership, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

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
            string? packageDirectory = Path.GetDirectoryName(packageRoot);
            if (packageDirectory is null)
            {
                DiscardDirectory(packageRoot);
                return true;
            }

            using (await _packageLock.AcquireAsync(packageDirectory, cancellationToken))
            {
                RestoreInterruptedReplacements(packageDirectory);
                DiscardDirectory(packageRoot);
                TryDeleteReplacedDirectories(packageDirectory);
            }
        }

        return true;
    }

    private async Task<WorkloadInstallResult?> TryReuseImplementationCoreAsync(string packageId, string version, string runtimeIdentifier,
        LogicalPackage logicalPackage, WorkloadEntry? currentLogicalOwner, WorkloadStackRequirement? requiredStack, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ArgumentNullException.ThrowIfNull(logicalPackage);

        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        WorkloadEntry? existing = FindReusableImplementation(installed, packageId, version, runtimeIdentifier, requiredStack);
        if (existing is null)
        {
            return null;
        }

        currentLogicalOwner ??= ResolveCurrentLogicalOwner(installed, WorkloadOwnershipKind.Logical, logicalPackage);
        return await AttachOwnershipAsync(existing, WorkloadOwnershipKind.Logical, logicalPackage, currentLogicalOwner, cancellationToken);
    }

    private async Task<WorkloadInstallResult> AttachOwnershipAsync(WorkloadEntry existing, WorkloadOwnershipKind ownership,
        LogicalPackage? logicalPackage, WorkloadEntry? currentLogicalOwner, CancellationToken cancellationToken)
    {
        if (LogicalOwnerMoves(currentLogicalOwner, existing.PackageId, existing.PackageVersion))
        {
            WorkloadEntry incoming = CopyForOwnership(existing, WorkloadOwnershipKind.Logical, logicalPackage);
            WorkloadOwnershipMoveResult moved =
                await _store.MoveLogicalOwnershipAsync(currentLogicalOwner!.PackageId, currentLogicalOwner.PackageVersion, incoming, cancellationToken);
            if (moved.PreviousEntryRemoved)
            {
                DiscardDirectory(GetPackageRoot(currentLogicalOwner));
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
                $"Failed to read .nupkg at '{nupkgPath}': {ex.Message}",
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

    /// <summary>
    /// Moves <paramref name="stagingPath"/> to <paramref name="installPath"/>, restoring any previous install if the move fails.
    /// </summary>
    /// <remarks>
    /// The previous install is renamed aside rather than deleted because this process may have loaded its
    /// assemblies, and Windows refuses to delete a loaded assembly while still allowing its directory to be renamed.
    /// The package lock keeps other CLI processes from sweeping or replacing the package until the previous install
    /// has been discarded. A discarded copy that can't be deleted yet is removed by a later install, update, or uninstall.
    /// </remarks>
    private async Task ReplaceInstallDirectoryAsync(string stagingPath, string installPath, CancellationToken cancellationToken)
    {
        string packageDirectory = Path.GetDirectoryName(installPath)!;
        using (await _packageLock.AcquireAsync(packageDirectory, cancellationToken))
        {
            RestoreInterruptedReplacements(packageDirectory);
            TryDeleteReplacedDirectories(packageDirectory);
            if (!Directory.Exists(installPath))
            {
                MoveDirectory(stagingPath, installPath);
                return;
            }

            string previousPath = Path.Combine(
                packageDirectory, ReplacingDirectoryPrefix + Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(installPath));
            Directory.Move(installPath, previousPath);
            string supersededPath = Path.Combine(packageDirectory, ReplacedDirectoryPrefix + Guid.NewGuid().ToString("N"));
            try
            {
                MoveDirectory(stagingPath, installPath);

                // Recovery restores any ".replacing-" copy, so the copy must stay complete until this rename retires it.
                Directory.Move(previousPath, supersededPath);
            }
            catch (Exception replaceFailure)
            {
                RestoreReplacedDirectory(previousPath, installPath, replaceFailure);
                throw;
            }

            TryDeleteDirectory(supersededPath);
        }
    }

    private static void RestoreReplacedDirectory(string replacedPath, string installPath, Exception moveFailure)
    {
        try
        {
            if (Directory.Exists(installPath))
            {
                Directory.Delete(installPath, recursive: true);
            }

            Directory.Move(replacedPath, installPath);
        }
        catch (Exception restoreFailure) when (restoreFailure is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Failed to replace the install directory '{installPath}', and the previous install could not be restored from '{replacedPath}'.",
                new AggregateException(moveFailure, restoreFailure));
        }
    }

    /// <summary>
    /// Moves previous installs left by an interrupted replacement back to their install directories. Call only while
    /// holding the package lock.
    /// </summary>
    /// <remarks>
    /// The previous install is discarded before the registry is updated, so a remaining copy means the registry still
    /// describes it. Anything the interrupted process already moved to the install directory is discarded first.
    /// Failures leave the copy for a later operation to restore.
    /// </remarks>
    private static void RestoreInterruptedReplacements(string packageDirectory)
    {
        foreach (string previousPath in EnumerateDirectoriesOrEmpty(packageDirectory, ReplacingDirectoryPrefix + "*"))
        {
            string? installDirectoryName = GetReplacementTarget(Path.GetFileName(previousPath));
            if (installDirectoryName is null)
            {
                continue;
            }

            string installPath = Path.Combine(packageDirectory, installDirectoryName);
            try
            {
                if (Directory.Exists(installPath))
                {
                    string supersededPath = Path.Combine(packageDirectory, ReplacedDirectoryPrefix + Guid.NewGuid().ToString("N"));
                    Directory.Move(installPath, supersededPath);
                    TryDeleteDirectory(supersededPath);
                }

                Directory.Move(previousPath, installPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keeping the copy is safe: the next operation on this package retries the restore.
            }
        }
    }

    private static string? GetReplacementTarget(string replacingDirectoryName)
    {
        const int GuidLength = 32;
        int targetStart = ReplacingDirectoryPrefix.Length + GuidLength + 1;
        if (replacingDirectoryName.Length <= targetStart
            || replacingDirectoryName[targetStart - 1] != '-'
            || replacingDirectoryName.AsSpan(ReplacingDirectoryPrefix.Length, GuidLength).ContainsAnyExcept("0123456789abcdef"))
        {
            return null;
        }

        string target = replacingDirectoryName[targetStart..];
        return target is "." or ".." || target.IndexOfAny(['/', '\\']) >= 0 ? null : target;
    }

    /// <summary>
    /// Removes a superseded payload directory, renaming it aside first when possible.
    /// </summary>
    /// <remarks>
    /// Deleting in place leaves a partial directory under its version name when this process has loaded one of
    /// its assemblies on Windows. A renamed copy that can't be deleted yet is removed by a later sweep instead.
    /// </remarks>
    private static void DiscardDirectory(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (parent is null || !Directory.Exists(path))
        {
            TryDeleteDirectory(path);
            return;
        }

        string discardedPath = Path.Combine(parent, ReplacedDirectoryPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.Move(path, discardedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The rename can fail, for example when another process holds a file without delete sharing;
            // fall back to the previous best-effort delete in place.
            TryDeleteDirectory(path);
            return;
        }

        TryDeleteDirectory(discardedPath);
    }

    private static void TryDeleteReplacedDirectories(string packageDirectory)
    {
        foreach (string replaced in EnumerateDirectoriesOrEmpty(packageDirectory, ReplacedDirectoryPrefix + "*"))
        {
            TryDeleteDirectory(replaced);
        }
    }

    // Leftovers are only reclaimed opportunistically and a later operation retries, so a listing failure must not
    // fail the caller, for example an uninstall that already removed ownership.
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
}
