// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Telemetry;
using Azure.Monitor.OpenTelemetry.Exporter;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryPipelineFactoryTests
{
    [Fact]
    public void CreateHttpMessageHandler_AllowsIngestionRedirects()
    {
        using HttpClientHandler handler = TelemetryPipelineFactory.CreateHttpMessageHandler();

        handler.AllowAutoRedirect.Should().BeTrue();
    }

    [Fact]
    public void ConfigureExporter_ConfiguresCliOnlyExport()
    {
        TelemetryExportSettings settings = new(
            "InstrumentationKey=11111111-1111-1111-1111-111111111111",
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        AzureMonitorExporterOptions options = new();

        new TelemetryPipelineFactory().ConfigureExporter(options, settings);

        options.ConnectionString.Should().Be(settings.ConnectionString);
        options.StorageDirectory.Should().Be(settings.StorageDirectory);
        options.EnablePerformanceCounters.Should().BeFalse();
        options.EnableStandardMetrics.Should().BeFalse();
        options.Transport.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_ConfiguresForegroundShutdownToPersistWithoutWaiting()
    {
        _ = new TelemetryPipelineFactory();

        AppContext.GetData(TelemetryPipelineFactory.ShutdownDrainBudgetSwitch).Should().Be(0);
        AppContext.TryGetSwitch(TelemetryPipelineFactory.PersistOnForceFlushSwitch, out bool persistOnForceFlush).Should().BeTrue();
        persistOnForceFlush.Should().BeFalse();
    }

    [Fact]
    public void CreateCommandPipeline_DisablesExporterBackgroundDrains()
    {
        Type handlerType = typeof(AzureMonitorExporterOptions).Assembly.GetType(
            "Azure.Monitor.OpenTelemetry.Exporter.Internals.TransmitFromStorageHandler")!;
        FieldInfo eagerDrain = handlerType.GetField("DisableEagerDrainForTesting", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo shutdownDrain = handlerType.GetField("DisableShutdownDrainForTesting", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool originalEagerDrain = (bool)eagerDrain.GetValue(null)!;
        bool originalShutdownDrain = (bool)shutdownDrain.GetValue(null)!;

        try
        {
            TelemetryExportSettings settings = new(
                "InstrumentationKey=11111111-1111-1111-1111-111111111111",
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            using TelemetryPipeline pipeline = new TelemetryPipelineFactory().CreateCommandPipeline(settings);

            eagerDrain.GetValue(null).Should().Be(true);
            shutdownDrain.GetValue(null).Should().Be(true);
        }
        finally
        {
            eagerDrain.SetValue(null, originalEagerDrain);
            shutdownDrain.SetValue(null, originalShutdownDrain);
        }
    }

    [Fact]
    public void CreateUploadSession_ConfiguresBoundedStorageDrain()
    {
        TelemetryExportSettings settings = new(
            "InstrumentationKey=11111111-1111-1111-1111-111111111111",
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        TelemetryPipelineFactory factory = new();

        try
        {
            using ITelemetryUploadSession session = factory.CreateUploadSession(settings);

            AppContext.GetData(TelemetryPipelineFactory.ShutdownDrainBudgetSwitch)
                .Should().Be(TelemetryPipelineFactory.UploadDrainBudgetMilliseconds);
            AppContext.TryGetSwitch(TelemetryPipelineFactory.PersistOnForceFlushSwitch, out bool persistOnForceFlush).Should().BeTrue();
            persistOnForceFlush.Should().BeTrue();
        }
        finally
        {
            AppContext.SetData(TelemetryPipelineFactory.ShutdownDrainBudgetSwitch, 0);
            AppContext.SetSwitch(TelemetryPipelineFactory.PersistOnForceFlushSwitch, false);
        }
    }
}
