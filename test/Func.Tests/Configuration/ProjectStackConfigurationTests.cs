// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Configuration;

public sealed class ProjectStackConfigurationTests : IDisposable
{
    private readonly TempDirectory _directory = new PhysicalFileSystem().CreateTempDirectory();
    private readonly ProjectStackConfiguration _config = new(new PhysicalFileSystem(), new LocalSettingsProvider());
    private readonly IProjectStack _stack = new TestProjectStack("go", "Go", "native", new LanguageDescriptor("go", "Go"));
    private DirectoryInfo Directory => new(_directory.Path);
    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":123}}""")]
    [InlineData("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native","functions_worker_runtime":"different"}}""")]
    [InlineData("invalid json")]
    public void Read_MalformedHostRuntimeDoesNotBecomeAnAbsentSignal(string json)
    {
        File.WriteAllText(Path.Combine(_directory.Path, "local.settings.json"), json);

        FluentActions.Invoking(() => _config.Read(Directory)).Should().Throw<ProjectStackConfigurationException>()
            .WithMessage("*FUNCTIONS_WORKER_RUNTIME in local.settings.json*");
        File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(Directory)).Should().BeFalse();
    }

    [Fact]
    public async Task Read_AfterCreateReturnsPersistedStackInsteadOfCachedLocalRuntime()
    {
        File.WriteAllText(Path.Combine(_directory.Path, "local.settings.json"), """{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native"}}""");
        _config.Read(Directory).Should().Be(new ProjectStackSettings(WorkerRuntime: "native"));

        await _config.CreateAsync(Directory, _stack, _stack.SupportedLanguages[0], TestContext.Current.CancellationToken);

        _config.Read(Directory).Should().Be(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "go"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Initialization_PendingCreationRefusesRepairUntilCompleted(bool hasAttributes)
    {
        Dictionary<string, string> attributes = hasAttributes ? new() { ["model"] = "v4" } : [];
        await _config.CreateWithAttributesAsync(Directory, _stack, null, attributes,
            TestContext.Current.CancellationToken, initializationPending: true);
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        string pending = File.ReadAllText(path);
        _config.Read(Directory).InitializationPending.Should().BeTrue();
        var repair = () => _config.AddMissingFactsAsync(Directory, _stack, null,
            new Dictionary<string, string> { ["additional"] = "certain" }, TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<ProjectStackConfigurationException>().WithMessage("*partly created project*");
        File.ReadAllText(path).Should().Be(pending);
        await _config.CompleteInitializationAsync(Directory, _stack, TestContext.Current.CancellationToken);

        _config.Read(Directory).InitializationPending.Should().BeFalse();
        File.ReadAllText(path).Should().NotContain("initializationPending");
        _config.ReadAttributes(Directory).Should().BeEquivalentTo(attributes);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("null")]
    public void Read_InvalidInitializationMarker_NamesFileAndRule(string value)
    {
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $$"""{"stack":{"runtime":"go"},"initializationPending":{{value}}}""");

        var read = () => _config.Read(Directory);

        read.Should().Throw<ProjectStackConfigurationException>()
            .WithMessage($"*initializationPending*{path}*must be a boolean*");
    }

    [Fact]
    public async Task CompleteInitialization_WriteFailureRetainsPendingMarker()
    {
        await _config.CreateAsync(Directory, _stack, null, TestContext.Current.CancellationToken,
            initializationPending: true);
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        string pending = File.ReadAllText(path);
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        fileSystem.OpenReadIfExists(path).Returns(_ => File.OpenRead(path));
        fileSystem.WriteAllTextAsync(path, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("disk full")));
        ProjectStackConfiguration config = new(fileSystem, new LocalSettingsProvider());

        var complete = () => config.CompleteInitializationAsync(
            Directory, _stack, TestContext.Current.CancellationToken);

        await complete.Should().ThrowAsync<ProjectStackConfigurationException>().WithMessage("*disk full*");
        File.ReadAllText(path).Should().Be(pending);
        _config.Read(Directory).InitializationPending.Should().BeTrue();
    }

    [Fact]
    public async Task CompleteInitialization_CancellationRetainsPendingMarker()
    {
        await _config.CreateAsync(Directory, _stack, null, TestContext.Current.CancellationToken,
            initializationPending: true);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        var complete = () => _config.CompleteInitializationAsync(Directory, _stack, cancellation.Token);

        await complete.Should().ThrowAsync<OperationCanceledException>();
        _config.Read(Directory).InitializationPending.Should().BeTrue();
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

    [Theory]
    [InlineData("programmingModel", "v4")]
    [InlineData("model2", "3.11")]
    [InlineData("Model", "node-20")]
    [InlineData("Model", "v_4")]
    public async Task Create_ValidAttributes_RoundTripWithCaseInsensitiveNames(string name, string value)
    {
        Dictionary<string, string> attributes = new() { [name] = value };

        await _config.CreateWithAttributesAsync(Directory, _stack, null, attributes,
            TestContext.Current.CancellationToken);

        _config.ReadAttributes(Directory)[name.ToUpperInvariant()].Should().Be(value);
        _config.Read(Directory).StackIdentifier.Should().Be("go");
    }

    [Theory]
    [InlineData("2model")]
    [InlineData("programming model")]
    [InlineData("programming-model")]
    [InlineData("a:b")]
    [InlineData("model_name")]
    [InlineData(" model")]
    [InlineData("")]
    [InlineData("\u00e9")]
    public void ReadAttributes_InvalidName_FailsOnlyAttributeReaders(string name)
    {
        string path = WriteAttributes($$"""{"{{name}}":"v4"}""");
        AssertStartupAndIdentityStillWork();

        var read = () => _config.ReadAttributes(Directory);

        read.Should().Throw<ProjectStackConfigurationException>()
            .WithMessage($"*Attribute '{name}'*{path}*{StackAttributeRules.NameRule}*Rename*");
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"v 4\"")]
    [InlineData("4")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("\"v4\\n\"")]
    [InlineData("\"v\u00e9\"")]
    public void ReadAttributes_InvalidValue_FailsOnlyAttributeReaders(string json)
    {
        string path = WriteAttributes($$"""{"programmingModel":{{json}}}""");
        AssertStartupAndIdentityStillWork();

        var read = () => _config.ReadAttributes(Directory);

        read.Should().Throw<ProjectStackConfigurationException>()
            .WithMessage($"*Attribute 'programmingModel'*{path}*{StackAttributeRules.ValueRule}*Correct*");
    }

    [Theory]
    [InlineData("ProgrammingModel")]
    [InlineData("programmingModel")]
    public void ReadAttributes_DuplicateNames_FailsOnlyAttributeReaders(string duplicate)
    {
        string path = WriteAttributes($$"""{"programmingModel":"v4","{{duplicate}}":"v3"}""");
        AssertStartupAndIdentityStillWork();

        var read = () => _config.ReadAttributes(Directory);

        read.Should().Throw<ProjectStackConfigurationException>()
            .WithMessage($"*Attribute '{duplicate}'*{path}*case-insensitive*remove the duplicate*");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"v4\"")]
    [InlineData("true")]
    public void ReadAttributes_NonObject_FailsOnlyAttributeReaders(string json)
    {
        string path = WriteAttributes(json);
        AssertStartupAndIdentityStillWork();

        var read = () => _config.ReadAttributes(Directory);

        read.Should().Throw<ProjectStackConfigurationException>().WithMessage($"*{path}*must be an object*Correct*");
    }

    [Fact]
    public async Task AddMissingFacts_AddsOnlyMissingFactsAndPreservesOtherConfiguration()
    {
        string path = WriteAttributes("""{"programmingModel":"v4","keep":"existing"}""");
        var detected = new Dictionary<string, string>
        {
            ["ProgrammingModel"] = "v4",
            ["added"] = "new",
        };

        bool changed = await _config.AddMissingFactsAsync(Directory, _stack, null, detected,
            TestContext.Current.CancellationToken);

        changed.Should().BeTrue();
        _config.ReadAttributes(Directory).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["programmingModel"] = "v4",
            ["keep"] = "existing",
            ["added"] = "new",
        });
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        document.RootElement.GetProperty("keep").GetString().Should().Be("untouched");
    }

    [Theory]
    [InlineData("v3")]
    [InlineData("V4")]
    public async Task AddMissingFacts_ConflictDoesNotReplaceValuesOrAddOtherFacts(string stored)
    {
        string path = WriteAttributes($$"""{"programmingModel":"{{stored}}"}""");
        string before = File.ReadAllText(path);
        var detected = new Dictionary<string, string> { ["added"] = "new", ["ProgrammingModel"] = "v4" };

        var repair = () => _config.AddMissingFactsAsync(Directory, _stack, null, detected,
            TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<ProjectStackConfigurationException>()
            .WithMessage($"*ProgrammingModel*{path}*'{stored}'*'v4'*Nothing was changed*");
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact]
    public async Task AddMissingFacts_MatchingFacts_DoesNotRewriteTheFile()
    {
        string path = WriteAttributes("""{"programmingModel":"v4"}""");
        string before = File.ReadAllText(path);
        var detected = new Dictionary<string, string> { ["ProgrammingModel"] = "v4" };

        bool changed = await _config.AddMissingFactsAsync(Directory, _stack, null, detected,
            TestContext.Current.CancellationToken);

        changed.Should().BeFalse();
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact]
    public async Task AddMissingFacts_LanguageAndAttributes_AreWrittenTogether()
    {
        WriteAttributes("{}");
        LanguageDescriptor first = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [first, new("second", "Second")]);

        await _config.AddMissingFactsAsync(Directory, stack, first,
            new Dictionary<string, string> { ["model"] = "v4" }, TestContext.Current.CancellationToken);

        _config.Read(Directory).Language.Should().Be("first");
        _config.ReadAttributes(Directory)["model"].Should().Be("v4");
    }

    [Fact]
    public async Task AddMissingFacts_AttributeConflict_DoesNotAddLanguage()
    {
        string path = WriteAttributes("""{"model":"v3"}""");
        string before = File.ReadAllText(path);
        LanguageDescriptor first = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [first, new("second", "Second")]);

        var repair = () => _config.AddMissingFactsAsync(Directory, stack, first,
            new Dictionary<string, string> { ["model"] = "v4" }, TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<ProjectStackConfigurationException>();
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact]
    public async Task AddMissingFacts_Cancelled_DoesNotWrite()
    {
        string path = WriteAttributes("{}");
        string before = File.ReadAllText(path);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        var repair = () => _config.AddMissingFactsAsync(Directory, _stack, null,
            new Dictionary<string, string> { ["model"] = "v4" }, cancellation.Token);

        await repair.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact]
    public async Task Create_DuplicateWorkloadAttributes_DoesNotWrite()
    {
        var attributes = new Dictionary<string, string> { ["model"] = "v4", ["Model"] = "v4" };

        var create = () => _config.CreateWithAttributesAsync(Directory, _stack, null, attributes,
            TestContext.Current.CancellationToken);

        await create.Should().ThrowAsync<ProjectStackConfigurationException>().WithMessage("*duplicate declaration*");
        File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(Directory)).Should().BeFalse();
    }

    [Fact]
    public void ReadAttributes_NullDirectory_Throws()
    {
        var read = () => _config.ReadAttributes(null!);
        read.Should().Throw<ArgumentNullException>().WithParameterName("projectDirectory");
    }

    private string WriteAttributes(string attributes)
    {
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,
            $$"""{"stack":{"runtime":"go","attributes":{{attributes}}},"keep":"untouched"}""");
        return path;
    }

    private void AssertStartupAndIdentityStillWork()
    {
        _config.Read(Directory).StackIdentifier.Should().Be("go");
        CliConfigurationProvider provider = new(new LocalSettingsProvider(),
            new CliConfigurationPathsOptions(Path.Combine(_directory.Path, "home")), _config);
        IConfiguration configuration = provider.GetEffectiveConfiguration(Directory);
        configuration["stack:runtime"].Should().Be("go");
        configuration["keep"].Should().Be("untouched");
        configuration.GetSection("stack:attributes").GetChildren().Should().BeEmpty();
    }
}
