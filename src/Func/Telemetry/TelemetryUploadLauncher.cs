// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryUploadLauncher(
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    IBackgroundProcessLauncher processLauncher,
    TelemetryOptions options)
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly IBackgroundProcessLauncher _processLauncher = processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
    private readonly TelemetryOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    public Task EnsureRunningAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_storage.HasPendingTelemetry(_options.StorageDirectory, _options))
        {
            return Task.CompletedTask;
        }

        using IDisposable? launchLease = _fileLock.TryAcquire(_options.LaunchLockFilePath);
        if (launchLease is null || !_storage.HasPendingTelemetry(_options.StorageDirectory, _options))
        {
            return Task.CompletedTask;
        }

        IDisposable? drainLease = _fileLock.TryAcquire(_options.DrainLockFilePath);
        if (drainLease is not null)
        {
            drainLease.Dispose();
            _processLauncher.Start(_options.ExecutablePath, _options.EntryAssemblyPath, _options.FuncHomeDirectory);
        }

        return Task.CompletedTask;
    }
}
