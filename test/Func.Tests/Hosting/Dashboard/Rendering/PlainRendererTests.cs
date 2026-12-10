// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.Dashboard;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Hosting.Events;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace Azure.Functions.Cli.Tests.Hosting.Dashboard.Rendering;

public class PlainRendererTests
{
    [Fact]
    public async Task HttpFunctionRoute_RendersFullClickableUrl_WhenTerminalSupportsLinks()
    {
        (PlainRenderer renderer, StringWriter writer, IAnsiConsole console) = NewRenderer();
        console.Profile.Capabilities.Links = true;

        await PumpScenarioAsync(renderer);

        string output = writer.ToString();
        const string url = "http://localhost:7071/api/hello";
        const string expectedOsc8Open = "\u001b]8;;" + url + "\u001b\\";
        const string expectedOsc8Close = "\u001b]8;;\u001b\\";

        output.Should().Contain(expectedOsc8Open);
        output.Should().Contain(expectedOsc8Close);
        output.Should().Contain("GET,POST " + expectedOsc8Open + url + expectedOsc8Close);
    }

    [Fact]
    public async Task HttpFunctionRoute_RendersPlainUrl_WhenTerminalDoesNotSupportLinks()
    {
        (PlainRenderer renderer, StringWriter writer, IAnsiConsole console) = NewRenderer();
        console.Profile.Capabilities.Links = false;

        await PumpScenarioAsync(renderer);

        string output = writer.ToString();
        output.Should().Contain("GET,POST http://localhost:7071/api/hello");
        output.Should().NotContain("\u001b]8;");
    }

    [Fact]
    public async Task NonHttpFunctionRoute_NotRenderedAsHyperlink()
    {
        (PlainRenderer renderer, StringWriter writer, IAnsiConsole console) = NewRenderer();
        console.Profile.Capabilities.Links = true;

        var state = new DashboardState();
        await renderer.OnStartAsync(state, TestContext.Current.CancellationToken);
        await PumpHostReadyAsync(renderer, state);

        HostLogEntry entry = MakeEntry(new Dictionary<string, object?>
        {
            [HostLogAttributeKeys.CliEventKind] = CliEventKinds.FunctionDiscovered,
            [HostLogAttributeKeys.FunctionName] = "QueueProcessor",
            [HostLogAttributeKeys.FunctionTriggerType] = "queue",
            [HostLogAttributeKeys.FunctionRoute] = "my-queue",
        });
        await renderer.OnEventAsync(entry, state.Observe(entry), TestContext.Current.CancellationToken);

        string output = writer.ToString();
        output.Should().Contain("QueueProcessor");
        output.Should().Contain("my-queue");
        output.Should().Contain("[function discovered]");
        output.Should().NotContain("[function loaded]");
        output.Should().NotContain("\u001b]8;");
    }

