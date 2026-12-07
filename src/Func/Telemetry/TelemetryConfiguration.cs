// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;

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

internal interface IIngestionEndpointResolver
{
    public string Resolve(string connectionString);
}

internal sealed class IngestionEndpointResolver(HttpClient httpClient, TimeProvider timeProvider) : IIngestionEndpointResolver
{
    private const string GlobalIngestionHost = "dc.services.visualstudio.com";
    private const string TrustedRegionalHostSuffix = ".applicationinsights.azure.com";
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public string Resolve(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        string? configuredEndpoint = GetValue(connectionString, "IngestionEndpoint");
        if (!Uri.TryCreate(configuredEndpoint, UriKind.Absolute, out Uri? endpoint)
            || !string.Equals(endpoint.Host, GlobalIngestionHost, StringComparison.OrdinalIgnoreCase))
        {
            return connectionString;
        }

        string? configuredKey = GetValue(connectionString, "InstrumentationKey");
        if (!Guid.TryParse(configuredKey, out Guid instrumentationKey))
        {
            throw new InvalidOperationException("The global ingestion endpoint requires a valid instrumentation key.");
        }

        Uri redirect = ResolveRedirect(endpoint, instrumentationKey);
        return ReplaceValue(connectionString, "IngestionEndpoint", redirect.GetLeftPart(UriPartial.Authority) + "/");
    }

    private Uri ResolveRedirect(Uri endpoint, Guid instrumentationKey)
    {
        Uri requestUri = new(endpoint, "v2.1/track");
        string timestamp = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
        string content =
            "{\"name\":\"Microsoft.ApplicationInsights.Event\",\"time\":\""
            + timestamp
            + "\",\"sampleRate\":0,\"iKey\":\""
            + instrumentationKey.ToString("D")
            + "\",\"data\":{\"baseType\":\"EventData\",\"baseData\":{\"ver\":2,"
            + "\"name\":\"azure-functions-cli-endpoint-resolution\",\"properties\":{},\"measurements\":{}}}}";
        using HttpRequestMessage request = new(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage response = _httpClient.Send(request, HttpCompletionOption.ResponseHeadersRead);
        if (response.IsSuccessStatusCode)
        {
            return endpoint;
        }

        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            || response.StatusCode >= HttpStatusCode.InternalServerError)
        {
            throw new HttpRequestException(
                $"The global ingestion endpoint returned transient HTTP {(int)response.StatusCode}.",
                inner: null,
                response.StatusCode);
        }

        Uri? location = response.Headers.Location;
        if (response.StatusCode is not HttpStatusCode.TemporaryRedirect and not HttpStatusCode.PermanentRedirect
            || location is null)
        {
            throw new InvalidOperationException(
                $"The global ingestion endpoint returned HTTP {(int)response.StatusCode} without a trusted redirect.");
        }

        Uri redirect = location.IsAbsoluteUri ? location : new Uri(endpoint, location);
        if (!string.Equals(redirect.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !redirect.Host.EndsWith(TrustedRegionalHostSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The global ingestion endpoint returned an untrusted redirect.");
        }

        return redirect;
    }

    private static string? GetValue(string connectionString, string key)
    {
        foreach (string segment in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = segment.IndexOf('=');
            if (separator > 0 && string.Equals(segment[..separator], key, StringComparison.OrdinalIgnoreCase))
            {
                return segment[(separator + 1)..].Trim();
            }
        }

        return null;
    }

    private static string ReplaceValue(string connectionString, string key, string value)
    {
        string[] segments = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int index = 0; index < segments.Length; index++)
        {
            int separator = segments[index].IndexOf('=');
            if (separator > 0 && string.Equals(segments[index][..separator], key, StringComparison.OrdinalIgnoreCase))
            {
                segments[index] = $"{segments[index][..separator]}={value}";
                return string.Join(';', segments);
            }
        }

        throw new InvalidOperationException("The connection string does not contain an ingestion endpoint.");
    }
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
