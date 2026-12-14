// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.IO;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Python.Tests;

public class PythonProjectStackTests
{
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly IDirectory _directory;
    private readonly IProjectStack _stack = PythonWorkloadTests.Stack;

    public PythonProjectStackTests()
    {
        _directory = _fileSystem.AddDirectory("project");
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_MissingProjectReturnsNoFactsAndValidatesInputs()
    {
        IProjectStack stack = PythonWorkloadTests.Stack;
        IDirectory directory = _directory.GetDirectory("new");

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
    [InlineData("requirements.txt", "azure-functions", "pip")]
    [InlineData("pyproject.toml", "[project]\nname = 'app'", "pip")]
    [InlineData("pyproject.toml", "[tool.uv]", "uv")]
    [InlineData("pyproject.toml", "[tool.uv.pip]\nindex-url = 'https://example.test/simple'", "pip")]
    [InlineData("uv.lock", "version = 1", "uv")]
    [InlineData("poetry.lock", "", "pip")]
    public async Task GetProjectAttributesAsync_ReportsDetectedPackageManager(string file, string content, string manager)
    {
        WriteFile(_directory, file, content);

        PythonProjectAttributes attributes = await PythonWorkloadTests.Stack.GetProjectAttributesAsync(
            _directory, TestContext.Current.CancellationToken);

        attributes.PackageManager.Should().Be(manager == "uv" ? PythonPackageManager.Uv : PythonPackageManager.Pip);
        attributes.IsUvWorkspaceMember.Should().BeFalse();
        attributes.ToEnumerable().Should().BeEquivalentTo(new Dictionary<string, string> { ["packageManager"] = manager });
    }

    [Fact]
    public async Task GetProjectAttributesAsync_RechecksFilesWithoutCachingFactsOrCreationDefaults()
    {
        IDirectory directory = _directory.GetDirectory("new");
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        PythonProjectAttributes initial = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);
        directory.Create();
        PythonProjectAttributes empty = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);
        IFile uvLock = WriteFile(directory, "uv.lock", "version = 1");

        PythonProjectAttributes uv = await stack.GetProjectAttributesAsync(directory, TestContext.Current.CancellationToken);
        uvLock.Delete();
        WriteFile(directory, "requirements.txt", "azure-functions");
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
        IDirectory app = _directory.GetDirectory("apps/function-app");
        WriteFile(_directory, "pyproject.toml", "[tool.uv.workspace]\nmembers = ['apps/*']");
        WriteFile(app, "pyproject.toml", "[project]\nname = 'function-app'");
        WriteFile(app, "function_app.py", string.Empty);

        PythonProjectAttributes attributes = await PythonWorkloadTests.Stack.GetProjectAttributesAsync(
            app, TestContext.Current.CancellationToken);

        attributes.Should().Be(new PythonProjectAttributes(PythonPackageManager.Pip, true, true));
        attributes.ToEnumerable().Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["packageManager"] = "pip",
            ["uvWorkspace"] = "member",
            ["programmingModel"] = "v2",
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadProjectAttributesAsync_ReportsPackageManagerAlongsideUnambiguousModel(bool hasLegacyFunction)
    {
        WriteFile(_directory, "uv.lock", "version = 1");
        WriteFile(_directory, "function_app.py", string.Empty);
        if (hasLegacyFunction)
        {
            WriteFile(_directory, "function.json", "{}");
        }

        PythonProjectAttributes typed = await PythonWorkloadTests.Stack.GetProjectAttributesAsync(
            _directory, TestContext.Current.CancellationToken);
        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(
            _directory, TestContext.Current.CancellationToken);

        typed.PackageManager.Should().Be(PythonPackageManager.Uv);
        typed.HasV2ProgrammingModel.Should().Be(!hasLegacyFunction);
        Dictionary<string, string> expected = new() { ["packageManager"] = "uv" };
        if (!hasLegacyFunction)
        {
            expected["programmingModel"] = "v2";
        }

        typed.ToEnumerable().Should().BeEquivalentTo(expected);
        attributes.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_InterfaceSerializesTheTypedAttributes()
    {
        PythonProjectStack stack = Substitute.For<PythonProjectStack>(PythonWorkloadTests.Stack.Descriptor, new PythonPackageManagerDetector());
        IDirectory directory = _directory;
        using CancellationTokenSource cancellation = new();
        stack.GetProjectAttributesAsync(directory, cancellation.Token)
            .Returns(new ValueTask<PythonProjectAttributes>(new PythonProjectAttributes(PythonPackageManager.Uv, true, true)));
        IProjectStack contract = stack;

        IEnumerable<KeyValuePair<string, string>> attributes = await contract.ReadProjectAttributesAsync(directory, cancellation.Token);

        attributes.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["packageManager"] = "uv",
            ["uvWorkspace"] = "member",
            ["programmingModel"] = "v2",
        });
        await stack.Received(1).GetProjectAttributesAsync(directory, cancellation.Token);
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_UnreadableManifest_ReportsResolutionFailure()
    {
        IOException failure = new("Manifest is unavailable.");
        IProjectStack stack = new PythonProjectStack(PythonWorkloadTests.Stack.Descriptor, new(_ => throw failure));

        ProjectAttributeResolutionException exception = await Assert.ThrowsAsync<ProjectAttributeResolutionException>(
            () => stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken).AsTask());

        exception.Message.Should().Contain("pyproject.toml");
        exception.InnerException.Should().BeOfType<PythonManifestReadException>().Which.InnerException.Should().BeSameAs(failure);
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
            WriteFile(_directory, "function_app.py", "import azure.functions as func");
        }

