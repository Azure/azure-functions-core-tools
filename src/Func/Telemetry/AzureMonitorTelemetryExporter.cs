// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Azure.Functions.Cli.Telemetry;

internal interface ITelemetryBatchSender : IDisposable
{
    public TelemetrySendResult Export(TelemetryRecord record, CancellationToken cancellationToken);
}

internal enum TelemetrySendResult
{
    Succeeded,
    RetryableFailure,
    PermanentlyRejected,
}

internal interface ITelemetryBatchSenderFactory
{
    public ITelemetryBatchSender Create();
}

internal sealed class AzureMonitorTelemetryExporterFactory(
    TelemetryOptions options,
    IIngestionEndpointResolver endpointResolver,
    ITelemetryInstallation installation,
    HttpClient httpClient) : ITelemetryBatchSenderFactory
{
    private readonly TelemetryOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly IIngestionEndpointResolver _endpointResolver =
        endpointResolver ?? throw new ArgumentNullException(nameof(endpointResolver));
    private readonly ITelemetryInstallation _installation = installation ?? throw new ArgumentNullException(nameof(installation));
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public ITelemetryBatchSender Create()
    {
        string connectionString = _endpointResolver.Resolve(_options.ConnectionString);
        string installationId = _installation.GetOrCreateIdentifier(_options.TelemetryRoot);
        return new AzureMonitorTelemetryExporter(connectionString, installationId, _httpClient);
    }
}

internal sealed class AzureMonitorTelemetryExporter : ITelemetryBatchSender
{
    private const string RoleName = "azure.functions.cli";
    private readonly string _instrumentationKey;
    private readonly string _installationId;
    private readonly HttpClient _httpClient;
    private readonly Uri _trackEndpoint;

    public AzureMonitorTelemetryExporter(string connectionString, string installationId, HttpClient httpClient)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _instrumentationKey = GetRequiredConnectionStringValue(connectionString, "InstrumentationKey");
        string endpoint = GetRequiredConnectionStringValue(connectionString, "IngestionEndpoint");
        if (!Guid.TryParse(_instrumentationKey, out _)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? ingestionEndpoint)
            || !string.Equals(ingestionEndpoint.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The telemetry connection string is invalid.");
        }

