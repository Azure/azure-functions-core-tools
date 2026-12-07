// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Diagnostics;

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Leases install directories by holding <c>.lease-&lt;install directory&gt;</c> files next to them open with shared access.
/// </summary>
/// <remarks>
/// Retiring a directory first opens its lease file exclusively, which fails while another process holds a lease; Windows
/// enforces the share mode and .NET emulates it on Unix with <c>flock</c>. The operating system releases leases when a
/// process exits. A reader leases before checking that the directory exists, so it either blocks retirement or sees that
/// the directory is gone. Lease files are created by installs and registry changes, never by readers, so commands that
/// only read workloads don't write to the workload home.
/// </remarks>
internal sealed class FileWorkloadUsageLeases : IWorkloadUsageLeases, IDisposable
{
    internal const string LeasePrefix = ".lease-";

    private readonly ConcurrentDictionary<string, FileStream> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _waitLimit;
    private readonly TimeSpan _retryDelay;

    public FileWorkloadUsageLeases()
        : this(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(25))
    {
    }

    internal FileWorkloadUsageLeases(TimeSpan waitLimit, TimeSpan retryDelay)
    {
        _waitLimit = waitLimit;
        _retryDelay = retryDelay;
    }

    public async Task<bool> AcquireAsync(string installDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);

        string path = Path.GetFullPath(installDirectory);
        if (_held.ContainsKey(path))
        {
            return Directory.Exists(path);
        }

        FileStream? lease = await OpenSharedAsync(GetLeasePath(path), cancellationToken);
        if (!Directory.Exists(path))
        {
            lease?.Dispose();
            return false;
        }

        if (lease is not null && !_held.TryAdd(path, lease))
        {
            lease.Dispose();
        }

        return true;
    }

    public bool TryRetire(string installDirectory, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        string path = Path.GetFullPath(installDirectory);
        if (!Directory.Exists(path))
        {
            return true;
        }

        // The process changing a workload no longer uses the version it replaces, so only other processes' leases block.
        if (_held.TryRemove(path, out FileStream? ownLease))
        {
            ownLease.Dispose();
        }

        string leasePath = GetLeasePath(path);
        bool moved = false;
        try
        {
            // Creating the file when it's missing stops a reader from leasing between this check and the move.
            using FileStream probe = new(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Directory.Move(path, destination);
            moved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leased by another process, the lease can't be checked, or the move failed; keep the directory in place.
        }

        // A reused name must keep its lease file: on Unix a reader could still hold a deleted file and believe it leases
        // the directory recreated under that name. Unique names are never reused, so their lease files can go.
        if (moved && IsNeverReused(path))
        {
            TryDeleteFile(leasePath);
        }

        return moved;
    }

    public void EnableLeases(string installDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);

        string leasePath = GetLeasePath(Path.GetFullPath(installDirectory));
        try
        {
            using FileStream created = new(leasePath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Already exists, or the workload home is read-only; readers then use the directory without a lease.
        }
    }

    public void DeleteStaleLeases(string packageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);

        IEnumerable<string> leases;
        try
        {
            leases = Directory.Exists(packageDirectory) ? [.. Directory.EnumerateFiles(packageDirectory, LeasePrefix + "*")] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string lease in leases)
        {
            string installDirectory = Path.Combine(packageDirectory, Path.GetFileName(lease)[LeasePrefix.Length..]);
            if (Directory.Exists(installDirectory) || !IsNeverReused(installDirectory))
            {
                continue;
            }

            try
            {
                using FileStream stale = new(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still open, or already deleted by another process; a later change retries.
            }
        }
    }

    public void Dispose()
    {
        foreach (FileStream lease in _held.Values)
        {
            lease.Dispose();
        }

        _held.Clear();
    }

    internal static string GetLeasePath(string installDirectory)
        => Path.Combine(Path.GetDirectoryName(installDirectory)!, LeasePrefix + Path.GetFileName(installDirectory));

    private static bool IsNeverReused(string installDirectory) => WorkloadInstallDirectory.IsUniqueInstallDirectoryName(Path.GetFileName(installDirectory));

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A reader that saw the directory gone may still hold it open; DeleteStaleLeases removes it later.
        }
    }

    private async Task<FileStream?> OpenSharedAsync(string leasePath, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(leasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch (IOException ex) when (FileContention.IsHeldByAnotherHandle(ex))
            {
                // Another process holds the lease file exclusively only while it retires the directory.
                if (Stopwatch.GetElapsedTime(start) >= _waitLimit)
                {
                    throw new WorkloadBusyException(
                        "Another Azure Functions CLI process is changing workloads. Wait for it to finish, then try again.", ex);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                // No lease file (an install from an older CLI, or a directory just retired) or no access to it. The caller
                // still checks that the directory exists, and using it unleased is no worse than before leases existed.
                return null;
            }
            catch (IOException)
            {
                // Any other failure to open the lease degrades the same way rather than stopping the CLI from starting.
                return null;
            }

            await Task.Delay(_retryDelay, cancellationToken);
        }
    }
}
