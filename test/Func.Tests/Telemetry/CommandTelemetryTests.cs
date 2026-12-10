// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Telemetry;
using NSubstitute;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class CommandTelemetryTests
{
    // CliTelemetry's source and meter are process-wide and other tests emit through them in
    // parallel, so every assertion filters on a command name unique to the test.
    private readonly string _commandName = $"test-{Guid.NewGuid():N}";

    [Fact]
    public void Dispose_AfterComplete_ExportsCommandActivityAndMetric()
    {
        RecordingActivityExporter activities = new();
        RecordingMetricExporter metrics = new();
        TelemetryPipeline pipeline = CreatePipeline(activities, metrics);

        using (CommandTelemetry telemetry = new(pipeline))
        {
            telemetry.Activity.Should().NotBeNull("providers built before the activity starts must sample it");
            telemetry.Activity!.SetCommandName(_commandName);
            telemetry.Complete(_commandName, exitCode: 3);
        }

        activities.DisplayNames.Should().Contain(_commandName);
        metrics.CommandTags.Should().Contain((TelemetryConventions.CommandCountInstrument, _commandName, 3L));
        metrics.CommandTags.Should().Contain((TelemetryConventions.CommandDurationInstrument, _commandName, 3L));
    }

    [Fact]
    public void Dispose_WithoutComplete_StopsActivityBeforeDisposingPipeline()
    {
        using ActivityListener listener = SubscribeListener();
        IDisposable pipeline = Substitute.For<IDisposable>();
        CommandTelemetry telemetry = new(pipeline);
        bool? stoppedAtPipelineDispose = null;
        pipeline.When(p => p.Dispose()).Do(_ => stoppedAtPipelineDispose = telemetry.Activity!.IsStopped);

        telemetry.Dispose();

        stoppedAtPipelineDispose.Should().BeTrue();
        pipeline.Received(1).Dispose();
    }

    [Fact]
    public void Complete_CalledTwice_RecordsMetricOnce()
    {
        RecordingMetricExporter metrics = new();
        TelemetryPipeline pipeline = CreatePipeline(new RecordingActivityExporter(), metrics);

        using (CommandTelemetry telemetry = new(pipeline))
        {
            telemetry.Complete(_commandName, exitCode: 0);
            telemetry.Complete(_commandName, exitCode: 1);
        }

        metrics.CommandTags.Should().ContainSingle(t => t.Instrument == TelemetryConventions.CommandCountInstrument && t.CommandName == _commandName)
            .Which.ExitCode.Should().Be(0);
    }

    [Fact]
    public void Dispose_WithoutPipeline_DoesNotThrow()
    {
        CommandTelemetry telemetry = new(pipeline: null);

        telemetry.Complete(_commandName, exitCode: 0);
        telemetry.Dispose();
    }

    private static TelemetryPipeline CreatePipeline(RecordingActivityExporter activities, RecordingMetricExporter metrics)
    {
        TracerProvider tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(CliTelemetry.SourceName)
            .AddProcessor(new SimpleActivityExportProcessor(activities))
            .Build();
        MeterProvider meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddMeter(CliTelemetry.SourceName)
            .AddReader(new BaseExportingMetricReader(metrics))
            .Build();
        return new TelemetryPipeline(tracerProvider, meterProvider);
    }

    private static ActivityListener SubscribeListener()
    {
        ActivityListener listener = new()
        {
            ShouldListenTo = s => s.Name == CliTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private sealed class RecordingActivityExporter : BaseExporter<Activity>
    {
        public List<string> DisplayNames { get; } = [];

        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (Activity activity in batch)
            {
                DisplayNames.Add(activity.DisplayName);
            }

            return ExportResult.Success;
        }
    }

    private sealed class RecordingMetricExporter : BaseExporter<Metric>
    {
        public List<(string Instrument, string CommandName, long ExitCode)> CommandTags { get; } = [];

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (Metric metric in batch)
            {
                foreach (ref readonly MetricPoint point in metric.GetMetricPoints())
                {
                    string? commandName = null;
                    long exitCode = -1;
                    foreach (KeyValuePair<string, object?> tag in point.Tags)
                    {
                        if (tag.Key == TelemetryConventions.CliCommandName)
                        {
                            commandName = tag.Value as string;
                        }
                        else if (tag.Key == TelemetryConventions.ProcessExitCode)
                        {
                            exitCode = Convert.ToInt64(tag.Value, System.Globalization.CultureInfo.InvariantCulture);
                        }
                    }

                    if (commandName is not null)
                    {
                        CommandTags.Add((metric.Name, commandName, exitCode));
                    }
                }
            }

            return ExportResult.Success;
        }
    }
}
