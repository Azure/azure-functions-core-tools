// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using TestFileSystem = Azure.Functions.Cli.Tests.IO.InMemoryFileSystem;

namespace Azure.Functions.Cli.Workloads.Node.Tests;

public sealed class NodeRestorePostActionProcessorTests
{
    private static IEnumerable<TemplateFileChange> Changes(params string[] targetPaths)
        => targetPaths.Select(path => new TemplateFileChange(path, path, TemplateFileChangeKind.Create));

    private readonly INpmCliRunner _npmCli = Substitute.For<INpmCliRunner>();
    private readonly IFunctionsReporter _reporter = Substitute.For<IFunctionsReporter>();
    private readonly TestFileSystem _fileSystem = new();
    private readonly string _outputDirectory = Path.Combine(Path.GetTempPath(), "func node restore tests");

    [Theory]
    [InlineData("node", "JavaScript", true)]
    [InlineData("NODE", "javascript", true)]
    [InlineData("node", "ts", true)]
    [InlineData("other", "JavaScript", false)]
    [InlineData("node", "Python", false)]
    [InlineData("", "JavaScript", false)]
    [InlineData("node", "", false)]
    public void CanProcess_TemplateTags_SelectsNodeLanguages(string stack, string language, bool expected)
    {
        CreateProcessor().CanProcess(new(stack, language)).Should().Be(expected);
    }

    [Fact]
    public void CanProcess_StackDescriptor_UsesConfiguredIdentifier()
    {
        NodeProjectStack stack = new(new("custom-node", "node", "Node.js"));
        NodeRestorePostActionProcessor processor = new(_npmCli, stack);

        processor.CanProcess(new("CUSTOM-NODE", "JavaScript")).Should().BeTrue();
        processor.CanProcess(new("node", "JavaScript")).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessAsync_RunsNpmInstallInProjectDirectoryAndStreamsOutput()
    {
        using CancellationTokenSource cancellation = new();
        _npmCli.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<Action<string>>(),
            Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                call.Arg<IReadOnlyList<string>>().Should().Equal("install");
                call.Arg<string>().Should().Be(_outputDirectory);
                call.Arg<CancellationToken>().Should().Be(cancellation.Token);
                call.ArgAt<Action<string>>(2)("added 42 packages");
                call.ArgAt<Action<string>>(3)("npm warning");
                return Task.FromResult(0);
            });

        bool result = await CreateProcessor().ProcessAsync(Context(), cancellation.Token);

        result.Should().BeTrue();
        _reporter.Received(1).WriteLog("added 42 packages", FunctionsReportSeverity.Info);
        _reporter.Received(1).WriteLog("npm warning", FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_UnmatchedConfiguredFiles_DoesNotRestorePrimaryOutput()
    {
        PostActionOutputs outputs = Outputs("package.json");
        outputs.FileChanges.MatchSourcePattern("missing.json").Returns(Changes());
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "missing.json" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _npmCli.ReceivedCalls().Should().BeEmpty();
        _reporter.Received(1).WriteLog(
            "No generated files matched the configured 'files' patterns.", FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_ConfiguredPackageJson_RunsNpmInMatchedDirectory()
    {
        PostActionOutputs outputs = Outputs("other.json");
        outputs.FileChanges.MatchSourcePattern("package.json").Returns(Changes(Path.Combine("nested", "package.json")));
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "package.json" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        await _npmCli.Received(1).RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Path.Combine(_outputDirectory, "nested"),
            Arg.Any<Action<string>>(), Arg.Any<Action<string>>(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessAsync_FallbackFiltersOtherPrimaryOutputs()
    {
        PostActionContext context = Context(["host.json", Path.Combine("nested", "package.json")]);

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        await _npmCli.Received(1).RunStreamingAsync(
            Arg.Is<IReadOnlyList<string>>(args => args.SequenceEqual(new[] { "install" })),
            Path.Combine(_outputDirectory, "nested"), Arg.Any<Action<string>>(),
            Arg.Any<Action<string>>(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ProcessAsync_FallbackWithoutPackageJson_ReportsFailure()
    {
        bool result = await CreateProcessor().ProcessAsync(Context(["host.json"]), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _npmCli.ReceivedCalls().Should().BeEmpty();
        _reporter.Received(1).WriteLog("No package.json was found in the primary outputs.", FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_InvalidConfiguredTarget_DoesNotRunNpm()
    {
        PostActionOutputs outputs = Outputs("package.json");
        outputs.FileChanges.MatchSourcePattern("configured").Returns(Changes("other.json"));
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "configured" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _npmCli.ReceivedCalls().Should().BeEmpty();
        _reporter.Received(1).WriteLog(
            Arg.Is<string>(message => message.Contains("not a package.json")), FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_NonzeroExit_ReportsFailure()
    {
        _npmCli.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<Action<string>>(),
            Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(1));

        bool result = await CreateProcessor().ProcessAsync(Context(), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _reporter.Received(1).WriteLog("'npm install' failed (exit 1).", FunctionsReportSeverity.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessAsync_StartFailure_ReportsFailure(bool operatingSystemFailure)
    {
        Exception failure = operatingSystemFailure
            ? new Win32Exception("npm was not found")
            : new InvalidOperationException("Failed to start npm");
        _npmCli.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<Action<string>>(),
            Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<int>(failure));

        bool result = await CreateProcessor().ProcessAsync(Context(), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _reporter.Received(1).WriteLog(
            $"Could not start 'npm install': {failure.Message}", FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_Cancellation_Propagates()
    {
        OperationCanceledException failure = new();
        _npmCli.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string>(), Arg.Any<Action<string>>(),
            Arg.Any<Action<string>>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<int>(failure));

        OperationCanceledException exception = (await FluentActions.Awaiting(
            () => CreateProcessor().ProcessAsync(Context(), TestContext.Current.CancellationToken))
            .Should().ThrowAsync<OperationCanceledException>()).Which;

        exception.Should().BeSameAs(failure);
        _reporter.DidNotReceive().WriteLog(Arg.Any<string>(), FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task NullArguments_Throw()
    {
        FluentActions.Invoking(() => new NodeRestorePostActionProcessor(null!, NodeWorkloadTests.Stack))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new NodeRestorePostActionProcessor(_npmCli, null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => CreateProcessor().CanProcess(null!))
            .Should().Throw<ArgumentNullException>();
        await FluentActions.Awaiting(() => CreateProcessor().ProcessAsync(null!, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    private NodeRestorePostActionProcessor CreateProcessor()
        => new(_npmCli, NodeWorkloadTests.Stack);

    private PostActionContext Context(IReadOnlyList<string>? outputs = null, IReadOnlyDictionary<string, string>? arguments = null)
        => Context(Outputs([.. outputs ?? ["package.json"]]), arguments);

    private PostActionContext Context(PostActionOutputs outputs, IReadOnlyDictionary<string, string>? arguments = null)
        => new(new PostAction(CreateProcessor().Id, arguments ?? new Dictionary<string, string>()), outputs,
            Substitute.For<IConfiguration>(), _reporter);

    private PostActionOutputs Outputs(params string[] primaryOutputs)
    {
        IDirectory directory = _fileSystem.GetDirectory(_outputDirectory);
        return new(directory, [.. primaryOutputs.Select(directory.GetFile)], Substitute.For<ITemplateFileChangeList>());
    }
}
