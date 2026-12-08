// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.Text.Json;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Profile;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Profiles;
using Azure.Functions.Cli.Tests.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Tests.Commands.Profile;

public sealed class ProfileCommandTests : IDisposable
{
    private readonly string _tempDir;
    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly TestInteractionService _interaction = new();

    public ProfileCommandTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"func-profile-command-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _fileSystem.AddDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ProfileCommand_RegisteredInParser()
    {
        var root = TestParser.CreateRoot(_interaction);
        Command? profileCommand = root.Subcommands.SingleOrDefault(c => c.Name == "profile");

        profileCommand.Should().NotBeNull();
        profileCommand!.Subcommands.Should().Contain(c => c.Name == "list");
        profileCommand.Subcommands.Should().Contain(c => c.Name == "show");
        profileCommand.Subcommands.Should().Contain(c => c.Name == "set");
    }

    [Fact]
    public async Task List_WritesProfilesWithProjectSelection()
    {
        ProfileListCommand command = CreateListCommand(
            ProjectOptions(["my-preview", "flex"], defaultProfile: "my-preview"),
            Source(ProfileSourceKind.Project, Profile("staging", extends: "flex", hostRange: null)),
            Source(ProfileSourceKind.User, Profile("my-preview", hostRange: "[4.1.0, 5.0.0)")),
            Source(ProfileSourceKind.BuiltIn, Profile("flex", hostRange: "[4.0.0, 5.0.0)", bundleRange: "[3.0.0, 5.0.0)")));

        int exit = await InvokeAsync(command, _tempDir);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("  Project profiles    my-preview (default), flex");
        _interaction.Lines.Should().Contain("TABLE: [Name, Source, Host Version, Extension Bundle, Status]");
        _interaction.Lines.Should().Contain("  ROW: [flex, built-in, [4.0.0, 5.0.0), [3.0.0, 5.0.0), stable]");
        _interaction.Lines.Should().Contain("  ROW: [my-preview, user, [4.1.0, 5.0.0), -, stable]");
        _interaction.Lines.Should().Contain("  ROW: [staging, project, [4.0.0, 5.0.0), [3.0.0, 5.0.0), stable]");
    }

    [Fact]
    public async Task List_SourceFilter_UsesFilteredSourceWhenProfileNamesOverlap()
    {
        ProfileListCommand command = CreateListCommand(
            ProjectOptions(),
            Source(ProfileSourceKind.Project, Profile("flex", hostRange: "[9.0.0, 10.0.0)")),
            Source(ProfileSourceKind.BuiltIn, Profile("flex", hostRange: "[4.0.0, 5.0.0)")));

        int exit = await InvokeAsync(command, "--source", "built-in", _tempDir);

        exit.Should().Be(0);
        string row = _interaction.Lines.Should().ContainSingle(l => l.StartsWith("  ROW:")).Which;
        row.Should().Be("  ROW: [flex, built-in, [4.0.0, 5.0.0), -, stable]");
    }

    [Fact]
    public async Task List_Json_WritesStructuredProfiles()
    {
        ProfileListCommand command = CreateListCommand(
            ProjectOptions(["flex"], defaultProfile: "flex"),
            Source(ProfileSourceKind.BuiltIn, Profile("flex", hostRange: "[4.0.0, 5.0.0)")));

        int exit = await InvokeAsync(command, "--format", "json", _tempDir);

        exit.Should().Be(0);
        _interaction.Lines.Should().NotContain(l => l.StartsWith("TABLE:"));
        string json = _interaction.Lines.Single(l => l.StartsWith("JSON:"));
        json.Should().Contain("\"defaultProfile\":\"flex\"");
        json.Should().Contain("\"name\":\"flex\"");
        json.Should().Contain("\"source\":\"built-in\"");
    }

