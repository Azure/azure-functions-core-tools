// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryStorageOptions
{
    public string StorageDirectory { get; set; } = string.Empty;

    public string FuncHomeDirectory { get; set; } = string.Empty;

    public string LockFilePath { get; set; } = string.Empty;

    public string LaunchLockFilePath { get; set; } = string.Empty;

    public string SourceUploaderExecutablePath { get; set; } = string.Empty;

    public string RunnerDirectory { get; set; } = string.Empty;

    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumRuntime { get; set; } = TimeSpan.FromMinutes(5);

    public int MaximumBatchSize { get; set; } = 512;
}

internal static class TelemetryConfiguration
{
    public const string CloudRoleNameEnvironmentVariable = "APPLICATIONINSIGHTS_CLOUD_ROLE_NAME";
    public const string CloudRoleInstanceEnvironmentVariable = "APPLICATIONINSIGHTS_CLOUD_ROLE_INSTANCE";
    public const string ComponentVersionEnvironmentVariable = "APPLICATIONINSIGHTS_COMPONENT_VERSION";
    public const string OtelResourceAttributesEnvironmentVariable = "OTEL_RESOURCE_ATTRIBUTES";
    public const string OtelServiceNameEnvironmentVariable = "OTEL_SERVICE_NAME";
    public const string OptOutEnvironmentVariable = "FUNC_CLI_TELEMETRY_OPTOUT";
    public const string LegacyOptOutEnvironmentVariable = "FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT";
    public const string EmptyConnectionString =
        "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://dc.services.visualstudio.com/";

    private static readonly HashSet<string> _optOutFalseSentinels =
        [with(StringComparer.OrdinalIgnoreCase), "no", "n", "0", "false", "off"];

    public static bool TryGetConnectionString(
        string? configuredConnectionString,
        string? optOutValue,
        string? legacyOptOutValue,
        [NotNullWhen(true)] out string? connectionString)
    {
        connectionString = null;

        if (string.IsNullOrWhiteSpace(configuredConnectionString)
            || string.Equals(configuredConnectionString, EmptyConnectionString, StringComparison.Ordinal))
        {
            return false;
        }

        if (IsOptedOut(optOutValue) || IsOptedOut(legacyOptOutValue))
        {
            return false;
        }

        connectionString = configuredConnectionString;
        return true;
    }

    private static bool IsOptedOut(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return !_optOutFalseSentinels.Contains(value.Trim());
    }
}
