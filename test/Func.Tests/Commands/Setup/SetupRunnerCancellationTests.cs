// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting.FirstRun;
using Azure.Functions.Cli.Profiles;
using NSubstitute;
using NuGet.Versioning;
using Spectre.Console.Rendering;

namespace Azure.Functions.Cli.Tests.Commands.Setup;

public sealed class SetupRunnerCancellationTests
{
    public static TheoryData<string, bool, bool> TerminalFailureCases
    {
        get
        {
            TheoryData<string, bool, bool> cases = [];
            foreach (string branch in new[] { "install", "check", "setup", "profile", "bundle" })
            {
                foreach (bool json in new[] { false, true })
                {
                    foreach (bool cancel in new[] { false, true }) cases.Add(branch, json, cancel);
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(TerminalFailureCases))]
    public async Task RunAsync_CanceledDuringTerminalFailure_PropagatesAfterRendering(string branch, bool json, bool cancel)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        if (branch is "install" or "check")
        {
            fixture.Installer.EnsureDependencyAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupDependency>(), cancellation.Token)
                .Returns(call => SetupDependencyResult.Failed(call.Arg<SetupDependency>(), "dependency failed"));
        }
        else
        {
            Exception failure = branch switch
            {
                "setup" => new SetupConfigurationException("invalid setup"),
                "profile" => new ProfileConfigurationException("invalid profile"),
                _ => new ExtensionBundleConfigurationException("invalid bundle"),
            };
            fixture.Plans.BuildDependencyPlanAsync(Arg.Any<DirectoryInfo>(), Arg.Any<SetupFeaturePlan>(),
                Arg.Any<SetupProfileScope>(), cancellation.Token).Returns(Task.FromException<SetupDependencyPlan>(failure));
        }

        int terminalWrites = 0;
        void OnTerminalFailure()
        {
            terminalWrites++;
            if (cancel) cancellation.Cancel();
        }

        fixture.Interaction.AfterEvent = item =>
        {
            if (item.GetProperty("type").GetString() == "setup.failed") OnTerminalFailure();
        };
        fixture.Interaction.AfterError = message =>
        {
            if (message != "dependency failed") OnTerminalFailure();
        };

        Task<SetupRunResult> run = fixture.Runner().RunAsync(Options(check: branch == "check", json), cancellation.Token);

        if (cancel)
        {
            var error = await FluentActions.Awaiting(async () => await run).Should().ThrowAsync<OperationCanceledException>();
            error.Which.CancellationToken.Should().Be(cancellation.Token);
        }
        else
        {
            (await run).ExitCode.Should().Be(1);
        }

        // Cancellation cannot retract the terminal output which triggered it.
        terminalWrites.Should().Be(1);
        cancellation.IsCancellationRequested.Should().Be(cancel);
        if (json) fixture.Interaction.EventTypes.Should().ContainSingle(type => type == "setup.failed");
        fixture.Interaction.EventTypes.Should().NotContain("setup.completed");
        fixture.FirstRun.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task RunAsync_MarkerCompletesAfterCancellation_PropagatesUnlessUncanceled(bool noSelection, bool cancel, bool markerFails)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        if (noSelection)
        {
            fixture.Features.ResolveFeaturesAsync(Arg.Any<SetupCommandOptions>(), cancellation.Token)
                .Returns(Task.FromResult<SetupFeaturePlan?>(null));
        }

        TaskCompletionSource marker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.FirstRun.MarkCompleteAsync(cancellation.Token).Returns(marker.Task);
        Task<SetupRunResult> run = fixture.Runner().RunAsync(Options(check: false), cancellation.Token);
        run.IsCompleted.Should().BeFalse();
        fixture.FirstRun.ReceivedCalls().Should().ContainSingle();

        if (cancel) cancellation.Cancel();
        if (markerFails) marker.SetException(new IOException("Marker unavailable."));
        else marker.SetResult();

        if (cancel)
        {
            var error = await FluentActions.Awaiting(async () => await run).Should().ThrowAsync<OperationCanceledException>();
            error.Which.CancellationToken.Should().Be(cancellation.Token);
        }
        else
        {
            // Marker persistence remains best effort when cancellation was not requested.
            (await run).ExitCode.Should().Be(0);
        }

        fixture.Interaction.EventTypes.Last().Should().Be(noSelection ? "setup.skipped" : "setup.completed");
        fixture.Interaction.EventTypes.Should().NotContain("setup.failed");
        fixture.FirstRun.ReceivedCalls().Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task RunAsync_CanceledDuringSuccessfulTerminalRender_DoesNotWriteMarker(bool noSelection, bool check, bool cancel)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        if (noSelection)
        {
            fixture.Features.ResolveFeaturesAsync(Arg.Any<SetupCommandOptions>(), cancellation.Token)
                .Returns(Task.FromResult<SetupFeaturePlan?>(null));
        }

        string terminalType = noSelection ? "setup.skipped" : "setup.completed";
        fixture.Interaction.AfterEvent = item =>
        {
            if (cancel && item.GetProperty("type").GetString() == terminalType) cancellation.Cancel();
        };

        Task<SetupRunResult> run = fixture.Runner().RunAsync(Options(check), cancellation.Token);

        if (cancel)
        {
            var error = await FluentActions.Awaiting(async () => await run).Should().ThrowAsync<OperationCanceledException>();
            error.Which.CancellationToken.Should().Be(cancellation.Token);
        }
        else
        {
            (await run).ExitCode.Should().Be(0);
        }

        fixture.Interaction.EventTypes.Last().Should().Be(terminalType);
        fixture.Interaction.EventTypes.Should().ContainSingle(type => type == terminalType).And.NotContain("setup.failed");
        await fixture.FirstRun.Received(!check && !cancel ? 1 : 0).MarkCompleteAsync(cancellation.Token);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task RunAsync_RealPlannerReturnsFailureAfterFinalAwait_ObservesCancellation(bool cancel, bool check, bool json)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        fixture.Features.ResolveFeaturesAsync(Arg.Any<SetupCommandOptions>(), cancellation.Token)
            .Returns(new SetupFeaturePlan(["node"], [new SetupRuntimeFeature("node", "node", true)], ["node"], false));
        ResolvedProfile profile = new("python-only", new ProfileSourceInfo(ProfileSourceKind.BuiltIn, "built-in"),
            null, ProfileStatus.Stable, null, VersionRange.Parse("[4.0.0, 5.0.0)"),
            new Dictionary<string, VersionRange>(), null, ["python"], null);
        fixture.Profiles.ResolveProfileScopesAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupRenderer>(), cancellation.Token)
            .Returns([new SetupProfileScope(profile)]);
        var reader = Substitute.For<IHostJsonBundleSectionReader>();
        TaskCompletionSource<HostJsonBundleSection?> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.ReadAsync(Arg.Any<DirectoryInfo>(), cancellation.Token).Returns(read.Task);
        SetupDependencyPlanBuilder planner = new(reader);
        Task<SetupRunResult> run = fixture.Runner(planner).RunAsync(Options(check, json), cancellation.Token);
        run.IsCompleted.Should().BeFalse();
        reader.ReceivedCalls().Should().ContainSingle();

