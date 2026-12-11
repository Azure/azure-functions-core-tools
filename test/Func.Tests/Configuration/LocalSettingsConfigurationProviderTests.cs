// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Tests.IO;
using Microsoft.Extensions.Configuration;

namespace Azure.Functions.Cli.Tests.Configuration;

public sealed class LocalSettingsConfigurationProviderTests : IDisposable
{
    private const string EncryptedSecretSentinel = "S1_SYNTHETIC_CIPHERTEXT_SENTINEL";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("local-settings-configuration-");
    private readonly DirectoryInfo _userDir = Directory.CreateTempSubdirectory("user-settings-configuration-");
    private readonly SystemFileSystem _fileSystem = new();
    private readonly LocalSettingsProvider _localSettings = new();

    private IDirectory ProjectDirectory => _fileSystem.GetDirectory(_dir.FullName);

    public void Dispose()
    {
        _dir.Delete(recursive: true);
        _userDir.Delete(recursive: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"IsEncrypted\":false,")]
    public void Build_ProjectsOnlyCliRelevantLocalSettings(string encryptionMarker)
    {
        WriteSettings(
            $$"""
            {
              {{encryptionMarker}}
              "Values": {
                "FUNCTIONS_WORKER_RUNTIME": "node",
                "AzureWebJobsStorage": "UseDevelopmentStorage=true"
              },
              "Host": {
                "LocalHttpPort": "7073",
                "LocalHttpAddress": "0.0.0.0",
                "CORS": "*",
                "CORSCredentials": "true"
              }
            }
            """);

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .Add(new LocalSettingsConfigurationSource(ProjectDirectory, _localSettings))
            .Build();

        configuration["stack:runtime"].Should().BeNull();
        configuration["HostStartup:Port"].Should().Be("7073");
        configuration["HostStartup:Address"].Should().Be("0.0.0.0");
        configuration["HostStartup:Cors"].Should().Be("*");
        configuration["HostStartup:CorsCredentials"].Should().Be("True");
        configuration["AzureWebJobsStorage"].Should().BeNull();
    }

