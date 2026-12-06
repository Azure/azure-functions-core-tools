// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Immutable;
using System.Diagnostics;

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Holds the registry lock as an exclusively opened <c>workloads.json.lock</c> file next to the registry.
/// </summary>
/// <remarks>
/// <see cref="FileShare.None"/> is enforced by Windows and emulated with an advisory <c>flock</c> on Unix, so every
/// CLI process honors it, and the operating system releases it if the holding process exits. The file is never
/// deleted, because deleting it would let two processes lock different files with the same path.
/// </remarks>
internal sealed class FileWorkloadRegistryLock : IWorkloadRegistryLock
{
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const int WindowsLockViolation = unchecked((int)0x80070021);
    private const int LinuxWouldBlock = 11;
    private const int MacOSWouldBlock = 35;

    // Lock paths held by the current async flow, so nested store calls don't wait on their own caller.
    private static readonly AsyncLocal<ImmutableHashSet<string>?> _heldLocks = new();

    private readonly string _lockPath;
    private readonly TimeSpan _waitLimit;
    private readonly TimeSpan _retryDelay;

    public FileWorkloadRegistryLock(IWorkloadPaths paths)
        : this(paths, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100))
    {
    }

    internal FileWorkloadRegistryLock(IWorkloadPaths paths, TimeSpan waitLimit, TimeSpan retryDelay)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _lockPath = Path.GetFullPath(paths.WorkloadRegistryPath + ".lock");
        _waitLimit = waitLimit;
        _retryDelay = retryDelay;
    }

    public async Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        ImmutableHashSet<string> held = _heldLocks.Value ?? [];
        if (held.Contains(_lockPath))
        {
            return await action();
        }

        using FileStream handle = await AcquireAsync(cancellationToken);
        _heldLocks.Value = held.Add(_lockPath);
        try
        {
            return await action();
        }
        finally
        {
            _heldLocks.Value = held;
        }
    }

    private async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_lockPath)!);
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsHeldByAnotherHandle(ex))
            {
                if (Stopwatch.GetElapsedTime(start) >= _waitLimit)
                {
                    throw new WorkloadBusyException(
                        "Another Azure Functions CLI process is changing workloads. Wait for it to finish, then try again.", ex);
                }
            }

            await Task.Delay(_retryDelay, cancellationToken);
        }
    }

    private static bool IsHeldByAnotherHandle(IOException exception)
    {
        if (OperatingSystem.IsWindows())
        {
            return exception.HResult is WindowsSharingViolation or WindowsLockViolation;
        }

        // On Unix the HResult is the raw errno from the failed flock.
        return exception.HResult == (OperatingSystem.IsMacOS() ? MacOSWouldBlock : LinuxWouldBlock);
    }
}