        if (cancel) cancellation.Cancel();
        read.SetResult(null);

        if (cancel)
        {
            await AssertCanceledAsync(run, cancellation, fixture);
            fixture.Installer.ReceivedCalls().Should().BeEmpty();
            fixture.Interaction.EventTypes.Should().NotContain("dependency.detected").And.NotContain("dependency.result")
                .And.NotContain("profile.completed");
            fixture.Interaction.Errors.Should().BeEmpty();
        }
        else
        {
            (await run).ExitCode.Should().Be(1);
            fixture.Installer.ReceivedCalls().Should().ContainSingle();
            if (json)
            {
                fixture.Interaction.FailureMessages.Should().ContainSingle()
                    .Which.Should().Contain("does not support runtime 'node'");
                fixture.Interaction.EventTypes.Should().ContainSingle(type => type == "setup.failed");
            }
            else
            {
                fixture.Interaction.Errors.Should().Contain(message => message.Contains("does not support runtime 'node'", StringComparison.Ordinal));
            }
        }

        fixture.FirstRun.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RunAsync_DeferredFailureRendering_StopsBeforeTheNextFailureWhenCanceled(bool check, bool cancel)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        SetupDependencyResult[] failures =
        [
            SetupDependencyResult.Failed(SetupDependency.Runtime("node"), "first planning failure"),
            SetupDependencyResult.Failed(SetupDependency.Runtime("python"), "second planning failure"),
        ];
        fixture.Plans.BuildDependencyPlanAsync(Arg.Any<DirectoryInfo>(), Arg.Any<SetupFeaturePlan>(),
            Arg.Any<SetupProfileScope>(), cancellation.Token).Returns(new SetupDependencyPlan([SetupDependency.Host(null)], failures));
        fixture.Interaction.AfterEvent = item =>
        {
            if (cancel && item.GetProperty("type").GetString() == "dependency.result"
                && item.GetProperty("status").GetString() == "failed") cancellation.Cancel();
        };

