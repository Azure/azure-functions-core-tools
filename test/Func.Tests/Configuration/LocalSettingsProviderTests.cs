// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Tests.IO;

namespace Azure.Functions.Cli.Tests.Configuration;

public sealed class LocalSettingsProviderTests : IDisposable
{
    private const string EncryptedSecretSentinel = "S1_SYNTHETIC_CIPHERTEXT_SENTINEL";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("local-settings-provider-");
    private readonly LocalSettingsProvider _provider = new(new SystemFileSystem());

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void Get_FileMissing_ReturnsEmptySnapshot()
    {
        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.IsEncrypted.Should().BeFalse();
        snapshot.Values.Should().BeEmpty();
        snapshot.WorkerRuntime.Should().BeNull();
        snapshot.Host.Should().BeNull();
    }

    [Fact]
    public void Get_ProjectDirectoryMissing_ReturnsEmptySnapshot()
    {
        LocalSettingsSnapshot snapshot = _provider.Get(new DirectoryInfo(Path.Combine(_dir.FullName, "missing")));

        snapshot.Values.Should().BeEmpty();
        snapshot.LoadError.Should().BeNull();
    }

    [Fact]
    public void Get_PathIsDirectory_ReturnsEmptySnapshotWithLoadError()
    {
        string path = Path.Combine(_dir.FullName, CliConfigurationNames.LocalSettingsFileName);
        Directory.CreateDirectory(path);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.Values.Should().BeEmpty();
        snapshot.LoadError.Should().Be("The file could not be read.");
        snapshot.WorkerRuntimeReadError.Should().NotContain(path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"IsEncrypted\":false,")]
    public void Get_ValuesAndHostPresent_ReadsSnapshot(string encryptionMarker)
    {
        WriteSettings(
            $$"""
            {
              {{encryptionMarker}}
              "Values": {
                "FUNCTIONS_WORKER_RUNTIME": "python",
                "AzureWebJobsStorage": "UseDevelopmentStorage=true",
                "Port": 7071,
                "Enabled": true
              },
              "Host": {
                "LocalHttpPort": 7072,
                "LocalHttpAddress": "127.0.0.1",
                "CORS": "http://localhost,http://example",
                "CORSCredentials": true
              }
            }
            """);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.IsEncrypted.Should().BeFalse();
        snapshot.LoadError.Should().BeNull();
        snapshot.WorkerRuntime.Should().Be("python");
        snapshot.Values["AzureWebJobsStorage"].Should().Be("UseDevelopmentStorage=true");
        snapshot.Values["Port"].Should().Be("7071");
        snapshot.Values["Enabled"].Should().Be("true");
        snapshot.SkippedValueNames.Should().BeEmpty();
        snapshot.Host.Should().NotBeNull();
        snapshot.Host!.LocalHttpPort.Should().Be(7072);
        snapshot.Host.LocalHttpAddress.Should().Be("127.0.0.1");
        snapshot.Host.Cors.Should().Be("http://localhost,http://example");
        snapshot.Host.CorsCredentials.Should().BeTrue();
    }

