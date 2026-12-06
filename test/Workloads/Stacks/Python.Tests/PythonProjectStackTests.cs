// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonProjectStackTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("func-python-stack-");
    private readonly IProjectStack _stack = PythonWorkloadTests.Stack;

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task ReadProjectAttributesAsync_MissingProjectReturnsNoFactsAndValidatesInputs()
    {
        IProjectStack stack = PythonWorkloadTests.Stack;
        DirectoryInfo directory = new(Path.Combine(Path.GetTempPath(), "unused-project"));

        IEnumerable<KeyValuePair<string, string>> attributes = await stack.ReadProjectAttributesAsync(
            directory, TestContext.Current.CancellationToken);

        attributes.Should().BeEmpty();
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => stack.ReadProjectAttributesAsync(null!, TestContext.Current.CancellationToken).AsTask());
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => stack.ReadProjectAttributesAsync(directory, cancellation.Token).AsTask());
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    [InlineData(false, "Timer/function.json", false)]
    [InlineData(true, "function.json", false)]
    [InlineData(true, "Timer/function.json", false)]
    [InlineData(true, "functions/nested/function.json", true)]
    public async Task ReadProjectAttributesAsync_UsesOnlyHostFunctionFolders(bool entryPoint, string? legacy, bool expectedV2)
    {
        if (entryPoint)
        {
            File.WriteAllText(Path.Combine(_directory.FullName, "function_app.py"), "import azure.functions as func");
        }

        if (legacy is not null)
        {
            string path = Path.Combine(_directory.FullName, legacy);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
        }

        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);

        attributes.Should().Equal(expectedV2 ? new Dictionary<string, string> { ["programmingModel"] = "v2" } : []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadProjectAttributesAsync_LinkedVirtualEnvironmentIsSkipped(bool nested)
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "function_app.py"), "import azure.functions as func");
        DirectoryInfo target = Directory.CreateTempSubdirectory("func-python-venv-");
        string parent = nested ? Directory.CreateDirectory(Path.Combine(_directory.FullName, ".venv")).FullName : _directory.FullName;
        string link = Path.Combine(parent, nested ? "lib64" : ".venv");
        try
        {
            File.WriteAllText(Path.Combine(target.FullName, "function.json"), "{}");
            try
            {
                Directory.CreateSymbolicLink(link, target.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
            }

            IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);

            attributes.Should().Equal(new Dictionary<string, string> { ["programmingModel"] = "v2" });
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            target.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_RereadsFilesAndIgnoresSavedAttributes()
    {
        string configPath = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory.FullName, ".func")).FullName, "config.json");
        const string config = """{"stack":{"runtime":"python","attributes":{"programmingModel":"v2"}}}""";
        File.WriteAllText(configPath, config);
        IEnumerable<KeyValuePair<string, string>> missing = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(_directory.FullName, "function_app.py"), string.Empty);
        IEnumerable<KeyValuePair<string, string>> detected = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(_directory.FullName, "function.json"), "{}");
        IEnumerable<KeyValuePair<string, string>> mixed = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);

        missing.Should().BeEmpty();
        detected.Should().Equal(new Dictionary<string, string> { ["programmingModel"] = "v2" });
        mixed.Should().BeEmpty();
        File.ReadAllText(configPath).Should().Be(config);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadProjectAttributesAsync_UnreadableEvidenceReportsResolutionFailure(bool accessDenied)
    {
        Exception failure = accessDenied ? new UnauthorizedAccessException("Unreadable file") : new IOException("Unreadable file");
        IProjectStack stack = new UnreadableProjectStack(failure);

        ProjectAttributeResolutionException exception = await Assert.ThrowsAsync<ProjectAttributeResolutionException>(() => stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken).AsTask());

        exception.InnerException.Should().BeSameAs(failure);
        exception.Message.Should().Contain(_directory.FullName);
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_UnexpectedFailureIsNotWrapped()
    {
        InvalidOperationException failure = new("Unexpected failure");
        IProjectStack stack = new UnreadableProjectStack(failure);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken).AsTask());

        exception.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_LockedEntryPointReportsResolutionFailure()
    {
        string path = Path.Combine(_directory.FullName, "function_app.py");
        File.WriteAllText(path, string.Empty);
        using FileStream locked = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        ProjectAttributeResolutionException exception = await Assert.ThrowsAsync<ProjectAttributeResolutionException>(() => _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken).AsTask());

        exception.InnerException.Should().BeOfType<IOException>();
    }

    private sealed class UnreadableProjectStack(Exception failure) : PythonProjectStack(PythonWorkloadTests.Stack.Descriptor)
    {
        internal override bool HasV2EntryPoint(DirectoryInfo directory, CancellationToken cancellationToken)
        {
            cancellationToken.Should().Be(TestContext.Current.CancellationToken);
            throw failure;
        }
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
        FluentActions.Invoking(() => new PythonProjectStack(null!)).Should().Throw<ArgumentNullException>();
    }
}
