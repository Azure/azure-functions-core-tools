// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using OpenTelemetry;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class DiskActivityListener : IDisposable
{
    private readonly DiskActivityExporter _exporter;
    private readonly ActivityListener _listener;

    public DiskActivityListener(DiskActivityExporter exporter)
    {
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));
        _listener = new()
        {
            ShouldListenTo = source => string.Equals(source.Name, CliTelemetry.SourceName, StringComparison.Ordinal),
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = static (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = OnActivityStopped,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _exporter.Dispose();
    }

    private void OnActivityStopped(Activity activity)
    {
        try
        {
            _exporter.Export(new(activity));
        }
        catch (Exception)
        {
            // Telemetry persistence is best effort and must not change command behavior.
        }
    }
}

internal sealed class DiskActivityExporter(
    ITelemetryStorage storage,
    TelemetryOptions options,
    TimeProvider timeProvider,
    IMetricRecordBuffer? metricRecords = null) : BaseExporter<Activity>
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly TelemetryOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly IMetricRecordBuffer? _metricRecords = metricRecords;

    public override ExportResult Export(in Batch<Activity> batch)
    {
        bool succeeded = true;
        foreach (Activity activity in batch)
        {
            if (!string.Equals(activity.Source.Name, CliTelemetry.SourceName, StringComparison.Ordinal)
                || activity.OperationName is not ActivityExtensions.CommandActivityName
                    and not TelemetryConventions.WorkloadBootActivityName)
            {
                continue;
            }

            TelemetryRecord record = new()
            {
                ItemId = Guid.NewGuid().ToString("N"),
                CreatedAtUtc = _timeProvider.GetUtcNow(),
                SignalKind = TelemetrySignalKind.Activity,
                ProducerVersion = TelemetryRecordMetadata.ProducerVersion,
                OsType = TelemetryRecordMetadata.OsType,
                OsArchitecture = TelemetryRecordMetadata.OsArchitecture,
                RuntimeDescription = TelemetryRecordMetadata.RuntimeDescription,
                Name = activity.OperationName,
                DisplayName = activity.OperationName == ActivityExtensions.CommandActivityName
                    ? TelemetryAttributeValue.Normalize(
                        activity.GetTagItem(TelemetryConventions.CliCommandName) as string ?? activity.OperationName)
                    : activity.OperationName,
                TraceId = activity.TraceId.ToHexString(),
                SpanId = activity.SpanId.ToHexString(),
                ParentSpanId = activity.ParentSpanId.ToHexString(),
                StartTimeUtc = activity.StartTimeUtc,
                DurationTicks = activity.Duration.Ticks,
                IsError = activity.Status == ActivityStatusCode.Error,
                Attributes = FilterActivityAttributes(activity),
            };
            IReadOnlyList<TelemetryRecord> records = activity.OperationName == ActivityExtensions.CommandActivityName
                ? [record, .. (_metricRecords?.Drain() ?? [])]
                : [record];
            succeeded &= _storage.Write(_options.StorageDirectory, records, _options, enforceBounds: false);
        }

        return succeeded ? ExportResult.Success : ExportResult.Failure;
    }

    private static IReadOnlyList<TelemetryAttribute> FilterActivityAttributes(Activity activity)
    {
        List<TelemetryAttribute> attributes = [];
        AddString(activity, TelemetryConventions.CliCommandName, attributes);
        AddLong(activity, TelemetryConventions.CliWorkloadCount, attributes);
        AddString(activity, TelemetryConventions.ErrorType, attributes);
        return attributes;
    }

    private static void AddString(Activity activity, string key, List<TelemetryAttribute> attributes)
    {
        string? value = activity.GetTagItem(key) as string;
        if (!string.IsNullOrEmpty(value))
        {
            attributes.Add(new() { Key = key, StringValue = TelemetryAttributeValue.Normalize(value) });
        }
    }

    private static void AddLong(Activity activity, string key, List<TelemetryAttribute> attributes)
    {
        object? value = activity.GetTagItem(key);
        if (value is int intValue)
        {
            attributes.Add(new() { Key = key, LongValue = intValue });
        }
        else if (value is long longValue)
        {
            attributes.Add(new() { Key = key, LongValue = longValue });
        }
    }
}

internal interface IMetricRecordBuffer
{
    public IReadOnlyList<TelemetryRecord> Drain();
}

