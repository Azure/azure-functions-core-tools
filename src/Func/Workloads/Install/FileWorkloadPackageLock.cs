// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Holds a package's lock as an exclusively opened <c>.lock</c> file in the package directory.
/// </summary>
/// <remarks>
/// <see cref="FileShare.None"/> is enforced by Windows and emulated with an advisory <c>flock</c> on Unix, so every
/// CLI process honors it. The operating system releases the lock if the holding process exits. The file is never
/// deleted, because deleting it would let two processes lock different files with the same path.
/// </remarks>
internal sealed class FileWorkloadPackageLock : IWorkloadPackageLock
{
    internal const string LockFileName = ".lock";

    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const int WindowsLockViolation = unchecked((int)0x80070021);
    private const int LinuxWouldBlock = 11;
    private const int MacOSWouldBlock = 35;

    private readonly TimeSpan _waitLimit;
    private readonly TimeSpan _retryDelay;

    public FileWorkloadPackageLock()
        : this(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100))
    {
    }

    internal FileWorkloadPackageLock(TimeSpan waitLimit, TimeSpan retryDelay)
    {
        _waitLimit = waitLimit;
        _retryDelay = retryDelay;
    }

    public async Task<IDisposable> AcquireAsync(string packageDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);

        Directory.CreateDirectory(packageDirectory);
        string lockPath = Path.Combine(packageDirectory, LockFileName);
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsHeldByAnotherProcess(ex))
            {
                if (Stopwatch.GetElapsedTime(start) >= _waitLimit)
                {
                    throw new WorkloadBusyException(
                        $"Another Azure Functions CLI process is changing workload '{Path.GetFileName(packageDirectory)}'. " +
                        "Wait for it to finish, then try again.",
                        ex);
                }
            }

            await Task.Delay(_retryDelay, cancellationToken);
        }
    }

    private static bool IsHeldByAnotherProcess(IOException exception)
    {
        if (OperatingSystem.IsWindows())
        {
            return exception.HResult is WindowsSharingViolation or WindowsLockViolation;
        }

        // On Unix the HResult is the raw errno from the failed flock.
        return exception.HResult == (OperatingSystem.IsMacOS() ? MacOSWouldBlock : LinuxWouldBlock);
    }
}
