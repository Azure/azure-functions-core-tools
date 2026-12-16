// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Workloads.Compatibility;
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

        // A startup check during the replacement may have read the payload that was just moved away.
        InvalidateStartupCheck();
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
    public IReadOnlyList<string> Recover(string packageDirectory) => Recover(packageDirectory, out _);

    private IReadOnlyList<string> Recover(string packageDirectory, out bool payloadChanged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        payloadChanged = false;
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
                bool restored = RestoreAside(installPath, asidePath, rollback, out bool moved);
                payloadChanged |= moved;
                if (!restored)
                {
                    // Keep the marker and the aside directory for the next attempt.
                    pending.Add(Path.GetFullPath(asidePath));
                    continue;
                }
            }

            // A marker without a generated aside name was written before the rename, so nothing was moved aside.
            TryDeleteFile(markerPath);
        }

        if (payloadChanged)
        {
            // workloads.json didn't change, so only this tells the next command that a check of the old payload no longer holds.
            InvalidateStartupCheck();
        }

        return [.. EnumerateOrEmpty(() => Directory.EnumerateDirectories(packageDirectory))
            .Where(directory => !pending.Contains(Path.GetFullPath(directory)) && IsLeftover(directory))];
    }

    /// <summary>
    /// Restores replacements a crash interrupted in any package. If another process holds the registry lock, waits as long
    /// as the lock allows and otherwise leaves recovery to that process or a later run.
    /// </summary>
    /// <returns>Whether recovery moved a payload, and whether a replacement is still pending afterwards.</returns>
    /// <remarks>
    /// Runs at CLI startup so a workload whose directory was moved aside loads again. Takes the lock only when a marker
    /// exists, so a normal start neither waits nor writes. Waiting also lets a replacement in progress finish first.
    /// </remarks>
    public async Task<WorkloadRecoveryResult> RecoverInterruptedAsync(CancellationToken cancellationToken = default)
    {
        string[] packageDirectories = FindPendingPackageDirectories();
        if (packageDirectories.Length == 0)
        {
            return default;
        }

        bool payloadChanged = false;
        try
        {
            await _registryLock.RunAsync(() =>
            {
                foreach (string packageDirectory in packageDirectories)
                {
                    Recover(packageDirectory, out bool changed);
                    payloadChanged |= changed;
                }

                return Task.FromResult(true);
            }, cancellationToken);
        }
        catch (WorkloadBusyException)
        {
            // Another process held the lock past the wait; it or a later run finishes the recovery.
            return new(payloadChanged, ReplacementPending: true);
        }

        return new(payloadChanged, HasAnyPendingReplacement());
    }

    /// <summary>
    /// Returns whether a replacement of <paramref name="installPath"/> is in progress or was interrupted.
    /// </summary>
    public bool HasPendingReplacement(string installPath) => File.Exists(GetMarkerPath(installPath));

    /// <summary>
    /// Returns whether a replacement of any package is in progress or was interrupted. Reads only the package folders, without
    /// the lock.
    /// </summary>
    public bool HasAnyPendingReplacement() => FindPendingPackageDirectories().Length > 0;

    /// <summary>
    /// Deletes the startup check marker, <see cref="WorkloadCheckMarker.FileName"/>, so the next command checks the installed
    /// workloads again. Call it after a payload at an install path changes while <c>workloads.json</c> stays the same.
    /// </summary>
    public void InvalidateStartupCheck()
    {
        try
        {
            File.Delete(Path.Combine(_paths.Home, WorkloadCheckMarker.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort, like WorkloadCheckMarker.Clear: a locked or read-only home keeps the marker until a check rewrites it.
        }
    }

    private string[] FindPendingPackageDirectories()
        => [.. EnumerateOrEmpty(() => Directory.Exists(_paths.WorkloadsRoot)
                ? Directory.EnumerateFiles(_paths.WorkloadsRoot, ReplacingMarkerPrefix + "*",
                    new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true, AttributesToSkip = 0 })
                : [])
            .Select(marker => Path.GetDirectoryName(marker)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    internal static bool IsAsideName(string name) => IsGeneratedName(name, AsideSeparator);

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

    // Moves the aside directory back into place. A rollback first moves away the unregistered payload that took its place.
    // Sets moved when the install path changed, even if the restore then failed.
    private static bool RestoreAside(string installPath, string asidePath, bool rollback, out bool moved)
    {
        moved = false;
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
                moved = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        try
        {
            Directory.Move(asidePath, installPath);
            moved = true;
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

    private void WriteMarker(string markerPath, string asideName, bool rollback = false)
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

            File.Move(tempPath, markerPath, overwrite: true);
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