internal sealed class DiskMetricListener : IMetricRecordBuffer, IDisposable
{
    private readonly ITelemetryStorage _storage;
    private readonly TelemetryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private readonly List<TelemetryRecord> _records = [];
    private readonly MeterListener _listener = new();

    public DiskMetricListener(ITelemetryStorage storage, TelemetryOptions options, TimeProvider timeProvider)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, CliTelemetry.SourceName, StringComparison.Ordinal)
                && IsApprovedInstrument(instrument.Name))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>(RecordLong);
        _listener.SetMeasurementEventCallback<double>(RecordDouble);
        _listener.Start();
    }

    public bool Flush()
    {
        IReadOnlyList<TelemetryRecord> records = Drain();

        return _storage.Write(_options.StorageDirectory, records, _options, enforceBounds: false)
            || records.Count == 0;
    }

    public void Dispose() => _listener.Dispose();

    public IReadOnlyList<TelemetryRecord> Drain()
    {
        lock (_sync)
        {
            TelemetryRecord[] records = [.. _records];
            _records.Clear();
            return records;
        }
    }

    private void RecordLong(
        Instrument instrument,
        long measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        if (!string.Equals(instrument.Name, TelemetryConventions.CommandCountInstrument, StringComparison.Ordinal))
        {
            return;
        }

        AddRecord(instrument.Name, measurement, null, null, tags);
    }

    private void RecordDouble(
        Instrument instrument,
        double measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        if (instrument.Name is not TelemetryConventions.CommandDurationInstrument
            and not TelemetryConventions.WorkloadBootDurationInstrument)
        {
            return;
        }

        AddRecord(instrument.Name, null, measurement, 1, tags);
    }

    private void AddRecord(
        string instrumentName,
        long? longValue,
        double? doubleValue,
        long? count,
        ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        DateTimeOffset timestamp = _timeProvider.GetUtcNow();
        TelemetryRecord record = new()
        {
            ItemId = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = timestamp,
            SignalKind = TelemetrySignalKind.Metric,
            ProducerVersion = TelemetryRecordMetadata.ProducerVersion,
            OsType = TelemetryRecordMetadata.OsType,
            OsArchitecture = TelemetryRecordMetadata.OsArchitecture,
            RuntimeDescription = TelemetryRecordMetadata.RuntimeDescription,
            InstrumentName = instrumentName,
            StartTimeUtc = timestamp,
            LongValue = longValue,
            DoubleValue = doubleValue,
            Count = count,
            Attributes = FilterMetricAttributes(tags),
        };

        lock (_sync)
        {
            _records.Add(record);
        }
    }

    private static bool IsApprovedInstrument(string name) =>
        name is TelemetryConventions.CommandCountInstrument
            or TelemetryConventions.CommandDurationInstrument
            or TelemetryConventions.WorkloadBootDurationInstrument;

    private static IReadOnlyList<TelemetryAttribute> FilterMetricAttributes(
        ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        List<TelemetryAttribute> attributes = [];
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            switch (tag.Key)
            {
                case TelemetryConventions.CliCommandName:
                case TelemetryConventions.ErrorType:
                    if (tag.Value is string stringValue)
                    {
                        attributes.Add(new() { Key = tag.Key, StringValue = TelemetryAttributeValue.Normalize(stringValue) });
                    }

                    break;
                case TelemetryConventions.ProcessExitCode:
                case TelemetryConventions.CliWorkloadCount:
                    if (tag.Value is int intValue)
                    {
                        attributes.Add(new() { Key = tag.Key, LongValue = intValue });
                    }
                    else if (tag.Value is long longValue)
                    {
                        attributes.Add(new() { Key = tag.Key, LongValue = longValue });
                    }

                    break;
            }
        }

        return attributes;
    }
}

internal static class TelemetryAttributeValue
{
    private const int MaximumLength = 256;

    public static string Normalize(string value) =>
        value.Length <= MaximumLength ? value : value[..MaximumLength];
}

internal static class TelemetryRecordMetadata
{
    public static readonly string ProducerVersion = TelemetryAttributeValue.Normalize(CliTelemetry.CliVersion);
    public static readonly string OsType = TelemetryAttributeValue.Normalize(RuntimeInformation.OSDescription);
    public static readonly string OsArchitecture = RuntimeInformation.OSArchitecture.ToString();
    public static readonly string RuntimeDescription = TelemetryAttributeValue.Normalize(RuntimeInformation.FrameworkDescription);
}