        Task<SetupRunResult> run = fixture.Runner().RunAsync(Options(check), cancellation.Token);

        if (cancel)
        {
            await AssertCanceledAsync(run, cancellation, fixture);
            fixture.Interaction.FailureMessages.Should().Equal("first planning failure");
            fixture.Interaction.EventTypes.Should().NotContain("profile.completed");
        }
        else
        {
            (await run).ExitCode.Should().Be(1);
            fixture.Interaction.FailureMessages.Should().Equal(check
                ? ["first planning failure", "second planning failure"]
                : ["first planning failure"]);
            fixture.Interaction.Events.Should().ContainSingle(item => item.GetProperty("type").GetString() == "setup.failed")
                .Which.GetProperty("failure_count").GetInt32().Should().Be(check ? 2 : 1);
        }

        fixture.Installer.ReceivedCalls().Should().ContainSingle();
        fixture.FirstRun.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("features", false)]
    [InlineData("features", true)]
    [InlineData("profiles", false)]
    [InlineData("profiles", true)]
    [InlineData("installer-result", false)]
    [InlineData("installer-result", true)]
    [InlineData("dependency.detected", false)]
    [InlineData("dependency.detected", true)]
    [InlineData("dependency.result", false)]
    [InlineData("dependency.result", true)]
    [InlineData("profile.completed", false)]
    [InlineData("profile.completed", true)]
    public async Task RunAsync_CancellationAtPhaseBoundary_PropagatesWithoutFinalFailure(string boundary, bool check)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        fixture.Features.ResolveFeaturesAsync(Arg.Any<SetupCommandOptions>(), cancellation.Token).Returns(_ =>
        {
            if (boundary == "features") cancellation.Cancel();
            return Task.FromResult<SetupFeaturePlan?>(new SetupFeaturePlan(["host"], [], [], false));
        });
        fixture.Profiles.ResolveProfileScopesAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupRenderer>(), cancellation.Token)
            .Returns(_ =>
            {
                if (boundary == "profiles") cancellation.Cancel();
                return Task.FromResult<IReadOnlyList<SetupProfileScope>>([SetupProfileScope.Unconstrained]);
            });
        fixture.Installer.EnsureDependencyAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupDependency>(), cancellation.Token)
            .Returns(call =>
            {
                if (boundary == "installer-result") cancellation.Cancel();
                return Task.FromResult(SetupDependencyResult.Failed(call.Arg<SetupDependency>(), "installation failed"));
            });
        fixture.Interaction.AfterEvent = item =>
        {
            if (item.GetProperty("type").GetString() == boundary) cancellation.Cancel();
        };

        await AssertCanceledAsync(fixture.Runner().RunAsync(Options(check), cancellation.Token), cancellation, fixture);

        if (boundary == "features") fixture.Profiles.ReceivedCalls().Should().BeEmpty();
        if (boundary is "features" or "profiles") fixture.Interaction.Events.Should().BeEmpty();
        if (boundary is "features" or "profiles" or "dependency.detected") fixture.Installer.ReceivedCalls().Should().BeEmpty();
        if (boundary == "installer-result") fixture.Interaction.EventTypes.Should().NotContain("dependency.result");
        if (boundary != "profile.completed") fixture.Interaction.EventTypes.Should().NotContain("profile.completed");
    }

    [Theory]
    [InlineData("setup", false)]
    [InlineData("setup", true)]
    [InlineData("profile", false)]
    [InlineData("profile", true)]
    [InlineData("bundle", false)]
    [InlineData("bundle", true)]
    public async Task RunAsync_KnownConfigurationFailure_ReportsErrorUnlessCanceled(string category, bool cancel)
    {
        using CancellationTokenSource cancellation = new();
        Fixture fixture = new();
        Exception failure = category switch
        {
            "setup" => new SetupConfigurationException("invalid setup"),
            "profile" => new ProfileConfigurationException("invalid profile"),
            _ => new ExtensionBundleConfigurationException("invalid bundle"),
        };
        fixture.Plans.BuildDependencyPlanAsync(Arg.Any<DirectoryInfo>(), Arg.Any<SetupFeaturePlan>(),
            Arg.Any<SetupProfileScope>(), cancellation.Token).Returns(_ =>
            {
                if (cancel) cancellation.Cancel();
                return Task.FromException<SetupDependencyPlan>(failure);
            });

        Task<SetupRunResult> run = fixture.Runner().RunAsync(Options(check: false), cancellation.Token);

        if (cancel) await AssertCanceledAsync(run, cancellation, fixture);
        else
        {
            (await run).ExitCode.Should().Be(1);
            fixture.Interaction.EventTypes.Should().ContainSingle(type => type == "setup.failed");
            fixture.Interaction.Lines.Should().Contain(line => line.Contains(failure.Message, StringComparison.Ordinal));
        }

        fixture.Installer.ReceivedCalls().Should().BeEmpty();
        fixture.FirstRun.ReceivedCalls().Should().BeEmpty();
    }

    private static async Task AssertCanceledAsync(Task<SetupRunResult> run, CancellationTokenSource cancellation, Fixture fixture)
    {
        var failure = await FluentActions.Awaiting(async () => await run).Should().ThrowAsync<OperationCanceledException>();
        failure.Which.CancellationToken.Should().Be(cancellation.Token);
        cancellation.IsCancellationRequested.Should().BeTrue();
        fixture.Interaction.EventTypes.Should().NotContain("setup.failed").And.NotContain("setup.completed");
        fixture.FirstRun.ReceivedCalls().Should().BeEmpty();
    }

    private static SetupCommandOptions Options(bool check, bool json = true)
        => new(new DirectoryInfo("setup-cancellation-tests"), ["host"], [], null, SetupInstallPolicy.IfNeeded,
            false, true, true, check, json ? SetupOutputMode.Json : SetupOutputMode.Plain);

    private sealed class Fixture
    {
        public ISetupFeatureResolver Features { get; } = Substitute.For<ISetupFeatureResolver>();
        public ISetupProfileScopeResolver Profiles { get; } = Substitute.For<ISetupProfileScopeResolver>();
        public ISetupDependencyPlanBuilder Plans { get; } = Substitute.For<ISetupDependencyPlanBuilder>();
        public ISetupDependencyInstaller Installer { get; } = Substitute.For<ISetupDependencyInstaller>();
        public IFirstRunStateStore FirstRun { get; } = Substitute.For<IFirstRunStateStore>();
        public SetupRecordingInteraction Interaction { get; } = new();

        public Fixture()
        {
            Features.ResolveFeaturesAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<CancellationToken>())
                .Returns(new SetupFeaturePlan(["host"], [], [], false));
            Profiles.ResolveProfileScopesAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupRenderer>(), Arg.Any<CancellationToken>())
                .Returns([SetupProfileScope.Unconstrained]);
            Plans.BuildDependencyPlanAsync(Arg.Any<DirectoryInfo>(), Arg.Any<SetupFeaturePlan>(),
                Arg.Any<SetupProfileScope>(), Arg.Any<CancellationToken>()).Returns(new SetupDependencyPlan([SetupDependency.Host(null)], []));
            Installer.EnsureDependencyAsync(Arg.Any<SetupCommandOptions>(), Arg.Any<SetupDependency>(), Arg.Any<CancellationToken>())
                .Returns(call => SetupDependencyResult.Satisfied(call.Arg<SetupDependency>(), "host", "1.0.0", "Already installed."));
        }

        public SetupRunner Runner(ISetupDependencyPlanBuilder? planner = null)
            => new(Interaction, Features, Profiles, planner ?? Plans, Installer, FirstRun);
    }
}

