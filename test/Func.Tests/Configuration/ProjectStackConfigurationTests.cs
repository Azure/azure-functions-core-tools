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
    [InlineData("programmingModel", "v4")]
    [InlineData("model2", "3.11")]
    [InlineData("Model", "node-20")]
    [InlineData("Model", "v_4")]
    public async Task Create_ValidAttributes_RoundTripWithCaseInsensitiveNames(string name, string value)
    {
        Dictionary<string, string> attributes = new() { [name] = value };

        await _config.CreateAsync(Directory, _stack, null, attributes, TestContext.Current.CancellationToken);

        _config.Read(Directory).Attributes[name.ToUpperInvariant()].Should().Be(value);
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
    public void Attributes_InvalidName_FailsOnlyAttributeReaders(string name)
    {
        string path = WriteAttributes($$"""{"{{name}}":"v4"}""");
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Attributes.Should().BeEmpty();
        settings.AttributesReadError.Should().Match($"*Attribute '{name}'*{path}*{StackAttributeRules.NameRule}*Rename*");
    }

    [Fact]
    public void Attributes_InvalidName_ReportsPathExactlyOnce()
    {
        string path = WriteAttributes("""{"2model":"v4"}""");

        ProjectStackSettings settings = _config.Read(Directory);

        settings.AttributesReadError.Should().Be(
            $"Attribute '2model' in '{path}' has an invalid name. Names must use ASCII letters and digits, starting with a letter. " +
            "Rename the attribute; whitespace is not trimmed.");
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
    public void Attributes_InvalidValue_FailsOnlyAttributeReaders(string json)
    {
        string path = WriteAttributes($$"""{"programmingModel":{{json}}}""");
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Attributes.Should().BeEmpty();
        settings.AttributesReadError.Should().Match($"*Attribute 'programmingModel'*{path}*{StackAttributeRules.ValueRule}*Correct*");
    }

    [Theory]
    [InlineData("ProgrammingModel")]
    [InlineData("programmingModel")]
    public void Attributes_DuplicateNames_FailsOnlyAttributeReaders(string duplicate)
    {
        string path = WriteAttributes($$"""{"programmingModel":"v4","{{duplicate}}":"v3"}""");
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Attributes.Should().BeEmpty();
        settings.AttributesReadError.Should().Match($"*Attribute '{duplicate}'*{path}*case-insensitive*remove the duplicate*");
    }

    [Theory]
    [InlineData("attributes")]
    [InlineData("Attributes")]
    public void Attributes_DuplicateSections_FailsOnlyAttributeReaders(string duplicate)
    {
        string path = WriteAttributes("{}");
        File.WriteAllText(path,
            $$$"""{"stack":{"runtime":"go","language":"go","attributes":{},"{{{duplicate}}}":{}},"keep":"untouched"}""");
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Language.Should().Be("go");
        settings.Attributes.Should().BeEmpty();
        settings.AttributesReadError.Should().Contain(path).And.Contain("attributes").And.Contain("declared more than once");
        File.ReadAllText(path).Should().Contain($"\"{duplicate}\":{{}}");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"v4\"")]
    [InlineData("true")]
    public void Attributes_NonObject_FailsOnlyAttributeReaders(string json)
    {
        string path = WriteAttributes(json);
        AssertStartupAndIdentityStillWork();

        ProjectStackSettings settings = _config.Read(Directory);

        settings.Attributes.Should().BeEmpty();
        settings.AttributesReadError.Should().Match($"*{path}*must be an object*Correct*");
    }

    [Fact]
    public async Task AddMissingLanguage_KeepsStoredAttributesAndOtherConfiguration()
    {
        string path = WriteAttributes("""{"programmingModel":"v4"}""");
        LanguageDescriptor first = new("first", "First");
        IProjectStack stack = new TestProjectStack("go", "Go", languages: [first, new("second", "Second")]);

        await _config.AddMissingLanguageAsync(Directory, stack, first, TestContext.Current.CancellationToken);

        _config.Read(Directory).Language.Should().Be("first");
        _config.Read(Directory).Attributes.Should().BeEquivalentTo(new Dictionary<string, string> { ["programmingModel"] = "v4" });
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        document.RootElement.GetProperty("keep").GetString().Should().Be("untouched");
    }

    [Fact]
    public async Task Create_DuplicateWorkloadAttributes_DoesNotWrite()
    {
        var attributes = new Dictionary<string, string> { ["model"] = "v4", ["Model"] = "v4" };

        var create = () => _config.CreateAsync(Directory, _stack, null, attributes, TestContext.Current.CancellationToken);

        await create.Should().ThrowAsync<ProjectStackConfigurationException>().WithMessage("*duplicate declaration*");
        File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(Directory)).Should().BeFalse();
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public void Read_ConfigWithByteOrderMark_IsDecoded(string encodingName)
    {
        Encoding encoding = encodingName == "utf-8" ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) : Encoding.Unicode;
        WriteAttributes("""{"programmingModel":"v4"}""", encoding);

        IReadOnlyDictionary<string, string> attributes = _config.Read(Directory).Attributes;

        attributes.Should().BeEquivalentTo(new Dictionary<string, string> { ["programmingModel"] = "v4" });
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