    [Theory]
    [InlineData("true")]
    [InlineData("\"true\"")]
    public void Get_ExplicitlyEncryptedValues_AreWithheldWithoutRewritingFile(string encryptionMarker)
    {
        WriteSettings(
            $$"""
            {
              "IsEncrypted": {{encryptionMarker}},
              "Values": {
                "FUNCTIONS_WORKER_RUNTIME": "{{EncryptedSecretSentinel}}",
                "PrivateSetting": "{{EncryptedSecretSentinel}}",
                "IgnoredNumber": 42
              },
              "Host": {
                "LocalHttpPort": 7072
              }
            }
            """);
        string path = Path.Combine(_dir.FullName, CliConfigurationNames.LocalSettingsFileName);
        byte[] originalBytes = File.ReadAllBytes(path);
        DateTime originalWriteTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, originalWriteTime);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.IsEncrypted.Should().BeTrue();
        snapshot.Values.Should().BeEmpty();
        snapshot.WorkerRuntime.Should().BeNull();
        snapshot.Host!.LocalHttpPort.Should().Be(7072);
        File.ReadAllBytes(path).Should().Equal(originalBytes);
        File.GetLastWriteTimeUtc(path).Should().Be(originalWriteTime);
        Directory.Exists(Path.Combine(_dir.FullName, CliConfigurationNames.ProjectConfigFolderName)).Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"IsEncrypted":true}""")]
    [InlineData("""{"IsEncrypted":true,"Values":null}""")]
    [InlineData("""{"IsEncrypted":true,"Values":[]}""")]
    [InlineData("""{"IsEncrypted":true,"Values":{"IgnoredNumber":42}}""")]
    public void Get_EncryptedMarkerWithoutStringValues_ReturnsEncryptedSnapshot(string settings)
    {
        WriteSettings(settings);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.IsEncrypted.Should().BeTrue();
        snapshot.Values.Should().BeEmpty();
        snapshot.WorkerRuntime.Should().BeNull();
        snapshot.SkippedValueNames.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"Values":[]}""")]
    [InlineData("""{"Values":"text"}""")]
    [InlineData("""{"Values":null}""")]
    public void Get_NonObjectValues_ReturnsEmptyValuesAndRecordsIt(string settings)
    {
        WriteSettings(settings);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.Values.Should().BeEmpty();
        snapshot.HasNonObjectValues.Should().BeTrue();
    }

    [Fact]
    public void Get_ObjectArrayAndNullValues_AreSkippedAndRecorded()
    {
        WriteSettings(
            """
            {
              "Values": {
                "Kept": "value",
                "Nested": { "Child": "x" },
                "List": ["a"],
                "Flag": true,
                "Ratio": 1.50,
                "Missing": null
              }
            }
            """);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.Values.Keys.Should().Equal("Kept", "Flag", "Ratio");
        snapshot.Values["Flag"].Should().Be("true");
        snapshot.Values["Ratio"].Should().Be("1.50");
        snapshot.SkippedValueNames.Should().Equal("Nested", "List", "Missing");
    }

    [Fact]
    public void Get_NonStringWorkerRuntime_ReportsReadErrorInsteadOfSkippedValue()
    {
        WriteSettings("""{ "Values": { "FUNCTIONS_WORKER_RUNTIME": 1 } }""");

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.WorkerRuntime.Should().BeNull();
        snapshot.WorkerRuntimeReadError.Should().NotBeNull();
        snapshot.SkippedValueNames.Should().BeEmpty();
    }

    [Fact]
    public void Get_DuplicateValueNames_ReportsUnsupportedEntriesOnceEvenWhenAnotherCaseLoads()
    {
        WriteSettings("""{ "Values": { "Mixed": {}, "mixed": "loaded", "Repeated": [], "repeated": null } }""");

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.Values["Mixed"].Should().Be("loaded");
        snapshot.SkippedValueNames.Should().Equal("Mixed", "Repeated");
    }

    [Theory]
    [InlineData("""{ "Values": { "retry_count": 1, "RETRY_COUNT": "2" } }""")]
    [InlineData("""{ "Values": { "retry_count": "1", "RETRY_COUNT": 2 } }""")]
    public void Get_ValueNamesDifferingOnlyByCase_ExportsTheLaterNameAndValue(string json)
    {
        WriteSettings(json);

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        KeyValuePair<string, string> entry = snapshot.Values.Should().ContainSingle().Which;
        entry.Key.Should().Be("RETRY_COUNT");
        entry.Value.Should().Be("2");
    }

    [Fact]
    public void WorkerRuntime_ExplicitlyEncryptedSnapshot_DoesNotProvideFallback()
    {
        var snapshot = new LocalSettingsSnapshot
        {
            IsEncrypted = true,
            Values = new Dictionary<string, string>
            {
                ["FUNCTIONS_WORKER_RUNTIME"] = EncryptedSecretSentinel,
            },
        };

        snapshot.WorkerRuntime.Should().BeNull();
    }

    [Fact]
    public void Get_MalformedJson_ReturnsEmptySnapshot()
    {
        WriteSettings("not json {");

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.Values.Should().BeEmpty();
        snapshot.WorkerRuntime.Should().BeNull();
        snapshot.LoadError.Should().MatchRegex(@"^The file is not valid JSON \(line 1, position \d+\)\.$");
    }

    [Fact]
    public void Get_MalformedJson_DoesNotReportFileContent()
    {
        WriteSettings("""{ "Values": { "A": "1" "Secret": "S1_SYNTHETIC_SECRET" } }""");

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.LoadError.Should().MatchRegex(@"^The file is not valid JSON \(line 1, position \d+\)\.$");
        snapshot.WorkerRuntimeReadError.Should().NotContain("Secret");
    }

    [Fact]
    public void Get_RootIsNotObject_ReturnsEmptySnapshotWithLoadError()
    {
        WriteSettings("[]");

        LocalSettingsSnapshot snapshot = _provider.Get(_dir);

        snapshot.Values.Should().BeEmpty();
        snapshot.LoadError.Should().Be("The file must contain a JSON object.");
    }

    [Fact]
    public void Get_CachesSnapshotForDirectory()
    {
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"python"}}""");
        LocalSettingsSnapshot first = _provider.Get(_dir);

        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"node"}}""");
        LocalSettingsSnapshot second = _provider.Get(_dir);

        second.Should().BeSameAs(first);
        second.WorkerRuntime.Should().Be("python");
    }

    [Fact]
    public void Get_NullDirectory_Throws()
    {
        FluentActions.Invoking(() => _provider.Get((DirectoryInfo)null!)).Should().ThrowExactly<ArgumentNullException>();
        FluentActions.Invoking(() => _provider.Get((IDirectory)null!)).Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public async Task Get_SameProjectPathOnDifferentFileSystems_UsesSeparateSnapshots()
    {
        WriteSettings("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"python"}}""");
        IDirectory directory = new InMemoryFileSystem().GetDirectory(_dir.FullName);
        directory.Create();
        await directory.GetFile(CliConfigurationNames.LocalSettingsFileName)
            .WriteAllTextAsync("""{"Values":{"FUNCTIONS_WORKER_RUNTIME":"node"}}""", TestContext.Current.CancellationToken);

        LocalSettingsSnapshot physical = _provider.Get(_dir);
        LocalSettingsSnapshot inMemory = _provider.Get(directory);

        physical.WorkerRuntime.Should().Be("python");
        inMemory.WorkerRuntime.Should().Be("node");
    }

    private void WriteSettings(string contents)
        => File.WriteAllText(Path.Combine(_dir.FullName, CliConfigurationNames.LocalSettingsFileName), contents);
}
