// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Workloads.DotNet.Templates;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using TestFileSystem = Azure.Functions.Cli.Tests.IO.InMemoryFileSystem;
using NSubstitute.ExceptionExtensions;

namespace Azure.Functions.Cli.Workloads.DotNet.Tests.Templates;

public sealed class DotNetRestorePostActionProcessorTests
{
    private static IEnumerable<TemplateFileChange> Changes(params string[] targetPaths)
        => targetPaths.Select(path => new TemplateFileChange(path, path, TemplateFileChangeKind.Create));

    private readonly IDotnetCliRunner _runner = Substitute.For<IDotnetCliRunner>();
    private readonly IFunctionsReporter _reporter = Substitute.For<IFunctionsReporter>();
    private readonly TestFileSystem _fileSystem = new();
    private readonly string _outputDirectory = Path.Combine(Path.GetTempPath(), "func restore tests");

    [Theory]
    [InlineData("dotnet", "C#", true)]
    [InlineData("DOTNET", "csharp", true)]
    [InlineData("dotnet", "F#", true)]
    [InlineData("dotnet", "FSHARP", true)]
    [InlineData(" dotnet ", " C# ", true)]
    [InlineData("dotnet-isolated", "C#", false)]
    [InlineData("node", "C#", false)]
    [InlineData("", "C#", false)]
    [InlineData("dotnet", "", false)]
    [InlineData("dotnet", "Visual Basic", false)]
    public void CanProcess_TemplateTags_SelectsDotNetLanguages(string stack, string language, bool expected)
    {
        CreateProcessor().CanProcess(new(stack, language)).Should().Be(expected);
    }

    [Fact]
    public void CanProcess_StackDescriptor_UsesConfiguredIdentifier()
    {
        DotNetProjectStack stack = new(new("custom-dotnet", "dotnet-isolated", ".NET"));
        var processor = new DotNetRestorePostActionProcessor(_runner, stack);

        processor.CanProcess(new("CUSTOM-DOTNET", "C#")).Should().BeTrue();
        processor.CanProcess(new("dotnet", "C#")).Should().BeFalse();
    }

