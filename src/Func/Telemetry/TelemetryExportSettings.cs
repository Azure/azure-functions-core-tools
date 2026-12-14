// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Where and how CLI telemetry is exported. Only exists when telemetry is configured and the user has not opted out.
/// </summary>
/// <param name="ConnectionString">The Azure Monitor connection string.</param>
/// <param name="StorageDirectory">
/// The exporter offline storage root. Shared by every CLI process so the background uploader can
/// send what short-lived commands persisted.
/// </param>
internal sealed record TelemetryExportSettings(string ConnectionString, string StorageDirectory)
{
    public const string StorageDirectoryName = "telemetry";

    /// <summary>
    /// Gets the cross-process lock held by the running background uploader.
    /// </summary>
    /// <remarks>
    /// The extension avoids <c>.blob</c>/<c>.lock</c>, which the exporter's storage provider owns.
    /// </remarks>
    public string UploaderLockPath => Path.Combine(StorageDirectory, ".uploader-mutex");

    /// <summary>
    /// Resolves settings from the current process environment, or <c>null</c> when telemetry is disabled.
    /// </summary>
    public static TelemetryExportSettings? Resolve()
    {
        return Create(
            Constants.TelemetryConnectionString,
            Environment.GetEnvironmentVariable(Constants.TelemetryOptOutEnvVar),
            Environment.GetEnvironmentVariable(Constants.LegacyTelemetryOptOutEnvVar),
            Abstractions.Common.FuncHomeResolver.Resolve());
    }

    /// <summary>
    /// Evaluates the configured connection string, opt-out values, and CLI home without reading process state.
    /// </summary>
    internal static TelemetryExportSettings? Create(
        string? configuredConnectionString,
        string? optOutValue,
        string? legacyOptOutValue,
        string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);

        return CliTelemetry.TryGetConnectionString(
            configuredConnectionString,
            optOutValue,
            legacyOptOutValue,
            out string? connectionString)
            ? new TelemetryExportSettings(connectionString, Path.Combine(home, StorageDirectoryName))
            : null;
    }
}
