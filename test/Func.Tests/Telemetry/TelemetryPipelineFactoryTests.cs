// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Telemetry;
using Azure.Monitor.OpenTelemetry.Exporter;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryPipelineFactoryTests
{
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
            TelemetryExportSettings settings = new("InstrumentationKey=11111111-1111-1111-1111-111111111111", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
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
}
