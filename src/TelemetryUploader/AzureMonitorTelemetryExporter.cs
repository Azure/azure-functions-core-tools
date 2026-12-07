// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.InteropServices;
using Azure.Functions.Cli.Telemetry;
using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Azure.Functions.Cli.TelemetryUploader;

internal sealed class AzureMonitorTelemetryExporterFactory(
    string connectionString,
    string storageDirectory,
    IIngestionEndpointResolver endpointResolver) : ITelemetryBatchExporterFactory
{
    private readonly string _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
    private readonly string _storageDirectory = storageDirectory ?? throw new ArgumentNullException(nameof(storageDirectory));
    private readonly IIngestionEndpointResolver _endpointResolver =
        endpointResolver ?? throw new ArgumentNullException(nameof(endpointResolver));

    public ITelemetryBatchExporter Create() =>
        new AzureMonitorTelemetryExporter(_endpointResolver.Resolve(_connectionString), _storageDirectory);

    public bool HasPendingTelemetry()
    {
        try
        {
            return Directory.Exists(_storageDirectory)
                && Directory.EnumerateFiles(_storageDirectory, "*", SearchOption.AllDirectories)
                    .Any(path =>
                        path.EndsWith(".blob", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".lock", StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException)
        {
            // A concurrent exporter can remove the last persisted blob while the helper checks for work.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // The helper cannot drain storage it can no longer access; leave it untouched for a later invocation.
            return false;
        }
    }
}

internal sealed class AzureMonitorTelemetryExporter : ITelemetryBatchExporter
{
    private const int FlushTimeoutMilliseconds = 5000;
    private const string SourceName = "azure.functions.cli";
    private const string CommandActivityName = "cli.command";
    private static readonly string _cliVersion = ResolveCliVersion();
    private readonly ActivitySource _activitySource = new(SourceName, _cliVersion);
    private readonly Meter _meter = new(SourceName, _cliVersion);
    private readonly Counter<long> _commandCount;
    private readonly Histogram<double> _commandDuration;
    private readonly Histogram<double> _workloadBootDuration;
    private readonly TracerProvider _tracerProvider;
    private readonly MeterProvider _meterProvider;

    public AzureMonitorTelemetryExporter(string connectionString, string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);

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
        _tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(CreateResourceBuilder())
            .AddSource(SourceName)
            .AddAzureMonitorTraceExporter(
                options => TelemetryExporterConfiguration.Configure(options, connectionString, storageDirectory))
            .Build();
        _meterProvider = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(CreateResourceBuilder())
            .AddMeter(SourceName)
            .AddAzureMonitorMetricExporter(
                options => TelemetryExporterConfiguration.Configure(options, connectionString, storageDirectory))
            .Build();
    }

    public bool Export(IReadOnlyList<TelemetryEnvelope> envelopes)
    {
        ArgumentNullException.ThrowIfNull(envelopes);

        foreach (TelemetryEnvelope envelope in envelopes)
        {
            DateTimeOffset endTime = envelope.StartTimeUtc.AddMilliseconds(envelope.DurationMilliseconds);
            using Activity? activity = _activitySource.StartActivity(
                CommandActivityName,
                ActivityKind.Internal,
                default(ActivityContext),
                startTime: envelope.StartTimeUtc);
            if (activity is not null)
            {
                activity.DisplayName = envelope.CommandName;
                activity.SetTag(TelemetryConventions.CliCommandName, envelope.CommandName);
            }

            if (envelope.ErrorType is not null)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                activity?.SetTag(TelemetryConventions.ErrorType, envelope.ErrorType);
            }

            activity?.SetEndTime(endTime.UtcDateTime);
            var tags = new TagList
            {
                { TelemetryConventions.CliCommandName, envelope.CommandName },
                { TelemetryConventions.ProcessExitCode, envelope.ExitCode },
            };
            _commandCount.Add(1, tags);
            _commandDuration.Record(envelope.DurationMilliseconds, tags);

            RecordWorkloadBoot(envelope);
        }

        return _tracerProvider.ForceFlush(FlushTimeoutMilliseconds)
            && _meterProvider.ForceFlush(FlushTimeoutMilliseconds);
    }

    public void Dispose()
    {
        _tracerProvider.Dispose();
        _meterProvider.Dispose();
        _activitySource.Dispose();
        _meter.Dispose();
    }

    private void RecordWorkloadBoot(TelemetryEnvelope envelope)
    {
        if (envelope.WorkloadBootStartTimeUtc is not DateTimeOffset startTime
            || envelope.WorkloadBootDurationMilliseconds is not long durationMilliseconds)
        {
            return;
        }

        DateTimeOffset endTime = startTime.AddMilliseconds(durationMilliseconds);
        using Activity? activity = _activitySource.StartActivity(
            TelemetryConventions.WorkloadBootActivityName,
            ActivityKind.Internal,
            default(ActivityContext),
            startTime: startTime);
        activity?.SetTag(TelemetryConventions.CliWorkloadCount, envelope.WorkloadCount);
        if (envelope.WorkloadBootErrorType is not null)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(TelemetryConventions.ErrorType, envelope.WorkloadBootErrorType);
        }

        activity?.SetEndTime(endTime.UtcDateTime);
        var tags = new TagList
        {
            { TelemetryConventions.CliWorkloadCount, envelope.WorkloadCount },
        };
        if (envelope.WorkloadBootErrorType is not null)
        {
            tags.Add(TelemetryConventions.ErrorType, envelope.WorkloadBootErrorType);
        }

        _workloadBootDuration.Record(durationMilliseconds, tags);
    }

    private static ResourceBuilder CreateResourceBuilder() =>
        ResourceBuilder.CreateDefault()
            .AddService(serviceName: SourceName, serviceVersion: _cliVersion)
            .AddAttributes(
            [
                new(TelemetryConventions.OsType, RuntimeInformation.OSDescription),
                new(TelemetryConventions.OsArchitecture, RuntimeInformation.OSArchitecture.ToString()),
                new(TelemetryConventions.ProcessRuntimeDescription, RuntimeInformation.FrameworkDescription),
            ]);

    private static string ResolveCliVersion() =>
        typeof(AzureMonitorTelemetryExporter).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "unknown";
}
