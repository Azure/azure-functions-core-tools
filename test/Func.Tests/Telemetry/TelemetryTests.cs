// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Net;
using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryTests
{
    private const string ConnectionString =
        "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://west.example/";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(TelemetryConfiguration.EmptyConnectionString)]
    public void TryGetConnectionString_UnconfiguredValue_ReturnsFalse(string? configuredValue)
    {
        bool result = CliTelemetry.TryGetConnectionString(configuredValue, null, null, out var connectionString);

        result.Should().BeFalse();
        connectionString.Should().BeNull();
    }

    public class WorkloadBootTelemetryTests
    {
        [Fact]
        public void Record_CompletedWorkloadRegistration_StoresHandoffValues()
        {
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            WorkloadBootTelemetry telemetry = new();

            telemetry.Record(startedAt, durationMilliseconds: 42, workloadCount: 3, errorType: "failure");

            telemetry.HasValue.Should().BeTrue();
            telemetry.StartTimeUtc.Should().Be(startedAt);
            telemetry.DurationMilliseconds.Should().Be(42);
            telemetry.WorkloadCount.Should().Be(3);
            telemetry.ErrorType.Should().Be("failure");
        }

        public class IngestionEndpointResolverTests
        {
            [Fact]
            public void Resolve_GlobalEndpoint_ReplacesItWithTrustedRegionalRedirect()
            {
                StubHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                {
                    Headers =
                    {
                        Location = new Uri("https://westus-0.in.applicationinsights.azure.com/v2.1/track"),
                    },
                });
                using HttpClient client = new(handler);
                IngestionEndpointResolver resolver = new(client, TimeProvider.System);
                string connectionString =
                    "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://dc.services.visualstudio.com/;ApplicationId=app";

                string result = resolver.Resolve(connectionString);

                result.Should().Be(
                    "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/;ApplicationId=app");
                handler.RequestCount.Should().Be(1);
            }

            [Fact]
            public void Resolve_GlobalEndpointWithUntrustedRedirect_Throws()
            {
                StubHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                {
                    Headers =
                    {
                        Location = new Uri("https://example.com/v2.1/track"),
                    },
                });
                using HttpClient client = new(handler);
                IngestionEndpointResolver resolver = new(client, TimeProvider.System);

                Action act = () => resolver.Resolve(
                    "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://dc.services.visualstudio.com/");

                act.Should().Throw<InvalidOperationException>().WithMessage("*untrusted redirect*");
            }

            [Theory]
            [InlineData(HttpStatusCode.RequestTimeout)]
            [InlineData(HttpStatusCode.TooManyRequests)]
            [InlineData(HttpStatusCode.ServiceUnavailable)]
            public void Resolve_GlobalEndpointWithTransientFailure_ThrowsHttpRequestException(HttpStatusCode statusCode)
            {
                StubHttpMessageHandler handler = new(_ => new HttpResponseMessage(statusCode));
                using HttpClient client = new(handler);
                IngestionEndpointResolver resolver = new(client, TimeProvider.System);

                Action act = () => resolver.Resolve(
                    "InstrumentationKey=11111111-1111-1111-1111-111111111111;IngestionEndpoint=https://dc.services.visualstudio.com/");

                act.Should().Throw<HttpRequestException>()
                    .Which.StatusCode.Should().Be(statusCode);
            }

            [Fact]
            public void Resolve_RegionalEndpoint_DoesNotSendProbe()
            {
                StubHttpMessageHandler handler = new(_ => throw new InvalidOperationException("A regional endpoint must not be probed."));
                using HttpClient client = new(handler);
                IngestionEndpointResolver resolver = new(client, TimeProvider.System);

                string result = resolver.Resolve(ConnectionString);

                result.Should().Be(ConnectionString);
                handler.RequestCount.Should().Be(0);
            }

            private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
                : HttpMessageHandler
            {
                private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory =
                    responseFactory ?? throw new ArgumentNullException(nameof(responseFactory));

                public int RequestCount { get; private set; }

                protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    RequestCount++;
                    return _responseFactory(request);
                }

                protected override Task<HttpResponseMessage> SendAsync(
                    HttpRequestMessage request,
                    CancellationToken cancellationToken) =>
                    Task.FromResult(Send(request, cancellationToken));
            }
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void TryGetConnectionString_OptOutUnsetOrEmpty_ReturnsConnectionString(string? optOutValue, string? legacyOptOutValue)
    {
        bool result = CliTelemetry.TryGetConnectionString(ConnectionString, optOutValue, legacyOptOutValue, out var connectionString);

        result.Should().BeTrue();
        connectionString.Should().Be(ConnectionString);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData(null, "0")]
    [InlineData("false", null)]
    [InlineData(null, "false")]
    [InlineData("no", null)]
    [InlineData(null, "no")]
    [InlineData("n", null)]
    [InlineData(null, "n")]
    [InlineData("off", null)]
    [InlineData(null, "off")]
    [InlineData("FALSE", null)]
    [InlineData(null, "FALSE")]
    [InlineData("OfF", null)]
    [InlineData(null, "OfF")]
    [InlineData("  off  ", null)]
    [InlineData(null, "  off  ")]
    [InlineData("false", "off")]
    public void TryGetConnectionString_OptOutFalseSentinels_ReturnsConnectionString(string? optOutValue, string? legacyOptOutValue)
    {
        bool result = CliTelemetry.TryGetConnectionString(ConnectionString, optOutValue, legacyOptOutValue, out var connectionString);

        result.Should().BeTrue();
        connectionString.Should().Be(ConnectionString);
    }

    [Fact]
    public void TryGetConnectionString_TabAndNewlinePaddedFalseSentinels_ReturnsConnectionString()
    {
        bool result = CliTelemetry.TryGetConnectionString(ConnectionString, "\tFALSE\n", "\r\nOff\t", out var connectionString);

        result.Should().BeTrue();
        connectionString.Should().Be(ConnectionString);
    }

    [Theory]
    [InlineData("1", null)]
    [InlineData(null, "1")]
    [InlineData("true", null)]
    [InlineData(null, "true")]
    [InlineData("yes", null)]
    [InlineData(null, "yes")]
    [InlineData("on", null)]
    [InlineData(null, "on")]
    [InlineData("anything-else", null)]
    [InlineData(null, "anything-else")]
    [InlineData(" ", null)]
    [InlineData(null, " ")]
    public void TryGetConnectionString_OptOutTruthyValues_ReturnsFalse(string? optOutValue, string? legacyOptOutValue)
    {
        bool result = CliTelemetry.TryGetConnectionString(ConnectionString, optOutValue, legacyOptOutValue, out var connectionString);

        result.Should().BeFalse();
        connectionString.Should().BeNull();
    }

    [Theory]
    [InlineData("true", "off")]
    [InlineData("off", "true")]
    [InlineData("true", "true")]
    public void TryGetConnectionString_EitherVariableOptsOut_ReturnsFalse(string optOutValue, string legacyOptOutValue)
    {
        bool result = CliTelemetry.TryGetConnectionString(ConnectionString, optOutValue, legacyOptOutValue, out var connectionString);

        result.Should().BeFalse();
        connectionString.Should().BeNull();
    }

    [Fact]
    public void RecordCommand_NoListener_DoesNotThrow()
    {
        // Metric instruments record nothing when no MeterListener is wired up.
        CliTelemetry.Metric.RecordCommand("test", exitCode: 0, durationMs: 100);
        CliTelemetry.Metric.RecordCommand("test", exitCode: 1, durationMs: 50);
    }

    [Fact]
    public void StartCommandActivity_WithListener_UsesFixedOperationName()
    {
        // The activity is started before the command path is known, so it
        // gets a stable operation name and no cli.command.name tag yet.
        using var listener = SubscribeListener();

        using var activity = CliTelemetry.Trace.StartCommandActivity();
        activity.Should().NotBeNull();

        activity.OperationName.Should().Be(ActivityExtensions.CommandActivityName);
        activity.Kind.Should().Be(ActivityKind.Internal);
        activity.GetTagItem(TelemetryConventions.CliCommandName).Should().BeNull();
    }

    [Fact]
    public void SetCommandName_AppliesDisplayNameAndTag()
    {
        using var listener = SubscribeListener();

        using var activity = CliTelemetry.Trace.StartCommandActivity();
        activity.Should().NotBeNull();

        activity.SetCommandName("workload install");

        activity.DisplayName.Should().Be("workload install");
        activity.GetTagItem(TelemetryConventions.CliCommandName).Should().Be("workload install");
        // Operation name (fixed at creation) is left alone — only DisplayName moves.
        activity.OperationName.Should().Be(ActivityExtensions.CommandActivityName);
    }

    [Fact]
    public void SetCommandName_LastValueWins()
    {
        // Defensive: tag should reflect the most recent name in case a future
        // caller resolves the command in stages.
        using var listener = SubscribeListener();

        using var activity = CliTelemetry.Trace.StartCommandActivity();
        activity.Should().NotBeNull();

        activity.SetCommandName("workload");
        activity.SetCommandName("workload install");

        activity.DisplayName.Should().Be("workload install");
        activity.GetTagItem(TelemetryConventions.CliCommandName).Should().Be("workload install");
    }

    [Fact]
    public void Fail_RecordsExceptionTypeAndSetsErrorStatus()
    {
        using var listener = SubscribeListener();

        using var activity = CliTelemetry.Trace.StartCommandActivity();
        activity.Should().NotBeNull();

        var ex = new InvalidOperationException("boom");
        activity.Fail(ex);

        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.StatusDescription.Should().Be("boom");
        activity.Events.Should().ContainSingle();
    }

    [Fact]
    public void CreateResourceBuilder_IncludesServiceAndOsAttributes()
    {
        var resource = CliTelemetry.CreateResourceBuilder().Build();
        var attrs = resource.Attributes.ToDictionary(kv => kv.Key, kv => kv.Value);

        attrs["service.name"].Should().Be(CliTelemetry.SourceName);
        attrs["service.version"].Should().Be(CliTelemetry.CliVersion);
        attrs.ContainsKey("os.type").Should().BeTrue();
        attrs.ContainsKey("os.architecture").Should().BeTrue();
        attrs.ContainsKey("process.runtime.description").Should().BeTrue();
    }

    private static ActivityListener SubscribeListener()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == CliTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