    [Fact]
    public void Build_EncryptedValues_DoNotProvideRuntimeFallbackOrApplicationConfiguration()
    {
        WriteEncryptedSettings();
        string path = Path.Combine(_dir.FullName, CliConfigurationNames.LocalSettingsFileName);
        string originalContents = File.ReadAllText(path);

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .Add(new LocalSettingsConfigurationSource(ProjectDirectory, _localSettings))
            .Build();
        StackOptions options = new();
        new StackOptionsSetup(configuration).Configure(options);

        options.Runtime.Should().BeNull();
        options.Language.Should().BeNull();
        configuration["stack:runtime"].Should().BeNull();
        configuration["PrivateSetting"].Should().BeNull();
        configuration.AsEnumerable().Select(pair => pair.Value).Should().NotContain(EncryptedSecretSentinel);
        File.ReadAllText(path).Should().Be(originalContents);
        Directory.Exists(Path.Combine(_dir.FullName, CliConfigurationNames.ProjectConfigFolderName)).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_EncryptedValues_DoNotBlockSafeRuntimeSources(bool safeRuntimeIsHigherPriority)
    {
        WriteEncryptedSettings();
        Dictionary<string, string?> safeRuntime = new()
        {
            ["stack:runtime"] = "python",
        };
        var builder = new ConfigurationBuilder();
        if (!safeRuntimeIsHigherPriority)
        {
            builder.AddInMemoryCollection(safeRuntime);
        }

        builder.Add(new LocalSettingsConfigurationSource(ProjectDirectory, _localSettings));
        if (safeRuntimeIsHigherPriority)
        {
            builder.AddInMemoryCollection(safeRuntime);
        }

        IConfigurationRoot configuration = builder.Build();
        StackOptions options = new();
        new StackOptionsSetup(configuration).Configure(options);

        options.Runtime.Should().Be("python");
        configuration.AsEnumerable().Select(pair => pair.Value).Should().NotContain(EncryptedSecretSentinel);
    }

    [Fact]
    public void CliConfigurationProvider_EncryptedValues_DoNotBlockUnrelatedProjectConfiguration()
    {
        WriteEncryptedSettings();
        const string projectConfiguration = """{"defaultProfile":"flex","profiles":["project-profile"]}""";
        WriteProjectConfig(projectConfiguration);
        var configurationProvider = new CliConfigurationProvider(_localSettings, _userDir, _fileSystem);

        IConfiguration configuration = configurationProvider.GetProjectConfiguration(_dir);

        configuration["defaultProfile"].Should().Be("flex");
        configuration["profiles:0"].Should().Be("project-profile");
        configuration["stack:runtime"].Should().BeNull();
        configuration.AsEnumerable().Select(pair => pair.Value).Should().NotContain(EncryptedSecretSentinel);
        string projectConfigPath = Path.Combine(
            _dir.FullName, CliConfigurationNames.ProjectConfigFolderName, CliConfigurationNames.ConfigFileName);
        File.ReadAllText(projectConfigPath).Should().Be(projectConfiguration);
    }

    [Fact]
    public void Build_ProjectStackIdRemainsIndependentOfLocalWorkerRuntime()
    {
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"node"}}""");

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .Add(new LocalSettingsConfigurationSource(ProjectDirectory, _localSettings))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["stack:runtime"] = "python",
            })
            .Build();

        StackOptions options = new();
        new StackOptionsSetup(configuration).Configure(options);

        options.Runtime.Should().Be("python");
    }

    [Fact]
    public void Build_SourceOrderAppliesProjectLocalGlobalEnvironmentPrecedence()
    {
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"local"}}""");

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["stack:runtime"] = "environment",
            })
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["stack:runtime"] = "global",
            })
            .Add(new LocalSettingsConfigurationSource(ProjectDirectory, _localSettings))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["stack:runtime"] = "project",
            })
            .Build();

        StackOptions options = new();
        new StackOptionsSetup(configuration).Configure(options);

        options.Runtime.Should().Be("project");
    }

    [Fact]
    public void Build_LocalWorkerRuntimeDoesNotOverrideStackIdFromOtherSources()
    {
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"local"}}""");

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["stack:runtime"] = "environment",
            })
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["stack:runtime"] = "global",
            })
            .Add(new LocalSettingsConfigurationSource(ProjectDirectory, _localSettings))
            .Build();

        StackOptions options = new();
        new StackOptionsSetup(configuration).Configure(options);

        options.Runtime.Should().Be("global");
    }

    [Fact]
    public void StackOptionsSetup_NamedOptionsUseRequestedProjectDirectory()
    {
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native"}}""");
        WriteProjectConfig("""{"stack":{"runtime":"go"}}""");
        IConfigurationRoot defaultConfiguration = new ConfigurationBuilder().Build();
        var configurationProvider = new CliConfigurationProvider(_localSettings, _userDir, _fileSystem);
        var setup = new StackOptionsSetup(defaultConfiguration, configurationProvider);
        StackOptions options = new();

        setup.Configure(_dir.FullName, options);

        options.Runtime.Should().Be("go");
    }

    [Fact]
    public void HostStartupOptionsSetup_NamedOptionsUseRequestedProjectDirectory()
    {
        WriteSettings("""{"Host":{"LocalHttpPort":7074,"LocalHttpAddress":"::1"}}""");
        IConfigurationRoot defaultConfiguration = new ConfigurationBuilder().Build();
        var configurationProvider = new CliConfigurationProvider(_localSettings, _userDir, _fileSystem);
        var setup = new HostStartupOptionsSetup(defaultConfiguration, configurationProvider);
        HostStartupOptions options = new();

        setup.Configure(_dir.FullName, options);

        options.Port.Should().Be(7074);
        options.Address.Should().Be("::1");
    }

    [Fact]
    public void CliConfigurationProvider_ProjectConfigurationIncludesProjectSourcesOnly()
    {
        WriteUserConfig("""{"defaultProfile":"user-default","profiles":["user-profile"]}""");
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"node"}}""");
        WriteProjectConfig("""{"profiles":["project-profile"]}""");
        var configurationProvider = new CliConfigurationProvider(_localSettings, _userDir, _fileSystem);

        IConfiguration configuration = configurationProvider.GetProjectConfiguration(_dir);

        configuration["profiles:0"].Should().Be("project-profile");
        configuration["defaultProfile"].Should().BeNull();
        configuration["stack:runtime"].Should().BeNull();
    }

    [Fact]
    public void CliConfigurationProvider_EffectiveConfigurationPreservesSourcePrecedence()
    {
        WriteUserConfig("""{"stack":{"runtime":"user"}}""");
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"local"}}""");
        WriteProjectConfig("""{"stack":{"runtime":"project"}}""");
        var configurationProvider = new CliConfigurationProvider(_localSettings, _userDir, _fileSystem);

        IConfiguration configuration = configurationProvider.GetEffectiveConfiguration(_dir);

        configuration["stack:runtime"].Should().Be("project");
    }

    [Fact]
    public void CliConfigurationProvider_ReusesCachedProjectConfiguration()
    {
        WriteProjectConfig("""{"defaultProfile":"flex"}""");
        var configurationProvider = new CliConfigurationProvider(_localSettings, _userDir, _fileSystem);
        IConfiguration firstConfiguration = configurationProvider.GetProjectConfiguration(_dir);

        WriteProjectConfig("""{"defaultProfile":"linux-premium"}""");
        IConfiguration secondConfiguration = configurationProvider.GetProjectConfiguration(_dir);

        secondConfiguration.Should().BeSameAs(firstConfiguration);
        secondConfiguration["defaultProfile"].Should().Be("flex");
    }

    [Fact]
    public async Task CliConfigurationProvider_ReadsLocalSettingsFromInjectedFileSystem()
    {
        WriteSettings("""{"Host":{"LocalHttpPort":7071}}""");
        var fileSystem = new InMemoryFileSystem();
        IDirectory project = fileSystem.GetDirectory(_dir.FullName);
        project.Create();
        await project.GetFile(CliConfigurationNames.LocalSettingsFileName)
            .WriteAllTextAsync("""{"Host":{"LocalHttpPort":7075}}""", TestContext.Current.CancellationToken);
        var provider = new CliConfigurationProvider(_localSettings, _userDir, fileSystem);

        IConfiguration configuration = provider.GetProjectConfiguration(_dir);

        configuration["HostStartup:Port"].Should().Be("7075");
    }

    private void WriteEncryptedSettings()
        => WriteSettings(
            $$"""
            {
              "IsEncrypted": true,
              "Values": {
                "FUNCTIONS_WORKER_RUNTIME": "{{EncryptedSecretSentinel}}",
                "PrivateSetting": "{{EncryptedSecretSentinel}}"
              }
            }
            """);

    private void WriteSettings(string contents)
        => File.WriteAllText(Path.Combine(_dir.FullName, CliConfigurationNames.LocalSettingsFileName), contents);

    private void WriteUserConfig(string contents)
        => File.WriteAllText(Path.Combine(_userDir.FullName, CliConfigurationNames.ConfigFileName), contents);

    private void WriteProjectConfig(string contents)
    {
        string folder = Path.Combine(_dir.FullName, CliConfigurationNames.ProjectConfigFolderName);
        Directory.CreateDirectory(folder);

        string path = Path.Combine(folder, CliConfigurationNames.ConfigFileName);
        File.WriteAllText(path, contents);
    }
}