    [Fact]
    public async Task ProcessAsync_MixedPrimaryOutputs_RestoresUniqueOutputsInOrderAndStreamsOutput()
    {
        string csharp = Path.Combine("nested folder", "My App.csproj");
        string fsharp = Path.Combine("nested folder", "Library.FSPROJ");
        string[] outputs =
        [
            "Program.cs", csharp, Path.Combine(_outputDirectory, csharp),
            Path.Combine("nested folder", ".", "My App.csproj"), fsharp, "host.json",
        ];
        using CancellationTokenSource cancellation = new();
        List<string> restored = [];
        _runner.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                IReadOnlyList<string> arguments = call.Arg<IReadOnlyList<string>>();
                arguments[0].Should().Be("restore");
                arguments.Should().HaveCount(4);
                arguments[2].Should().Be("-tlp:verbosity=quiet");
                arguments[3].Should().Be("--no-logo");
                restored.Add(arguments[1]);
                call.ArgAt<string>(1).Should().Be(_outputDirectory);
                call.Arg<CancellationToken>().Should().Be(cancellation.Token);
                call.ArgAt<Action<string>>(2)("Restored [project].");
                call.ArgAt<Action<string>>(3)("NU1301: source unavailable");
                return Task.CompletedTask;
            });

        bool result = await CreateProcessor().ProcessAsync(Context(outputs), cancellation.Token);

        result.Should().BeTrue();
        restored.Should().Equal(
            Path.Combine(_outputDirectory, "Program.cs"),
            Path.Combine(_outputDirectory, csharp),
            Path.Combine(_outputDirectory, fsharp),
            Path.Combine(_outputDirectory, "host.json"));
        _reporter.Received(4).WriteLog("Restored [project].", FunctionsReportSeverity.Info);
        _reporter.Received(4).WriteLog("NU1301: source unavailable", FunctionsReportSeverity.Error);
        _reporter.Received(4).ReportStatus(Arg.Is<string>(message => message.Contains("Restoring dependencies")));
    }

    [Theory]
    [InlineData("*.csproj;*.fsproj")]
    [InlineData("\"*.csproj;*.fsproj\"")]
    [InlineData("[\"*.csproj\", null, 123, false, \"*.fsproj\"]")]
    [InlineData("[\"*.csproj\", /* comment */ \"*.fsproj\",]")]
    public async Task ProcessAsync_FilesArgument_RestoresMatchesInsteadOfPrimaryOutputs(string files)
    {
        PostActionOutputs outputs = Outputs("fallback.csproj");
        outputs.FileChanges.MatchSourcePattern("*.csproj").Returns(Changes("renamed.csproj", Path.Combine("nested", "other.csproj")));
        outputs.FileChanges.MatchSourcePattern("*.fsproj").Returns(Changes("renamed.fsproj"));
        List<string> restored = RecordTargets();
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = files });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        restored.Should().Equal(
            Path.Combine(_outputDirectory, "renamed.csproj"),
            Path.Combine(_outputDirectory, "nested", "other.csproj"),
            Path.Combine(_outputDirectory, "renamed.fsproj"));
        Received.InOrder(() =>
        {
            outputs.FileChanges.MatchSourcePattern("*.csproj");
            outputs.FileChanges.MatchSourcePattern("*.fsproj");
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ProcessAsync_BlankFiles_FallsBackToPrimaryOutputs(string files)
    {
        PostActionOutputs outputs = Outputs("fallback.csproj");
        List<string> restored = RecordTargets();
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = files });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        restored.Should().Equal(Path.Combine(_outputDirectory, "fallback.csproj"));
        outputs.FileChanges.DidNotReceiveWithAnyArgs().MatchSourcePattern(default!);
    }

    [Theory]
    [InlineData("missing.csproj", "missing.csproj")]
    [InlineData("[]", "[]")]
    [InlineData("{\"other\":true}", "{\"other\":true}")]
    [InlineData("[\"invalid\"", "[\"invalid\"")]
    public async Task ProcessAsync_NoConfiguredMatches_FailsWithoutFallingBack(string files, string expectedPattern)
    {
        PostActionOutputs outputs = Outputs("fallback.csproj");
        outputs.FileChanges.MatchSourcePattern(Arg.Any<string>()).Returns(Changes());
        List<string> restored = RecordTargets();
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = files });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        restored.Should().BeEmpty();
        outputs.FileChanges.Received(1).MatchSourcePattern(expectedPattern);
        _reporter.Received(1).WriteLog(
            "No generated files matched the configured 'files' patterns.", FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_JsonArray_DoesNotSplitElementsAndRestoresUniqueTargets()
    {
        PostActionOutputs outputs = Outputs("fallback.csproj");
        outputs.FileChanges.MatchSourcePattern("*.csproj;*.fsproj").Returns(Changes("shared.csproj"));
        List<string> restored = RecordTargets();
        PostActionContext context = Context(
            outputs, new Dictionary<string, string> { ["files"] = "[\"*.csproj;*.fsproj\", \"*.csproj;*.fsproj\"]" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        restored.Should().Equal(Path.Combine(_outputDirectory, "shared.csproj"));
        outputs.FileChanges.Received(2).MatchSourcePattern("*.csproj;*.fsproj");
    }

    [Fact]
    public async Task ProcessAsync_SemicolonPatterns_PreserveWhitespaceAndSkipEmptyEntries()
    {
        PostActionOutputs outputs = Outputs();
        outputs.FileChanges.MatchSourcePattern("*.csproj").Returns(Changes("first.csproj"));
        outputs.FileChanges.MatchSourcePattern(" *.fsproj").Returns(Changes("second.fsproj"));
        List<string> restored = RecordTargets();
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "*.csproj;; *.fsproj;" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        restored.Should().Equal(
            Path.Combine(_outputDirectory, "first.csproj"),
            Path.Combine(_outputDirectory, "second.fsproj"));
        Received.InOrder(() =>
        {
            outputs.FileChanges.MatchSourcePattern("*.csproj");
            outputs.FileChanges.MatchSourcePattern(" *.fsproj");
        });
    }

    [Fact]
    public async Task ProcessAsync_SourcePathsUnavailable_FailsWithoutFallingBack()
    {
        List<string> restored = RecordTargets();
        PostActionContext context = Context(["fallback.csproj"], new Dictionary<string, string> { ["files"] = "*.csproj" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        restored.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_NoConfiguredMatches_FailsWithoutLaunching()
    {
        PostActionOutputs outputs = Outputs();
        outputs.FileChanges.MatchSourcePattern("missing.csproj").Returns(Changes());
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "missing.csproj" });

        bool result = await CreateProcessor().ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _runner.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_PrimaryOutputOutsideOutputDirectory_ThrowsWithoutLaunching(bool rooted)
    {
        string outside = rooted
            ? Path.Combine(Path.GetTempPath(), "Rooted.csproj")
            : Path.Combine("..", "Other.csproj");
        Func<Task> act = () => CreateProcessor().ProcessAsync(
            Context(["App.csproj", outside]), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*resolves outside directory*");
        _runner.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("resolve")]
    [InlineData("start")]
    [InlineData("os")]
    public async Task ProcessAsync_ExpectedProcessFailure_ReportsFailureAndAttemptsRemainingTargets(string failure)
    {
        Exception exception = failure switch
        {
            "exit" => new DotnetCliException(1, "Restore failed", "", "restore"),
            "resolve" => new GracefulException("Could not locate the dotnet host."),
            "start" => new InvalidOperationException("Failed to start dotnet process."),
            _ => new Win32Exception(2),
        };
        int attempts = 0;
        _runner.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(), Arg.Any<CancellationToken>()).Returns(_ =>
                ++attempts == 1 ? Task.FromException(exception) : Task.CompletedTask);

        bool result = await CreateProcessor().ProcessAsync(Context(["App.csproj", "Other.fsproj"]), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        _runner.ReceivedCalls().Should().HaveCount(2);
        _reporter.Received().WriteLog(Arg.Is<string>(message => message.Contains(exception.Message)), FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_CancellationDuringRestore_PropagatesWithoutReportingFailure()
    {
        using CancellationTokenSource cancellation = new();
        FailRunner(new OperationCanceledException(cancellation.Token));

        Func<Task> act = () => CreateProcessor().ProcessAsync(Context(["App.csproj", "Other.fsproj"]), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _runner.ReceivedCalls().Should().ContainSingle();
        _reporter.DidNotReceive().WriteLog(Arg.Any<string>(), FunctionsReportSeverity.Error);
    }

    [Fact]
    public async Task ProcessAsync_AlreadyCancelled_DoesNotLaunch()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Func<Task> act = () => CreateProcessor().ProcessAsync(Context(["App.csproj"]), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _runner.ReceivedCalls().Should().BeEmpty();
        _reporter.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_UnexpectedFailure_Propagates()
    {
        var exception = new IOException("Unexpected runner failure");
        FailRunner(exception);

        Func<Task> act = () => CreateProcessor().ProcessAsync(Context(["App.csproj"]), TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(exception);
    }

    [Fact]
    public async Task NullArguments_Throw()
    {
        FluentActions.Invoking(() => new DotNetRestorePostActionProcessor(null!, DotNetWorkloadTests.Stack))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new DotNetRestorePostActionProcessor(_runner, null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => CreateProcessor().CanProcess(null!))
            .Should().Throw<ArgumentNullException>();
        await FluentActions.Awaiting(() => CreateProcessor().ProcessAsync(null!, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    private DotNetRestorePostActionProcessor CreateProcessor() => new(_runner, DotNetWorkloadTests.Stack);

    private PostActionContext Context(IReadOnlyList<string> outputs, IReadOnlyDictionary<string, string>? arguments = null)
        => Context(Outputs([.. outputs]), arguments);

    private PostActionContext Context(PostActionOutputs outputs, IReadOnlyDictionary<string, string>? arguments = null)
        => new(new PostAction(CreateProcessor().Id, arguments ?? new Dictionary<string, string>()), outputs,
            Substitute.For<IConfiguration>(), _reporter);

    private PostActionOutputs Outputs(params string[] primaryOutputs)
    {
        IDirectory directory = _fileSystem.GetDirectory(_outputDirectory);
        return new(directory, [.. primaryOutputs.Select(directory.GetFile)], Substitute.For<ITemplateFileChangeList>());
    }

    private List<string> RecordTargets()
    {
        List<string> restored = [];
        _runner.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                restored.Add(call.Arg<IReadOnlyList<string>>()[1]);
                return Task.CompletedTask;
            });
        return restored;
    }

    private void FailRunner(Exception exception)
        => _runner.RunStreamingAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<Action<string>?>(),
            Arg.Any<Action<string>?>(), Arg.Any<CancellationToken>()).ThrowsAsync(exception);
}