internal sealed class SetupRecordingInteraction : IInteractionService
{
    private readonly TestInteractionService _inner = new();

    public ITheme Theme => _inner.Theme;
    public bool IsInteractive => _inner.IsInteractive;
    public bool IsStandardOutputReserved => _inner.IsStandardOutputReserved;
    public IReadOnlyList<string> Lines => _inner.Lines;
    public List<JsonElement> Events { get; } = [];
    public List<string> Errors { get; } = [];
    public IEnumerable<string> EventTypes => Events.Select(item => item.GetProperty("type").GetString()!);
    public IEnumerable<string> FailureMessages => Events
        .Where(item => item.GetProperty("type").GetString() == "dependency.result" && item.GetProperty("status").GetString() == "failed")
        .Select(item => item.GetProperty("message").GetString()!);
    public Action<JsonElement>? AfterEvent { get; set; }
    public Action<string>? AfterError { get; set; }

    public void WriteLine(string text)
    {
        _inner.WriteLine(text);
        if (!text.StartsWith('{')) return;
        using var document = JsonDocument.Parse(text);
        JsonElement item = document.RootElement.Clone();
        Events.Add(item);
        AfterEvent?.Invoke(item);
    }

    // Keep the same observer when the renderer switches to unformatted JSON output.
    public void WriteRawLine(string text) => WriteLine(text);

