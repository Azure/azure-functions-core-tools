// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Telemetry;
using Azure.Monitor.OpenTelemetry.Exporter;

namespace Azure.Functions.Cli.Tests.Telemetry;

[Collection(TelemetryPipelineAppContextCollection.Name)]
public class TelemetryPipelineFactoryTests
{
    private const string ConnectionString =
        "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/";

    [Fact]
    public void ConfigureExporter_ConfiguresCliOnlyExport()
    {
        using TempDirectory storage = new PhysicalFileSystem().CreateTempDirectory();
        TelemetryExportSettings settings = new(ConnectionString, storage.Path);
        AzureMonitorExporterOptions options = new();

        TelemetryPipelineFactory.ConfigureExporter(options, settings);

        options.ConnectionString.Should().Be(settings.ConnectionString);
        options.StorageDirectory.Should().Be(settings.StorageDirectory);
        options.EnablePerformanceCounters.Should().BeFalse();
        options.EnableStandardMetrics.Should().BeFalse();
    }

    [Fact]
    public void Constructor_ConfiguresForegroundShutdownToPersistWithoutWaiting()
    {
        _ = new TelemetryPipelineFactory();

        AppContext.GetData(TelemetryPipelineFactory.ShutdownDrainBudgetSwitch).Should().Be(0);
    }

    [Fact]
    public void CreateCommandPipeline_DisablesExporterBackgroundDrains()
    {
        using TempDirectory storage = new PhysicalFileSystem().CreateTempDirectory();
        Type handlerType = typeof(AzureMonitorExporterOptions).Assembly.GetType(
            "Azure.Monitor.OpenTelemetry.Exporter.Internals.TransmitFromStorageHandler")!;
        FieldInfo eagerDrain = handlerType.GetField("DisableEagerDrainForTesting", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo shutdownDrain = handlerType.GetField("DisableShutdownDrainForTesting", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool originalEagerDrain = (bool)eagerDrain.GetValue(null)!;
        bool originalShutdownDrain = (bool)shutdownDrain.GetValue(null)!;

        try
        {
            TelemetryExportSettings settings = new(ConnectionString, storage.Path);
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
        using TempDirectory storage = new PhysicalFileSystem().CreateTempDirectory();
        TelemetryExportSettings settings = new(ConnectionString, storage.Path);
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

[CollectionDefinition(Name)]
public sealed class TelemetryPipelineAppContextCollection
{
    public const string Name = "Telemetry pipeline AppContext";
}
