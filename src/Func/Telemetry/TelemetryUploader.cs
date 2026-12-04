// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryUploader(
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    TimeProvider timeProvider,
    IOptions<TelemetryStorageOptions> options)
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

    public async Task DrainAsync(CancellationToken cancellationToken)
    {
        IDisposable? lease = _fileLock.TryAcquire(_options.LockFilePath);
        if (lease is null)
        {
            return;
        }

        await DrainAsync(lease, cancellationToken);
    }

    public async Task DrainAsync(IDisposable initialLease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(initialLease);

        long startedAt = _timeProvider.GetTimestamp();
        IDisposable? lease = initialLease;
        do
        {
            using (lease)
            {
                while (_storage.HasPendingTelemetry(_options.StorageDirectory))
                {
                    TimeSpan remaining = _options.MaximumRuntime - _timeProvider.GetElapsedTime(startedAt);
                    if (remaining <= TimeSpan.Zero)
                    {
                        return;
                    }

                    await Task.Delay(
                        remaining < _options.PollInterval ? remaining : _options.PollInterval,
                        _timeProvider,
                        cancellationToken);
                }
            }

            // A producer racing shutdown either starts a successor after the lease is released
            // or leaves work that this re-check observes.
            lease = _storage.HasPendingTelemetry(_options.StorageDirectory)
                ? _fileLock.TryAcquire(_options.LockFilePath)
                : null;
        }
        while (lease is not null);
    }
}
