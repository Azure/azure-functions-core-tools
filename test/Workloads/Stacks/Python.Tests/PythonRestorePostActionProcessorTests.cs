// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.Configuration;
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
        ITemplateFileChangeList matcher = Substitute.For<ITemplateFileChangeList>();
        matcher.MatchSourcePattern("pyproject.toml").Returns(Changes("nested/pyproject.toml"));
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
        ITemplateFileChangeList matcher = Substitute.For<ITemplateFileChangeList>();
        matcher.MatchSourcePattern("pyproject.toml").Returns(Changes());
        File.WriteAllText(Path.Combine(_root, "function_app.py"), string.Empty);

        (await Processor().ProcessAsync(Context(["function_app.py"], matcher), TestContext.Current.CancellationToken))
            .Should().BeFalse();
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_MissingManifestIsRejectedEvenWithUvLock(bool hasUvLock)
    {
        if (hasUvLock)
        {
            File.WriteAllText(Path.Combine(_root, "uv.lock"), "version = 1");
        }

        (await Processor().ProcessAsync(Context(["pyproject.toml"]), TestContext.Current.CancellationToken))
            .Should().BeFalse();
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("uv", true)]
    [InlineData("pip", false)]
    public async Task ProcessAsync_UsesStackAttributesForTheTarget(string manager, bool expected)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "nested")).FullName;
        File.WriteAllText(Path.Combine(directory, "pyproject.toml"), "[project]\nname = 'app'");
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        stack.GetProjectAttributesAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<PythonProjectAttributes>(new PythonProjectAttributes(
                manager == "uv" ? PythonPackageManager.Uv : PythonPackageManager.Pip, false)));
        _runner.RunAsync(Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((0, true)));
        using CancellationTokenSource cancellation = new();

        bool success = await Processor(stack).ProcessAsync(Context(["nested/pyproject.toml"]), cancellation.Token);

        success.Should().Be(expected);
        await stack.Received(1).GetProjectAttributesAsync(
            Arg.Is<DirectoryInfo>(working => working.FullName == directory), cancellation.Token);
        await _runner.Received(expected ? 1 : 0).RunAsync(
            directory, Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), cancellation.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_RejectsWorkspaceMembersButAllowsExcludedProjects(bool excluded)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "apps", "my-app")).FullName;
        string exclusion = excluded ? "exclude = ['apps/my-app']\n" : string.Empty;
        File.WriteAllText(Path.Combine(_root, "pyproject.toml"),
            $"[tool.uv.workspace]\nmembers = ['apps/*']\n{exclusion}");
        File.WriteAllText(Path.Combine(directory, "pyproject.toml"), "[project]\nname = 'my-app'\n[tool.uv]\n");
        _runner.RunAsync(Arg.Any<string>(), Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((0, true)));

        bool success = await Processor().ProcessAsync(
            Context(["apps/my-app/pyproject.toml"]), TestContext.Current.CancellationToken);

        success.Should().Be(excluded);
        await _runner.Received(excluded ? 1 : 0).RunAsync(
            directory, Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), Arg.Any<CancellationToken>());
        if (!excluded)
        {
            _reporter.Received().WriteLog(
                Arg.Is<string>(message => message.Contains(directory)
                    && message.Contains("non-root member of a uv workspace")
                    && message.Contains("independent uv project outside the workspace")
                    && message.Contains("exclude the app in [tool.uv.workspace]")),
                FunctionsReportSeverity.Error);
        }
    }

    [Fact]
    public async Task ProcessAsync_ReportsAttributeDetectionFailuresWithoutRunningUv()
    {
        File.WriteAllText(Path.Combine(_root, "pyproject.toml"), "[tool.uv]");
        var stack = new PythonProjectStack(PythonWorkloadTests.Stack.Descriptor,
            new(_ => throw new UnauthorizedAccessException("Manifest is inaccessible")));

        bool success = await Processor(stack).ProcessAsync(Context(["pyproject.toml"]), TestContext.Current.CancellationToken);

        success.Should().BeFalse();
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains("Restore access")), FunctionsReportSeverity.Error);
        await _runner.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessAsync_ReportsUnreadableProgrammingModelWithoutRunningUv()
    {
        File.WriteAllText(Path.Combine(_root, "pyproject.toml"), "[tool.uv]");
        ProjectAttributeResolutionException failure = new("Cannot read the Python entry point.", new IOException());
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        stack.GetProjectAttributesAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromException<PythonProjectAttributes>(failure));

        bool success = await Processor(stack).ProcessAsync(Context(["pyproject.toml"]), TestContext.Current.CancellationToken);

        success.Should().BeFalse();
        _reporter.Received().WriteLog("Cannot read the Python entry point.", FunctionsReportSeverity.Error);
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

    private PythonRestorePostActionProcessor Processor(PythonProjectStack? stack = null) => new(_runner, stack ?? PythonWorkloadTests.Stack);

    private static IEnumerable<TemplateFileChange> Changes(params string[] targetPaths)
        => targetPaths.Select(path => new TemplateFileChange(path, path, TemplateFileChangeKind.Create));

    private PostActionContext Context(string[] primaryOutputs, ITemplateFileChangeList? fileChanges = null)
        => new(
            new PostAction(Processor().Id, fileChanges is null ? [] : new Dictionary<string, string> { ["files"] = "pyproject.toml" }),
            new PostActionOutputs(_root, primaryOutputs, fileChanges ?? Substitute.For<ITemplateFileChangeList>()),
            Substitute.For<IConfiguration>(),
            _reporter);
}
