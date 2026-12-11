// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Core.Pipeline;
using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.Reflection;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Builds Azure Monitor pipelines that persist to offline storage on shutdown instead of
/// waiting on the network, so short-lived commands exit promptly without losing telemetry.
/// </summary>
internal sealed class TelemetryPipelineFactory : ITelemetryPipelineFactory
{
    // The global v2.1 ingestion endpoint redirects to the component's regional endpoint.
    private readonly HttpClientTransport _transport = new(CreateHttpMessageHandler());

    internal const string ShutdownDrainBudgetSwitch = "Azure.Monitor.OpenTelemetry.Exporter.ShutdownDrainBudgetMilliseconds";

    internal const string StorageSubDirectorySwitch = "Azure.Monitor.OpenTelemetry.Exporter.StorageSubDirectory";

    internal const string StorageSubDirectoryName = "func";

    internal const string PersistOnForceFlushSwitch = "Azure.Monitor.OpenTelemetry.Exporter.PersistOnForceFlush";

    internal const int UploadDrainBudgetMilliseconds = 5000;

    public TelemetryPipelineFactory()
    {
        // The exporter reads these when providers are built, so they must be set first. A zero budget
        // skips the post-shutdown network drain; the background uploader sends the persisted data.
        AppContext.SetData(ShutdownDrainBudgetSwitch, 0);

        // The default storage name hashes the process name and install directory, which would split
        // the backlog between installs and 'dotnet func.dll' launches. Share one store instead.
        AppContext.SetData(StorageSubDirectorySwitch, StorageSubDirectoryName);
        AppContext.SetSwitch(PersistOnForceFlushSwitch, false);
    }

    /// <inheritdoc/>
    public TelemetryPipeline CreateCommandPipeline(TelemetryExportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        DisableExporterBackgroundDrains();

        ResourceBuilder resource = CliTelemetry.CreateResourceBuilder();

        TracerProvider tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource(CliTelemetry.SourceName)
            .AddAzureMonitorTraceExporter(o => ConfigureExporter(o, settings))
            .Build();

        MeterProvider meterProvider = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(resource)
            .AddMeter(CliTelemetry.SourceName)
            .AddAzureMonitorMetricExporter(o => ConfigureExporter(o, settings))
            .Build();

        return new TelemetryPipeline(tracerProvider, meterProvider);
    }

    /// <inheritdoc/>
    public ITelemetryUploadSession CreateUploadSession(TelemetryExportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // The uploader is a separate process, so it can spend a bounded interval waiting for each
        // drain without delaying the foreground command that persisted the telemetry.
        AppContext.SetData(ShutdownDrainBudgetSwitch, UploadDrainBudgetMilliseconds);
        AppContext.SetSwitch(PersistOnForceFlushSwitch, true);

        // No sources: constructing the exporter starts its storage transmitter, which uploads
        // every persisted blob for this connection string (traces and metrics share one store).
        TracerProvider tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(CliTelemetry.CreateResourceBuilder())
            .AddAzureMonitorTraceExporter(o => ConfigureExporter(o, settings))
            .Build();

        return new UploadSession(tracerProvider);
    }

    internal static HttpClientHandler CreateHttpMessageHandler() => new() { AllowAutoRedirect = true };

    internal void ConfigureExporter(AzureMonitorExporterOptions options, TelemetryExportSettings settings)
    {
        options.ConnectionString = settings.ConnectionString;
        options.StorageDirectory = settings.StorageDirectory;
        options.EnablePerformanceCounters = false;
        options.EnableStandardMetrics = false;
        options.Transport = _transport;
    }

    private void DisableExporterBackgroundDrains()
    {
        Type handlerType = typeof(AzureMonitorExporterOptions).Assembly.GetType(
            "Azure.Monitor.OpenTelemetry.Exporter.Internals.TransmitFromStorageHandler")
            ?? throw new InvalidOperationException("The Azure Monitor exporter storage handler was not found.");

        SetExporterFlag(handlerType, "DisableEagerDrainForTesting");
        SetExporterFlag(handlerType, "DisableShutdownDrainForTesting");
    }

    private void SetExporterFlag(Type handlerType, string fieldName)
    {
        FieldInfo field = handlerType.GetField(fieldName, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"The Azure Monitor exporter field '{fieldName}' was not found.");

        if (field.FieldType != typeof(bool))
        {
            throw new InvalidOperationException($"The Azure Monitor exporter field '{fieldName}' is not a Boolean.");
        }

        field.SetValue(null, true);
    }

    private sealed class UploadSession(TracerProvider tracerProvider) : ITelemetryUploadSession
    {
        public void RequestUpload() => tracerProvider.ForceFlush(UploadDrainBudgetMilliseconds);

        public void Dispose() => tracerProvider.Dispose();
    }
}
