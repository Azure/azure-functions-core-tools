// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryUploaderLauncher(
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    IBackgroundProcessLauncher processLauncher,
    IOptions<TelemetryStorageOptions> options)
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly IBackgroundProcessLauncher _processLauncher = processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

    public void EnsureRunning()
    {
        if (!_storage.HasPendingTelemetry(_options.StorageDirectory))
        {
            return;
        }

        using (IDisposable? lease = _fileLock.TryAcquire(_options.LockFilePath))
        {
            if (lease is null)
            {
                return;
            }
        }

        string workingDirectory = Path.GetDirectoryName(_options.StorageDirectory)
            ?? throw new InvalidOperationException("The telemetry storage directory must have a parent directory.");
        _processLauncher.Start(_options.UploaderExecutablePath, workingDirectory);
    }
}
