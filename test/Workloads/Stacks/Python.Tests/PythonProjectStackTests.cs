// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonProjectStackTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"python-attributes-{Guid.NewGuid():N}");

    public PythonProjectStackTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task ReadProjectAttributesAsync_NewProjectReturnsNoFactsAndValidatesInputs()
    {
        IProjectStack stack = PythonWorkloadTests.Stack;
        DirectoryInfo directory = new(Path.Combine(_directory, "new"));

        IEnumerable<KeyValuePair<string, string>> attributes = await stack.ReadProjectAttributesAsync(
            directory, TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
        await Assert.ThrowsAsync<ArgumentNullException>(() => stack.ReadProjectAttributesAsync(
            null!, TestContext.Current.CancellationToken).AsTask());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => stack.ReadProjectAttributesAsync(directory, cancellation.Token).AsTask());
    }

    [Theory]
    [InlineData("requirements.txt", "azure-functions", "pip")]
    [InlineData("pyproject.toml", "[project]\nname = 'app'", "pip")]
    [InlineData("pyproject.toml", "[tool.uv]", "uv")]
    [InlineData("pyproject.toml", "[tool.uv.pip]\nindex-url = 'https://example.test/simple'", "pip")]
    [InlineData("uv.lock", "version = 1", "uv")]
    [InlineData("poetry.lock", "", "pip")]
    public async Task GetProjectAttributesAsync_ReportsDetectedPackageManager(string file, string content, string manager)
    {
        File.WriteAllText(Path.Combine(_directory, file), content);

        PythonProjectAttributes attributes = await PythonWorkloadTests.Stack.GetProjectAttributesAsync(
            new DirectoryInfo(_directory), TestContext.Current.CancellationToken);

        attributes.PackageManager.Should().Be(manager == "uv" ? PythonPackageManager.Uv : PythonPackageManager.Pip);
        attributes.IsUvWorkspaceMember.Should().BeFalse();
        attributes.ToEnumerable().Should().BeEquivalentTo(new Dictionary<string, string> { ["packageManager"] = manager });
    }

    [Fact]
    public async Task GetProjectAttributesAsync_RechecksFilesWithoutCachingFactsOrCreationDefaults()
    {
        DirectoryInfo directory = new(Path.Combine(_directory, "new"));
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        PythonProjectAttributes initial = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(directory.FullName);
        PythonProjectAttributes empty = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(directory.FullName, "uv.lock"), "version = 1");

        PythonProjectAttributes uv = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(directory.FullName, "uv.lock"));
        File.WriteAllText(Path.Combine(directory.FullName, "requirements.txt"), "azure-functions");
        PythonProjectAttributes pip = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);

        initial.Should().Be(new PythonProjectAttributes(null, false));
        empty.Should().Be(new PythonProjectAttributes(null, false));
        initial.ToEnumerable().Should().BeEmpty();
        empty.ToEnumerable().Should().BeEmpty();
        uv.Should().Be(new PythonProjectAttributes(PythonPackageManager.Uv, false));
        pip.Should().Be(new PythonProjectAttributes(PythonPackageManager.Pip, false));
        uv.ToEnumerable().Should().BeEquivalentTo(new Dictionary<string, string> { ["packageManager"] = "uv" });
        pip.ToEnumerable().Should().BeEquivalentTo(new Dictionary<string, string> { ["packageManager"] = "pip" });
    }

    [Fact]
    public async Task GetProjectAttributesAsync_ReportsWorkspaceMembershipAsAScalarFact()
    {
        string app = Directory.CreateDirectory(Path.Combine(_directory, "apps", "function-app")).FullName;
        File.WriteAllText(Path.Combine(_directory, "pyproject.toml"), "[tool.uv.workspace]\nmembers = ['apps/*']");
        File.WriteAllText(Path.Combine(app, "pyproject.toml"), "[project]\nname = 'function-app'");

        PythonProjectAttributes attributes = await PythonWorkloadTests.Stack.GetProjectAttributesAsync(
            new DirectoryInfo(app), TestContext.Current.CancellationToken);

        attributes.Should().Be(new PythonProjectAttributes(PythonPackageManager.Pip, true));
        attributes.ToEnumerable().Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["packageManager"] = "pip",
            ["uvWorkspace"] = "member",
        });
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_InterfaceSerializesTheTypedAttributes()
    {
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        DirectoryInfo directory = new(_directory);
        using CancellationTokenSource cancellation = new();
        stack.GetProjectAttributesAsync(directory, cancellation.Token)
            .Returns(new ValueTask<PythonProjectAttributes>(new PythonProjectAttributes(PythonPackageManager.Uv, true)));
        IProjectStack contract = stack;

        IEnumerable<KeyValuePair<string, string>> attributes = await contract.ReadProjectAttributesAsync(directory, cancellation.Token);

        attributes.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["packageManager"] = "uv",
            ["uvWorkspace"] = "member",
        });
        await stack.Received(1).GetProjectAttributesAsync(directory, cancellation.Token);
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_UnreadableManifest_ReportsResolutionFailure()
    {
        IOException failure = new("Manifest is unavailable.");
        IProjectStack stack = new PythonProjectStack(PythonWorkloadTests.Stack.Descriptor, new(_ => throw failure));

        ProjectAttributeResolutionException exception = await Assert.ThrowsAsync<ProjectAttributeResolutionException>(
            () => stack.ReadProjectAttributesAsync(new DirectoryInfo(_directory), TestContext.Current.CancellationToken).AsTask());

        exception.Message.Should().Contain("pyproject.toml");
        exception.InnerException.Should().BeOfType<PythonManifestReadException>().Which.InnerException.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task GetInitTemplateAsync_SelectsIdentityAndSkipsAdoption()
    {
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        ProjectInitContext context = new(ProjectInitOperation.Create, stack.SupportedLanguages[0],
            WorkingDirectory.FromExplicit(Path.Combine(Path.GetTempPath(), "unused-project")), "App");

        (await stack.GetInitTemplateAsync(context, TestContext.Current.CancellationToken)).Should().Be("Azure.Functions.Cli.Python.Project.Python");
        (await stack.GetInitTemplateAsync(context with { Operation = ProjectInitOperation.Adopt },
            TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task GetInitTemplateAsync_RejectsInvalidInputsAndCancellation()
    {
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        ProjectInitContext context = new(ProjectInitOperation.Create, stack.SupportedLanguages[0],
            WorkingDirectory.FromExplicit(Path.Combine(Path.GetTempPath(), "unused-project")), null);
        await Assert.ThrowsAsync<ArgumentNullException>(() => stack.GetInitTemplateAsync(null!, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => stack.GetInitTemplateAsync(
            context with { Language = new("unknown", "Unknown") }, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => stack.GetInitTemplateAsync(
            context with { Operation = (ProjectInitOperation)99 }, TestContext.Current.CancellationToken).AsTask());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => stack.GetInitTemplateAsync(context, cancellation.Token).AsTask());
        FluentActions.Invoking(() => new PythonProjectStack(null!, new())).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new PythonProjectStack(PythonWorkloadTests.Stack.Descriptor, null!)).Should().Throw<ArgumentNullException>();
    }
}
