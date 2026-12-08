// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.IO;
using CliIO = Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.Configuration;

public sealed class ProjectStackConfigurationTests : IDisposable
{
    private readonly CliIO.TempDirectory _directory = new CliIO.SystemFileSystem().CreateTempDirectory();
    private readonly ProjectStackConfiguration _config = new(new LocalSettingsProvider());
    private readonly IProjectStack _stack = new TestProjectStack("go", "Go", "native", new LanguageDescriptor("go", "Go"));
    private IDirectory Directory => _directory;
    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Constructor_NullLocalSettings_Throws() =>
        FluentActions.Invoking(() => new ProjectStackConfiguration(null!))
            .Should().Throw<ArgumentNullException>().WithParameterName("localSettings");

    [Theory]
    [InlineData("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":123}}""")]
    [InlineData("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native","functions_worker_runtime":"different"}}""")]
    [InlineData("invalid json")]
    public void Read_MalformedHostRuntimeDoesNotBecomeAnAbsentSignal(string json)
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "local.settings.json"), json);

        FluentActions.Invoking(() => _config.Read(Directory)).Should().Throw<ProjectStackConfigurationException>()
            .WithMessage("*FUNCTIONS_WORKER_RUNTIME in local.settings.json*");
        File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(Directory)).Should().BeFalse();
    }

    [Fact]
    public async Task Read_AfterCreateReturnsPersistedStackInsteadOfCachedLocalRuntime()
    {
        File.WriteAllText(
            Path.Combine(_directory.FullName, "local.settings.json"),
            """{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native"}}""");
        _config.Read(Directory).Should().Be(new ProjectStackSettings(WorkerRuntime: "native"));

        await _config.CreateAsync(Directory, _stack, _stack.SupportedLanguages[0], TestContext.Current.CancellationToken);

        _config.Read(Directory).Should().Be(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "go"));
    }

    [Fact]
    public async Task Create_DoesNotReplaceAConfigCreatedSinceRead()
    {
        _config.Read(Directory).HasProjectConfig.Should().BeFalse();
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string concurrent = """{"stack":{"runtime":"comet"},"keep":true}""";
        File.WriteAllText(path, concurrent);

        var write = () => _config.CreateAsync(Directory, _stack, null, TestContext.Current.CancellationToken);

        await write.Should().ThrowAsync<ProjectStackConfigurationException>();
        File.ReadAllText(path).Should().Be(concurrent);
        System.IO.Directory.GetFiles(Path.GetDirectoryName(path)!).Should().ContainSingle();
    }

    [Fact]
    public async Task Create_RejectsForeignLanguageEvenWhenSingleLanguageWouldBeOmitted()
    {
        var write = () => _config.CreateAsync(Directory, _stack, new LanguageDescriptor("other", "Other"), TestContext.Current.CancellationToken);

        await write.Should().ThrowAsync<ProjectStackConfigurationException>();
        File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(Directory)).Should().BeFalse();
    }

    [Fact]
    public async Task AddMissingLanguage_KeepsOtherConfiguration()
    {
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"stack":{"runtime":"go"},"keep":"untouched"}""");
        LanguageDescriptor first = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [first, new("second", "Second")]);

        await _config.AddMissingLanguageAsync(Directory, stack, first, TestContext.Current.CancellationToken);

        _config.Read(Directory).Language.Should().Be("first");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        document.RootElement.GetProperty("keep").GetString().Should().Be("untouched");
    }

    [Fact]
    public void Read_UsesProjectDirectoryFileSystem()
    {
        InMemoryFileSystem projectFileSystem = new();
        InMemoryFileSystem otherFileSystem = new();
        IDirectory projectDirectory = projectFileSystem.GetDirectory("project");
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        projectFileSystem.AddFile(path, """{"stack":{"runtime":"go"}}""");
        otherFileSystem.AddFile(path, """{"stack":{"runtime":"other"}}""");
        ProjectStackConfiguration config = new(new LocalSettingsProvider());

        ProjectStackSettings result = config.Read(projectDirectory);
        ProjectStackSettings otherResult = config.Read(otherFileSystem.GetDirectory(projectDirectory.FullName));

        result.Should().Be(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "go"));
        otherResult.Should().Be(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "other"));
    }

    [Fact]
    public void Read_UsesProjectDirectoryFileSystemForAdoption()
    {
        InMemoryFileSystem projectFileSystem = new();
        IDirectory projectDirectory = projectFileSystem.GetDirectory("project");
        projectFileSystem.AddFile(projectDirectory.GetFile("host.json").FullName, "{}");
        projectFileSystem.AddFile(
            projectDirectory.GetFile("local.settings.json").FullName,
            """{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native"}}""");
        ProjectStackConfiguration config = new(new LocalSettingsProvider());

        ProjectStackSettings result = config.Read(projectDirectory);

        result.Should().Be(new ProjectStackSettings(WorkerRuntime: "native", IsAdoptable: true));
    }

    [Fact]
    public async Task Create_UsesProjectDirectoryFileSystem()
    {
        InMemoryFileSystem projectFileSystem = new();
        InMemoryFileSystem otherFileSystem = new();
        IDirectory projectDirectory = projectFileSystem.GetDirectory("project");
        IFile file = projectDirectory.GetFile(CliConfigurationPathsOptions.ProjectConfigDisplayPath);
        ProjectStackConfiguration config = new(new LocalSettingsProvider());

        await config.CreateAsync(projectDirectory, _stack, null, TestContext.Current.CancellationToken);

        string contents = await file.ReadAllTextAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(contents);
        document.RootElement.GetProperty("stack").GetProperty("runtime").GetString().Should().Be("go");
        otherFileSystem.GetFile(file.FullName).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task AddMissingLanguage_UsesProjectDirectoryFileSystem()
    {
        InMemoryFileSystem projectFileSystem = new();
        InMemoryFileSystem otherFileSystem = new();
        IDirectory projectDirectory = projectFileSystem.GetDirectory("project");
        IFile file = projectDirectory.GetFile(CliConfigurationPathsOptions.ProjectConfigDisplayPath);
        const string original = """{"stack":{"runtime":"go"},"keep":"untouched"}""";
        projectFileSystem.AddFile(file.FullName, original);
        otherFileSystem.AddFile(file.FullName, original);
        LanguageDescriptor language = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [language, new("second", "Second")]);
        ProjectStackConfiguration config = new(new LocalSettingsProvider());

        await config.AddMissingLanguageAsync(projectDirectory, stack, language, TestContext.Current.CancellationToken);

        string contents = await file.ReadAllTextAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(contents);
        document.RootElement.GetProperty("stack").GetProperty("language").GetString().Should().Be("first");
        document.RootElement.GetProperty("keep").GetString().Should().Be("untouched");
        (await otherFileSystem.GetFile(file.FullName).ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be(original);
    }
}
