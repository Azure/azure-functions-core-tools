// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Telemetry;

internal interface ITelemetryBatchExporter : IDisposable
{
    public bool Export(IReadOnlyList<TelemetryEnvelope> envelopes);
}

internal interface ITelemetryBatchExporterFactory
{
    public ITelemetryBatchExporter Create();

    public bool HasPendingTelemetry();
}

internal sealed class TelemetryUploader(
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    ITelemetryBatchExporterFactory exporterFactory,
    TimeProvider timeProvider,
    IOptions<TelemetryStorageOptions> options)
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly ITelemetryBatchExporterFactory _exporterFactory =
        exporterFactory ?? throw new ArgumentNullException(nameof(exporterFactory));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

    public async Task DrainAsync(CancellationToken cancellationToken)
    {
        long startedAt = _timeProvider.GetTimestamp();
        IDisposable? lease = _fileLock.TryAcquire(_options.LockFilePath);
        while (lease is not null)
        {
            using (lease)
            {
                ITelemetryBatchExporter? exporter = null;
                try
                {
                    while (TryGetRemaining(startedAt, out TimeSpan remaining))
                    {
                        IReadOnlyList<TelemetryFile> pending = _storage.ReadPending(_options.StorageDirectory)
                            .Take(_options.MaximumBatchSize)
                            .ToArray();
                        if (pending.Count == 0 && !_exporterFactory.HasPendingTelemetry())
                        {
                            break;
                        }

                        try
                        {
                            exporter ??= _exporterFactory.Create();
                        }
                        catch (HttpRequestException)
                        {
                            await DelayForRetryAsync(remaining, cancellationToken);
                            continue;
                        }
                        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            await DelayForRetryAsync(remaining, cancellationToken);
                            continue;
                        }

                        if (exporter.Export(pending.Select(file => file.Envelope).ToArray()))
                        {
                            foreach (TelemetryFile file in pending)
                            {
                                _storage.Delete(file);
                            }
                        }

                        if (_storage.HasPendingTelemetry(_options.StorageDirectory)
                            || _exporterFactory.HasPendingTelemetry())
                        {
                            await DelayForRetryAsync(remaining, cancellationToken);
                        }
                    }
                }
                finally
                {
                    exporter?.Dispose();
                }
            }

            lease = (_storage.HasPendingTelemetry(_options.StorageDirectory)
                    || _exporterFactory.HasPendingTelemetry())
                && TryGetRemaining(startedAt, out _)
                ? _fileLock.TryAcquire(_options.LockFilePath)
                : null;
        }
    }

    private bool TryGetRemaining(long startedAt, out TimeSpan remaining)
    {
        remaining = _options.MaximumRuntime - _timeProvider.GetElapsedTime(startedAt);
        return remaining > TimeSpan.Zero;
    }

    private Task DelayForRetryAsync(TimeSpan remaining, CancellationToken cancellationToken) =>
        Task.Delay(
            remaining < _options.RetryInterval ? remaining : _options.RetryInterval,
            _timeProvider,
            cancellationToken);
}
