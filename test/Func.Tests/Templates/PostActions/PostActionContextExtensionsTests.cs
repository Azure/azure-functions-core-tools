// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.Extensions.Configuration;
using Azure.Functions.Cli.Tests.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class PostActionContextExtensionsTests
{
    private static IEnumerable<TemplateFileChange> Changes(params string[] targetPaths)
        => targetPaths.Select(path => new TemplateFileChange(path, path, TemplateFileChangeKind.Create));

    private readonly string _outputDirectory = Path.Combine(Path.GetTempPath(), "func-post-action-base");
    private readonly PostActionOutputs _outputs;

    public PostActionContextExtensionsTests()
    {
        _outputs = new PostActionOutputs(new InMemoryFileSystem().GetDirectory(_outputDirectory), [], Substitute.For<ITemplateFileChangeList>());
    }

    [Fact]
    public void GetConfiguredFiles_CustomArgumentAndFilter_ResolvesTargetsInOrder()
    {
        _outputs.FileChanges.MatchSourcePattern("*.csproj").Returns(Changes("one.csproj", "ignore.txt"));
        _outputs.FileChanges.MatchSourcePattern("*.fsproj").Returns(Changes("nested/two.fsproj", "one.csproj"));
        PostActionContext context = Context(new Dictionary<string, string>
        {
            ["files"] = "unused",
            ["projects"] = "*.csproj;*.fsproj",
        });

        IReadOnlyList<IFile> result = context.GetConfiguredFiles("projects", file => !file.Name.EndsWith(".txt", StringComparison.Ordinal));

        result.Select(file => file.FullName).Should().Equal(
            Path.Combine(_outputDirectory, "one.csproj"),
            Path.Combine(_outputDirectory, "nested", "two.fsproj"),
            Path.Combine(_outputDirectory, "one.csproj"));
        Received.InOrder(() =>
        {
            _outputs.FileChanges.MatchSourcePattern("*.csproj");
            _outputs.FileChanges.MatchSourcePattern("*.fsproj");
        });
    }

    [Theory]
    [InlineData("\"a.csproj;b.csproj\"", new string[] { "a.csproj", "b.csproj" }, new string[] { "first.project", "second.project" })]
    [InlineData("[\"a.csproj\", \"b.csproj\"]", new string[] { "a.csproj", "b.csproj" }, new string[] { "first.project", "second.project" })]
    [InlineData("[\"a.csproj\", 42, null, \"b.csproj\"]", new string[] { "a.csproj", "b.csproj" }, new string[] { "first.project", "second.project" })]
    [InlineData("[\"a;b.csproj\"]", new string[] { "a;b.csproj" }, new string[] { "semicolon.project" })]
    [InlineData("[]", new string[] { "[]" }, new string[] { })]
    [InlineData("[42, null]", new string[] { "[42, null]" }, new string[] { })]
    [InlineData("broken[;b.csproj", new string[] { "broken[", "b.csproj" }, new string[] { "broken.project", "second.project" })]
    public void GetConfiguredFiles_ParsesConfiguredPatternsInOrder(string files, string[] expectedPatterns, string[] expectedTargets)
    {
        List<string> receivedPatterns = [];
        _outputs.FileChanges.MatchSourcePattern(Arg.Any<string>()).Returns(call =>
        {
            string pattern = call.Arg<string>();
            receivedPatterns.Add(pattern);
            return pattern switch
            {
                "a.csproj" => Changes("first.project"),
                "b.csproj" => Changes("second.project"),
                "a;b.csproj" => Changes("semicolon.project"),
                "broken[" => Changes("broken.project"),
                _ => [],
            };
        });
        PostActionContext context = Context(new Dictionary<string, string> { ["files"] = files });

        IReadOnlyList<IFile> result = context.GetConfiguredFiles("files");

        receivedPatterns.Should().Equal(expectedPatterns);
        result.Select(file => file.FullName).Should().Equal(expectedTargets.Select(target => Path.Combine(_outputDirectory, target)));
    }

    [Fact]
    public void GetConfiguredFiles_ArgumentName_IsRequired()
    {
        typeof(PostActionContextExtensions).GetMethod(nameof(PostActionContextExtensions.GetConfiguredFiles))!
            .GetParameters().Single(parameter => parameter.Name == "argumentName").IsOptional.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void TryGetConfiguredFiles_ArgumentMissingOrBlank_ReturnsFalse(string? files)
    {
        Dictionary<string, string> arguments = [];
        if (files is not null)
        {
            arguments["files"] = files;
        }

        PostActionContext context = Context(arguments);

        bool configured = context.TryGetConfiguredFiles("files", out IReadOnlyList<IFile> result);

        configured.Should().BeFalse();
        result.Should().BeEmpty();
        _outputs.FileChanges.DidNotReceiveWithAnyArgs().MatchSourcePattern(default!);
    }

    [Fact]
    public void TryGetConfiguredFiles_ConfiguredPatterns_ReturnsFilteredTargets()
    {
        _outputs.FileChanges.MatchSourcePattern("*.proj").Returns(Changes("app.proj", "ignore.txt"));
        PostActionContext context = Context(new Dictionary<string, string> { ["files"] = "*.proj" });

        bool configured = context.TryGetConfiguredFiles(
            "files", out IReadOnlyList<IFile> files, file => file.Name.EndsWith(".proj", StringComparison.Ordinal));

        configured.Should().BeTrue();
        files.Select(file => file.FullName).Should().Equal(Path.Combine(_outputDirectory, "app.proj"));
    }

    [Fact]
    public void TryGetConfiguredFiles_ConfiguredWithoutMatches_ReturnsTrue()
    {
        _outputs.FileChanges.MatchSourcePattern("missing.proj").Returns(Changes());
        PostActionContext context = new(
            new PostAction(Guid.Empty, new Dictionary<string, string> { ["files"] = "missing.proj" }),
            _outputs,
            Substitute.For<IConfiguration>());

        bool configured = context.TryGetConfiguredFiles("files", out IReadOnlyList<IFile> files);

        configured.Should().BeTrue();
        files.Should().BeEmpty();
    }

    [Theory]
    [InlineData("App.csproj;..\\Other.csproj")]
    [InlineData("[\"App.csproj\", \"..\\\\Other.csproj\"]")]
    public void GetConfiguredPaths_ResolvesAgainstOutputWithoutMatching(string paths)
    {
        PostActionContext context = Context(new Dictionary<string, string>
        {
            ["targetFiles"] = paths.Replace('\\', Path.DirectorySeparatorChar),
        });

        IReadOnlyList<string> result = context.GetConfiguredPaths("targetFiles");

        result.Should().HaveCount(2);
        result[0].Should().Be(Path.Combine(_outputDirectory, "App.csproj"));
        result[1].Should().Be(Path.GetFullPath(Path.Combine(_outputDirectory, "..", "Other.csproj")));
        _outputs.FileChanges.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void GetConfiguredPaths_MissingArgument_ReturnsEmpty()
    {
        Context(new Dictionary<string, string>()).GetConfiguredPaths("targetFiles").Should().BeEmpty();
    }

    [Fact]
    public void GetConfiguredPaths_EmptyJsonArray_ReturnsEmpty()
    {
        PostActionContext context = Context(new Dictionary<string, string> { ["targetFiles"] = "[]" });

        context.GetConfiguredPaths("targetFiles").Should().BeEmpty();
    }

    [Fact]
    public void FileHelpers_NullContextOrInvalidArguments_Throw()
    {
        PostActionContext context = Context(new Dictionary<string, string>());

        FluentActions.Invoking(() => PostActionContextExtensions.GetConfiguredFiles(null!, "files")).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => context.GetConfiguredFiles(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => context.GetConfiguredFiles(" ")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PostActionContextExtensions.TryGetConfiguredFiles(null!, "files", out _))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => context.TryGetConfiguredFiles(null!, out _)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => context.TryGetConfiguredFiles(" ", out _)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PostActionContextExtensions.GetConfiguredPaths(null!, "files"))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => context.GetConfiguredPaths(" ")).Should().Throw<ArgumentException>();
    }

    private PostActionContext Context(IReadOnlyDictionary<string, string> arguments)
        => new(new PostAction(Guid.Empty, arguments), _outputs, Substitute.For<IConfiguration>());
}
