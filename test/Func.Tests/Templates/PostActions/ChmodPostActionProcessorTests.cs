// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Common.Processes;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;
using NSubstitute;
using IPostAction = Microsoft.TemplateEngine.Abstractions.IPostAction;
using NSubstitute.ExceptionExtensions;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class ChmodPostActionProcessorTests
{
    private static readonly ProcessOutcome _success = new(0, string.Empty, string.Empty, false, false);

    private readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "func-chmod-tests"));
    private readonly IPlatform _platform = Substitute.For<IPlatform>();
    private readonly IProcessRunner _runner = Substitute.For<IProcessRunner>();
    private readonly IInteractionService _interaction = Substitute.For<IInteractionService>();
    private readonly List<ProcessRunRequest> _requests = [];
    private readonly ChmodPostActionProcessor _processor;

    public ChmodPostActionProcessorTests()
    {
        _runner.RunAsync(Arg.Do<ProcessRunRequest>(_requests.Add), Arg.Any<CancellationToken>()).Returns(_success);
        _processor = new(_platform, _runner, _interaction);
    }

    public static TheoryData<int> NullDependencies => [0, 1, 2];

    [Theory]
    [MemberData(nameof(NullDependencies))]
    public void Constructor_NullDependency_Throws(int index)
    {
        Action act = () => _ = new ChmodPostActionProcessor(
            index == 0 ? null! : _platform,
            index == 1 ? null! : _runner,
            index == 2 ? null! : _interaction);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Id_IsUpstreamChmodActionId()
    {
        _processor.Id.Should().Be(new Guid("cb9a6cf3-4f5c-4860-b9d2-03a574959774"));
    }

    [Fact]
    public async Task ProcessAsync_NullContext_Throws()
    {
        Func<Task> act = () => _processor.ProcessAsync(null!, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task ProcessAsync_Windows_SucceedsWithoutRunningChmod()
    {
        _platform.IsWindows.Returns(true);

        bool result = await _processor.ProcessAsync(Context(("+x", "run.sh")), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        _requests.Should().BeEmpty();
        _interaction.DidNotReceiveWithAnyArgs().WriteError(default!);
    }

    [Fact]
    public async Task ProcessAsync_NoArguments_Succeeds()
    {
        bool result = await _processor.ProcessAsync(Context(), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        _requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("+x", "run.sh", "chmod +x run.sh")]
    [InlineData("u+x,g-w", "a.sh  b.sh", "chmod u+x,g-w a.sh  b.sh")]
    [InlineData("755", "scripts/*.sh", "chmod 755 scripts/*.sh")]
    public async Task ProcessAsync_Value_RunsChmodThroughShell(string mode, string value, string command)
    {
        bool result = await _processor.ProcessAsync(Context((mode, value)), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        ProcessRunRequest request = _requests.Should().ContainSingle().Subject;
        request.FileName.Should().Be("/bin/sh");
        request.Arguments.Should().Equal("-c", command);
        request.WorkingDirectory.Should().Be(_root);
    }

    [Fact]
    public async Task ProcessAsync_JsonArray_RunsChmodPerElement()
    {
        bool result = await _processor.ProcessAsync(
            Context(("755", """["a.sh", "bin/b.sh"]""")), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        _requests.Select(request => request.Arguments[1]).Should().Equal("chmod 755 a.sh", "chmod 755 bin/b.sh");
    }

    [Fact]
    public async Task ProcessAsync_MultipleModes_RunsEachMode()
    {
        bool result = await _processor.ProcessAsync(
            Context(("+x", "a.sh"), ("-w", "b.txt")), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        _requests.Select(request => request.Arguments[1]).Should().Equal("chmod +x a.sh", "chmod -w b.txt");
    }

    [Fact]
    public async Task ProcessAsync_NonzeroExit_ReportsErrorAndContinues()
    {
        _runner.RunAsync(Arg.Is<ProcessRunRequest>(request => request.Arguments[1].EndsWith("bad.sh")), Arg.Any<CancellationToken>())
            .Returns(new ProcessOutcome(1, string.Empty, "chmod: bad.sh: No such file or directory\n", false, false));

        bool result = await _processor.ProcessAsync(
            Context(("+x", """["bad.sh", "good.sh"]""")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _requests.Should().HaveCount(2);
        _interaction.Received(1).WriteError(
            "Unable to apply permissions +x to \"bad.sh\". chmod: bad.sh: No such file or directory");
    }

    [Fact]
    public async Task ProcessAsync_NonzeroExitWithoutStandardError_ReportsExitCode()
    {
        _runner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProcessOutcome(2, string.Empty, string.Empty, false, false));

        bool result = await _processor.ProcessAsync(Context(("+x", "run.sh")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _interaction.Received(1).WriteError("Unable to apply permissions +x to \"run.sh\". chmod exited with code 2.");
    }

    [Fact]
    public async Task ProcessAsync_TimedOut_Fails()
    {
        _runner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProcessOutcome(null, string.Empty, string.Empty, true, false));

        bool result = await _processor.ProcessAsync(Context(("+x", "run.sh")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _interaction.Received(1).WriteError("Unable to apply permissions +x to \"run.sh\". chmod timed out.");
    }

    [Fact]
    public async Task ProcessAsync_StartFailure_Fails()
    {
        _runner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Win32Exception(13, "Permission denied"));

        bool result = await _processor.ProcessAsync(Context(("+x", "run.sh")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _interaction.Received(1).WriteError("Unable to apply permissions +x to \"run.sh\". Permission denied");
    }

    [Fact]
    public async Task ProcessAsync_ShellNotFound_Fails()
    {
        _runner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProcessOutcome(null, string.Empty, string.Empty, false, true));

        bool result = await _processor.ProcessAsync(Context(("+x", "run.sh")), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _interaction.Received(1).WriteError("Unable to apply permissions +x to \"run.sh\". /bin/sh was not found.");
    }

    [Fact]
    public async Task ProcessAsync_Cancelled_Throws()
    {
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        Func<Task> act = () => _processor.ProcessAsync(Context(("+x", "run.sh")), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_CancelledWhileRunning_PropagatesAndPassesToken()
    {
        using CancellationTokenSource cts = new();
        _runner.RunAsync(Arg.Any<ProcessRunRequest>(), cts.Token).ThrowsAsync(new OperationCanceledException(cts.Token));

        Func<Task> act = () => _processor.ProcessAsync(Context(("+x", "run.sh")), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _interaction.DidNotReceiveWithAnyArgs().WriteError(default!);
    }

    private EnginePostActionContext Context(params (string Mode, string Value)[] args)
    {
        IPostAction action = Substitute.For<IPostAction>();
        action.ActionId.Returns(ChmodPostActionProcessor.ActionProcessorId);
        action.Args.Returns(args.ToDictionary(arg => arg.Mode, arg => arg.Value));
        ITemplateCreationResult result = Substitute.For<ITemplateCreationResult>();
        result.CreationEffects.Returns(Substitute.For<ICreationEffects>());
        result.CreationResult.Returns(Substitute.For<ICreationResult>());
        result.OutputBaseDirectory.Returns(_root);
        return new(
            Substitute.For<IEngineEnvironmentSettings>(),
            action,
            result,
            Substitute.For<ITemplateInfo>());
    }
}