    [Fact]
    public async Task LabeledLines_StartNamesAndMessagesInOneColumn()
    {
        (PlainRenderer renderer, StringWriter writer, _) = NewRenderer();
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTimeOffset ts = DateTimeOffset.UtcNow;
        var queueFunction = new FunctionInfo("QueueFn", "queue", "my-queue", [], FunctionStatus.Ready, 0, 0, 0, null, null);
        var error = new HostLogExceptionDetails("System.InvalidOperationException", "Listener failed.", null, null);
        DashboardEvent[] events =
        [
            new HostStateChangedEvent(ts, HostLifecycleState.Starting, HostLifecycleState.Recycling, null, null, "host.json"),
            new FunctionDiscoveredEvent(ts, queueFunction),
            new FunctionRemovedEvent(ts, "OldFn"),
            new InvocationStartedEvent(ts, "QueueFn", "11111111-1111", null, new Dictionary<string, object?>()),
            new InvocationCompletedEvent(ts, "QueueFn", "11111111-1111", null, "failed", 12d, error),
            new CliDiagnosticEvent(ts, "AZFUNC001", "Storage is not configured.", "Set AzureWebJobsStorage."),
        ];
        HostLogEntry eventEntry = MakeEntry(new Dictionary<string, object?>
        {
            [HostLogAttributeKeys.CliEventKind] = CliEventKinds.HostStateChanged,
        });
        await renderer.OnEventAsync(eventEntry, events, ct);

        Dictionary<string, object?> logAttributes = new() { [HostLogAttributeKeys.CliEventKind] = CliEventKinds.Log };
        await renderer.OnEventAsync(MakeEntry(logAttributes, message: "Information"), [], ct);
        await renderer.OnEventAsync(MakeEntry(logAttributes, level: LogLevel.Warning, message: "Warning"), [], ct);
        await renderer.OnEventAsync(MakeEntry(logAttributes, level: LogLevel.Error, message: "Error", exceptionDetails: error), [], ct);
        await renderer.OnSummaryAsync(new SummaryEvent(ts, "ctrl_c", 5, 1, 1, 0, 1, 1), ct);

        string[] lines = writer.ToString().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        var labeled = lines
            .Where(static line => line.Length > 10 && line[2] == ':' && line[5] == ':' && line[10] == '[')
            .Select(static line =>
            {
                int labelEnd = line.IndexOf(']', StringComparison.Ordinal) + 1;
                int contentColumn = labelEnd + (line.Length - labelEnd - line[labelEnd..].TrimStart().Length);
                return (Label: line[10..labelEnd], ContentColumn: contentColumn);
            })
            .ToList();

        labeled.Select(static l => l.Label).Should().BeEquivalentTo(
            "[host]", "[function discovered]", "[function removed]", "[invocation start]", "[invocation end]",
            "[diagnostic]", "[log]", "[warn]", "[error]", "[shutdown]");
        int column = labeled.Select(static l => l.ContentColumn).Distinct().Should().ContainSingle().Which;

        string[] continuations = [.. lines.Where(static line => line.StartsWith(' '))];
        continuations.Should().HaveCount(3);
        continuations.Should().AllSatisfy(line => (line.Length - line.TrimStart().Length).Should().Be(column + 4));
    }

    [Fact]
    public async Task FailedInvocation_RendersExceptionSummaryOnce()
    {
        (PlainRenderer renderer, StringWriter writer, _) = NewRenderer();
        var state = new DashboardState();
        var exceptionDetails = new HostLogExceptionDetails(
            "Microsoft.Azure.WebJobs.Script.Workers.WorkerProcessExitException",
            "Language worker process exited.",
            Stack: null,
            InnerException: new HostLogExceptionDetails("System.InvalidOperationException", "A connection string was not found.", null, null));
        HostLogEntry entry = MakeEntry(
            new Dictionary<string, object?>
            {
                [HostLogAttributeKeys.CliEventKind] = CliEventKinds.InvocationCompleted,
                [HostLogAttributeKeys.FunctionName] = "HttpTrigger1",
                [HostLogAttributeKeys.FunctionInvocationId] = "11111111-1111-1111-1111-111111111111",
                [HostLogAttributeKeys.FunctionResult] = "failed",
                [HostLogAttributeKeys.DurationMs] = 10d,
            },
            category: "Function.HttpTrigger1",
            level: LogLevel.Error,
            message: "Executed 'Functions.HttpTrigger1' (Failed, Id=11111111-1111-1111-1111-111111111111, Duration=10ms)",
            exceptionDetails: exceptionDetails);

        await renderer.OnEventAsync(entry, state.Observe(entry), TestContext.Current.CancellationToken);

        string output = writer.ToString();
        output.Should().Contain("[invocation end]");
        output.Should().Contain("WorkerProcessExitException");
        CountOccurrences(output, "A connection string was not found.").Should().Be(1);
    }