    [Fact]
    public void List_InvalidFormat_IsRejectedByParser()
    {
        ProfileListCommand command = CreateListCommand(ProjectOptions(), Source(ProfileSourceKind.BuiltIn, Profile("flex")));
        var root = new RootCommand();
        root.Subcommands.Add(command);

        ParseResult result = root.Parse(["list", "--format", "yaml", _tempDir]);

        result.Errors.Should().ContainSingle();
        result.Errors[0].Message.Should().Contain("yaml");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_BundledRegistry_IncludesAllHostingProfiles(bool json)
    {
        ProfileListCommand command = CreateListCommand(ProjectOptions(), new BuiltInProfileSource(new ProfileDocumentParser()));
        string[] args = ["--source", "built-in", "--format", json ? "json" : "default", _tempDir];
        string[] expectedNames =
        [
            "flex", "linux-consumption", "linux-dedicated",
            "linux-premium", "windows-consumption", "windows-dedicated", "windows-premium",
        ];

        int exit = await InvokeAsync(command, args);

        exit.Should().Be(0);
        if (json)
        {
            string output = _interaction.Lines.Single(l => l.StartsWith("JSON:"));
            using var document = JsonDocument.Parse(output["JSON:".Length..]);
            document.RootElement.GetProperty("profiles").EnumerateArray()
                .Select(p => p.GetProperty("name").GetString()).Should().BeEquivalentTo(expectedNames);
        }
        else
        {
            _interaction.Lines.Where(l => l.StartsWith("  ROW:")).Should().BeEquivalentTo(
                expectedNames.Select(name =>
                    $"  ROW: [{name}, built-in, [1.8.1, 4.1054.200], [3.0.0, 5.0.0), {(name == "linux-consumption" ? "deprecated" : "stable")}]"));
        }
    }

    [Fact]
    public async Task Show_WritesResolvedProfile()
    {
        ProfileShowCommand command = CreateShowCommand(
            Source(ProfileSourceKind.Project, Profile(
                "staging",
                extends: "flex",
                hostRange: null,
                workers: Workers(("node", "[4.0.0]")))),
            Source(ProfileSourceKind.BuiltIn, Profile(
                "flex",
                hostRange: "[4.0.0, 5.0.0)",
                bundleRange: "[3.0.0, 5.0.0)",
                supportedRuntimes: ["node"])));

        int exit = await InvokeAsync(command, "staging", _tempDir);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("  Name    staging");
        _interaction.Lines.Should().Contain("  Source    project");
        _interaction.Lines.Should().Contain("  Host version    [4.0.0, 5.0.0)");
        _interaction.Lines.Should().Contain("  Extension bundle    [3.0.0, 5.0.0)");
        _interaction.Lines.Should().Contain("  Workers    node [4.0.0]");
        _interaction.Lines.Should().Contain("  Supported runtimes    node");
    }

    [Fact]
    public async Task Show_Raw_WritesDefinitionWithoutInheritance()
    {
        ProfileShowCommand command = CreateShowCommand(
            Source(ProfileSourceKind.Project, Profile("staging", extends: "flex", hostRange: null)),
            Source(ProfileSourceKind.BuiltIn, Profile("flex", hostRange: "[4.0.0, 5.0.0)")));

        int exit = await InvokeAsync(command, "staging", "--raw", _tempDir);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("  Name    staging");
        _interaction.Lines.Should().Contain("  Extends    flex");
        _interaction.Lines.Should().Contain("  Host version    -");
    }

    [Theory]
    [InlineData("flex", false)]
    [InlineData("flex", true)]
    [InlineData("windows-premium", false)]
    [InlineData("windows-premium", true)]
    [InlineData("linux-dedicated", false)]
    [InlineData("linux-dedicated", true)]
    public async Task Show_BundledProfile_IncludesJavaAndPowerShellWorkers(string profileName, bool raw)
    {
        ProfileShowCommand command = CreateShowCommand(new BuiltInProfileSource(new ProfileDocumentParser()));
        string[] args = raw ? [profileName, "--raw", _tempDir] : [profileName, _tempDir];

        int exit = await InvokeAsync(command, args);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain($"  Name    {profileName}");
        _interaction.Lines.Should().Contain("  Source    built-in");
        string workers = _interaction.Lines.Should().ContainSingle(l => l.StartsWith("  Workers    ")).Which;
        workers.Should().Contain("java [2.19.5]").And.Contain("powershell [4.0.5362]");
    }

    [Fact]
    public async Task Show_MissingProfile_ThrowsGracefulException()
    {
        ProfileShowCommand command = CreateShowCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex", hostRange: "[4.0.0, 5.0.0)")));

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(command, "missing", _tempDir)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("Profile 'missing' was not found.");
    }

    [Fact]
    public async Task Set_AddsProfileToExistingProjectConfigAndSetsDefault()
    {
        WriteProjectConfig("{}");
        ProfileSetCommand command = CreateSetCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex", hostRange: "[4.0.0, 5.0.0)")));

        int exit = await InvokeAsync(command, "flex", _tempDir);

        exit.Should().Be(0);
        _interaction.Lines.Should().Contain("SUCCESS: Profile 'flex' set as this project's default.");
        _interaction.Lines.Should().Contain("HINT: Added 'flex' to this project's profiles list.");
        using JsonDocument document = ReadProjectConfig();
        JsonElement root = document.RootElement;
        root.GetProperty("defaultProfile").GetString().Should().Be("flex");
        root.GetProperty("profiles").EnumerateArray().Should().ContainSingle().Which.GetString().Should().Be("flex");
    }

    [Fact]
    public async Task Set_PreservesExistingProjectConfigAndAddsProfile()
    {
        WriteProjectConfig(
            """
            {
              "stack": {
                "runtime": "node"
              },
              "profiles": [ "flex" ],
              "defaultProfile": "flex"
            }
            """);
        ProfileSetCommand command = CreateSetCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex"), Profile("staging")));

        int exit = await InvokeAsync(command, "staging", _tempDir);

        exit.Should().Be(0);
        using JsonDocument document = ReadProjectConfig();
        JsonElement root = document.RootElement;
        root.GetProperty("stack").GetProperty("runtime").GetString().Should().Be("node");
        root.GetProperty("defaultProfile").GetString().Should().Be("staging");
        string?[] profiles = [.. root.GetProperty("profiles").EnumerateArray().Select(p => p.GetString())];
        string?[] expectedProfiles = ["flex", "staging"];
        profiles.Should().Equal(expectedProfiles);
    }

    [Fact]
    public async Task ProjectConfigStore_UsesEachProjectDirectoryFileSystem()
    {
        string configPath = ProjectConfigPath();
        _fileSystem.AddFile(configPath, """{"keep":"first"}""");
        InMemoryFileSystem otherFileSystem = new();
        otherFileSystem.AddFile(configPath, """{"keep":"second"}""");
        ProjectProfileConfigStore store = new();

        await store.SetDefaultProfileAsync(_fileSystem.GetDirectory(_tempDir), "flex", TestContext.Current.CancellationToken);
        await store.SetDefaultProfileAsync(otherFileSystem.GetDirectory(_tempDir), "staging", TestContext.Current.CancellationToken);

        using var first = JsonDocument.Parse(await _fileSystem.GetFile(configPath).ReadAllTextAsync(TestContext.Current.CancellationToken));
        using var second = JsonDocument.Parse(await otherFileSystem.GetFile(configPath).ReadAllTextAsync(TestContext.Current.CancellationToken));
        first.RootElement.GetProperty("keep").GetString().Should().Be("first");
        first.RootElement.GetProperty("defaultProfile").GetString().Should().Be("flex");
        second.RootElement.GetProperty("keep").GetString().Should().Be("second");
        second.RootElement.GetProperty("defaultProfile").GetString().Should().Be("staging");
    }

    [Fact]
    public async Task Set_ExistingProfile_DoesNotDuplicateProfile()
    {
        WriteProjectConfig("""{"profiles":["FLEX"],"defaultProfile":"FLEX"}""");
        ProfileSetCommand command = CreateSetCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex")));

        int exit = await InvokeAsync(command, "flex", _tempDir);

        exit.Should().Be(0);
        _interaction.Lines.Should().NotContain(l => l.StartsWith("HINT: Added", StringComparison.Ordinal));
        using JsonDocument document = ReadProjectConfig();
        JsonElement root = document.RootElement;
        root.GetProperty("profiles").EnumerateArray().Should().ContainSingle().Which.GetString().Should().Be("FLEX");
        root.GetProperty("defaultProfile").GetString().Should().Be("FLEX");
    }

    [Fact]
    public async Task Set_MissingProfile_ThrowsGracefulException()
    {
        ProfileSetCommand command = CreateSetCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex")));

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(command, "missing", _tempDir)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("Profile 'missing' was not found.");
        _fileSystem.GetFile(ProjectConfigPath()).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task Set_MissingProjectConfig_ThrowsGracefulException()
    {
        ProfileSetCommand command = CreateSetCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex")));

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(command, "flex", _tempDir)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("Project not initialized.");
        ex.Message.Should().Contain("Run 'func init'");
        _fileSystem.GetFile(ProjectConfigPath()).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task Set_InvalidProjectConfig_ThrowsGracefulException()
    {
        WriteProjectConfig("{ not valid json");
        ProfileSetCommand command = CreateSetCommand(
            Source(ProfileSourceKind.BuiltIn, Profile("flex")));

        GracefulException ex = (await FluentActions.Awaiting(() => InvokeAsync(command, "flex", _tempDir)).Should().ThrowAsync<GracefulException>()).Which;

        ex.Message.Should().Contain("contains invalid JSON");
    }

    private ProfileListCommand CreateListCommand(ProjectProfileOptions options, params IProfileSource[] sources)
    {
        var catalog = new ProfileCatalog(sources, NullLogger<ProfileCatalog>.Instance);
        var optionsMonitor = new TestOptionsMonitor<ProjectProfileOptions>(options);
        return new ProfileListCommand(_interaction, catalog, optionsMonitor, _fileSystem);
    }

    private ProfileShowCommand CreateShowCommand(params IProfileSource[] sources)
    {
        var catalog = new ProfileCatalog(sources, NullLogger<ProfileCatalog>.Instance);
        return new ProfileShowCommand(_interaction, catalog, _fileSystem);
    }

    private ProfileSetCommand CreateSetCommand(params IProfileSource[] sources)
    {
        var catalog = new ProfileCatalog(sources, NullLogger<ProfileCatalog>.Instance);
        var store = new ProjectProfileConfigStore();
        return new ProfileSetCommand(_interaction, catalog, store, _fileSystem);
    }

    private static Task<int> InvokeAsync(FuncCliCommand command, params string[] args)
    {
        var root = new RootCommand();
        root.Subcommands.Add(command);
        ParseResult result = root.Parse(new[] { command.Name }.Concat(args).ToArray());
        var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        return result.InvokeAsync(config);
    }

    private static ProjectProfileOptions ProjectOptions(IReadOnlyList<string>? profiles = null, string? defaultProfile = null)
        => new()
        {
            Profiles = profiles?.ToList() ?? [],
            DefaultProfile = defaultProfile,
        };

    private static IProfileSource Source(ProfileSourceKind kind, params KeyValuePair<string, ProfileDefinition>[] profiles)
        => new FakeProfileSource(new ProfileSourceInfo(kind, $"{kind} profiles"), profiles);

    private static KeyValuePair<string, ProfileDefinition> Profile(
        string name,
        string? hostRange = "[1.0.0, 2.0.0)",
        string? bundleRange = null,
        string? status = null,
        string? deprecationUrl = null,
        string? extends = null,
        Dictionary<string, ProfileWorkerConstraint?>? workers = null,
        List<string>? supportedRuntimes = null)
        => new(name, new ProfileDefinition
        {
            Status = status,
            DeprecationUrl = deprecationUrl,
            Extends = extends,
            Host = hostRange is null ? null : new ProfileVersionConstraint { Version = hostRange },
            ExtensionBundle = bundleRange is null ? null : new ProfileVersionConstraint { Version = bundleRange },
            Workers = workers,
            SupportedRuntimes = supportedRuntimes,
        });

    private static Dictionary<string, ProfileWorkerConstraint?> Workers(params (string Runtime, string Range)[] workers)
        => workers.ToDictionary(
            worker => worker.Runtime,
            worker => (ProfileWorkerConstraint?)new ProfileWorkerConstraint { Version = worker.Range },
            StringComparer.OrdinalIgnoreCase);

    private void WriteProjectConfig(string contents)
        => _fileSystem.AddFile(ProjectConfigPath(), contents);

    private JsonDocument ReadProjectConfig()
    {
        using Stream stream = _fileSystem.GetFile(ProjectConfigPath()).OpenRead();
        return JsonDocument.Parse(stream);
    }

    private string ProjectConfigPath()
        => Path.Combine(_tempDir, ".func", "config.json");

    private sealed class FakeProfileSource(
        ProfileSourceInfo source,
        IReadOnlyList<KeyValuePair<string, ProfileDefinition>> profiles) : IProfileSource
    {
        private readonly ProfileSourceInfo _source = source;
        private readonly IReadOnlyList<KeyValuePair<string, ProfileDefinition>> _profiles = profiles;

        public Task<ProfileSourceSnapshot> LoadAsync(ProfileSourceContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<string, ProfileDefinition> profiles = [with(StringComparer.OrdinalIgnoreCase)];
            foreach ((string name, ProfileDefinition definition) in _profiles)
            {
                profiles.Add(name, definition);
            }

            var snapshot = new ProfileSourceSnapshot(_source, profiles);
            return Task.FromResult(snapshot);
        }
    }

    private sealed class TestOptionsMonitor<TOptions>(TOptions value) : IOptionsMonitor<TOptions>
    {
        private readonly TOptions _value = value;

        public TOptions CurrentValue => _value;

        public TOptions Get(string? name) => _value;

        public IDisposable OnChange(Action<TOptions, string?> listener) => NoopDisposable.Instance;
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static NoopDisposable Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
