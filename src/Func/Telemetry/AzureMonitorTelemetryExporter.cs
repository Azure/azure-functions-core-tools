// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Azure.Functions.Cli.Telemetry;

internal interface ITelemetryBatchSender : IDisposable
{
    public TelemetryBatchSendResult Export(IReadOnlyList<TelemetryRecord> records);
}

internal readonly record struct TelemetryBatchSendResult(bool ActivitiesSucceeded, bool MetricsSucceeded)
{
    public bool Succeeded(TelemetrySignalKind signalKind) =>
        signalKind == TelemetrySignalKind.Activity ? ActivitiesSucceeded : MetricsSucceeded;
}

internal interface ITelemetryBatchSenderFactory
{
    public ITelemetryBatchSender Create();
}

internal sealed class AzureMonitorTelemetryExporterFactory(
    TelemetryOptions options,
    IIngestionEndpointResolver endpointResolver,
    ITelemetryInstallation installation) : ITelemetryBatchSenderFactory
{
    private readonly TelemetryOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly IIngestionEndpointResolver _endpointResolver =
        endpointResolver ?? throw new ArgumentNullException(nameof(endpointResolver));
    private readonly ITelemetryInstallation _installation = installation ?? throw new ArgumentNullException(nameof(installation));

    public ITelemetryBatchSender Create()
    {
        string connectionString = _endpointResolver.Resolve(_options.ConnectionString);
        string installationId = _installation.GetOrCreateIdentifier(_options.TelemetryRoot);
        return new AzureMonitorTelemetryExporter(connectionString, installationId);
    }
}

internal sealed class AzureMonitorTelemetryExporter : ITelemetryBatchSender
{
    private const int FlushTimeoutMilliseconds = 5000;
    private const string ReplaySourceName = "azure.functions.cli.telemetry.replay";
    private readonly ActivitySource _activitySource = new(ReplaySourceName, CliTelemetry.CliVersion);
    private readonly Meter _meter = new(ReplaySourceName, CliTelemetry.CliVersion);
    private readonly Counter<long> _commandCount;
    private readonly Histogram<double> _commandDuration;
    private readonly Histogram<double> _workloadBootDuration;
    private readonly string _installationId;
    private readonly ResultTrackingTransport _traceTransport = new(new HttpClientTransport());
    private readonly ResultTrackingTransport _metricTransport = new(new HttpClientTransport());
    private readonly TracerProvider _tracerProvider;
    private readonly MeterProvider _meterProvider;

    public AzureMonitorTelemetryExporter(string connectionString, string installationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        _installationId = installationId;

        _commandCount = _meter.CreateCounter<long>(
            TelemetryConventions.CommandCountInstrument,
            unit: "{command}",
            description: "Number of CLI commands invoked.");
        _commandDuration = _meter.CreateHistogram<double>(
            TelemetryConventions.CommandDurationInstrument,
            unit: "ms",
            description: "Duration of CLI command execution.");
        _workloadBootDuration = _meter.CreateHistogram<double>(
            TelemetryConventions.WorkloadBootDurationInstrument,
            unit: "ms",
            description: "Duration of workload load + Configure at CLI startup.");
        ResourceBuilder resource = CliTelemetry.CreateResourceBuilder(installationId);
        AzureMonitorExporterOptions traceOptions = new();
        Configure(traceOptions, connectionString, _traceTransport);
        AzureMonitorTraceExporter traceExporter = new(traceOptions);
        _tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource(ReplaySourceName)
            .AddProcessor(new SimpleActivityExportProcessor(traceExporter))
            .Build();
        AzureMonitorExporterOptions metricOptions = new();
        Configure(metricOptions, connectionString, _metricTransport);
        AzureMonitorMetricExporter metricExporter = new(metricOptions);
        ExplicitFlushMetricReader metricReader = new(metricExporter);
        _meterProvider = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(resource)
            .AddMeter(ReplaySourceName)
            .AddReader(metricReader)
            .Build();
    }

    public TelemetryBatchSendResult Export(IReadOnlyList<TelemetryRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _traceTransport.Reset();
        _metricTransport.Reset();
        bool hasActivities = false;
        bool hasMetrics = false;
        foreach (TelemetryRecord record in records)
        {
            if (record.SignalKind == TelemetrySignalKind.Activity)
            {
                hasActivities = true;
                RecordActivity(record);
            }
            else
            {
                hasMetrics = true;
                RecordMetric(record);
            }
        }

        bool activitiesSucceeded = !hasActivities
            || (_tracerProvider.ForceFlush(FlushTimeoutMilliseconds) && _traceTransport.Succeeded);
        bool metricsSucceeded = !hasMetrics
            || (_meterProvider.ForceFlush(FlushTimeoutMilliseconds) && _metricTransport.Succeeded);
        return new(activitiesSucceeded, metricsSucceeded);
    }

