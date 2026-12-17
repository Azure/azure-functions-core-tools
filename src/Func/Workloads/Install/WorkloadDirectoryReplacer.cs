// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Replaces a workload install directory by renaming the current one aside, and recovers a replacement that a crash
/// interrupted.
/// </summary>
/// <remarks>
/// Windows can't delete an assembly a process has loaded, but it can rename the directory that contains it. Before the
/// rename, a <c>.replacing-&lt;version&gt;</c> marker records the aside name, so recovery can restore the directory if
/// the process exits before the new one is in place. Aside directories are named <c>&lt;version&gt;.old_&lt;id&gt;</c>;
/// NuGet versions can't contain <c>_</c>, so the name never matches an install. Call every member except
/// <see cref="RecoverInterruptedAsync"/> while holding the registry lock.
/// </remarks>
internal class WorkloadDirectoryReplacer(IWorkloadPaths paths, IWorkloadRegistryLock registryLock)
{
    internal const string ReplacingMarkerPrefix = ".replacing-";
    internal const string AsideSeparator = ".old_";

    internal const string PurgeSeparator = ".purge_";
    private const string LivePurgeSeparator = ".purgl_";
    private const string PurgeMarkerPrefix = ".purging-";
    private const string LivePurgeMarkerPrefix = PurgeMarkerPrefix + "live-";

    // NuGet versions can't contain '_', so neither generated suffix ever matches an install directory.
    internal const string StagingSeparator = ".staging_";

    // Doesn't match the marker prefix, so a half-written marker is never read as one.
    private const string MarkerTempPrefix = ".marker-tmp_";

    private const string RollbackFlag = "rollback";
    private const int IdLength = 32;
    private static readonly TimeSpan _stagingRetention = TimeSpan.FromDays(1);
    private static readonly TimeSpan _moveRetryLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _moveRetryDelay = TimeSpan.FromMilliseconds(50);

    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IWorkloadRegistryLock _registryLock = registryLock ?? throw new ArgumentNullException(nameof(registryLock));

