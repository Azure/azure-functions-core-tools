// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.InteropServices;
using Azure.Functions.Cli.Common;
using OpenTelemetry.Resources;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Holds the singleton <see cref="ActivitySource"/> and <see cref="Meter"/>
/// used to emit CLI telemetry, and exposes the resource attributes that all
/// spans and metrics share.
/// </summary>
/// <remarks>
/// No OpenTelemetry SDK is wired up here. <c>Program.cs</c> builds the Azure
/// Monitor pipeline only when telemetry is enabled; otherwise no listener is
/// subscribed and the .NET diagnostic APIs are effectively no-ops, so call
/// sites stay free of opt-out branches.
/// </remarks>
internal static class CliTelemetry
{
    private const int ConnectionStringMaxLength = 4096;

    /// <summary>
    /// OTel source / service name. Lowercase, dotted form to match the
    /// convention used by the Functions host (<c>azure.functions.host</c>).
    /// </summary>
    public const string SourceName = "azure.functions.cli";

    public static readonly string CliVersion = ResolveCliVersion();

    public static readonly ActivitySource Trace = new(SourceName, CliVersion);

    public static readonly Meter Metric = new(SourceName, CliVersion);

    /// <summary>
    /// Returns the OS / runtime attributes that should be applied to the OTel
    /// resource (in addition to <c>service.name</c> / <c>service.version</c>,
    /// which are added via <c>AddService</c>).
    /// </summary>
    public static IEnumerable<KeyValuePair<string, object>> GetResourceAttributes()
    {
        return
        [
            new(TelemetryConventions.OsType, RuntimeInformation.OSDescription),
            new(TelemetryConventions.OsArchitecture, RuntimeInformation.OSArchitecture.ToString()),
            new(TelemetryConventions.ProcessRuntimeDescription, RuntimeInformation.FrameworkDescription),
        ];
    }

    /// <summary>
    /// Builds a standalone <see cref="ResourceBuilder"/> with the same
    /// service/OS/runtime attributes used by the live exporters. Intended
    /// for tests and tooling that need the resource without going through
    /// the host.
    /// </summary>
    public static ResourceBuilder CreateResourceBuilder()
    {
        return ResourceBuilder.CreateEmpty()
            .AddService(serviceName: SourceName, serviceVersion: CliVersion)
            .AddAttributes(GetResourceAttributes());
    }

    private static readonly HashSet<string> _optOutFalseSentinels =
        [with(StringComparer.OrdinalIgnoreCase), "no", "n", "0", "false", "off"];

    /// <summary>
    /// Returns the Azure Monitor connection string when telemetry is configured and neither opt-out
    /// value is set, without reading process state.
    /// </summary>
    internal static bool TryGetConnectionString(
        string? configuredConnectionString,
        string? optOutValue,
        string? legacyOptOutValue,
        [NotNullWhen(true)] out string? connectionString)
    {
        connectionString = null;

        if (!IsValidConnectionString(configuredConnectionString))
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

    private static bool IsValidConnectionString([NotNullWhen(true)] string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Length > ConnectionStringMaxLength)
        {
            return false;
        }

        string[] segments = connectionString.Split(';');
        Dictionary<string, string> values = new(segments.Length, StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            if (string.IsNullOrWhiteSpace(segment))
            {
                if (index == segments.Length - 1)
                {
                    continue;
                }

                return false;
            }

            int separator = segment.IndexOf('=');
            if (separator <= 0 || separator == segment.Length - 1)
            {
                return false;
            }

            string key = segment[..separator].Trim();
            string value = segment[(separator + 1)..].Trim();
            if (key.Length == 0 || value.Length == 0 || !values.TryAdd(key, value))
            {
                return false;
            }
        }

        return values.TryGetValue("InstrumentationKey", out string? instrumentationKey)
            && Guid.TryParseExact(instrumentationKey, "D", out Guid parsedKey)
            && parsedKey != Guid.Empty
            && values.TryGetValue("IngestionEndpoint", out string? ingestionEndpoint)
            && Uri.TryCreate(ingestionEndpoint, UriKind.Absolute, out Uri? endpoint)
            && endpoint.Scheme == Uri.UriSchemeHttps;
    }

    private static bool IsOptedOut(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        // Explicit "off" sentinels mean the user has not opted out;
        // anything else (including unrecognized values) is treated as
        // opt-out, so we fail safe toward not collecting telemetry.
        return !_optOutFalseSentinels.Contains(value.Trim());
    }

    private static string ResolveCliVersion()
    {
        return typeof(CliTelemetry).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "unknown";
    }
}
