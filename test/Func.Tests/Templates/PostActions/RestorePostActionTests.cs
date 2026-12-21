// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.Configuration;
using Azure.Functions.Cli.Tests.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class RestorePostActionTests
{
    private static IEnumerable<TemplateFileChange> Changes(params string[] targetPaths)
        => targetPaths.Select(path => new TemplateFileChange(path, path, TemplateFileChangeKind.Create));

    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly string _outputDirectory = Path.Combine(Path.GetTempPath(), "func-restore-base");

    [Fact]
    public async Task ProcessAsync_ConfiguredFiles_RestoresUniqueTargetsAndAggregatesFailure()
    {
        PostActionOutputs outputs = Outputs("ignored.project");
        outputs.FileChanges.MatchSourcePattern("*.project").Returns(Changes("renamed/App.project", "other/Lib.project", "renamed/App.project"));
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "*.project" });
        using CancellationTokenSource cancellation = new();
        List<string> targets = [];
        var action = new RecordingRestoreAction((receivedContext, path, token) =>
        {
            receivedContext.Should().BeSameAs(context);
            token.Should().Be(cancellation.Token);
            targets.Add(path);
            return Task.FromResult(targets.Count != 1);
        });

        bool result = await action.ProcessAsync(context, cancellation.Token);

        action.Id.Should().Be(new Guid("210D431B-A78B-4D2F-B762-4ED3E3EA9025"));
        result.Should().BeFalse();
        targets.Should().Equal(
            Path.Combine(_outputDirectory, "renamed", "App.project"),
            Path.Combine(_outputDirectory, "other", "Lib.project"));
    }

    [Fact]
    public async Task ProcessAsync_ConfiguredFileOutsideOutputDirectory_ThrowsBeforeRestoringAnyTarget()
    {
        PostActionOutputs outputs = Outputs();
        outputs.FileChanges.MatchSourcePattern("*.project").Returns(Changes("inside.project", "../outside.project"));
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "*.project" });
        int calls = 0;
        var action = new RecordingRestoreAction((_, _, _) =>
        {
            calls++;
            return Task.FromResult(true);
        });

        Func<Task> act = () => action.ProcessAsync(context, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*resolves outside directory*");
        calls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_PrimaryOutputOutsideOutputDirectory_ThrowsBeforeRestoring()
    {
        var action = new RecordingRestoreAction((_, _, _) => throw new InvalidOperationException("Unexpected restore."));

        Func<Task> act = () => action.ProcessAsync(Context(["../outside.project"]), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*resolves outside directory*");
    }

    [Fact]
    public async Task ProcessAsync_RootedConfiguredFileOutsideOutputDirectory_ThrowsBeforeRestoring()
    {
        PostActionOutputs outputs = Outputs();
        outputs.FileChanges.MatchSourcePattern("*.project").Returns(Changes(Path.Combine(_outputDirectory, "..", "outside.project")));
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "*.project" });
        var action = new RecordingRestoreAction((_, _, _) => throw new InvalidOperationException("Unexpected restore."));

        Func<Task> act = () => action.ProcessAsync(context, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*resolves outside directory*");
    }

    [Fact]
    public async Task ProcessAsync_NoConfiguredMatches_FailsWithoutFallingBack()
    {
        PostActionOutputs outputs = Outputs("first.project", "second.project");
        outputs.FileChanges.MatchSourcePattern("missing.project").Returns(Changes());
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = "missing.project" });
        List<string> targets = [];
        var action = new RecordingRestoreAction((_, path, _) =>
        {
            targets.Add(path);
            return Task.FromResult(true);
        });

        bool result = await action.ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        targets.Should().BeEmpty();
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[42, null]")]
    public async Task ProcessAsync_ArrayWithoutStrings_FailsWithoutFallingBack(string files)
    {
        PostActionOutputs outputs = Outputs("primary.project");
        outputs.FileChanges.MatchSourcePattern(files).Returns(Changes());
        PostActionContext context = Context(outputs, new Dictionary<string, string> { ["files"] = files });
        List<string> targets = [];
        var action = new RecordingRestoreAction((_, path, _) =>
        {
            targets.Add(path);
            return Task.FromResult(true);
        });

        bool result = await action.ProcessAsync(context, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        targets.Should().BeEmpty();
        outputs.FileChanges.Received(1).MatchSourcePattern(files);
    }

    [Fact]
    public async Task ProcessAsync_NoFilesArgument_UsesWorkloadFallback()
    {
        List<string> targets = [];
        var action = new RecordingRestoreAction((_, path, _) =>
        {
            targets.Add(path);
            return Task.FromResult(true);
        }, ["custom.project"]);

        bool result = await action.ProcessAsync(Context(["primary.project"]), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        targets.Should().Equal(Path.Combine(_outputDirectory, "custom.project"));
    }

    [Fact]
    public async Task ProcessAsync_NoTargets_SucceedsWithoutCallingRestore()
    {
        var action = new RecordingRestoreAction((_, _, _) => throw new InvalidOperationException("Unexpected restore."));

        bool result = await action.ProcessAsync(Context([]), TestContext.Current.CancellationToken);

        result.Should().BeTrue();
    }

    [Fact]
    public async Task ProcessAsync_RestoreCancels_PropagatesCancellationAndStops()
    {
        using CancellationTokenSource cancellation = new();
        int calls = 0;
        var action = new RecordingRestoreAction((_, _, token) =>
        {
            token.Should().Be(cancellation.Token);
            calls++;
            throw new OperationCanceledException(token);
        });

        Func<Task> act = () => action.ProcessAsync(Context(["first", "second"]), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        calls.Should().Be(1);
    }

    [Fact]
    public async Task ProcessAsync_AlreadyCancelled_DoesNotCallRestore()
    {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        var action = new RecordingRestoreAction((_, _, _) => throw new InvalidOperationException("Unexpected restore."));

        Func<Task> act = () => action.ProcessAsync(Context([]), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ProcessAsync_FinalRestoreCancels_PropagatesCancellation()
    {
        using CancellationTokenSource cancellation = new();
        var action = new RecordingRestoreAction((_, _, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult(true);
        });

        Func<Task> act = () => action.ProcessAsync(Context(["project"]), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private PostActionContext Context(IReadOnlyList<string> outputs, IReadOnlyDictionary<string, string>? arguments = null)
        => Context(Outputs([.. outputs]), arguments);

    private PostActionContext Context(PostActionOutputs outputs, IReadOnlyDictionary<string, string>? arguments = null)
        => new(new PostAction(Guid.Empty, arguments ?? new Dictionary<string, string>()), outputs, Substitute.For<IConfiguration>());

    private PostActionOutputs Outputs(params string[] primaryOutputs)
    {
        IDirectory directory = _fileSystem.GetDirectory(_outputDirectory);
        return new(directory, [.. primaryOutputs.Select(directory.GetFile)], Substitute.For<ITemplateFileChangeList>());
    }

    private sealed class RecordingRestoreAction(
        Func<PostActionContext, string, CancellationToken, Task<bool>> restore, IReadOnlyList<string>? fallback = null) : RestorePostAction
    {
        private readonly Func<PostActionContext, string, CancellationToken, Task<bool>> _restore =
            restore ?? throw new ArgumentNullException(nameof(restore));

        public override bool CanProcess(PostActionSelectionContext context) => true;

        protected override bool TryFindTargets(PostActionContext context, out IReadOnlyList<IFile> targets)
        {
            if (fallback is null)
            {
                return base.TryFindTargets(context, out targets);
            }

            targets = [.. fallback.Select(context.Outputs.OutputDirectory.GetFile)];
            return true;
        }

        protected override Task<bool> RestoreAsync(PostActionContext context, IFile target, CancellationToken cancellationToken)
            => _restore(context, target.FullName, cancellationToken);
    }
}
