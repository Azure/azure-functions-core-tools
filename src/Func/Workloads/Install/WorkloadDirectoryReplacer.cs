// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
internal sealed class WorkloadDirectoryReplacer(IWorkloadPaths paths, IWorkloadRegistryLock registryLock)
{
    internal const string ReplacingMarkerPrefix = ".replacing-";
    internal const string AsideSeparator = ".old_";
    internal const string StagingSeparator = ".staging-";

    private const int IdLength = 32;
    private static readonly TimeSpan _stagingRetention = TimeSpan.FromDays(1);

    private readonly IWorkloadPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IWorkloadRegistryLock _registryLock = registryLock ?? throw new ArgumentNullException(nameof(registryLock));

    /// <summary>
    /// Renames <paramref name="installPath"/> aside so a new payload can take its place.
    /// </summary>
    /// <returns>The aside directory, or <c>null</c> when <paramref name="installPath"/> doesn't exist.</returns>
    /// <exception cref="WorkloadBusyException">Another program has a file in the directory open in a way that blocks the rename.</exception>
    public string? MoveAside(string installPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
        if (!Directory.Exists(installPath))
        {
            return null;
        }

        string asidePath = CreateAsidePath(installPath);
        string markerPath = GetMarkerPath(installPath);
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
                // The marker stays, so recovery keeps whichever directory is in place.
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

        HashSet<string> pending = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string markerPath in EnumerateOrEmpty(() => Directory.EnumerateFiles(packageDirectory, ReplacingMarkerPrefix + "*")))
        {
            string version = Path.GetFileName(markerPath)[ReplacingMarkerPrefix.Length..];
            string installPath = Path.Combine(packageDirectory, version);
            if (TryReadMarker(markerPath) is { } asideName && IsAsideNameFor(version, asideName))
            {
                string asidePath = Path.Combine(packageDirectory, asideName);
                if (!Directory.Exists(installPath) && Directory.Exists(asidePath))
                {
                    try
                    {
                        Directory.Move(asidePath, installPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Keep the marker and the aside directory for the next attempt.
                        pending.Add(Path.GetFullPath(asidePath));
                        continue;
                    }
                }
            }

            // An unreadable marker was written before the rename, so nothing was moved aside.
            TryDeleteFile(markerPath);
        }

        return [.. EnumerateOrEmpty(() => Directory.EnumerateDirectories(packageDirectory))
            .Where(directory => !pending.Contains(Path.GetFullPath(directory)) && IsLeftover(directory))];
    }

    /// <summary>
    /// Restores replacements a crash interrupted in any package, without waiting if another process holds the registry
    /// lock.
    /// </summary>
    /// <remarks>
    /// Runs at CLI startup so a workload whose directory was moved aside loads again. When another process holds the lock,
    /// its marker may belong to a replacement in progress, so recovery is left to a later run.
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
            // Another process is changing workloads; it or a later run finishes the recovery.
        }
    }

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

    private static void WriteMarker(string markerPath, string asideName)
    {
        using FileStream stream = new(markerPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using (StreamWriter writer = new(stream, leaveOpen: true))
        {
            writer.Write(asideName);
        }

        // The marker must be durable before the rename it describes.
        stream.Flush(flushToDisk: true);
    }

    private static string? TryReadMarker(string markerPath)
    {
        try
        {
            return File.ReadAllText(markerPath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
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
