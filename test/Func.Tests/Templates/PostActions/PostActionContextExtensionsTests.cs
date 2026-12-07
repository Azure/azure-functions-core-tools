// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.TestHelpers.Common.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.PostActions;

public sealed class PostActionContextExtensionsTests
{
    private readonly IPostActionFileMatcher _matcher = Substitute.For<IPostActionFileMatcher>();
    private readonly string _outputDirectory = Path.Combine(Path.GetTempPath(), "func-post-action-base");
    private readonly InMemoryFileSystem _fileSystem = new();

    [Fact]
    public void GetConfiguredFiles_CustomArgumentAndFilter_ResolvesTargetsInOrder()
    {
        _matcher.MatchTargetPaths("*.csproj").Returns(["one.csproj", "ignore.txt"]);
        _matcher.MatchTargetPaths("*.fsproj").Returns(["nested/two.fsproj", "one.csproj"]);
        PostActionContext context = Context(new Dictionary<string, string>
        {
            ["files"] = "unused",
            ["projects"] = "*.csproj;*.fsproj",
        });

        IReadOnlyList<IFile> result = context.GetConfiguredFiles(
            "projects", path => !path.FullName.EndsWith(".txt", StringComparison.Ordinal));

        result.Select(file => file.FullName).Should().Equal(
            Path.Combine(_outputDirectory, "one.csproj"),
            Path.Combine(_outputDirectory, "nested", "two.fsproj"),
            Path.Combine(_outputDirectory, "one.csproj"));
        Received.InOrder(() =>
        {
            _matcher.MatchTargetPaths("*.csproj");
            _matcher.MatchTargetPaths("*.fsproj");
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
        _matcher.MatchTargetPaths(Arg.Any<string>()).Returns(call =>
        {
            string pattern = call.Arg<string>();
            receivedPatterns.Add(pattern);
            return pattern switch
            {
                "a.csproj" => ["first.project"],
                "b.csproj" => ["second.project"],
                "a;b.csproj" => ["semicolon.project"],
                "broken[" => ["broken.project"],
                _ => [],
            };
        });
        PostActionContext context = Context(new Dictionary<string, string> { ["files"] = files });

        IReadOnlyList<IFile> result = context.GetConfiguredFiles("files");

        receivedPatterns.Should().Equal(expectedPatterns);
        result.Select(file => file.FullName).Should().Equal(
            expectedTargets.Select(target => Path.Combine(_outputDirectory, target)));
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

        bool configured = context.TryGetConfiguredFiles("files", out IReadOnlyList<IFile> paths);

        configured.Should().BeFalse();
        paths.Should().BeEmpty();
        _matcher.DidNotReceiveWithAnyArgs().MatchTargetPaths(default!);
    }

    [Fact]
    public void TryGetConfiguredFiles_ConfiguredPatterns_ReturnsFilteredTargets()
    {
        _matcher.MatchTargetPaths("*.proj").Returns(["app.proj", "ignore.txt"]);
        PostActionContext context = Context(new Dictionary<string, string> { ["files"] = "*.proj" });

        bool configured = context.TryGetConfiguredFiles(
            "files", out IReadOnlyList<IFile> paths,
            path => path.FullName.EndsWith(".proj", StringComparison.Ordinal));

        configured.Should().BeTrue();
        paths.Select(file => file.FullName).Should().Equal(Path.Combine(_outputDirectory, "app.proj"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetConfiguredFiles_ConfiguredWithoutMatches_ReturnsTrue(bool hasMatcher)
    {
        _matcher.MatchTargetPaths("missing.proj").Returns([]);
        PostActionContext context = new(
            Guid.Empty,
            new Dictionary<string, string> { ["files"] = "missing.proj" },
            null,
            null,
            false,
            _fileSystem.GetDirectory(_outputDirectory),
            [],
            [],
            fileMatcher: hasMatcher ? _matcher : null);

        bool configured = context.TryGetConfiguredFiles("files", out IReadOnlyList<IFile> paths);

        configured.Should().BeTrue();
        paths.Should().BeEmpty();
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
        _matcher.ReceivedCalls().Should().BeEmpty();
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
        => new(
            Guid.Empty, arguments, null, null, false,
            _fileSystem.GetDirectory(_outputDirectory), [], [], fileMatcher: _matcher);
}
