// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Microsoft.Extensions.Configuration;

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
    [InlineData("attributes")]
    [InlineData("Attributes")]
    public void Read_ObsoleteDuplicateAttributeSections_AreIgnored(string duplicate)
    {
        string path = WriteAttributes("{}");
        File.WriteAllText(path,
            $$$"""{"stack":{"runtime":"go","language":"go","attributes":{},"{{{duplicate}}}":{}},"keep":"untouched"}""");
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Language.Should().Be("go");
        File.ReadAllText(path).Should().Contain($"\"{duplicate}\":{{}}");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"v4\"")]
    [InlineData("true")]
    [InlineData("""{"programmingModel":"v3"}""")]
    [InlineData("""{"2model":4}""")]
    [InlineData("""{"model":"v3","model":"v4"}""")]
    public void Read_ObsoleteAttributes_AreIgnoredWithoutChangingConfig(string json)
    {
        string path = WriteAttributes(json);
        string before = File.ReadAllText(path);
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Should().Be(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "go"));
        File.ReadAllText(path).Should().Be(before);
    }

    [Fact]
    public async Task AddMissingLanguage_KeepsStoredAttributesAndOtherConfiguration()
    {
        string path = WriteAttributes("""{"programmingModel":"v4"}""");
        LanguageDescriptor first = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [first, new("second", "Second")]);

        await _config.AddMissingLanguageAsync(Directory, stack, first, TestContext.Current.CancellationToken);

        _config.Read(Directory).Language.Should().Be("first");
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        document.RootElement.GetProperty("keep").GetString().Should().Be("untouched");
        document.RootElement.GetProperty("stack").GetProperty("attributes").GetProperty("programmingModel").GetString().Should().Be("v4");
    }

    [Theory]
    [InlineData("attributes")]
    [InlineData("Attributes")]
    public async Task AddMissingLanguage_IgnoresObsoleteDuplicateAttributeSections(string duplicate)
    {
        string path = WriteAttributes("{}");
        File.WriteAllText(path,
            $$$"""{"stack":{"runtime":"go","attributes":{"model":"v3"},"{{{duplicate}}}":{"model":"v4"}},"keep":"untouched"}""");
        LanguageDescriptor first = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [first, new("second", "Second")]);

        await _config.AddMissingLanguageAsync(Directory, stack, first, TestContext.Current.CancellationToken);

        _config.Read(Directory).Language.Should().Be("first");
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        document.RootElement.GetProperty("keep").GetString().Should().Be("untouched");
        document.RootElement.GetProperty("stack").EnumerateObject()
            .Where(property => property.Name.Equals("attributes", StringComparison.OrdinalIgnoreCase))
            .Select(property => property.Value.GetProperty("model").GetString()).Should().Equal("v3", "v4");
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public void Read_ConfigWithByteOrderMark_IsDecoded(string encodingName)
    {
        Encoding encoding = encodingName == "utf-8" ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) : Encoding.Unicode;
        WriteAttributes("""{"programmingModel":"v4"}""", encoding);

        AssertStartupAndIdentityStillWork();
    }

    private string WriteAttributes(string attributes, Encoding? encoding = null)
    {
        string path = CliConfigurationPathsOptions.GetProjectConfigPath(Directory);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string json = $$"""{"stack":{"runtime":"go","attributes":{{attributes}}},"keep":"untouched"}""";
        File.WriteAllText(path, json, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private void AssertStartupAndIdentityStillWork()
    {
        _config.Read(Directory).StackIdentifier.Should().Be("go");
        CliConfigurationPathsOptions paths = new(Path.Combine(_directory.Path, "home"));
        CliConfigurationProvider provider = new(new LocalSettingsProvider(), paths);
        IConfiguration configuration = provider.GetEffectiveConfiguration(Directory);
        configuration["stack:runtime"].Should().Be("go");
        configuration["keep"].Should().Be("untouched");
        configuration.GetSection("stack:attributes").GetChildren().Should().BeEmpty();
    }
}
