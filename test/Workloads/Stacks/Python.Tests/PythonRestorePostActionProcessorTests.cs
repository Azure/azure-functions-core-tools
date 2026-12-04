// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.PostActions;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public sealed class PythonRestorePostActionProcessorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "python-restore-" + Guid.NewGuid().ToString("N"));
    private readonly IUvSyncRunner _runner = Substitute.For<IUvSyncRunner>();
    private readonly IFunctionsReporter _reporter = Substitute.For<IFunctionsReporter>();

    public PythonRestorePostActionProcessorTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("python", "Python", true)]
    [InlineData("PYTHON", "py", true)]
    [InlineData("node", "python", false)]
    [InlineData("python", "javascript", false)]
    [InlineData("", "python", false)]
    public void CanProcess_SelectsPython(string stack, string language, bool expected)
        => Processor().CanProcess(new(stack, language)).Should().Be(expected);

    [Fact]
    public async Task ProcessAsync_UsesSelectedTargetDirectoryAndStreamsOutput()
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "nested")).FullName;
        File.WriteAllText(Path.Combine(directory, "pyproject.toml"), "[tool.uv]\n");
        IPostActionFileMatcher matcher = Substitute.For<IPostActionFileMatcher>();
        matcher.MatchTargetPaths("pyproject.toml").Returns(["nested/pyproject.toml"]);
        using CancellationTokenSource cancellation = new();
        _runner.RunAsync(Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<string>().Should().Be(directory);
                call.Arg<CancellationToken>().Should().Be(cancellation.Token);
                call.ArgAt<Action<string>>(1)("stdout");
                call.ArgAt<Action<string>>(2)("uv progress");
                return Task.FromResult((0, true));
            });

        bool success = await Processor().ProcessAsync(Context(["function_app.py"], matcher), cancellation.Token);

        success.Should().BeTrue();
        _reporter.Received(1).WriteLog("stdout", FunctionsReportSeverity.Info);
        _reporter.Received(1).WriteLog("uv progress", FunctionsReportSeverity.Info);
    }

    [Theory]
    [InlineData(-1, false, "Could not start uv")]
    [InlineData(2, true, "'uv sync' failed (exit 2)")]
    public async Task ProcessAsync_ToolFailuresReturnFalse(int exit, bool launched, string message)
    {
        File.WriteAllText(Path.Combine(_root, "pyproject.toml"), "[tool.uv]\n");
        _runner.RunAsync(Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((exit, launched)));

        (await Processor().ProcessAsync(Context(["pyproject.toml"]), TestContext.Current.CancellationToken)).Should().BeFalse();
        _reporter.Received().WriteLog(Arg.Is<string>(s => s.Contains(message)), FunctionsReportSeverity.Error);
    }

    [Theory]
    [InlineData("requirements.txt", "azure-functions")]
    [InlineData("pyproject.toml", "[tool.uv]\nmanaged = false\n")]
    [InlineData("pyproject.toml", "[tool.poetry]\nname = 'x'\n")]
    public async Task ProcessAsync_InvalidTargetsDoNotRunUv(string name, string content)
    {
        File.WriteAllText(Path.Combine(_root, name), content);

        (await Processor().ProcessAsync(Context([name]), TestContext.Current.CancellationToken)).Should().BeFalse();
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessAsync_UnmatchedConfiguredFileRejectsPrimaryOutputFallback()
    {
        IPostActionFileMatcher matcher = Substitute.For<IPostActionFileMatcher>();
        matcher.MatchTargetPaths("pyproject.toml").Returns([]);
        File.WriteAllText(Path.Combine(_root, "function_app.py"), string.Empty);

        (await Processor().ProcessAsync(Context(["function_app.py"], matcher), TestContext.Current.CancellationToken))
            .Should().BeFalse();
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessAsync_MissingManifestIsRejected()
    {
        (await Processor().ProcessAsync(Context(["pyproject.toml"]), TestContext.Current.CancellationToken))
            .Should().BeFalse();
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessAsync_CancellationPropagates()
    {
        File.WriteAllText(Path.Combine(_root, "pyproject.toml"), "[tool.uv]\n");
        _runner.RunAsync(Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<(int, bool)>(new OperationCanceledException()));

        await FluentActions.Awaiting(() => Processor().ProcessAsync(Context(["pyproject.toml"]), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private PythonRestorePostActionProcessor Processor() => new(_runner, PythonWorkloadTests.Stack);

    private PostActionContext Context(string[] primaryOutputs, IPostActionFileMatcher? matcher = null)
        => new(Processor().Id,
            matcher is null ? [] : new Dictionary<string, string> { ["files"] = "pyproject.toml" },
            null, null, false, _root, primaryOutputs, [], _reporter, matcher);
}