    public void WriteRawErrorLine(string text) => _inner.WriteRawErrorLine(text);

    public void WriteError(string message)
    {
        _inner.WriteError(message);
        Errors.Add(message);
        AfterError?.Invoke(message);
    }

    public void WriteBlankLine() => _inner.WriteBlankLine();
    public void WriteLine(Action<InlineLine> build) => _inner.WriteLine(build);
    public void Write(IRenderable renderable) => _inner.Write(renderable);
    public void WriteTitle(string text) => _inner.WriteTitle(text);
    public void WriteSectionHeader(string title) => _inner.WriteSectionHeader(title);
    public void WriteHint(string message) => _inner.WriteHint(message);
    public void WriteSuccess(string message) => _inner.WriteSuccess(message);
    public void WriteWarning(string message) => _inner.WriteWarning(message);
    public void WriteDefinitionList(IEnumerable<DefinitionItem> items) => _inner.WriteDefinitionList(items);
    public void WriteTable(string[] columns, IEnumerable<string[]> rows) => _inner.WriteTable(columns, rows);
    public void WriteJson(object value) => _inner.WriteJson(value);

    public Task<T> ShowStatusAsync<T>(string statusMessage, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken = default)
        => _inner.ShowStatusAsync(statusMessage, action, cancellationToken);

    public Task StatusAsync(string statusMessage, Func<CancellationToken, Task> action, CancellationToken cancellationToken = default, bool writeCompletion = true)
        => _inner.StatusAsync(statusMessage, action, cancellationToken, writeCompletion);

    public Task<T> RunWithProgressAsync<T>(string initialDescription, Func<IProgressContext, CancellationToken, Task<T>> action, CancellationToken cancellationToken = default, bool writeCompletion = true)
        => _inner.RunWithProgressAsync(initialDescription, action, cancellationToken, writeCompletion);

    public Task<bool> ConfirmAsync(string prompt, bool defaultValue = false, CancellationToken cancellationToken = default)
        => _inner.ConfirmAsync(prompt, defaultValue, cancellationToken);

    public Task<bool> ConfirmAsync(string prompt, bool defaultValue, bool whenInputUnavailable, CancellationToken cancellationToken = default)
        => _inner.ConfirmAsync(prompt, defaultValue, whenInputUnavailable, cancellationToken);

    public Task<string> PromptForSelectionAsync(string title, IEnumerable<string> choices, CancellationToken cancellationToken = default)
        => _inner.PromptForSelectionAsync(title, choices, cancellationToken);

    public Task<T> PromptForSelectionAsync<T>(string title, IEnumerable<T> choices, Func<T, string> display, CancellationToken cancellationToken = default) where T : notnull
        => _inner.PromptForSelectionAsync(title, choices, display, cancellationToken);

    public Task<IReadOnlyList<string>> PromptForMultiSelectionAsync(string title, IEnumerable<string> choices, CancellationToken cancellationToken = default)
        => _inner.PromptForMultiSelectionAsync(title, choices, cancellationToken);

    public Task<IReadOnlyList<string>> PromptForMultiSelectionAsync(string title, IEnumerable<MultiSelectionChoice> choices, CancellationToken cancellationToken = default)
        => _inner.PromptForMultiSelectionAsync(title, choices, cancellationToken);

    public Task<string> PromptForInputAsync(string prompt, string? defaultValue = null, CancellationToken cancellationToken = default)
        => _inner.PromptForInputAsync(prompt, defaultValue, cancellationToken);
}