        _installationId = installationId;
        _trackEndpoint = new Uri(ingestionEndpoint, "v2.1/track");
    }

    public TelemetrySendResult Export(TelemetryRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        byte[] content = Serialize(record);
        using HttpRequestMessage request = new(HttpMethod.Post, _trackEndpoint)
        {
            Content = new ByteArrayContent(content),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
        {
            CharSet = Encoding.UTF8.WebName,
        };
        using HttpResponseMessage response =
            _httpClient.Send(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return TelemetrySendResult.Succeeded;
        }

        int status;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            int? itemStatus = TryGetPartialFailureStatus(response, cancellationToken);
            if (itemStatus is null)
            {
                return TelemetrySendResult.RetryableFailure;
            }

            status = itemStatus.Value;
        }
        else
        {
            status = (int)response.StatusCode;
        }

        return IsRetryable(status)
            ? TelemetrySendResult.RetryableFailure
            : TelemetrySendResult.PermanentlyRejected;
    }

    public void Dispose()
    {
    }

    private byte[] Serialize(TelemetryRecord record)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString(
                "name",
                record.SignalKind == TelemetrySignalKind.Activity
                    ? "Microsoft.ApplicationInsights.RemoteDependency"
                    : "Microsoft.ApplicationInsights.Metric");
            writer.WriteString("time", record.StartTimeUtc ?? record.CreatedAtUtc);
            writer.WriteString("iKey", _instrumentationKey);
            WriteTags(writer, record);
            writer.WritePropertyName("data");
            writer.WriteStartObject();
            writer.WriteString(
                "baseType",
                record.SignalKind == TelemetrySignalKind.Activity ? "RemoteDependencyData" : "MetricData");
            writer.WritePropertyName("baseData");
            if (record.SignalKind == TelemetrySignalKind.Activity)
            {
                WriteActivity(writer, record);
            }
            else
            {
                WriteMetric(writer, record);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();
        }

        return stream.ToArray();
    }

    private void WriteActivity(Utf8JsonWriter writer, TelemetryRecord record)
    {
        writer.WriteStartObject();
        writer.WriteNumber("ver", 2);
        writer.WriteString("id", record.SpanId);
        writer.WriteString("name", record.DisplayName ?? record.Name);
        writer.WriteString(
            "duration",
            TimeSpan.FromTicks(record.DurationTicks ?? 0).ToString("c", CultureInfo.InvariantCulture));
        writer.WriteBoolean("success", !record.IsError);
        writer.WriteString("type", "InProc");
        WriteProperties(writer, record);
        writer.WriteEndObject();
    }

    private void WriteMetric(Utf8JsonWriter writer, TelemetryRecord record)
    {
        writer.WriteStartObject();
        writer.WriteNumber("ver", 2);
        writer.WritePropertyName("metrics");
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WriteString("name", record.InstrumentName);
        if (record.LongValue is long longValue)
        {
            writer.WriteNumber("value", longValue);
        }
        else
        {
            writer.WriteNumber("value", record.DoubleValue ?? 0);
        }

        if (record.Count is > 0 and <= int.MaxValue)
        {
            writer.WriteNumber("count", record.Count.Value);
        }

        writer.WriteEndObject();
        writer.WriteEndArray();
        WriteProperties(writer, record);
        writer.WriteEndObject();
    }

    private void WriteTags(Utf8JsonWriter writer, TelemetryRecord record)
    {
        writer.WritePropertyName("tags");
        writer.WriteStartObject();
        writer.WriteString("ai.cloud.role", RoleName);
        writer.WriteString("ai.application.ver", record.ProducerVersion ?? CliTelemetry.CliVersion);
        if (record.SignalKind == TelemetrySignalKind.Activity)
        {
            writer.WriteString("ai.operation.id", record.TraceId);
            if (record.ParentSpanId is not null and not "0000000000000000")
            {
                writer.WriteString("ai.operation.parentId", record.ParentSpanId);
            }
        }

        writer.WriteEndObject();
    }

    private void WriteProperties(Utf8JsonWriter writer, TelemetryRecord record)
    {
        writer.WritePropertyName("properties");
        writer.WriteStartObject();
        if (record.SignalKind == TelemetrySignalKind.Activity)
        {
            writer.WriteString(TelemetryResourceAttributes.InstallationId, _installationId);
            writer.WriteString(TelemetryConventions.TelemetryItemId, record.ItemId);
        }

        WriteProperty(writer, TelemetryConventions.OsType, record.OsType);
        WriteProperty(writer, TelemetryConventions.OsArchitecture, record.OsArchitecture);
        WriteProperty(writer, TelemetryConventions.ProcessRuntimeDescription, record.RuntimeDescription);
        foreach (TelemetryAttribute attribute in record.Attributes)
        {
            writer.WriteString(
                attribute.Key,
                attribute.StringValue ?? attribute.LongValue?.ToString(CultureInfo.InvariantCulture));
        }

        writer.WriteEndObject();
    }

    private static void WriteProperty(Utf8JsonWriter writer, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            writer.WriteString(name, value);
        }
    }

    private static string GetRequiredConnectionStringValue(string connectionString, string key)
    {
        foreach (string segment in connectionString.Split(
                     ';',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = segment.IndexOf('=');
            if (separator > 0 && string.Equals(segment[..separator].Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                string value = segment[(separator + 1)..].Trim();
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
        }

        throw new InvalidOperationException($"The telemetry connection string does not contain {key}.");
    }

    private static int? TryGetPartialFailureStatus(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using Stream content = response.Content.ReadAsStream(cancellationToken);
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("errors", out JsonElement errors)
                && errors.ValueKind == JsonValueKind.Array
                && errors.GetArrayLength() > 0
                && errors[0].TryGetProperty("statusCode", out JsonElement status)
                && status.TryGetInt32(out int value))
            {
                return value;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static bool IsRetryable(int status) =>
        status is 401 or 403 or 408 or 429 or 439 or 500 or 502 or 503 or 504;
}
