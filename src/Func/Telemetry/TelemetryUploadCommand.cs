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
                    while (TryGetRemaining(startedAt, out TimeSpan remaining))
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
                            sender ??= _senderFactory.Create();
                            TelemetryBatchSendResult result =
                                sender.Export(pending.SelectMany(file => file.Envelope.Records).ToArray());
                            if (AcknowledgeSucceededRecords(pending, result))
                            {
                                continue;
                            }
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

                        await DelayForRetryAsync(remaining, cancellationToken);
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
        TelemetryConfiguration.IsOptedOut(_environment.Get(TelemetryConfiguration.OptOutEnvironmentVariable))
        || TelemetryConfiguration.IsOptedOut(_environment.Get(TelemetryConfiguration.LegacyOptOutEnvironmentVariable))
        || TelemetryConfiguration.IsOptedOut(_environment.Get(TelemetryConfiguration.DotNetOptOutEnvironmentVariable));

    private bool TryGetRemaining(long startedAt, out TimeSpan remaining)
    {
        remaining = _options.UploadRuntime - _timeProvider.GetElapsedTime(startedAt);
        return remaining > TimeSpan.Zero;
    }

    private Task DelayForRetryAsync(TimeSpan remaining, CancellationToken cancellationToken) =>
        Task.Delay(
            remaining < _options.RetryInterval ? remaining : _options.RetryInterval,
            _timeProvider,
            cancellationToken);

    private bool AcknowledgeSucceededRecords(
        IReadOnlyList<TelemetryFile> pending,
        TelemetryBatchSendResult result)
    {
        bool madeProgress = false;
        foreach (TelemetryFile file in pending)
        {
            TelemetryRecord[] remaining =
            [
                .. file.Envelope.Records.Where(record => !result.Succeeded(record.SignalKind)),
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
