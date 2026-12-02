// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Telemetry;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

string? instrumentationKey = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<TelemetryInstrumentationKeyAttribute>()
    ?.Value;
if (instrumentationKey is null
    || TelemetryConfiguration.HasApplicationIdentity(
        Environment.GetEnvironmentVariable(TelemetryConfiguration.CloudRoleNameEnvironmentVariable),
        Environment.GetEnvironmentVariable(TelemetryConfiguration.CloudRoleInstanceEnvironmentVariable),
        Environment.GetEnvironmentVariable(TelemetryConfiguration.ComponentVersionEnvironmentVariable))
    || !TelemetryConfiguration.TryGetConnectionString(
    instrumentationKey,
    Environment.GetEnvironmentVariable(TelemetryConfiguration.OptOutEnvironmentVariable),
    Environment.GetEnvironmentVariable(TelemetryConfiguration.LegacyOptOutEnvironmentVariable),
    out string? connectionString))
{
    return 0;
}

TelemetryDirectoryProvider directories = new();
if (!directories.TryCreateRoot(out string? telemetryRoot))
{
    return 0;
}

string storageDirectory = TelemetryStoragePath.CreatePartition(telemetryRoot, instrumentationKey);
string lockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, instrumentationKey);
string? statsbeatDisabled = Environment.GetEnvironmentVariable(TelemetryConfiguration.DisableStatsbeatEnvironmentVariable);
string? sdkStatsDisabled = Environment.GetEnvironmentVariable(TelemetryConfiguration.DisableSdkStatsEnvironmentVariable);
Environment.SetEnvironmentVariable(TelemetryConfiguration.DisableStatsbeatEnvironmentVariable, bool.TrueString);
Environment.SetEnvironmentVariable(TelemetryConfiguration.DisableSdkStatsEnvironmentVariable, bool.TrueString);
TracerProvider? tracerProvider = null;
MeterProvider? meterProvider = null;
try
{
    TelemetryExporterConfiguration.ConfigureUploaderProcess();
    tracerProvider = Sdk.CreateTracerProviderBuilder()
        .AddSource("azure.functions.cli")
        .AddAzureMonitorTraceExporter(options =>
            TelemetryExporterConfiguration.Configure(options, connectionString, storageDirectory))
        .Build();
    meterProvider = Sdk.CreateMeterProviderBuilder()
        .AddMeter("azure.functions.cli")
        .AddAzureMonitorMetricExporter(options =>
            TelemetryExporterConfiguration.Configure(options, connectionString, storageDirectory))
        .Build();
}
catch
{
    tracerProvider?.Dispose();
    meterProvider?.Dispose();
    throw;
}
finally
{
    Environment.SetEnvironmentVariable(TelemetryConfiguration.DisableStatsbeatEnvironmentVariable, statsbeatDisabled);
    Environment.SetEnvironmentVariable(TelemetryConfiguration.DisableSdkStatsEnvironmentVariable, sdkStatsDisabled);
}

ServiceCollection services = new();
services.AddSingleton(TimeProvider.System);
services.AddSingleton<ITelemetryStorage, TelemetryStorage>();
services.AddSingleton<ITelemetryFileLock, TelemetryFileLock>();
services.AddOptions<TelemetryStorageOptions>().Configure(options =>
{
    options.StorageDirectory = storageDirectory;
    options.LockFilePath = lockFilePath;
});
services.AddSingleton<TelemetryUploader>();

using ServiceProvider serviceProvider = services.BuildServiceProvider();
ITelemetryFileLock fileLock = serviceProvider.GetRequiredService<ITelemetryFileLock>();
IDisposable? lease = fileLock.TryAcquire(lockFilePath);
if (lease is null)
{
    return 0;
}

using (tracerProvider)
using (meterProvider)
{
    TelemetryUploader uploader = serviceProvider.GetRequiredService<TelemetryUploader>();
    await uploader.DrainAsync(lease, CancellationToken.None);
}

return 0;