        if (legacy is not null)
        {
            WriteFile(_directory, legacy, "{}");
        }

        IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);

        attributes.Should().Equal(expectedV2 ? new Dictionary<string, string> { ["programmingModel"] = "v2" } : []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadProjectAttributesAsync_LinkedVirtualEnvironmentIsSkipped(bool nested)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-python-stack-");
        try
        {
            DirectoryInfo project = root.CreateSubdirectory("project");
            DirectoryInfo target = root.CreateSubdirectory("venv");
            string parent = nested ? project.CreateSubdirectory(".venv").FullName : project.FullName;
            string link = Path.Combine(parent, nested ? "lib64" : ".venv");
            File.WriteAllText(Path.Combine(project.FullName, "function_app.py"), "import azure.functions as func");
            File.WriteAllText(Path.Combine(target.FullName, "function.json"), "{}");
            try
            {
                Directory.CreateSymbolicLink(link, target.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
            }

            IEnumerable<KeyValuePair<string, string>> attributes = await _stack.ReadProjectAttributesAsync(
                CreatePhysicalDirectory(project), TestContext.Current.CancellationToken);

            attributes.Should().Equal(new Dictionary<string, string> { ["programmingModel"] = "v2" });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReadProjectAttributesAsync_RereadsFilesAndIgnoresSavedAttributes()
    {
        const string config = """{"stack":{"runtime":"python","attributes":{"programmingModel":"v2"}}}""";
        IFile configFile = WriteFile(_directory, ".func/config.json", config);
        IEnumerable<KeyValuePair<string, string>> missing = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);
        WriteFile(_directory, "function_app.py", string.Empty);
        IEnumerable<KeyValuePair<string, string>> detected = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);
        WriteFile(_directory, "function.json", "{}");
        IEnumerable<KeyValuePair<string, string>> mixed = await _stack.ReadProjectAttributesAsync(_directory, TestContext.Current.CancellationToken);

        missing.Should().BeEmpty();
        detected.Should().Equal(new Dictionary<string, string> { ["programmingModel"] = "v2" });
        mixed.Should().BeEmpty();
        (await configFile.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(config);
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
        DirectoryInfo root = Directory.CreateTempSubdirectory("func-python-stack-");
        try
        {
            string path = Path.Combine(root.FullName, "function_app.py");
            using FileStream locked = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            IDirectory directory = CreatePhysicalDirectory(root);

            ProjectAttributeResolutionException exception = await Assert.ThrowsAsync<ProjectAttributeResolutionException>(
                () => _stack.ReadProjectAttributesAsync(directory, TestContext.Current.CancellationToken).AsTask());

            exception.InnerException.Should().BeOfType<IOException>();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class UnreadableProjectStack(Exception failure) : PythonProjectStack(PythonWorkloadTests.Stack.Descriptor, new())
    {
        internal override bool HasV2EntryPoint(IDirectory directory, CancellationToken cancellationToken)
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
            _directory.GetDirectory("unused-project"), "App");

        (await stack.GetInitTemplateAsync(context, TestContext.Current.CancellationToken)).Should().Be("Azure.Functions.Cli.Python.Project.Python");
        (await stack.GetInitTemplateAsync(context with { Operation = ProjectInitOperation.Adopt },
            TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task GetInitTemplateAsync_RejectsInvalidInputsAndCancellation()
    {
        PythonProjectStack stack = PythonWorkloadTests.Stack;
        ProjectInitContext context = new(ProjectInitOperation.Create, stack.SupportedLanguages[0],
            _directory.GetDirectory("unused-project"), null);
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

    private IFile WriteFile(IDirectory directory, string name, string content) => _fileSystem.AddFile(directory.GetFile(name).FullName, content);

    // Keep reparse points and file sharing behavior under test without depending on the CLI adapter.
    private static IDirectory CreatePhysicalDirectory(DirectoryInfo info)
    {
        IDirectory directory = Substitute.For<IDirectory>();
        directory.FullName.Returns(info.FullName);
        directory.Attributes.Returns(_ => info.Attributes);
        directory.GetFile(Arg.Any<string>()).Returns(call => CreatePhysicalFile(Path.Combine(info.FullName, call.Arg<string>())));
        directory.EnumerateDirectories(Arg.Any<string>(), Arg.Any<SearchOption>()).Returns(call =>
            info.EnumerateDirectories(call.Arg<string>(), call.Arg<SearchOption>()).Select(CreatePhysicalDirectory));
        return directory;
    }

    private static IFile CreatePhysicalFile(string path)
    {
        IFile file = Substitute.For<IFile>();
        file.FullName.Returns(path);
        file.Exists.Returns(_ => File.Exists(path));
        file.Attributes.Returns(_ => File.GetAttributes(path));
        file.Open(Arg.Any<FileStreamOptions>()).Returns(call => File.Open(path, call.Arg<FileStreamOptions>()));
        return file;
    }
}
