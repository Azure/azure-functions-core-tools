// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Telemetry;
using Azure.Functions.Cli.TelemetryUploader;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

string? configuredConnectionString = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<TelemetryConnectionStringAttribute>()
    ?.Value;
if (!TelemetryConfiguration.TryGetConnectionString(
    configuredConnectionString,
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

string storageDirectory = TelemetryStoragePath.CreatePartition(telemetryRoot, connectionString);
string lockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, connectionString, "drain");
string exporterStorageDirectory = Path.Combine(storageDirectory, "exporter");

// The helper is an isolated process. Remove application-owned resource overrides
// before constructing exporters so CLI telemetry cannot inherit app attribution.
Environment.SetEnvironmentVariable(TelemetryConfiguration.CloudRoleNameEnvironmentVariable, null);
Environment.SetEnvironmentVariable(TelemetryConfiguration.CloudRoleInstanceEnvironmentVariable, null);
Environment.SetEnvironmentVariable(TelemetryConfiguration.ComponentVersionEnvironmentVariable, null);
Environment.SetEnvironmentVariable(TelemetryConfiguration.OtelResourceAttributesEnvironmentVariable, null);
Environment.SetEnvironmentVariable(TelemetryConfiguration.OtelServiceNameEnvironmentVariable, null);
Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", bool.TrueString);
Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_SDKSTATS_DISABLED", bool.TrueString);

ServiceCollection services = new();
services.AddSingleton(TimeProvider.System);
services.AddSingleton<ITelemetryStorage, TelemetryStorage>();
services.AddSingleton<ITelemetryFileLock, TelemetryFileLock>();
services.AddSingleton(new HttpClient(new HttpClientHandler
{
    AllowAutoRedirect = false,
})
{
    Timeout = TimeSpan.FromSeconds(5),
});
services.AddSingleton<IIngestionEndpointResolver, IngestionEndpointResolver>();
services.AddSingleton<ITelemetryBatchExporterFactory>(provider =>
    new AzureMonitorTelemetryExporterFactory(
        connectionString,
        exporterStorageDirectory,
        provider.GetRequiredService<IIngestionEndpointResolver>()));
services.AddOptions<TelemetryStorageOptions>().Configure(options =>
{
    options.StorageDirectory = storageDirectory;
    options.LockFilePath = lockFilePath;
});
services.AddSingleton<TelemetryUploader>();

using ServiceProvider serviceProvider = services.BuildServiceProvider();
TelemetryUploader uploader = serviceProvider.GetRequiredService<TelemetryUploader>();
await uploader.DrainAsync(CancellationToken.None);
return 0;
