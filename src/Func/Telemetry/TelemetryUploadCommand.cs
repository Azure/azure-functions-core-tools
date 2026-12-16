// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryUploadCommand(
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    ITelemetryBatchSenderFactory senderFactory,
    IProcessEnvironment environment,
    TimeProvider timeProvider,
    TelemetryOptions options)
{
    public const string CommandName = "__telemetry-upload";
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly ITelemetryBatchSenderFactory _senderFactory =
        senderFactory ?? throw new ArgumentNullException(nameof(senderFactory));
    private readonly IProcessEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly TelemetryOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    public static bool IsRequested(string[] arguments) =>
        arguments is [CommandName];

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        if (IsOptedOut())
        {
            _storage.DeleteAll(_options.TelemetryRoot);
            return 0;
        }

        long startedAt = _timeProvider.GetTimestamp();
        IDisposable? lease = _fileLock.TryAcquire(_options.DrainLockFilePath);
        while (lease is not null)
        {
            using (lease)
            {
                ITelemetryBatchSender? sender = null;
                try
                {
                    while (TryGetRemaining(startedAt, out _))
                    {
                        if (IsOptedOut())
                        {
                            _storage.DeleteAll(_options.TelemetryRoot);
                            return 0;
                        }

                        IReadOnlyList<TelemetryFile> pending = _storage.ReadPending(_options.StorageDirectory, _options);
                        if (pending.Count == 0)
                        {
                            break;
                        }

                        try
                        {
                            if (IsOptedOut())
                            {
                                _storage.DeleteAll(_options.TelemetryRoot);
                                return 0;
                            }

                            sender ??= _senderFactory.Create();
                            HashSet<string> acknowledged = [];
                            bool retryableFailure = false;
                            foreach (TelemetryRecord record in pending.SelectMany(file => file.Envelope.Records))
                            {
                                if (IsOptedOut())
                                {
                                    _storage.DeleteAll(_options.TelemetryRoot);
                                    return 0;
                                }

                                if (!TryGetRemaining(startedAt, out TimeSpan recordRemaining))
                                {
                                    break;
                                }

                                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                                deadline.CancelAfter(recordRemaining);
                                TelemetrySendResult result = sender.Export(record, deadline.Token);
                                if (result == TelemetrySendResult.RetryableFailure)
                                {
                                    retryableFailure = true;
                                    break;
                                }

                                acknowledged.Add(record.ItemId);
                            }

                            if (IsOptedOut())
                            {
                                _storage.DeleteAll(_options.TelemetryRoot);
                                return 0;
                            }

                            bool madeProgress = AcknowledgeRecords(pending, acknowledged);
                            if (madeProgress && !retryableFailure)
                            {
                                continue;
                            }
                        }
                        catch (HttpRequestException)
                        {
                            await DelayForRetryAsync(startedAt, cancellationToken);
                            continue;
                        }
                        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            await DelayForRetryAsync(startedAt, cancellationToken);
                            continue;
                        }

                        await DelayForRetryAsync(startedAt, cancellationToken);
                    }
                }
                finally
                {
                    sender?.Dispose();
                }
            }

            lease = _storage.HasPendingTelemetry(_options.StorageDirectory, _options)
                && TryGetRemaining(startedAt, out _)
                ? _fileLock.TryAcquire(_options.DrainLockFilePath)
                : null;
        }

        return 0;
    }

    private bool IsOptedOut() =>
        _storage.IsOptedOut(_options.TelemetryRoot)
        || TelemetryConfiguration.IsOptedOut(_environment.Get(TelemetryConfiguration.OptOutEnvironmentVariable))
        || TelemetryConfiguration.IsOptedOut(_environment.Get(TelemetryConfiguration.LegacyOptOutEnvironmentVariable))
        || TelemetryConfiguration.IsOptedOut(_environment.Get(TelemetryConfiguration.DotNetOptOutEnvironmentVariable));

    private bool TryGetRemaining(long startedAt, out TimeSpan remaining)
    {
        remaining = _options.UploadRuntime - _timeProvider.GetElapsedTime(startedAt);
        return remaining > TimeSpan.Zero;
    }

    private Task DelayForRetryAsync(long startedAt, CancellationToken cancellationToken)
    {
        if (!TryGetRemaining(startedAt, out TimeSpan remaining))
        {
            return Task.CompletedTask;
        }

        return Task.Delay(
            remaining < _options.RetryInterval ? remaining : _options.RetryInterval,
            _timeProvider,
            cancellationToken);
    }

    private bool AcknowledgeRecords(IReadOnlyList<TelemetryFile> pending, IReadOnlySet<string> acknowledged)
    {
        bool madeProgress = false;
        foreach (TelemetryFile file in pending)
        {
            if (IsOptedOut())
            {
                _storage.DeleteAll(_options.TelemetryRoot);
                return false;
            }

            TelemetryRecord[] remaining =
            [
                .. file.Envelope.Records.Where(record => !acknowledged.Contains(record.ItemId)),
            ];
            if (remaining.Length == file.Envelope.Records.Count)
            {
                continue;
            }

            if (remaining.Length > 0
                && !_storage.Write(_options.StorageDirectory, remaining, _options, enforceBounds: false))
            {
                continue;
            }

            _storage.Delete(file);
            madeProgress = true;
        }

        return madeProgress;
    }
}
