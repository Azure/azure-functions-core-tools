// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.TestHelpers.Common.IO;

namespace Azure.Functions.Cli.Workloads.Node.Tests;

public sealed class NodeProjectStackAttributeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"node-attributes-{Guid.NewGuid():N}");
    private readonly NodeProjectStack _stack = NodeWorkloadTests.Stack;
    private readonly InMemoryFileSystem _fileSystem = new();

    public NodeProjectStackAttributeTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("dependencies", "^4.0.0", "v4")]
    [InlineData("devDependencies", "~3.2.0", "v3")]
    [InlineData("optionalDependencies", "^4.0.0", "v4")]
    [InlineData("optionalDependencies", "~3.2.0", "v3")]
    [InlineData("dependencies", "4", "v4")]
    [InlineData("dependencies", "4.x", "v4")]
    [InlineData("dependencies", "4.1.*", "v4")]
    [InlineData("dependencies", "v4.0.0", "v4")]
    [InlineData("dependencies", ">=3.0.0", null)]
    [InlineData("dependencies", "^3.0.0 || ^4.0.0", null)]
    [InlineData("dependencies", "latest", null)]
    [InlineData("dependencies", "file:../functions", null)]
    [InlineData("dependencies", "4.x.0", null)]
    public async Task ReadProjectAttributesAsync_ReportsOnlyUnambiguousDeclaredModels(
        string section, string version, string? model)
    {
        string json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [section] = new Dictionary<string, string> { ["@azure/functions"] = version },
        });
        _fileSystem.AddFile(Path.Combine(_directory, "package.json"), json);

        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(
            _fileSystem.GetDirectory(_directory), TestContext.Current.CancellationToken);

        if (model is null)
        {
            attributes.Should().BeEmpty();
        }
        else
        {
            attributes.Should().BeEquivalentTo(new Dictionary<string, string> { ["programmingModel"] = model });
        }
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_RechecksFilesAfterModelChanges()
    {
        Azure.Functions.Cli.IO.IDirectory directory = _fileSystem.GetDirectory(_directory);
        string package = Path.Combine(_directory, "package.json");
        _fileSystem.AddFile(package, """{"dependencies":{"@azure/functions":"^4.0.0"}}""");

        IEnumerable<KeyValuePair<string, string>> initial = await _stack.ReadProjectAttributesAsync(
            directory, TestContext.Current.CancellationToken);
        _fileSystem.AddFile(package, """{"dependencies":{"@azure/functions":"^3.0.0"}}""");
        IEnumerable<KeyValuePair<string, string>> updated = await _stack.ReadProjectAttributesAsync(
            directory, TestContext.Current.CancellationToken);

        initial.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("programmingModel", "v4"));
        updated.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("programmingModel", "v3"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"dependencies":{"@azure/functions":4}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"^4.0.0"},"devDependencies":{"@azure/functions":"^3.0.0"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"^4.0.0"},"optionalDependencies":{"@azure/functions":"^3.0.0"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"^3.0.0"},"optionalDependencies":{"@azure/functions":"^4.0.0"}}""")]
    [InlineData("""{"devDependencies":{"@azure/functions":"^4.0.0"},"optionalDependencies":{"@azure/functions":"^3.0.0"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"^4.0.0"},"optionalDependencies":{"@azure/functions":"file:../functions"}}""")]
    [InlineData("""{"dependencies":{"@azure/functions":"^4.0.0"},"optionalDependencies":{"@azure/functions":null}}""")]
    public async Task ReadProjectAttributesAsync_UncertainProject_OmitsModel(string package)
    {
        _fileSystem.AddFile(Path.Combine(_directory, "package.json"), package);

        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(
            _fileSystem.GetDirectory(_directory), TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_ConsistentOptionalDependency_ReportsModel()
    {
        string package = """
            {"dependencies":{"@azure/functions":"^4.0.0"},"optionalDependencies":{"@azure/functions":"~4.2.0"}}
            """;
        _fileSystem.AddFile(Path.Combine(_directory, "package.json"), package);

        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(
            _fileSystem.GetDirectory(_directory), TestContext.Current.CancellationToken);

        attributes.Should().BeEquivalentTo(new Dictionary<string, string> { ["programmingModel"] = "v4" });
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_NewProject_ReturnsNoAttributes()
    {
        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(
            _fileSystem.GetDirectory(Path.Combine(_directory, "new")), TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    public async Task ReadProjectAttributesAsync_MalformedPackage_ReportsResolutionFailure(string content)
    {
        string package = Path.Combine(_directory, "package.json");
        _fileSystem.AddFile(package, content);

        Func<Task> detect = () => _stack.ReadProjectAttributesAsync(
            _fileSystem.GetDirectory(_directory), TestContext.Current.CancellationToken).AsTask();

        (await detect.Should().ThrowAsync<ProjectAttributeResolutionException>())
            .Which.Should().Match<ProjectAttributeResolutionException>(
                ex => ex.Message.Contains(package) && ex.InnerException is JsonException);
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_ValidatesArgumentsAndCancellation()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _stack.ReadProjectAttributesAsync(
            null!, TestContext.Current.CancellationToken).AsTask());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _stack.ReadProjectAttributesAsync(
            _fileSystem.GetDirectory(_directory), cancellation.Token).AsTask());
    }
}