    public void Dispose()
    {
        _tracerProvider.Dispose();
        _meterProvider.Dispose();
        _activitySource.Dispose();
        _meter.Dispose();
    }

    private void RecordActivity(TelemetryRecord record)
    {
        if (record.Name is null || record.StartTimeUtc is not DateTimeOffset startTime || record.DurationTicks is not long durationTicks)
        {
            return;
        }

        using Activity? activity = _activitySource.StartActivity(
            record.Name,
            ActivityKind.Internal,
            default(ActivityContext),
            startTime: startTime);
        if (activity is null)
        {
            return;
        }

        activity.DisplayName = record.DisplayName ?? record.Name;
        AddAttributes(activity, record.Attributes);
        activity.SetTag(TelemetryResourceAttributes.InstallationId, _installationId);
        activity.SetTag(TelemetryConventions.TelemetryItemId, record.ItemId);
        activity.SetTag(TelemetryConventions.OriginalTraceId, record.TraceId);
        activity.SetTag(TelemetryConventions.OriginalSpanId, record.SpanId);
        if (record.ParentSpanId is not null)
        {
            activity.SetTag(TelemetryConventions.OriginalParentSpanId, record.ParentSpanId);
        }

        if (record.IsError)
        {
            activity.SetStatus(ActivityStatusCode.Error);
        }

        activity.SetEndTime(startTime.AddTicks(durationTicks).UtcDateTime);
    }

    private void RecordMetric(TelemetryRecord record)
    {
        TagList tags = CreateTags(record);
        switch (record.InstrumentName)
        {
            case TelemetryConventions.CommandCountInstrument when record.LongValue is long count:
                _commandCount.Add(count, tags);
                break;
            case TelemetryConventions.CommandDurationInstrument:
                RecordHistogram(_commandDuration, record, tags);
                break;
            case TelemetryConventions.WorkloadBootDurationInstrument:
                RecordHistogram(_workloadBootDuration, record, tags);
                break;
        }
    }

    private static void RecordHistogram(Histogram<double> histogram, TelemetryRecord record, TagList tags)
    {
        if (record.DoubleValue is not double sum || record.Count is not long count || count <= 0)
        {
            return;
        }

        double value = sum / count;
        for (long index = 0; index < count; index++)
        {
            histogram.Record(value, tags);
        }
    }

    private TagList CreateTags(TelemetryRecord record)
    {
        TagList tags = [];
        tags.Add(TelemetryResourceAttributes.InstallationId, _installationId);
        foreach (TelemetryAttribute attribute in record.Attributes)
        {
            tags.Add(attribute.Key, attribute.StringValue ?? (object?)attribute.LongValue);
        }

        return tags;
    }

    private static void AddAttributes(Activity activity, IReadOnlyList<TelemetryAttribute> attributes)
    {
        foreach (TelemetryAttribute attribute in attributes)
        {
            activity.SetTag(attribute.Key, attribute.StringValue ?? (object?)attribute.LongValue);
        }
    }

    private static void Configure(
        AzureMonitorExporterOptions options,
        string connectionString,
        HttpPipelineTransport transport)
    {
        options.ConnectionString = connectionString;
        options.DisableOfflineStorage = true;
        options.Transport = transport;
    }
}

internal sealed class ExplicitFlushMetricReader : BaseExportingMetricReader
{
    public ExplicitFlushMetricReader(BaseExporter<Metric> exporter)
        : base(exporter)
    {
        TemporalityPreference = MetricReaderTemporalityPreference.Delta;
    }

    protected override bool OnShutdown(int timeoutMilliseconds) => exporter.Shutdown(timeoutMilliseconds);
}

internal sealed class ResultTrackingTransport(HttpPipelineTransport inner) : HttpPipelineTransport
{
    private readonly HttpPipelineTransport _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private bool _failed;

    public bool Succeeded => !_failed;

    public void Reset() => _failed = false;

    public override Request CreateRequest() => _inner.CreateRequest();

    public override void Process(HttpMessage message)
    {
        bool previouslyFailed = _failed;
        _failed = true;
        _inner.Process(message);
        _failed = previouslyFailed || message.Response.Status != 200;
    }

    public override async ValueTask ProcessAsync(HttpMessage message)
    {
        bool previouslyFailed = _failed;
        _failed = true;
        await _inner.ProcessAsync(message);
        _failed = previouslyFailed || message.Response.Status != 200;
    }
}