    [Fact]
    public async Task LogEnvelope_WithExceptionDetails_RendersSummaryWithoutCategory()
    {
        (PlainRenderer renderer, StringWriter writer, _) = NewRenderer();
        var state = new DashboardState();
        var exceptionDetails = new HostLogExceptionDetails(
            "Microsoft.Azure.WebJobs.Script.Workers.WorkerProcessExitException",
            "Language worker process exited.",
            Stack: null,
            InnerException: new HostLogExceptionDetails("System.InvalidOperationException", "A connection string was not found.", null, null));
        HostLogEntry entry = MakeEntry(
            new Dictionary<string, object?>
            {
                [HostLogAttributeKeys.CliEventKind] = CliEventKinds.Log,
            },
            category: "Grpc",
            level: LogLevel.Error,
            message: "Executed 'Functions.HttpTrigger1' (Failed, Id=11111111-1111-1111-1111-111111111111, Duration=10ms)",
            exceptionDetails: exceptionDetails);

        await renderer.OnEventAsync(entry, state.Observe(entry), TestContext.Current.CancellationToken);

        string output = writer.ToString();
        output.Should().NotContain("Grpc");
        output.Should().Contain("WorkerProcessExitException");
        output.Should().Contain("A connection string was not found.");
    }

    [Fact]
    public async Task Log_WithExceptionDetailsOnly_RendersSummary()
    {
        (PlainRenderer renderer, StringWriter writer, _) = NewRenderer();
        var state = new DashboardState();
        HostLogEntry entry = MakeEntry(
            [],
            category: "Grpc",
            level: LogLevel.Error,
            message: string.Empty,
            exceptionDetails: new HostLogExceptionDetails("System.InvalidOperationException", "A connection string was not found.", null, null));

        await renderer.OnEventAsync(entry, state.Observe(entry), TestContext.Current.CancellationToken);

        string output = writer.ToString();
        output.Should().NotContain("Grpc");
        output.Should().Contain("A connection string was not found.");
    }

    private static async Task PumpScenarioAsync(PlainRenderer renderer)
    {
        var state = new DashboardState();
        await renderer.OnStartAsync(state, default);
        await PumpHostReadyAsync(renderer, state);

        HostLogEntry entry = MakeEntry(new Dictionary<string, object?>
        {
            [HostLogAttributeKeys.CliEventKind] = CliEventKinds.FunctionDiscovered,
            [HostLogAttributeKeys.FunctionName] = "HttpTrigger1",
            [HostLogAttributeKeys.FunctionTriggerType] = "http",
            [HostLogAttributeKeys.FunctionRoute] = "/api/hello",
            [HostLogAttributeKeys.FunctionHttpMethods] = new[] { "GET", "POST" },
        });
        await renderer.OnEventAsync(entry, state.Observe(entry), default);
    }

    private static async Task PumpHostReadyAsync(PlainRenderer renderer, DashboardState state)
    {
        HostLogEntry boot = MakeEntry(new Dictionary<string, object?>
        {
            [HostLogAttributeKeys.CliEventKind] = CliEventKinds.HostStateChanged,
            [HostLogAttributeKeys.HostState] = "ready",
            [HostLogAttributeKeys.HostListenUri] = "http://localhost:7071",
        });
        await renderer.OnEventAsync(boot, state.Observe(boot), default);
    }

    private static (PlainRenderer renderer, StringWriter writer, IAnsiConsole console) NewRenderer()
    {
        var writer = new StringWriter();
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = 240;

        var interaction = new SpectreInteractionService(new DefaultTheme(), console, console);
        return (new PlainRenderer(interaction, console), writer, console);
    }

    private static HostLogEntry MakeEntry(
        Dictionary<string, object?> attrs,
        string category = "Host.Lifecycle",
        LogLevel level = LogLevel.Information,
        string message = "msg",
        HostLogExceptionDetails? exceptionDetails = null)
    {
        var entry = new HostLogEntry(DateTimeOffset.UtcNow, category, level, default, message, null, attrs);
        return exceptionDetails is not null ? entry with { ExceptionDetails = exceptionDetails } : entry;
    }

    private static int CountOccurrences(string value, string search)
        => (value.Length - value.Replace(search, string.Empty, StringComparison.Ordinal).Length) / search.Length;
}