    /// <summary>
    /// Renames <paramref name="installPath"/> aside so a new payload can take its place.
    /// </summary>
    /// <returns>The aside directory, or <c>null</c> when <paramref name="installPath"/> doesn't exist.</returns>
    /// <exception cref="WorkloadBusyException">
    /// Another program has a file in the directory open in a way that blocks the rename, or an earlier replacement of
    /// the directory couldn't be finished.
    /// </exception>
    public string? MoveAside(string installPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
        string markerPath = GetMarkerPath(installPath);

        // Recovery runs first, so a remaining marker records a replacement it couldn't finish; overwriting it would lose
        // the only record of where the previous payload is.
        if (File.Exists(markerPath))
        {
            throw new WorkloadBusyException(
                $"An earlier replacement of the workload in '{installPath}' couldn't be finished because another program has " +
                "one of its files open. Close programs that use files in that folder, then try again.");
        }

        if (!Directory.Exists(installPath))
        {
            return null;
        }

        string asidePath = CreateAsidePath(installPath);
        WriteMarker(markerPath, Path.GetFileName(asidePath));
        try
        {
            Directory.Move(installPath, asidePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(markerPath);
            throw new WorkloadBusyException(
                $"The workload in '{installPath}' can't be replaced because another program has one of its files open. " +
                "Close programs that use files in that folder, then try again.", ex);
        }

        return asidePath;
    }

    /// <summary>
    /// Puts the directory moved aside by <see cref="MoveAside"/> back after the replacement failed before the registry
    /// changed.
    /// </summary>
    /// <returns>Directories to delete once the registry lock is released.</returns>
    public IReadOnlyList<string> Restore(string installPath, string asidePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(asidePath);

        List<string> leftovers = [];
        if (Directory.Exists(installPath))
        {
            // The new payload isn't registered; move it out of the way in one step rather than deleting it partway.
            if (Discard(installPath) is not { } discarded)
            {
                RecordRollback(installPath, asidePath);
                return leftovers;
            }

            leftovers.Add(discarded);
        }

        try
        {
            Directory.Move(asidePath, installPath);
            TryDeleteFile(GetMarkerPath(installPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The marker stays, so the next workload change or CLI start restores the directory.
        }

        return leftovers;
    }

    /// <summary>
    /// Ends a replacement after the registry references the new payload; the aside directory becomes a leftover.
    /// </summary>
    public void Complete(string installPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
        TryDeleteFile(GetMarkerPath(installPath));
    }

    /// <summary>
    /// Renames a directory the registry no longer references to an aside name, so it can be deleted after the registry
    /// lock is released without leaving a partly deleted install behind.
    /// </summary>
    /// <returns>The renamed directory, or <c>null</c> when it doesn't exist or can't be renamed.</returns>
    public string? Discard(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return null;
        }

        string asidePath = CreateAsidePath(directory);
        try
        {
            Directory.Move(directory, asidePath);
            return asidePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file is open without delete sharing; the unregistered directory stays until a later change replaces it.
            return null;
        }
    }

    /// <summary>
    /// Records and renames an installed payload for purge without letting the replacement sweep claim it.
    /// </summary>
    /// <returns>The retired path, or <c>null</c> if the live payload was absent.</returns>
    /// <exception cref="IOException">The path, marker or rename could not be accessed safely.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the payload or marker was denied.</exception>
    public string? RetireForPurge(string installPath)
    {
        string fullPath = NormalizePayloadPath(installPath);
        string version = Path.GetFileName(fullPath);
        if (!NuGetVersion.TryParse(version, out _))
        {
            throw new ArgumentException("The path must identify an installed version.", nameof(installPath));
        }

        bool payloadExists = PayloadExists(fullPath);
        if (GetAttributesIfPresent(GetMarkerPath(fullPath)) is not null)
        {
            throw new IOException($"An interrupted replacement must be resolved before purging '{fullPath}'.");
        }

        if (!payloadExists)
        {
            return null;
        }

        return RecordPurgeRetirement(fullPath, fullPath, LivePurgeSeparator);
    }

    internal string? GetLivePurgeRetirement(string installPath)
    {
        string fullPath = NormalizePayloadPath(installPath);
        string version = Path.GetFileName(fullPath);
        string markerPath = Path.Combine(Path.GetDirectoryName(fullPath)!, LivePurgeMarkerPrefix + version);
        if (GetAttributesIfPresent(markerPath) is not FileAttributes attributes)
        {
            return null;
        }

        EnsureRegularDirectory(_paths.WorkloadsRoot);
        EnsureRegularDirectory(Path.GetDirectoryName(fullPath)!);
        return ReadLivePurgeRetirement(markerPath, version, attributes);
    }

    internal bool HasLivePurgeRecord(string installPath)
        => File.Exists(Path.Combine(Path.GetDirectoryName(installPath)!, LivePurgeMarkerPrefix + Path.GetFileName(installPath)));

    internal void RestoreLivePurgeRetirement(string installPath, string retiredPath)
    {
        string fullPath = NormalizePayloadPath(installPath);
        if (!string.Equals(GetLivePurgeRetirement(fullPath), retiredPath, StringComparison.Ordinal))
        {
            throw new IOException($"The live purge record for '{fullPath}' changed before restoration.");
        }

        if (PayloadExists(retiredPath))
        {
            if (PayloadExists(fullPath))
            {
                throw new IOException($"Cannot restore '{retiredPath}' because '{fullPath}' already exists.");
            }

            MoveDirectory(retiredPath, fullPath);
        }
        else if (!PayloadExists(fullPath))
        {
            throw new IOException($"Neither the original nor the retired payload for '{fullPath}' exists.");
        }

        File.Delete(GetPurgeMarkerPath(retiredPath));
    }

    internal void MarkLivePurgeCommitted(string retiredPath)
        => File.Move(GetPurgeMarkerPath(retiredPath), GetCommittedPurgeMarkerPath(retiredPath));

    /// <summary>
    /// Resolves an interrupted replacement, returning the recorded retirement of any obsolete payload.
    /// </summary>
    /// <exception cref="IOException">The replacement marker or its payload could not be recovered safely.</exception>
    public string? RecoverPurgeTarget(string installPath)
    {
        string fullPath = NormalizePayloadPath(installPath);
        bool liveExists = PayloadExists(fullPath);
        string markerPath = GetMarkerPath(fullPath);
        if (GetAttributesIfPresent(markerPath) is not FileAttributes attributes)
        {
            return null;
        }

        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
            || !TryReadMarker(markerPath, out string? asideName, out bool rollback)
            || asideName is null || !IsAsideNameFor(Path.GetFileName(fullPath), asideName))
        {
            throw new IOException($"The replacement marker '{markerPath}' could not be read safely.");
        }

        string asidePath = Path.Combine(Path.GetDirectoryName(fullPath)!, asideName);
        string? retired = null;
        if (PayloadExists(asidePath))
        {
            if (liveExists && !rollback)
            {
                retired = RecordPurgeRetirement(asidePath, fullPath);
            }
            else
            {
                if (liveExists)
                {
                    retired = RecordPurgeRetirement(fullPath, fullPath);
                }

                MoveDirectory(asidePath, fullPath);
            }
        }

        File.Delete(markerPath);
        return retired;
    }

    /// <summary>
    /// Returns recorded purge destinations, including markers whose rename or final marker deletion was interrupted.
    /// </summary>
    /// <param name="reportFailure">Reports a failed package inventory, or throws if no callback is supplied.</param>
    /// <exception cref="IOException">The root inventory failed, or a package failed without a callback.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the inventory was denied.</exception>
    public IReadOnlyList<(string InstallPath, string RetiredPath)> GetPendingPurges(Action<string, Exception>? reportFailure = null)
    {
        if (GetAttributesIfPresent(_paths.WorkloadsRoot) is null)
        {
            return [];
        }

        EnsureRegularDirectory(_paths.WorkloadsRoot);
        List<(string InstallPath, string RetiredPath)> pending = [];
        foreach (string packageDirectory in Directory.EnumerateDirectories(_paths.WorkloadsRoot))
        {
            try
            {
                if ((File.GetAttributes(packageDirectory) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                List<(string InstallPath, string RetiredPath)> packagePending = [];
                foreach (string markerPath in Directory.EnumerateFileSystemEntries(packageDirectory, PurgeMarkerPrefix + "*"))
                {
                    string markerName = Path.GetFileName(markerPath);
                    if (markerName.StartsWith(LivePurgeMarkerPrefix, StringComparison.Ordinal))
                    {
                        string liveVersion = markerName[LivePurgeMarkerPrefix.Length..];
                        string liveRetirement = ReadLivePurgeRetirement(markerPath, liveVersion, File.GetAttributes(markerPath));
                        packagePending.Add((Path.Combine(packageDirectory, liveVersion), liveRetirement));
                        continue;
                    }

                    string retiredName = markerName[PurgeMarkerPrefix.Length..];
                    ValidatePurgeMarker(markerPath, retiredName);
                    string separator = IsGeneratedName(retiredName, LivePurgeSeparator) ? LivePurgeSeparator : PurgeSeparator;
                    string version = retiredName[..retiredName.LastIndexOf(separator, StringComparison.Ordinal)];
                    packagePending.Add((Path.Combine(packageDirectory, version), Path.Combine(packageDirectory, retiredName)));
                }

                pending.AddRange(packagePending);
            }
            catch (IOException ex) when (reportFailure is not null)
            {
                reportFailure(packageDirectory, ex);
            }
            catch (UnauthorizedAccessException ex) when (reportFailure is not null)
            {
                reportFailure(packageDirectory, ex);
            }
        }

        return pending;
    }

    /// <summary>
    /// Returns generated aside and stale staging directories that no replacement marker still needs.
    /// </summary>
    /// <remarks>
    /// Startup recovery can drop a replacement marker while leaving its obsolete aside behind, so purge reads leftovers from
    /// disk rather than relying on markers.
    /// </remarks>
    /// <param name="reportFailure">Reports a package whose directories could not be inspected.</param>
    /// <exception cref="IOException">The workloads root could not be inspected.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the workloads root was denied.</exception>
    public IReadOnlyList<string> GetPurgeLeftovers(Action<string, Exception> reportFailure)
    {
        ArgumentNullException.ThrowIfNull(reportFailure);
        if (GetAttributesIfPresent(_paths.WorkloadsRoot) is null)
        {
            return [];
        }

        EnsureRegularDirectory(_paths.WorkloadsRoot);
        List<string> leftovers = [];
        foreach (string packageDirectory in Directory.EnumerateDirectories(_paths.WorkloadsRoot))
        {
            try
            {
                if ((File.GetAttributes(packageDirectory) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                string[] directories = [.. Directory.EnumerateDirectories(packageDirectory)];
                HashSet<string> referenced = [with(StringComparer.OrdinalIgnoreCase)];
                foreach (string markerPath in Directory.EnumerateFiles(packageDirectory, ReplacingMarkerPrefix + "*"))
                {
                    string version = Path.GetFileName(markerPath)[ReplacingMarkerPrefix.Length..];
                    if (!TryReadMarker(markerPath, out string? asideName, out _))
                    {
                        // An unreadable marker may name any aside of its version, which may be the only registered copy.
                        referenced.UnionWith(directories
                            .Where(directory => Path.GetFileName(directory).StartsWith(version + AsideSeparator, StringComparison.Ordinal))
                            .Select(Path.GetFullPath));
                    }
                    else if (asideName is not null)
                    {
                        referenced.Add(Path.GetFullPath(Path.Combine(packageDirectory, asideName)));
                    }
                }

                leftovers.AddRange(directories.Where(directory => !referenced.Contains(Path.GetFullPath(directory)) && IsLeftover(directory)));
            }
            catch (IOException ex)
            {
                reportFailure(packageDirectory, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                reportFailure(packageDirectory, ex);
            }
        }

        return leftovers;
    }

    /// <summary>
    /// Deletes a directory returned by <see cref="GetPurgeLeftovers"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a generated aside or staging directory in a package directory.</exception>
    /// <exception cref="IOException">The directory is not a regular directory, or deletion failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Deletion was denied.</exception>
    public void DeleteLeftover(string path)
    {
        string fullPath = NormalizePayloadPath(path);
        string name = Path.GetFileName(fullPath);
        if (!IsAsideName(name) && !IsStagingName(name))
        {
            throw new ArgumentException("The path must be a generated aside or staging directory.", nameof(path));
        }

        DeletePayloadIfPresent(fullPath);
    }

    /// <summary>
    /// Deletes a recorded retirement after the caller reconciles its registry entry, then removes the retry marker.
    /// </summary>
    /// <exception cref="IOException">The marker is missing or invalid, or filesystem cleanup failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the payload or marker was denied.</exception>
    public void CompletePurge(string retiredPath)
    {
        string fullPath = NormalizePayloadPath(retiredPath);
        EnsureRegularDirectory(_paths.WorkloadsRoot);
        EnsureRegularDirectory(Path.GetDirectoryName(fullPath)!);
        string markerPath = GetPurgeMarkerPath(fullPath);
        string retiredName = Path.GetFileName(fullPath);
        if (IsGeneratedName(retiredName, LivePurgeSeparator))
        {
            string committedMarker = GetCommittedPurgeMarkerPath(fullPath);
            string version = retiredName[..retiredName.LastIndexOf(LivePurgeSeparator, StringComparison.Ordinal)];
            if (GetAttributesIfPresent(committedMarker) is not null)
            {
                markerPath = committedMarker;
                ValidatePurgeMarker(markerPath, retiredName);
            }
            else if (!string.Equals(GetLivePurgeRetirement(Path.Combine(Path.GetDirectoryName(fullPath)!, version)), fullPath, StringComparison.Ordinal))
            {
                throw new IOException($"The purge marker '{markerPath}' does not name '{fullPath}'.");
            }
        }
        else
        {
            ValidatePurgeMarker(markerPath, retiredName);
        }

        DeletePayloadIfPresent(fullPath);
        File.Delete(markerPath);
    }

    /// <summary>
    /// Restores replacements a crash interrupted in every package directory.
    /// </summary>
    /// <returns>Aside and stale staging directories to delete once the registry lock is released.</returns>
    /// <remarks>
    /// Covers every package, not only the one a change affects, so a directory left behind by an uninstall whose assembly
    /// was loaded is deleted by any later workload change.
    /// </remarks>
    public IReadOnlyList<string> RecoverAll()
        => [.. EnumerateOrEmpty(() => Directory.Exists(_paths.WorkloadsRoot) ? Directory.EnumerateDirectories(_paths.WorkloadsRoot) : [])
            .SelectMany(Recover)];

    /// <summary>
    /// Restores replacements a crash interrupted in <paramref name="packageDirectory"/>.
    /// </summary>
    /// <returns>Aside and stale staging directories to delete once the registry lock is released.</returns>
    public IReadOnlyList<string> Recover(string packageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        if (!Directory.Exists(packageDirectory))
        {
            return [];
        }

        string[] directories = [.. EnumerateOrEmpty(() => Directory.EnumerateDirectories(packageDirectory))];

        // Markers are only written under the lock, so a temporary file found here was left by a process that exited.
        foreach (string tempMarker in EnumerateOrEmpty(() => Directory.EnumerateFiles(packageDirectory, MarkerTempPrefix + "*")))
        {
            TryDeleteFile(tempMarker);
        }

        HashSet<string> pending = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string markerPath in EnumerateOrEmpty(() => Directory.EnumerateFiles(packageDirectory, ReplacingMarkerPrefix + "*")))
        {
            string version = Path.GetFileName(markerPath)[ReplacingMarkerPrefix.Length..];
            string installPath = Path.Combine(packageDirectory, version);
            if (!TryReadMarker(markerPath, out string? asideName, out bool rollback))
            {
                // Without the marker, an aside directory may be the only copy of the registered install; keep them all.
                pending.UnionWith(directories
                    .Where(directory => Path.GetFileName(directory).StartsWith(version + AsideSeparator, StringComparison.Ordinal))
                    .Select(Path.GetFullPath));
                continue;
            }

            if (asideName is not null && IsAsideNameFor(version, asideName))
            {
                string asidePath = Path.Combine(packageDirectory, asideName);
                if (!RestoreAside(installPath, asidePath, rollback))
                {
                    // Keep the marker and the aside directory for the next attempt.
                    pending.Add(Path.GetFullPath(asidePath));
                    continue;
                }
            }

            // A marker without a generated aside name was written before the rename, so nothing was moved aside.
            TryDeleteFile(markerPath);
        }

        return [.. EnumerateOrEmpty(() => Directory.EnumerateDirectories(packageDirectory))
            .Where(directory => !pending.Contains(Path.GetFullPath(directory)) && IsLeftover(directory))];
    }

    /// <summary>
    /// Restores replacements a crash interrupted in any package. If another process holds the registry lock, waits as long
    /// as the lock allows and otherwise leaves recovery to that process or a later run.
    /// </summary>
    /// <remarks>
    /// Runs at CLI startup so a workload whose directory was moved aside loads again. Takes the lock only when a marker
    /// exists, so a normal start neither waits nor writes. Waiting also lets a replacement in progress finish first.
    /// </remarks>
    public async Task RecoverInterruptedAsync(CancellationToken cancellationToken = default)
    {
        string[] packageDirectories = [.. EnumerateOrEmpty(() => Directory.Exists(_paths.WorkloadsRoot)
                ? Directory.EnumerateFiles(_paths.WorkloadsRoot, ReplacingMarkerPrefix + "*",
                    new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true, AttributesToSkip = 0 })
                : [])
            .Select(marker => Path.GetDirectoryName(marker)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (packageDirectories.Length == 0)
        {
            return;
        }

        try
        {
            await _registryLock.RunAsync(() =>
            {
                foreach (string packageDirectory in packageDirectories)
                {
                    Recover(packageDirectory);
                }

                return Task.FromResult(true);
            }, cancellationToken);
        }
        catch (WorkloadBusyException)
        {
            // Another process held the lock past the wait; it or a later run finishes the recovery.
        }
    }

    /// <summary>
    /// Returns whether a replacement of <paramref name="installPath"/> is in progress or was interrupted.
    /// </summary>
    public bool HasPendingReplacement(string installPath) => File.Exists(GetMarkerPath(installPath));

    internal static bool IsAsideName(string name) => IsGeneratedName(name, AsideSeparator);

    private string RecordPurgeRetirement(string sourcePath, string installPath, string separator = PurgeSeparator)
    {
        string retiredPath = installPath + separator + Guid.NewGuid().ToString("N");
        if (GetAttributesIfPresent(retiredPath) is not null)
        {
            throw new IOException($"The purge destination '{retiredPath}' already exists.");
        }

        WriteMarker(GetPurgeMarkerPath(retiredPath), Path.GetFileName(retiredPath), overwrite: false);
        MoveDirectory(sourcePath, retiredPath);
        return retiredPath;
    }

    private string NormalizePayloadPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_paths.WorkloadsRoot));
        string? packageDirectory = Path.GetDirectoryName(fullPath);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (packageDirectory is null || !string.Equals(Path.GetDirectoryName(packageDirectory), root, comparison))
        {
            throw new ArgumentException("The path must be inside a workload package directory.", nameof(path));
        }

        return fullPath;
    }

    private bool PayloadExists(string path)
    {
        try
        {
            EnsureRegularDirectory(_paths.WorkloadsRoot);
            EnsureRegularDirectory(Path.GetDirectoryName(path)!);
            EnsureRegularDirectory(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private void DeletePayloadIfPresent(string path)
    {
        if (PayloadExists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static FileAttributes? GetAttributesIfPresent(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static void ValidatePurgeMarker(string markerPath, string retiredName)
    {
        if (!(IsGeneratedName(retiredName, PurgeSeparator) || IsGeneratedName(retiredName, LivePurgeSeparator))
            || (File.GetAttributes(markerPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
            || !string.Equals(File.ReadAllText(markerPath), retiredName, StringComparison.Ordinal))
        {
            throw new IOException($"The purge marker '{markerPath}' is invalid.");
        }

    }

    private static string ReadLivePurgeRetirement(string markerPath, string version, FileAttributes attributes)
    {
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
        {
            string name = File.ReadAllText(markerPath);
            if (name.StartsWith(version + LivePurgeSeparator, StringComparison.Ordinal) && IsGeneratedName(name, LivePurgeSeparator))
            {
                return Path.Combine(Path.GetDirectoryName(markerPath)!, name);
            }
        }

        throw new IOException($"The live purge marker '{markerPath}' is invalid.");
    }

    private static void EnsureRegularDirectory(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
        {
            throw new IOException($"'{path}' is not a regular directory.");
        }
    }

    internal static bool IsStagingName(string name) => IsGeneratedName(name, StagingSeparator);

    private static bool IsAsideNameFor(string version, string name)
        => name.StartsWith(version + AsideSeparator, StringComparison.Ordinal) && IsAsideName(name);

    private static bool IsGeneratedName(string name, string separator)
    {
        int index = name.LastIndexOf(separator, StringComparison.Ordinal);
        if (index <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> id = name.AsSpan(index + separator.Length);
        return id.Length == IdLength && !id.ContainsAnyExcept("0123456789abcdef") && NuGetVersion.TryParse(name[..index], out _);
    }

    private static bool IsLeftover(string directory)
    {
        string name = Path.GetFileName(directory);
        if (IsAsideName(name))
        {
            return true;
        }

        if (!IsStagingName(name))
        {
            return false;
        }

        // Another process may still be extracting into a recent staging directory.
        try
        {
            return DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) > _stagingRetention;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string CreateAsidePath(string directory)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(directory))!, Path.GetFileName(directory) + AsideSeparator + Guid.NewGuid().ToString("N"));

    private static string GetMarkerPath(string installPath)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(installPath))!, ReplacingMarkerPrefix + Path.GetFileName(installPath));

    private static string GetPurgeMarkerPath(string retiredPath)
    {
        string name = Path.GetFileName(retiredPath);
        int liveSeparator = name.LastIndexOf(LivePurgeSeparator, StringComparison.Ordinal);
        string markerName = liveSeparator >= 0 ? LivePurgeMarkerPrefix + name[..liveSeparator] : PurgeMarkerPrefix + name;
        return Path.Combine(Path.GetDirectoryName(retiredPath)!, markerName);
    }

    private static string GetCommittedPurgeMarkerPath(string retiredPath)
        => Path.Combine(Path.GetDirectoryName(retiredPath)!, PurgeMarkerPrefix + Path.GetFileName(retiredPath));

    // Moves the aside directory back into place. A rollback first moves away the unregistered payload that took its place.
    private static bool RestoreAside(string installPath, string asidePath, bool rollback)
    {
        if (!Directory.Exists(asidePath))
        {
            return true;
        }

        if (Directory.Exists(installPath))
        {
            // Without a rollback flag the process exited after the new payload was in place, so keep it.
            if (!rollback)
            {
                return true;
            }

            try
            {
                Directory.Move(installPath, CreateAsidePath(installPath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        try
        {
            Directory.Move(asidePath, installPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Records that the replacement of <paramref name="installPath"/> must be undone, so recovery doesn't mistake the
    /// unregistered payload in its place for a completed replacement.
    /// </summary>
    internal void RecordRollback(string installPath, string asidePath)
        => TryWriteMarker(GetMarkerPath(installPath), Path.GetFileName(asidePath), rollback: true);

    /// <summary>
    /// Moves a staging directory into <paramref name="installPath"/> in one rename.
    /// </summary>
    /// <remarks>
    /// Recovery treats a present install directory as the complete new payload, so the move must never leave a partial
    /// one; there's no file-by-file fallback. Staging is a sibling, so the rename stays on one volume. On Windows, a file
    /// briefly held open by a scanner blocks the rename, so it's retried for a short time.
    /// </remarks>
    /// <exception cref="IOException">The rename failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The rename was denied.</exception>
    public async Task MoveIntoPlaceAsync(string stagingPath, string installPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);

        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                MoveDirectory(stagingPath, installPath);
                return;
            }
            catch (Exception ex) when (OperatingSystem.IsWindows()
                && (ex is UnauthorizedAccessException || (ex is IOException io && FileContention.IsHeldByAnotherHandle(io)))
                && Stopwatch.GetElapsedTime(start) < _moveRetryLimit)
            {
                await Task.Delay(_moveRetryDelay, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Renames a directory. Tests override this to make the rename fail.
    /// </summary>
    internal virtual void MoveDirectory(string source, string destination) => Directory.Move(source, destination);

    private void WriteMarker(string markerPath, string asideName, bool rollback = false, bool overwrite = true)
    {
        // Write a complete marker beside it, then replace in one step, so a failed write never truncates an existing marker.
        string tempPath = Path.Combine(Path.GetDirectoryName(markerPath)!, MarkerTempPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                WriteMarkerContent(stream, rollback ? asideName + "\n" + RollbackFlag : asideName);

                // The marker must be durable before the rename it describes.
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, markerPath, overwrite);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    /// <summary>
    /// Writes marker content. Tests override this to fail partway through a write.
    /// </summary>
    internal virtual void WriteMarkerContent(Stream stream, string content)
    {
        using StreamWriter writer = new(stream, leaveOpen: true);
        writer.Write(content);
    }

    private void TryWriteMarker(string markerPath, string asideName, bool rollback)
    {
        try
        {
            WriteMarker(markerPath, asideName, rollback);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The previous marker stays; recovery then keeps the unregistered payload, which is the same package version.
        }
    }

    // Returns false when the marker exists but can't be read, so the caller can't tell whether a directory was moved aside.
    private static bool TryReadMarker(string markerPath, out string? asideName, out bool rollback)
    {
        asideName = null;
        rollback = false;
        string[] lines;
        try
        {
            lines = File.ReadAllLines(markerPath);
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        asideName = lines.Length > 0 ? lines[0].Trim() : null;
        rollback = lines.Skip(1).Any(line => string.Equals(line.Trim(), RollbackFlag, StringComparison.Ordinal));
        return true;
    }

    private static IEnumerable<string> EnumerateOrEmpty(Func<IEnumerable<string>> enumerate)
    {
        try
        {
            return [.. enumerate()];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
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
            // A leftover marker is resolved by the next recovery.
        }
    }
}
