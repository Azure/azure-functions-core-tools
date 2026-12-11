// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.InteropServices;
using OpenTelemetry.Resources;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Holds the singleton <see cref="ActivitySource"/> and <see cref="Meter"/>
/// used to emit CLI telemetry, and exposes the resource attributes that all
/// spans and metrics share.
/// </summary>
internal static class CliTelemetry
{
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
    public static IEnumerable<KeyValuePair<string, object>> GetResourceAttributes(string installationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        return
        [
            new(TelemetryConventions.OsType, RuntimeInformation.OSDescription),
            new(TelemetryConventions.OsArchitecture, RuntimeInformation.OSArchitecture.ToString()),
            new(TelemetryConventions.ProcessRuntimeDescription, RuntimeInformation.FrameworkDescription),
            new(TelemetryResourceAttributes.InstallationId, installationId),
        ];
    }

    /// <summary>
    /// Builds a standalone <see cref="ResourceBuilder"/> with the same
    /// service/OS/runtime attributes used by the live exporters. Intended
    /// for tests and tooling that need the resource without going through
    /// the host.
    /// </summary>
    public static ResourceBuilder CreateResourceBuilder(string installationId)
    {
        return ResourceBuilder.CreateEmpty()
            .AddService(serviceName: SourceName, serviceVersion: CliVersion)
            .AddAttributes(GetResourceAttributes(installationId));
    }

    private static string ResolveCliVersion()
    {
        return typeof(CliTelemetry).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "unknown";
    }
}
