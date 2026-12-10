// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    internal const string ShutdownDrainBudgetSwitch = "Azure.Monitor.OpenTelemetry.Exporter.ShutdownDrainBudgetMilliseconds";

    internal const string StorageSubDirectorySwitch = "Azure.Monitor.OpenTelemetry.Exporter.StorageSubDirectory";

    internal const string StorageSubDirectoryName = "func";

    internal const string PersistOnForceFlushSwitch = "Azure.Monitor.OpenTelemetry.Exporter.PersistOnForceFlush";

    public TelemetryPipelineFactory()
    {
        // The exporter reads these when providers are built, so they must be set first. A zero budget
        // skips the post-shutdown network drain; the background uploader sends the persisted data.
        AppContext.SetData(ShutdownDrainBudgetSwitch, 0);

        // The default storage name hashes the process name and install directory, which would split
        // the backlog between installs and 'dotnet func.dll' launches. Share one store instead.
        AppContext.SetData(StorageSubDirectorySwitch, StorageSubDirectoryName);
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
            .AddAzureMonitorTraceExporter(o => Configure(o, settings))
            .Build();

        MeterProvider meterProvider = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(resource)
            .AddMeter(CliTelemetry.SourceName)
            .AddAzureMonitorMetricExporter(o => Configure(o, settings))
            .Build();

        return new TelemetryPipeline(tracerProvider, meterProvider);
    }

    /// <inheritdoc/>
    public ITelemetryUploadSession CreateUploadSession(TelemetryExportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Makes ForceFlush start a storage upload, so the uploader can retry on its own schedule
        // rather than the exporter's two-minute timer. Only the uploader process sets this.
        AppContext.SetSwitch(PersistOnForceFlushSwitch, true);

        // No sources: constructing the exporter starts its storage transmitter, which uploads
        // every persisted blob for this connection string (traces and metrics share one store).
        TracerProvider tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(CliTelemetry.CreateResourceBuilder())
            .AddAzureMonitorTraceExporter(o => Configure(o, settings))
            .Build();

        return new UploadSession(tracerProvider);
    }

    private static void Configure(AzureMonitorExporterOptions options, TelemetryExportSettings settings)
    {
        options.ConnectionString = settings.ConnectionString;
        options.StorageDirectory = settings.StorageDirectory;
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
        public void RequestUpload() => tracerProvider.ForceFlush(0);

        public void Dispose() => tracerProvider.Dispose();
    }
}
