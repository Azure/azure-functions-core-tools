// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;

namespace Azure.Functions.Cli.Telemetry;

internal static class TelemetryConfiguration
{
    public const string DisableStatsbeatEnvironmentVariable = "APPLICATIONINSIGHTS_STATSBEAT_DISABLED";
    public const string DisableSdkStatsEnvironmentVariable = "APPLICATIONINSIGHTS_SDKSTATS_DISABLED";
    public const string CloudRoleNameEnvironmentVariable = "APPLICATIONINSIGHTS_CLOUD_ROLE_NAME";
    public const string CloudRoleInstanceEnvironmentVariable = "APPLICATIONINSIGHTS_CLOUD_ROLE_INSTANCE";
    public const string ComponentVersionEnvironmentVariable = "APPLICATIONINSIGHTS_COMPONENT_VERSION";
    public const string OptOutEnvironmentVariable = "FUNC_CLI_TELEMETRY_OPTOUT";
    public const string LegacyOptOutEnvironmentVariable = "FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT";
    public const string EmptyInstrumentationKey = "00000000-0000-0000-0000-000000000000";

    private static readonly HashSet<string> _optOutFalseSentinels =
        [with(StringComparer.OrdinalIgnoreCase), "no", "n", "0", "false", "off"];

    public static bool TryGetConnectionString(
        string? key,
        string? optOutValue,
        string? legacyOptOutValue,
        [NotNullWhen(true)] out string? connectionString)
    {
        connectionString = null;

        if (string.IsNullOrEmpty(key) || key == EmptyInstrumentationKey)
        {
            return false;
        }

        if (IsOptedOut(optOutValue) || IsOptedOut(legacyOptOutValue))
        {
            return false;
        }

        connectionString = $"InstrumentationKey={key}";
        return true;
    }

    public static bool HasApplicationIdentity(string? cloudRoleName, string? cloudRoleInstance, string? componentVersion) =>
        !string.IsNullOrEmpty(cloudRoleName)
        || !string.IsNullOrEmpty(cloudRoleInstance)
        || !string.IsNullOrEmpty(componentVersion);

    private static bool IsOptedOut(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return !_optOutFalseSentinels.Contains(value.Trim());
    }
}
