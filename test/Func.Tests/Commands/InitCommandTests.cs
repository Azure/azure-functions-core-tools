// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Init;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Tests.Console;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Templates.Constraints;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Workers;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.DotNet;
using Azure.Functions.Cli.Workloads.Node;
using Azure.Functions.Cli.Workloads.PowerShell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Components;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands;

public class InitCommandTests : IAsyncLifetime
{
    private readonly string _templateRoot = Path.Combine(Path.GetTempPath(), $"func-init-defaults-{Guid.NewGuid():N}");
    private ITemplaterFactory _defaultTemplates = null!;
    private static readonly LanguageDescriptor _csharp = new("csharp", "C#", "c#");
    private static readonly LanguageDescriptor _fsharp = new("fsharp", "F#", "f#");
    private static readonly LanguageDescriptor _javascript = new("javascript", "JavaScript", "js");
    private static readonly LanguageDescriptor _typescript = new("typescript", "TypeScript", "ts");
    private static readonly LanguageDescriptor _python = new("python", "Python", "py");
    private readonly TestInteractionService _interaction;
    private readonly RecordingWorkloadHintRenderer _hintRenderer;
    private readonly ILocalSettingsProvider _localSettings;
    private readonly IFunctionsProjectResolver _projectResolver;
    private readonly IHostJsonBundleSectionReader _bundleReader;
    private readonly IInstalledBundleWorkloads _installedBundles;

    public InitCommandTests()
    {
        _interaction = new TestInteractionService();
        _hintRenderer = new RecordingWorkloadHintRenderer();
        _localSettings = Substitute.For<ILocalSettingsProvider>();
        _localSettings.Get(Arg.Any<DirectoryInfo>()).Returns(LocalSettingsSnapshot.Empty);
        _projectResolver = Substitute.For<IFunctionsProjectResolver>();
        _projectResolver
            .ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Unrecognized("no project"));
        _bundleReader = Substitute.For<IHostJsonBundleSectionReader>();
        _bundleReader
            .ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
            .Returns((HostJsonBundleSection?)null);
        _installedBundles = Substitute.For<IInstalledBundleWorkloads>();
        _installedBundles
            .ListInstalledAsync(Arg.Any<CancellationToken>())
            .Returns([]);
    }

    public async ValueTask InitializeAsync()
    {
        LanguageDescriptor[] languages =
        [
            _python, _csharp, _fsharp, _javascript, _typescript,
            new("go", "Go"), new("node", "node"), new("java", "Java"), new("dotnet", "dotnet"),
            new("powershell", "PowerShell"), new("left", "left"),
            new("type-a", "Script"), new("type-b", "Script"),
        ];
        string packages = Path.Combine(_templateRoot, "packages");
        foreach (LanguageDescriptor language in languages)
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                Path.Combine(packages, language.LanguageIdentifier),
                language: TemplateLanguage.ToTemplateTag(language),
                alternateIdentity: $"Func.Tests.Alternative.{language.LanguageIdentifier}");
            string path = Path.Combine(package, "project", ".template.config", "template.json");
            JsonNode template = JsonNode.Parse(File.ReadAllText(path))!;
            template["identity"] = $"{TemplateFixtures.InitProjectTemplateIdentity}.{language.LanguageIdentifier}";
            File.WriteAllText(path, template.ToJsonString());
        }

        await TemplateFixtures.InstallAsync(packages, Path.Combine(_templateRoot, "home", "templates"));
        _defaultTemplates = TemplateFixtures.CreateTemplaterFactory(Path.Combine(_templateRoot, "home"));
    }

    public ValueTask DisposeAsync()
    {
        CleanupDirectory(_templateRoot);
        return ValueTask.CompletedTask;
    }

    private InitCommand CreateCommand(
        IReadOnlyList<IProjectStack> selectedStacks,
        IInteractionService? interaction = null,
        IEnumerable<IProjectStack>? stacks = null,
        ILocalSettingsProvider? localSettings = null,
        IFunctionsProjectResolver? projectResolver = null,
        ITemplaterFactory? templaterFactory = null,
        IProjectStackConfiguration? configuration = null)
    {
        foreach (FakeProjectStack stack in selectedStacks.OfType<FakeProjectStack>())
        {
            stack.UseDefaultTemplates = templaterFactory is null;
        }

        return new(
            interaction ?? _interaction,
            _hintRenderer,
            configuration ?? new ProjectStackConfiguration(new PhysicalFileSystem(), localSettings ?? _localSettings),
            projectResolver ?? _projectResolver,
            _bundleReader,
            new InstalledBundleScanner(_installedBundles),
            new InstalledProjectStackCatalog(stacks ?? selectedStacks),
            templaterFactory ?? _defaultTemplates,
            selectedStacks);
    }

    private InitCommand CreateCommand(IReadOnlyList<IProjectStack> selectedStacks,
        ITemplaterFactory factory, IInteractionService? interaction = null)
        => CreateCommand(selectedStacks, interaction, templaterFactory: factory);

    [Theory]
    [InlineData("-?")]
    [InlineData("-h")]
    [InlineData("--help")]
    public async Task InitCommand_TemplateHelp_ShowsMetadataWithoutModifyingExistingProject(string helpOption)
    {
        string package = TemplateFixtures.WriteInitProjectPackage(Path.Combine(_templateRoot, "help-package"),
            postActionId: Guid.NewGuid(), constraints: """{"unknown":{"type":"unavailable"}}""");
        string configPath = Path.Combine(package, "project", ".template.config", "template.json");
        JsonNode template = JsonNode.Parse(File.ReadAllText(configPath))!;
        template["description"] = "Create a template-specific Python application.";
        template["symbols"]!["TargetFramework"]!["description"] = "Framework for the application.";
        File.WriteAllText(configPath, template.ToJsonString());
        File.WriteAllText(Path.Combine(package, "project", ".template.config", "func.host.json"), """
            {
              "symbolInfo": {
                "TargetFramework": { "longName": "target-framework", "shortName": "tfm" },
                "NoTelemetry": { "longName": "no-telemetry", "isHidden": true },
                "RemovedParameter": { "longName": "stale" }
              },
              "usageExamples": [ "func init func-python --target-framework net11.0" ]
            }
            """);
        string home = Path.Combine(_templateRoot, "help-home");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        string output = Path.Combine(_templateRoot, "existing");
        Directory.CreateDirectory(Path.Combine(output, ".func"));
        string projectConfig = Path.Combine(output, ".func", "config.json");
        File.WriteAllText(projectConfig, "existing project config must not be read or changed");
        InitCommand command = CreateCommand([new FakeProjectStack("python", [_python])],
            TemplateFixtures.CreateTemplaterFactory(home));
        FuncRootCommand root = TestParser.CreateRoot(_interaction);
        root.Subcommands.Remove(root.Subcommands.Single(c => c.Name == "init"));
        root.Subcommands.Add(command);

        int exitCode = await Parser.Parse(root,
            ["init", "func-python", "--output", output, "--force", helpOption])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("TITLE: func init func-python")
            .And.Contain("Create a template-specific Python application.")
            .And.Contain("--output, -o").And.Contain("--force").And.Contain("--stack, -s")
            .And.Contain("--verbose")
            .And.Contain("Template Options").And.Contain("--target-framework, -tfm")
            .And.Contain("Framework for the application.")
            .And.Contain("Choices: net10.0, net11.0.").And.Contain("Default: net10.0.")
            .And.Contain("Examples").And.Contain("func init func-python --target-framework net11.0")
            .And.NotContain("--no-telemetry").And.NotContain("--stale");
        File.ReadAllText(projectConfig).Should().Be("existing project config must not be read or changed");
        Directory.GetFiles(output, "*", SearchOption.AllDirectories).Should().Equal(projectConfig);
        _interaction.AllOutput.Should().NotContain("SELECT:").And.NotContain("CONFIRM:");
    }

    [Theory]
    [InlineData("missing", null, "No installed project template")]
    [InlineData("func-python", null, "Multiple project templates")]
    [InlineData("func-python", "python", null)]
    public async Task InitCommand_TemplateHelp_ResolvesNamesWithoutCreatingDestination(
        string reference, string? language, string? expectedError)
    {
        string output = Path.Combine(_templateRoot, "not-created");
        InteractiveTestInteractionService interaction = new();
        InitCommand command = CreateCommand([new FakeProjectStack("script", [_python, _javascript])], interaction);
        FuncRootCommand root = TestParser.CreateRoot(interaction);
        root.Subcommands.Remove(root.Subcommands.Single(c => c.Name == "init"));
        root.Subcommands.Add(command);
        string[] languageOptions = language is null ? [] : ["--language", language];

        int exitCode = await Parser.Parse(root,
            ["init", reference, "--output", output, .. languageOptions, "-?"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(expectedError is null ? 0 : 1, interaction.AllOutput);
        if (expectedError is not null)
        {
            interaction.AllOutput.Should().Contain(expectedError).And.NotContain("TITLE:");
        }
        else
        {
            interaction.AllOutput.Should().Contain("TITLE: func init func-python");
        }

        Directory.Exists(output).Should().BeFalse();
        interaction.AllOutput.Should().NotContain("SELECT:").And.NotContain("CONFIRM:");
    }

    [Fact]
    public void InitCommand_HasExpectedOptions()
    {
        var cmd = CreateCommand([]);
        var optionNames = cmd.Options.Select(o => o.Name).ToList();

        optionNames.Should().Contain("--output");
        optionNames.Should().Contain("--stack");
        optionNames.Should().Contain("--name");
        optionNames.Should().Contain("--language");
        optionNames.Should().Contain("--force");
    }

    [Fact]
    public void InitCommand_StackOptionDescription_NoStacks_PointsAtSetup()
    {
        var cmd = CreateCommand([]);
        string description = cmd.StackOption.Description ?? string.Empty;

        description.Should().Contain("Set up a stack");
        description.Should().Contain("func setup --features");
    }

    [Theory]
    [InlineData("--allow-scripts")]
    [InlineData("--allow-scripts=")]
    [InlineData("--allow-scripts maybe")]
    [InlineData("--allow-scripts 1")]
    [InlineData("--allow-scripts yes,no")]
    public async Task InitCommand_InvalidAllowScripts_RejectsBeforeCreatingProject(string option)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        FakeProjectStack stack = new("python", [_python]);
        RootCommand root = [CreateCommand([stack])];
        ParseResult result = root.Parse($"init \"{output}\" --stack python {option}");

        int exitCode = await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.Errors.Should().NotBeEmpty();
        exitCode.Should().NotBe(0);
        Directory.Exists(output).Should().BeFalse();
        stack.Selections.Should().BeEmpty();
    }

    [Fact]
    public void InitCommand_StackOptionDescription_ListsCanonicalIdsSorted()
    {
        var cmd = CreateCommand(
        [
            new FakeProjectStack("Python"),
            new FakeProjectStack("dotnet"),
            new FakeProjectStack("node"),
        ]);
        string description = cmd.StackOption.Description ?? string.Empty;

        description.Should().Contain("Supported values: dotnet, node, Python.");
    }

    [Fact]
    public void InitCommand_HelpFooterHint_PointsAtWorkloadSearch()
    {
        var cmd = CreateCommand([]);

        (cmd.GetHelpFooterHint() ?? string.Empty).Should().Contain("func workload search --stack");
    }

    [Fact]
    public void InitCommand_RegisteredInParser()
    {
        var root = TestParser.CreateRoot(_interaction);
        var names = root.Subcommands.Select(c => c.Name).ToList();

        names.Should().Contain("init");
    }

    [Fact]
    public void InitCommand_HasOptionalTemplateArgument()
    {
        var cmd = CreateCommand([]);
        cmd.Arguments.Should().ContainSingle();
        cmd.Arguments[0].Name.Should().Be("template-name");
        cmd.Arguments[0].Arity.MinimumNumberOfValues.Should().Be(0);
    }

    [Fact]
    public async Task InitCommand_NoInstalledStacks_DoesNotCreateDirectory()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        Directory.Exists(newDir).Should().BeFalse();

        try
        {
            var root = TestParser.CreateRoot(_interaction);
            var result = root.Parse($"init --output \"{newDir}\"");

            var exitCode = await result.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            Directory.Exists(newDir).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(newDir))
            {
                Directory.Delete(newDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InitCommand_UsesDefaultTemplateAndBindsHostOptionAliases()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                extraArgs: ["-tfm", "net11.0", "--no-http"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net11.0");
            File.Exists(Path.Combine(output, "Http.txt")).Should().BeFalse();
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_InvalidTemplateChoices_ReportEachOptionBeforeCreatingFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            string configPath = Path.Combine(package, "project", ".template.config", "template.json");
            JsonNode config = JsonNode.Parse(File.ReadAllText(configPath))!;
            config["symbols"]!.AsObject()["Flavor"] = JsonNode.Parse("""
                {
                  "type": "parameter",
                  "datatype": "choice",
                  "defaultValue": "http",
                  "choices": [ { "choice": "http" }, { "choice": "timer" } ]
                }
                """);
            File.WriteAllText(configPath, config.ToJsonString());
            string hostPath = Path.Combine(package, "project", ".template.config", "func.host.json");
            JsonNode host = JsonNode.Parse(File.ReadAllText(hostPath))!;
            host["symbolInfo"]!.AsObject()["Flavor"] = JsonNode.Parse("""{ "longName": "flavor" }""");
            File.WriteAllText(hostPath, host.ToJsonString());
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output, selectedStack, language: "python", stack: "python",
                extraArgs: ["-tfm", "net9.0", "--flavor", "invalid"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1);
            _interaction.AllOutput.Should().Contain("Invalid value 'net9.0' for '--target-framework'.")
                .And.Contain("net10.0").And.Contain("net11.0")
                .And.Contain("Invalid value 'invalid' for '--flavor'.").And.Contain("http").And.Contain("timer");
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_NoTelemetryAliasDisablesTelemetryInGeneratedContent()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                extraArgs: ["--no-telemetry"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0);
            string generatedProgram = File.ReadAllText(Path.Combine(output, "Program.cs"));
            generatedProgram.Should().Contain("FunctionsApplication.CreateBuilder");
            generatedProgram.Should().NotContain("AddOpenTelemetry");
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_UnknownTemplateOptionPreservesExistingDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        string sentinel = Path.Combine(output, "keep.txt");
        Directory.CreateDirectory(output);
        File.WriteAllText(sentinel, "original content");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                extraArgs: ["--does-not-exist"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1);
            File.ReadAllText(sentinel).Should().Be("original content");
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
            _interaction.Lines.Should().Contain(line => line.Contains("Unrecognized option '--does-not-exist'."));
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_LeavesUnspecifiedTemplateParametersToEngineDefaults()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0);
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net10.0");
            File.Exists(Path.Combine(output, "Http.txt")).Should().BeTrue();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_InvalidTemplateParameterDoesNotModifyTarget(bool force)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        string sentinel = Path.Combine(output, "keep.txt");
        if (force)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(sentinel, "original");
        }
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                force: force,
                extraArgs: ["--target-framework", "invalid"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1, string.Join(Environment.NewLine, _interaction.Lines));
            if (force)
            {
                File.ReadAllText(sentinel).Should().Be("original");
            }
            else
            {
                Directory.Exists(output).Should().BeFalse();
            }
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_MissingSelectedIdentityDoesNotFallBackToShortName()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python])
            {
                Selector = (_, _) => new("Missing.Project.Identity"),
            };

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1);
            Directory.Exists(output).Should().BeFalse();
            _interaction.AllOutput.Should().Contain("Missing.Project.Identity").And.Contain("func templates install");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_DuplicateShortNamesDoNotOverrideSelectedIdentity()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                root,
                alternateShortName: TemplateFixtures.InitProjectTemplateShortName);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0);
            File.Exists(Path.Combine(output, "App.txt")).Should().BeTrue();
            File.Exists(Path.Combine(output, "Alternative.txt")).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateAliasesCannotShadowRecursiveGlobalOptions()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root, targetFrameworkAlias: "verbose");
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            var command = CreateCommand([selectedStack], TemplateFixtures.CreateTemplaterFactory(home));
            RootCommand rootCommand = [command];
            rootCommand.Options.Add(new Option<bool>("--verbose") { Recursive = true });

            int exitCode = await rootCommand.Parse(
                ["init", "--output", output, "--language", "python", "--stack", "python", "--verbose"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            Directory.Exists(output).Should().BeFalse();
            _interaction.Lines.Should().Contain(line => line.Contains("conflicts with a built-in option"));
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("-fw")]
    [InlineData("--target-framework")]
    public async Task InitCommand_EveryTemplateAliasBindsToNativeParameter(string alias)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root, targetFrameworkShortName: "fw");
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                extraArgs: [alias, "net11.0"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net11.0");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    // '--target-framework' and '-tfm' are also registered by the stack; '-fw' and '--no-http' are template-only.
    [Theory]
    [InlineData("tfm", new[] { "--target-framework", "net11.0" })]
    [InlineData("tfm", new[] { "-tfm", "net11.0" })]
    [InlineData("fw", new[] { "-fw", "net11.0" })]
    [InlineData("tfm", new[] { "--no-http" })]
    public async Task InitCommand_TemplateNameBeforeTemplateOptionsCreatesProject(string templateShortName, string[] options)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                root, targetFrameworkShortName: templateShortName);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            RootCommand rootCommand = [CreateCommand([selectedStack], TemplateFixtures.CreateTemplaterFactory(home))];

            int exitCode = await rootCommand
                .Parse(["init", "--output", output, TemplateFixtures.InitProjectTemplateShortName, .. options,
                    "--stack", "python", "--language", "python"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            bool noHttp = options.Contains("--no-http");
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be(noHttp ? "net10.0" : "net11.0");
            File.Exists(Path.Combine(output, "Http.txt")).Should().Be(!noHttp);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("tfm", new[] { "--target-framework", "net11.0" }, null)]
    [InlineData("tfm", new[] { "-tfm", "net11.0" }, null)]
    [InlineData("fw", new[] { "-fw", "net11.0" }, null)]
    [InlineData("tfm", new[] { "--no-http" }, "--no-http")]
    public async Task InitCommand_TemplateNameAfterTemplateOptionIsRejectedBeforeCreation(
        string templateShortName, string[] options, string? booleanOption)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                root, targetFrameworkShortName: templateShortName);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            RootCommand rootCommand = [CreateCommand([selectedStack], TemplateFixtures.CreateTemplaterFactory(home))];

            int exitCode = await rootCommand
                .Parse(["init", "--output", output, .. options, TemplateFixtures.InitProjectTemplateShortName,
                    "--stack", "python", "--language", "python"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            // A Boolean option may take an inline value, so the name after it is reported as that option's value.
            exitCode.Should().Be(1);
            _interaction.Lines.Should().Equal(booleanOption is null
                ? $"ERROR: Unrecognized argument '{TemplateFixtures.InitProjectTemplateShortName}'. Specify the template name before template options."
                : $"ERROR: Invalid value '{TemplateFixtures.InitProjectTemplateShortName}' for option '{booleanOption}'. Expected 'true' or 'false'.");
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateShortOptionsMustBePassedSeparately()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            await TemplateFixtures.InstallAsync(
                TemplateFixtures.WriteInitProjectPackage(root), Path.Combine(home, "templates"));
            ITemplaterFactory factory = TemplateFixtures.CreateTemplaterFactory(home);
            FakeProjectStack selectedStack = new("python", [_python]);

            int combined = await RunInitAsync(output, selectedStack, language: "python", stack: "python",
                extraArgs: ["-xy"], templaterFactory: factory);

            combined.Should().Be(1);
            _interaction.Lines.Should().Equal("ERROR: Unrecognized option '-xy'.");
            Directory.Exists(output).Should().BeFalse();

            int separate = await RunInitAsync(output, selectedStack, language: "python", stack: "python",
                extraArgs: ["-x", "-y"], templaterFactory: factory);

            separate.Should().Be(0);
            File.Exists(Path.Combine(output, "Http.txt")).Should().BeFalse();
            File.ReadAllText(Path.Combine(output, "Program.cs")).Should().NotContain("AddOpenTelemetry");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("--no-http=garbage")]
    [InlineData("--no-telemetry=garbage")]
    public async Task InitCommand_InvalidInlineTemplateBooleanValueIsReportedBeforeCreation(string option)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                extraArgs: [option],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1);
            string name = option[..option.IndexOf('=')];
            _interaction.Lines.Should().Equal(
                $"ERROR: Invalid value 'garbage' for option '{name}'. Expected 'true' or 'false'.");
            Directory.Exists(output).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("-fw", "--target-framework")]
    [InlineData("--target-framework", "-fw")]
    [InlineData("-fw", "-fw")]
    public async Task InitCommand_TemplateParameterAssignedTwiceIsRejected(string first, string second)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root, targetFrameworkShortName: "fw");
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                extraArgs: [first, "net10.0", second, "net11.0"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1);
            Directory.Exists(output).Should().BeFalse();
            _interaction.Lines.Should().ContainSingle(line => line.Contains("was specified more than once."));
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateCreation_RunsPostActionsBeforeSuccess()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            var actionId = Guid.NewGuid();
            string package = TemplateFixtures.WriteInitProjectPackage(root, postActionId: actionId);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
            processor.Id.Returns(actionId);
            using CancellationTokenSource cancellation = new();
            processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var context = call.Arg<EnginePostActionContext>();
                    File.Exists(Path.Combine(output, "App.txt")).Should().BeTrue();
                    AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
                    context.Template.Identity.Should().Be(TemplateFixtures.InitProjectTemplateIdentity);
                    context.OutputBasePath.Should().Be(output);
                    context.CreationResult.PostActions.Should().Contain(context.Action);
                    context.CreationEffects.FileChanges.Should().Contain(change => Path.GetFileName(change.TargetRelativePath) == "App.txt");
                    call.Arg<CancellationToken>().CanBeCanceled.Should().BeTrue();
                    _interaction.AllOutput.Should().NotContain("Project initialized for");
                    return true;
                });
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
            component.Instance.Returns(processor);
            RootCommand command = [CreateCommand([selectedStack],
                TemplateFixtures.CreateTemplaterFactory(home, [component], _interaction))];

            int exitCode = await command.Parse(["init", "--output", output, "--stack", "python", "--language", "python"])
                .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

            exitCode.Should().Be(0, _interaction.AllOutput);
            await processor.Received(1).ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>());
            _interaction.AllOutput.Should().Contain("Project initialized for");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_TemplateCreation_DeclinedScriptDoesNotMaskPostActionFailures(bool otherActionFails)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root, postActionId: PostActionDispatcher.RunScriptActionId);
            string templatePath = Path.Combine(package, "project", ".template.config", "template.json");
            JsonNode template = JsonNode.Parse(File.ReadAllText(templatePath))!;
            JsonArray actions = template["postActions"]!.AsArray();
            actions[0]!["args"] = new JsonObject { ["executable"] = "setup", ["args"] = "--restore" };
            if (otherActionFails)
            {
                actions.Add(new JsonObject
                {
                    ["actionId"] = Guid.NewGuid().ToString(),
                    ["description"] = "Unsupported action",
                    ["continueOnError"] = true,
                });
            }

            File.WriteAllText(templatePath, template.ToJsonString());
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
            processor.Id.Returns(PostActionDispatcher.RunScriptActionId);
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
            component.Instance.Returns(processor);

            int exitCode = await RunInitAsync(
                output, selectedStack, language: "python", stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component], _interaction));

            exitCode.Should().Be(otherActionFails ? 1 : 0, _interaction.AllOutput);
            await processor.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
            _interaction.AllOutput.Should().Contain(
                "Execution of 'Run script' post action was declined because confirmation is unavailable.");
            _interaction.AllOutput.Should().Contain("Restore dependencies manually.");
            _interaction.AllOutput.Should().Contain("Actual command: setup --restore");
            if (otherActionFails)
            {
                _interaction.AllOutput.Should().Contain("post-creation actions did not complete successfully");
                _interaction.AllOutput.Should().NotContain("Project initialized for");
            }
            else
            {
                _interaction.AllOutput.Should().NotContain("post-creation actions did not complete successfully");
                _interaction.AllOutput.Should().Contain("Project initialized for");
            }
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("create", "yes", false, false, true, false)]
    [InlineData("create", "no", true, true, false, false)]
    [InlineData("create", "prompt", true, true, true, true)]
    [InlineData("create", "prompt", true, false, false, true)]
    [InlineData("create", "prompt", false, true, false, false)]
    [InlineData("create", null, true, true, true, true)]
    [InlineData("create", null, true, false, false, true)]
    [InlineData("create", null, false, true, false, false)]
    [InlineData("adopt", "yes", false, false, true, false)]
    [InlineData("adopt", "no", true, true, false, false)]
    [InlineData("complete", "prompt", true, true, true, true)]
    public async Task InitCommand_AllowScripts_AppliesConsentPolicy(
        string mode, string? policy, bool interactive, bool consent, bool shouldRun, bool shouldPrompt)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(directory.Path, "home");
        string output = Path.Combine(directory.Path, "App");
        if (mode != "create")
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "host.json"), "{}");
            if (mode == "complete")
            {
                Directory.CreateDirectory(Path.Combine(output, ".func"));
                File.WriteAllText(Path.Combine(output, ".func", "config.json"), """{"stack":{"runtime":"python"}}""");
            }
        }

        string package = TemplateFixtures.WriteInitProjectPackage(
            directory.Path, postActionId: PostActionDispatcher.RunScriptActionId);
        string templatePath = Path.Combine(package, "project", ".template.config", "template.json");
        JsonNode template = JsonNode.Parse(File.ReadAllText(templatePath))!;
        template["postActions"]![0]!["args"] = new JsonObject { ["executable"] = "setup", ["args"] = "--restore" };
        File.WriteAllText(templatePath, template.ToJsonString());
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        ScriptConsentInteractionService interaction = new(interactive, consent);
        FakeProjectStack stack = new("python", [_python, _typescript])
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
        };
        ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
        processor.Id.Returns(PostActionDispatcher.RunScriptActionId);
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(true);
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
        component.Instance.Returns(processor);
        RootCommand root = [CreateCommand([stack],
            TemplateFixtures.CreateTemplaterFactory(home, [component], interaction), interaction)];
        string[] policyArgs = policy is null ? [] : ["--allow-scripts", policy];
        string[] args = ["init", "--output", output, "--stack", "python", "--language", "python", .. policyArgs];

        int exitCode = await root.Parse(args).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, interaction.AllOutput);
        await processor.Received(shouldRun ? 1 : 0)
            .ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>());
        interaction.Lines.Count(line => line.StartsWith("CONFIRM: Do you want to run this action?", StringComparison.Ordinal))
            .Should().Be(shouldPrompt ? 1 : 0);
        stack.Selections.Should().ContainSingle().Which.Operation.Should().Be(
            mode == "create" ? ProjectInitOperation.Create : ProjectInitOperation.Adopt);
        interaction.AllOutput.Should().Contain(mode switch
        {
            "create" => "Project initialized for",
            "adopt" => "Existing project adopted for",
            _ => "Existing project completed for",
        });
        if (!shouldRun)
        {
            interaction.AllOutput.Should().Contain("Restore dependencies manually.");
            interaction.AllOutput.Should().Contain("Actual command: setup --restore");
        }
    }

    [Fact]
    public async Task InitCommand_AllowScripts_TemplateCannotRedefineOption()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(directory.Path, "home");
        string output = Path.Combine(directory.Path, "App");
        string package = TemplateFixtures.WriteInitProjectPackage(directory.Path, targetFrameworkAlias: "allow-scripts");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack stack = new("python", [_python]);

        int exitCode = await RunInitAsync(
            output, stack, language: "python", stack: "python",
            extraArgs: ["--allow-scripts", "yes"],
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("--allow-scripts").And.Contain("conflicts with a built-in option");
        Directory.Exists(output).Should().BeFalse();
        stack.Selections.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitCommand_TemplateCreation_FailedOrUnsupportedPostActionDoesNotReportSuccess(bool supported)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            var actionId = Guid.NewGuid();
            string package = TemplateFixtures.WriteInitProjectPackage(root, postActionId: actionId);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
            processor.Id.Returns(actionId);
            processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(false);
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
            component.Instance.Returns(processor);

            int exitCode = await RunInitAsync(
                output, selectedStack, language: "python", stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, supported ? [component] : [], _interaction));

            exitCode.Should().Be(1, _interaction.AllOutput);
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net10.0");
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
            _interaction.AllOutput.Should().Contain("Restore dependencies manually.");
            _interaction.AllOutput.Should().Contain("The template ran, but post-creation actions did not complete successfully.");
            _interaction.AllOutput.Should().NotContain("Project initialized for");
            await processor.Received(supported ? 1 : 0)
                .ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>());
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitCommand_TemplateCreation_PostActionCancellationOrBugPropagatesWithoutSuccess(bool cancel)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            var actionId = Guid.NewGuid();
            string package = TemplateFixtures.WriteInitProjectPackage(root, postActionId: actionId);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);
            using CancellationTokenSource cancellation = new();
            ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
            processor.Id.Returns(actionId);
            processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    if (cancel)
                    {
                        cancellation.Cancel();
                        call.Arg<CancellationToken>().IsCancellationRequested.Should().BeTrue();
                        return true;
                    }

                    throw new NullReferenceException("processor bug");
                });
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
            component.Instance.Returns(processor);
            RootCommand command = [CreateCommand([selectedStack],
                TemplateFixtures.CreateTemplaterFactory(home, [component], _interaction))];

            Func<Task> invoke = () => command.Parse(["init", "--output", output, "--stack", "python", "--language", "python"])
                .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

            if (cancel)
            {
                await invoke.Should().ThrowAsync<OperationCanceledException>();
            }
            else
            {
                await invoke.Should().ThrowAsync<NullReferenceException>().WithMessage("processor bug");
            }
            File.Exists(Path.Combine(output, "App.txt")).Should().BeTrue();
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeTrue();
            _interaction.AllOutput.Should().NotContain("Project initialized for");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateCreation_WritesConfigBeforeCreatingFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        string config = Path.Combine(output, ".func", "config.json");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                root, binding: $"{SentinelBindSymbolSource.Prefix}:value");
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            string[]? entriesAtCreation = null;
            SentinelBindSymbolSource source = new(
                () => entriesAtCreation = Directory.GetFileSystemEntries(output, "*", SearchOption.AllDirectories));
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(IBindSymbolSource));
            component.Instance.Returns(source);
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component]));

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            entriesAtCreation.Should().BeEquivalentTo([Path.Combine(output, ".func"), config]);
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
            _interaction.AllOutput.Should().Contain("Project initialized for");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("csharp", false, false)]
    [InlineData("csharp", false, true)]
    [InlineData("fsharp", true, false)]
    [InlineData("fsharp", true, true)]
    public async Task InitCommand_DotNetStack_NoMatchingTemplateDoesNotModifyDestination(
        string language, bool includeCSharpTemplates, bool force)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-dotnet-{Guid.NewGuid():N}");
        string output = Path.Combine(root, "MyFunctions");
        string sentinel = Path.Combine(output, "keep.txt");
        RuntimeWorkloadInfo dotnet = TestWorkloads.CreateInfo("Azure.Functions.Cli.Workloads.DotNet") with
        {
            Instance = new DotNetWorkload(new StackDescriptor("dotnet", "dotnet-isolated", ".NET")),
            TemplateRoot = includeCSharpTemplates ? Path.Combine(AppContext.BaseDirectory, "content", "templates", "csharp") : null,
        };
        IWorkloadProvider workloads = Substitute.For<IWorkloadProvider>();
        workloads.GetRuntimeWorkloads().Returns([dotnet]);
        object? dotnetCli = null;
        try
        {
            if (force)
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(sentinel, "original content");
            }

            FuncRootCommand rootCommand = TestParser.CreateRootWithWorkload(_interaction, dotnet, builder =>
            {
                dotnet.Instance.Configure(builder);
                Type dotnetCliType = builder.Services
                    .Single(service => service.ServiceType.Name == "IDotnetCliRunner").ServiceType;
                dotnetCli = Substitute.For([dotnetCliType], []);
                builder.Services.AddSingleton(dotnetCliType, dotnetCli);
                builder.Services.AddSingleton(workloads);
                builder.Services.AddSingleton(_projectResolver);
                builder.Services.AddSingleton(new CliConfigurationPathsOptions(Path.Combine(root, "home")));
                builder.Services.AddTemplating();
            });
            List<string> args = ["init", "--output", output, "--stack", "dotnet", "--language", language];
            if (force)
            {
                args.Add("--force");
            }

            int exitCode = await rootCommand.Parse(args.ToArray())
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            _interaction.AllOutput.Should().Contain(
                $"Azure.Functions.Cli.DotNet.Project.{(language == "csharp" ? "CSharp" : "FSharp")}")
                .And.Contain("func templates install").And.Contain("found 0");
            dotnetCli!.ReceivedCalls().Should().BeEmpty();
            if (force)
            {
                Directory.GetFileSystemEntries(output).Should().Equal(sentinel);
                File.ReadAllText(sentinel).Should().Be("original content");
            }
            else
            {
                Directory.Exists(output).Should().BeFalse();
            }
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_DotNetStack_UsesInstalledFSharpTemplate()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-dotnet-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "MyFunctions");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root, shortName: "func-dotnet", language: "F#");
            string templatePath = Path.Combine(package, "project", ".template.config", "template.json");
            JsonNode template = JsonNode.Parse(File.ReadAllText(templatePath))!;
            template["identity"] = "Azure.Functions.Cli.DotNet.Project.FSharp";
            File.WriteAllText(templatePath, template.ToJsonString());
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            ServiceCollection services = new();
            FunctionsCliBuilder builder = Substitute.For<FunctionsCliBuilder>();
            builder.Services.Returns(services);
            new DotNetWorkload(new StackDescriptor("dotnet", "dotnet-isolated", ".NET")).Configure(builder);
            using ServiceProvider provider = services.BuildServiceProvider();
            IProjectStack selectedStack = provider.GetRequiredService<IProjectStack>();

            int exitCode = await RunInitAsync(
                output, selectedStack, language: "fsharp", stack: "dotnet",
                extraArgs: ["--target-framework", "net11.0"],
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            File.ReadAllText(Path.Combine(output, "MyFunctions.txt")).Should().Be("net11.0");
            AssertConfigJsonHasShape(output, "dotnet", "fsharp");
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_NodeStack_ForceDoesNotClearBeforeMalformedPackageDetectionFailure()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string output = Path.Combine(root.Path, "MyFunctions");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "package.json"), "not json");
        string package = TemplateFixtures.WriteInitProjectPackage(
            root.Path, shortName: "func-node", language: TemplateLanguage.ToTemplateTag(_javascript));
        string templatePath = Path.Combine(package, "project", ".template.config", "template.json");
        JsonNode template = JsonNode.Parse(File.ReadAllText(templatePath))!;
        template["identity"] = "Azure.Functions.Cli.Node.Project.JavaScript";
        File.WriteAllText(templatePath, template.ToJsonString());
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        ServiceCollection services = new();
        FunctionsCliBuilder builder = Substitute.For<FunctionsCliBuilder>();
        builder.Services.Returns(services);
        new NodeWorkload(new StackDescriptor("node", "node", "Node.js")).Configure(builder);
        using ServiceProvider provider = services.BuildServiceProvider();
        IProjectStack stack = provider.GetRequiredService<IProjectStack>();

        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");

        int exitCode = await RunInitAsync(output, stack, language: "javascript", stack: "node", force: true,
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Could not detect project attributes").And.Contain("package.json");
        File.ReadAllText(Path.Combine(output, "package.json")).Should().Be("not json");
        File.ReadAllText(Path.Combine(output, "keep.txt")).Should().Be("keep");
        File.Exists(Path.Combine(output, "MyFunctions.txt")).Should().BeFalse();
        File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
    }

    [Theory]
    [InlineData("C#", "C#", "csharp", "cs", "net11.0", "--target-framework", false, true, false)]
    [InlineData("c#", "C#", "csharp", "cs", "net11.0", "-tfm", false, true, false)]
    [InlineData("csharp", "C#", "csharp", "cs", "net10.0", null, false, true, false)]
    [InlineData("C#", "C#", "csharp", "cs", "net9.0", "--target-framework", false, false, false)]
    [InlineData("F#", "F#", "fsharp", "fs", "net10.0", "--target-framework", false, true, false)]
    [InlineData("f#", "F#", "fsharp", "fs", "net10.0", "-tfm", false, true, false)]
    [InlineData("fsharp", "F#", "fsharp", "fs", "net10.0", null, true, true, false)]
    [InlineData("F#", "F#", "fsharp", "fs", "net11.0", "--target-framework", false, false, false)]
    [InlineData("csharp", "C#", "csharp", "cs", "net11.0", "--target-framework", false, true, true)]
    [InlineData("fsharp", "F#", "fsharp", "fs", "net10.0", null, true, true, true)]
    public async Task InitCommand_DotNetStack_UsesShippedLanguageTemplate(
        string language, string templateLanguage, string languageId, string extension,
        string framework, string? frameworkOption, bool noFeatures, bool supported, bool named)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-dotnet-{Guid.NewGuid():N}");
        string output = Path.Combine(root, "MyFunctions");
        RuntimeWorkloadInfo dotnet = TestWorkloads.CreateInfo("Azure.Functions.Cli.Workloads.DotNet") with
        {
            Instance = new DotNetWorkload(new StackDescriptor("dotnet", "dotnet-isolated", ".NET")),
            TemplateRoot = Path.Combine(AppContext.BaseDirectory, "content", "templates"),
        };
        IWorkloadProvider workloads = Substitute.For<IWorkloadProvider>();
        workloads.GetRuntimeWorkloads().Returns([dotnet]);
        object? dotnetCli = null;
        ITemplaterFactory? templaterFactory = null;
        try
        {
            FuncRootCommand rootCommand = TestParser.CreateRootWithWorkload(_interaction, dotnet, builder =>
            {
                dotnet.Instance.Configure(builder);

                Type dotnetCliType = builder.Services
                    .Single(service => service.ServiceType.Name == "IDotnetCliRunner").ServiceType;
                dotnetCli = Substitute.For([dotnetCliType], []);
                builder.Services.AddSingleton(dotnetCliType, dotnetCli);
                builder.Services.AddSingleton(workloads);
                builder.Services.AddSingleton(_projectResolver);
                builder.Services.AddSingleton(new CliConfigurationPathsOptions(Path.Combine(root, "home")));
                builder.Services.AddTemplating();
                builder.Services.AddSingleton<ITemplaterFactory>(services =>
                    templaterFactory = ActivatorUtilities.CreateInstance<TemplaterFactory>(services));
            });

            List<string> args = named
                ? ["init", "func-proj", "--output", output, "--language", language]
                : ["init", "--output", output, "--stack", "dotnet", "--language", language];
            if (frameworkOption is not null)
            {
                args.AddRange([frameworkOption, framework]);
            }

            if (noFeatures)
            {
                args.AddRange(["--no-http", "--no-telemetry"]);
            }

            int exitCode = await rootCommand
                .Parse(args.ToArray())
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            if (!supported)
            {
                exitCode.Should().Be(1);
                _interaction.AllOutput.Should().Contain("Invalid value").And.Contain("--target-framework")
                    .And.Contain(framework).And.Contain("net10.0");
                if (extension == "cs")
                {
                    _interaction.AllOutput.Should().Contain("net11.0");
                }

                dotnetCli!.ReceivedCalls().Should().BeEmpty();
                File.Exists(Path.Combine(output, $"MyFunctions.{extension}proj")).Should().BeFalse();
                File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
                return;
            }

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            var restore = dotnetCli!.ReceivedCalls().Should().ContainSingle().Which;
            restore.GetMethodInfo().Name.Should().Be("RunStreamingAsync");
            restore.GetArguments()[0].Should().BeAssignableTo<IReadOnlyList<string>>().Which.Take(2).Should()
                .Equal("restore", Path.Combine(output, $"MyFunctions.{extension}proj"));
            restore.GetArguments()[1].Should().Be(output);
            var workingDirectory = WorkingDirectory.FromExplicit(output);
            using (Templater templater = templaterFactory!.Create(new TemplateEngineContext(
                workingDirectory, new TemplateEngineProjectContext(workingDirectory, "dotnet", templateLanguage))))
            {
                IReadOnlyList<FuncTemplateInfo> candidates =
                    (await templater.ListProjectTemplatesAsync(templateLanguage, TestContext.Current.CancellationToken)).Templates;
                candidates.Should().ContainSingle(template => template.ShortNameList.Contains("func-proj"))
                    .Which.Identity.Should().Be($"Azure.Functions.Cli.DotNet.Project.{(extension == "cs" ? "CSharp" : "FSharp")}");
            }

            string project = File.ReadAllText(Path.Combine(output, $"MyFunctions.{extension}proj"));
            project.Should().Contain($"<TargetFramework>{framework}</TargetFramework>");
            project.Contains("Microsoft.Azure.Functions.Worker.Extensions.Http.AspNetCore").Should().Be(!noFeatures);
            project.Contains("Microsoft.Azure.Functions.Worker.OpenTelemetry").Should().Be(!noFeatures);
            string function = Path.Combine(output, $"HelloWorld.{extension}");
            File.Exists(function).Should().Be(!noFeatures);
            if (!noFeatures)
            {
                string expectedNamespace = extension == "cs" ? "MyFunctions" : "``MyFunctions``";
                File.ReadAllText(function).Should().Contain($"namespace {expectedNamespace}").And.Contain("HttpTrigger(");
            }

            File.Exists(Path.Combine(output, $"Program.{extension}")).Should().BeTrue();
            File.Exists(Path.Combine(output, "host.json")).Should().BeTrue();
            File.Exists(Path.Combine(output, "local.settings.json")).Should().BeTrue();
            Directory.Exists(Path.Combine(output, ".template.config")).Should().BeFalse();
            AssertConfigJsonHasShape(output, "dotnet", languageId);
            _interaction.Lines.Should().Contain(line => line.Contains("Project initialized for"));
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("default")]
    [InlineData("options")]
    [InlineData("invalid-runtime")]
    public async Task InitCommand_PowerShellStack_UsesShippedProjectTemplate(string scenario)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        RuntimeWorkloadInfo powershell = TestWorkloads.CreateInfo("Azure.Functions.Cli.Workloads.PowerShell") with
        {
            Instance = new PowerShellWorkload(new StackDescriptor("powershell", "powershell", "PowerShell")),
            TemplateRoot = Path.Combine(AppContext.BaseDirectory, "test-templates", "powershell"),
        };
        IWorkloadProvider workloads = Substitute.For<IWorkloadProvider>();
        workloads.GetRuntimeWorkloads().Returns([powershell]);
        FuncRootCommand root = TestParser.CreateRootWithWorkload(_interaction, powershell, builder =>
        {
            powershell.Instance.Configure(builder);
            builder.Services.AddSingleton(workloads);
            builder.Services.AddSingleton(_projectResolver);
            builder.Services.AddSingleton(new CliConfigurationPathsOptions(Path.Combine(directory.Path, "home")));
            builder.Services.AddTemplating();
            builder.Services.AddSingleton<ITemplaterFactory, TemplaterFactory>();
        });
        List<string> args = ["init", "--output", output, "--stack", "powershell"];
        if (scenario == "options")
        {
            args.AddRange(["--no-http", "--managed-dependencies", "--bundles-channel", "Preview"]);
        }
        else if (scenario == "invalid-runtime")
        {
            args.AddRange(["--runtime-version", "7.4"]);
        }

        int exitCode = await root.Parse(args.ToArray()).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        if (scenario == "invalid-runtime")
        {
            exitCode.Should().Be(1);
            _interaction.AllOutput.Should().Contain("--runtime-version").And.Contain("7.4");
            Directory.Exists(output).Should().BeFalse();
            return;
        }

        exitCode.Should().Be(0, _interaction.AllOutput);
        AssertConfigJsonHasShape(output, "powershell", null);
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "local.settings.json")));
        settings.RootElement.GetProperty("Values").GetProperty("FUNCTIONS_WORKER_RUNTIME_VERSION").GetString().Should().Be("7.6");
        using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("extensionBundle").GetProperty("id").GetString().Should().Be(
            scenario == "options" ? "Microsoft.Azure.Functions.ExtensionBundle.Preview" : "Microsoft.Azure.Functions.ExtensionBundle");
        File.Exists(Path.Combine(output, "HelloWorld", "run.ps1")).Should().Be(scenario == "default");
        File.Exists(Path.Combine(output, "requirements.psd1")).Should().Be(scenario == "options");
    }

    [Fact]
    public async Task InitCommand_TemplateCreation_DeclinedForceDoesNotCreateProject()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            Directory.CreateDirectory(output);
            string sentinel = Path.Combine(output, "keep.txt");
            File.WriteAllText(sentinel, "original content");
            InteractiveTestInteractionService interaction = new();
            FakeProjectStack selectedStack = new("python", [_python]);
            RootCommand rootCommand =
            [
                CreateCommand([selectedStack], TemplateFixtures.CreateTemplaterFactory(home), interaction),
            ];

            int exitCode = await rootCommand.Parse(
                ["init", "--output", output, "--stack", "python", "--language", "python", "--force"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            interaction.Lines.Should().Contain(line => line.StartsWith("CONFIRM:"));
            Directory.GetFileSystemEntries(output).Should().Equal(sentinel);
            File.ReadAllText(sentinel).Should().Be("original content");
            interaction.Lines.Should().NotContain(line => line.Contains("Project initialized for"));
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateCollisionDoesNotOverwriteExistingFile()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        Directory.CreateDirectory(output);
        string generatedFile = Path.Combine(output, "Http.txt");
        File.WriteAllText(generatedFile, "user content");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(1);
            File.ReadAllText(generatedFile).Should().Be("user content");
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateCreation_FileAddedAfterPreflightIsNotOverwritten()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                root, binding: $"{SentinelBindSymbolSource.Prefix}:value");
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            Directory.CreateDirectory(output);
            string sentinel = Path.Combine(output, "Http.txt");
            byte[] sentinelContent = "user content"u8.ToArray();
            SentinelBindSymbolSource source = new(() => File.WriteAllBytes(sentinel, sentinelContent));
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(IBindSymbolSource));
            component.Instance.Returns(source);
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component]));

            exitCode.Should().Be(1);
            Directory.GetFileSystemEntries(output).Should().BeEquivalentTo([sentinel, Path.Combine(output, ".func")]);
            File.ReadAllBytes(sentinel).Should().Equal(sentinelContent);
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
            _interaction.Lines.Should().Contain(
                "ERROR: Cannot initialize the project because these files already exist: ./Http.txt. "
                + "Use --force to replace the directory contents.");
            // Call 1 is the preflight dry run; the sentinel appears during call 2, before creation writes files.
            source.CallCount.Should().Be(2);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Fact]
    public async Task InitCommand_TemplateCreation_ForceReplacesExistingFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(root);
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "Http.txt"), "user content");
            File.WriteAllText(Path.Combine(output, "leftover.txt"), "user content");
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output,
                selectedStack,
                language: "python",
                stack: "python",
                force: true,
                templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

            exitCode.Should().Be(0);
            File.ReadAllText(Path.Combine(output, "Http.txt")).Should().Be("HTTP function");
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net10.0");
            File.Exists(Path.Combine(output, "leftover.txt")).Should().BeFalse();
            File.Exists(Path.Combine(output, ".func", "config.json")).Should().BeTrue();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_ProjectFolderCannotBeCreated_ChangesNothing(bool useTemplate)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-blocked-{Guid.NewGuid():N}");
        string project = Path.Combine(root, "App");
        try
        {
            ITemplaterFactory? factory = await CreateInitTemplaterFactoryAsync(root, useTemplate);
            Directory.CreateDirectory(root);
            File.WriteAllText(project, "user file");
            FakeProjectStack python = new("python", [_python]);

            int exitCode = await RunInitAsync(
                project, python, language: "python", stack: "python", templaterFactory: factory);

            exitCode.Should().Be(1);
            File.ReadAllText(project).Should().Be("user file");
            AssertFolderFailureReported(
                $"ERROR: Couldn't create the project folder '{project}': ",
                "HINT: Nothing was changed. Fix the problem, then run the same command again.");

            // The same command succeeds once the problem is fixed.
            File.Delete(project);
            int retryExitCode = await RunInitAsync(
                project, python, language: "python", stack: "python", templaterFactory: factory);

            retryExitCode.Should().Be(0, _interaction.AllOutput);
            AssertConfigJsonHasShape(project, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_ProjectFolderCannotBeCleared_SameCommandSucceedsOnceFixed(bool useTemplate)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks deleting a file that is open.");
        string root = Path.Combine(Path.GetTempPath(), $"func-init-locked-{Guid.NewGuid():N}");
        string project = Path.Combine(root, "App");
        try
        {
            ITemplaterFactory? factory = await CreateInitTemplaterFactoryAsync(root, useTemplate);
            Directory.CreateDirectory(project);
            string locked = Path.Combine(project, "locked.txt");
            File.WriteAllText(locked, "in use");
            FakeProjectStack python = new("python", [_python]);

            int exitCode;
            using (FileStream stream = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                exitCode = await RunInitAsync(
                    project, python, language: "python", stack: "python", force: true, templaterFactory: factory);
            }

            exitCode.Should().Be(1);
            Directory.Exists(Path.Combine(project, ".func")).Should().BeFalse();
            AssertFolderFailureReported(
                $"ERROR: Couldn't clear the project folder '{project}': ",
                "HINT: Some files may already be deleted. Fix the problem (for example, close programs that use "
                + "files in the folder), then run the same command again.");

            // The same command succeeds once the file is released.
            int retryExitCode = await RunInitAsync(
                project, python, language: "python", stack: "python", force: true, templaterFactory: factory);

            retryExitCode.Should().Be(0, _interaction.AllOutput);
            File.Exists(locked).Should().BeFalse();
            AssertConfigJsonHasShape(project, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("not json")]
    [InlineData("""{"stack":null}""")]
    public async Task InitCommand_MalformedProjectConfig_FailsWithoutChanges(string content)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, ".func"));
        DirectoryInfo projectDirectory = new(directory.Path);
        string configPath = CliConfigurationPathsOptions.GetProjectConfigPath(projectDirectory);
        File.WriteAllText(configPath, content);
        FakeProjectStack python = new("python", [_python]);
        bool isValidJson = content.StartsWith("{\"stack\"", StringComparison.Ordinal);

        int exitCode = await RunInitAsync(directory.Path, python, language: null, stack: "python");

        exitCode.Should().Be(1);
        File.ReadAllText(configPath).Should().Be(content);
        string expectedError = isValidJson
            ? "ERROR: stack.runtime in .func/config.json '' does not identify an installed stack."
            : $"ERROR: Could not read project config '{configPath}': ";
        _interaction.Lines.Should().ContainSingle(
            line => line.StartsWith(expectedError, StringComparison.Ordinal), _interaction.AllOutput);

        // Today the CLI's startup configuration loader rejects invalid JSON before init runs, so even
        // func init --force can't recover it: https://github.com/Azure/azure-functions-core-tools/issues/6024
        Action loadStartupConfiguration = () => new CliConfigurationProvider(
            new LocalSettingsProvider(), new DirectoryInfo(Path.Combine(directory.Path, "user")))
            .GetProjectConfiguration(projectDirectory);
        if (isValidJson)
        {
            loadStartupConfiguration.Should().NotThrow();
        }
        else
        {
            loadStartupConfiguration.Should().Throw<InvalidDataException>()
                .WithMessage("Failed to load configuration from file*");
        }

        // Past the startup loader, init --force doesn't read the old config and replaces it.
        int forceExitCode = await RunInitAsync(directory.Path, python, language: null, stack: "python", force: true);

        forceExitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
        AssertConfigJsonHasShape(directory.Path, expectedStack: "python", expectedLanguage: null);
    }

    [Fact]
    public async Task InitCommand_TemplateCreationFailure_KeepsConfigAndRetryNeedsForce()
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-template-{Guid.NewGuid():N}");
        string home = Path.Combine(root, "home");
        string output = Path.Combine(root, "App");
        try
        {
            string package = TemplateFixtures.WriteInitProjectPackage(
                root, binding: $"{SentinelBindSymbolSource.Prefix}:value");
            await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));

            // A folder where the template writes a file makes creation fail after the preflight passed.
            SentinelBindSymbolSource source = new(() => Directory.CreateDirectory(Path.Combine(output, "App.txt")));
            ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
            component.InterfaceType.Returns(typeof(IBindSymbolSource));
            component.Instance.Returns(source);
            ITemplaterFactory factory = TemplateFixtures.CreateTemplaterFactory(home, [component]);
            FakeProjectStack selectedStack = new("python", [_python]);

            int exitCode = await RunInitAsync(
                output, selectedStack, language: "python", stack: "python", templaterFactory: factory);

            exitCode.Should().Be(1);
            source.CallCount.Should().BeGreaterThan(1, "creation fails only after the preflight passed");
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
            AssertStartOverReported(
                "ERROR: Couldn't create the python project from template "
                + $"'{TemplateFixtures.InitProjectTemplateIdentity}': ",
                output,
                force: false);

            // The same command stops at the kept config instead of adopting the partly created project.
            int callsBeforeRetry = source.CallCount;
            int firstRetryLine = _interaction.Lines.Count;
            int sameExitCode = await RunInitAsync(
                output, selectedStack, language: "python", stack: "python", templaterFactory: factory);

            sameExitCode.Should().Be(1);
            source.CallCount.Should().Be(callsBeforeRetry);
            AssertExistingProjectRefused(firstRetryLine);

            // The original command with --force added.
            int retryExitCode = await RunInitAsync(
                output, selectedStack, language: "python", stack: "python", force: true, templaterFactory: factory);

            retryExitCode.Should().Be(0, _interaction.AllOutput);
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net10.0");
            AssertConfigJsonHasShape(output, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_ConfigCannotBeSaved_CreatesNoProjectFilesAndRetrySucceeds(bool useTemplate)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-config-{Guid.NewGuid():N}");
        string project = Path.Combine(root, "App");
        string blocker = Path.Combine(project, ".func");
        try
        {
            ITemplaterFactory? factory = await CreateInitTemplaterFactoryAsync(root, useTemplate);
            Directory.CreateDirectory(project);
            File.WriteAllText(blocker, "user content");
            FakeProjectStack python = new("python", [_python]);
            RootCommand rootCommand = [CreateCommand([python], templaterFactory: factory)];

            int exitCode = await rootCommand
                .Parse(["init", "--output", project, "--stack", "python"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1, _interaction.AllOutput);
            Directory.GetFileSystemEntries(project).Should().Equal(blocker);
            File.ReadAllText(blocker).Should().Be("user content");
            AssertConfigSaveFailureReported(force: false);

            // Fixing the problem lets the same command succeed.
            File.Delete(blocker);
            int retryExitCode = await rootCommand
                .Parse(["init", "--output", project, "--stack", "python"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            retryExitCode.Should().Be(0, _interaction.AllOutput);
            File.Exists(Path.Combine(project, "App.txt")).Should().BeTrue();
            AssertConfigJsonHasShape(project, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_ConfigCannotBeSavedWithForce_SaysFolderWasCleared(bool useTemplate)
    {
        string root = Path.Combine(Path.GetTempPath(), $"func-init-config-{Guid.NewGuid():N}");
        string project = Path.Combine(root, "App");
        try
        {
            ITemplaterFactory? factory = await CreateInitTemplaterFactoryAsync(root, useTemplate);
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "keep.txt"), "old");
            IProjectStackConfiguration configuration = Substitute.For<IProjectStackConfiguration>();
            configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings());
            configuration
                .CreateAsync(
                    Arg.Any<DirectoryInfo>(),
                    Arg.Any<IProjectStack>(),
                    Arg.Any<LanguageDescriptor?>(),
                    Arg.Any<CancellationToken>())
                .Returns(
                    _ => Task.FromException(new ProjectStackConfigurationException(
                        "Could not create 'x': The disk is full.", new IOException("The disk is full."))),
                    _ => Task.CompletedTask);
            FakeProjectStack python = new("python", [_python]);
            RootCommand rootCommand =
                [CreateCommand([python], templaterFactory: factory, configuration: configuration)];

            int exitCode = await rootCommand
                .Parse(["init", "--output", project, "--stack", "python", "--force"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1, _interaction.AllOutput);
            Directory.GetFileSystemEntries(project).Should().BeEmpty();
            _interaction.Lines.Should().Contain(
                $"ERROR: Couldn't save '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}': The disk is full.");
            AssertConfigSaveFailureReported(force: true);

            int retryExitCode = await rootCommand
                .Parse(["init", "--output", project, "--stack", "python", "--force"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            retryExitCode.Should().Be(0, _interaction.AllOutput);
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("template", "unknown-stack")]
    [InlineData("template", "unsupported-language")]
    [InlineData("template", "missing-language")]
    [InlineData("adopt", "unknown-stack")]
    [InlineData("adopt", "unsupported-language")]
    [InlineData("adopt", "missing-language")]
    [InlineData("complete", "unknown-stack")]
    [InlineData("complete", "unsupported-language")]
    [InlineData("complete", "missing-language")]
    public async Task InitCommand_InvalidStackOrLanguage_FailsBeforeAnyRouteWrites(string route, string failure)
    {
        string root = Directory.CreateTempSubdirectory("func-init-").FullName;
        string home = Path.Combine(root, "home");
        string project = Path.Combine(root, "App");
        try
        {
            ITemplaterFactory? templaterFactory = null;
            switch (route)
            {
                case "template":
                    await TemplateFixtures.InstallAsync(
                        TemplateFixtures.WriteInitProjectPackage(root), Path.Combine(home, "templates"));
                    templaterFactory = TemplateFixtures.CreateTemplaterFactory(home);
                    break;
                case "adopt":
                    Directory.CreateDirectory(project);
                    File.WriteAllText(Path.Combine(project, "host.json"), "{}");
                    StubLocalSettingsRuntime("python");
                    break;
                case "complete":
                    Directory.CreateDirectory(Path.Combine(project, ".func"));
                    File.WriteAllText(
                        Path.Combine(project, ".func", "config.json"),
                        """{ "stack": { "runtime": "python" }, "profiles": { "keep": true } }""");
                    break;
            }

            Dictionary<string, byte[]> before = SnapshotTree(project);

            // Two languages, so a missing --language is refused non-interactively on every route.
            FakeProjectStack selectedStack = new("python", [_python, _typescript]);
            string? stack = failure == "unknown-stack" ? "nope" : "python";
            string? language = failure switch
            {
                "unsupported-language" => "java",
                "missing-language" => null,
                _ => "python",
            };

            int exitCode = await RunInitAsync(
                project, selectedStack, language, stack, templaterFactory: templaterFactory);

            exitCode.Should().Be(1);
            Directory.Exists(project).Should().Be(route is "adopt" or "complete");
            SnapshotTree(project).Should().BeEquivalentTo(before);
            _interaction.Lines.Should().NotContain(line => line.Contains("Project initialized for"));
            switch (failure)
            {
                case "unknown-stack":
                    _hintRenderer.Hints.Should().ContainSingle()
                        .Which.Kind.Should().Be(WorkloadHintKind.NoMatchingStack);
                    break;
                case "unsupported-language":
                    _interaction.AllOutput.Should().Contain("Language 'java' from --language is not supported");
                    break;
                default:
                    _interaction.AllOutput.Should().Contain("--language <python|typescript>");
                    break;
            }
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("template")]
    [InlineData("adopt")]
    [InlineData("complete")]
    public async Task InitCommand_EveryRoute_WritesConfigOnlyThroughProjectStackConfiguration(string route)
    {
        string root = Directory.CreateTempSubdirectory("func-init-").FullName;
        string home = Path.Combine(root, "home");
        string project = Path.Combine(root, "App");
        try
        {
            ITemplaterFactory? templaterFactory = null;
            ProjectStackSettings settings = new();
            switch (route)
            {
                case "template":
                    await TemplateFixtures.InstallAsync(
                        TemplateFixtures.WriteInitProjectPackage(root), Path.Combine(home, "templates"));
                    templaterFactory = TemplateFixtures.CreateTemplaterFactory(home);
                    break;
                case "adopt":
                    Directory.CreateDirectory(project);
                    File.WriteAllText(Path.Combine(project, "host.json"), "{}");
                    settings = new(WorkerRuntime: "python", IsAdoptable: true);
                    break;
                case "complete":
                    Directory.CreateDirectory(project);
                    settings = new(HasProjectConfig: true, StackIdentifier: "python");
                    break;
            }

            IProjectStackConfiguration configuration = Substitute.For<IProjectStackConfiguration>();
            configuration.Read(Arg.Any<DirectoryInfo>()).Returns(settings);
            FakeProjectStack selectedStack = new("python", [_python, _typescript]);
            RootCommand rootCommand =
                [CreateCommand([selectedStack], templaterFactory: templaterFactory, configuration: configuration)];

            int exitCode = await rootCommand
                .Parse(["init", "--output", project, "--stack", "python", "--language", "python"])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            int creates = route == "complete" ? 0 : 1;
            await configuration.Received(creates).CreateAsync(
                Arg.Is<DirectoryInfo>(directory => directory.FullName == Path.GetFullPath(project)),
                selectedStack,
                _python,
                Arg.Any<CancellationToken>());
            await configuration.Received(1 - creates).AddMissingLanguageAsync(
                Arg.Any<DirectoryInfo>(), selectedStack, _python, Arg.Any<CancellationToken>());
            Directory.Exists(Path.Combine(project, ".func")).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(root);
        }
    }

    [Theory]
    [InlineData("null", "must contain a JSON object")]
    [InlineData("{}", "does not identify an installed stack")]
    [InlineData("""{"stack":5}""", "The 'stack' property in .func/config.json must be an object.")]
    [InlineData("""{"stack":{"runtime":5}}""", "The 'stack.runtime' property in .func/config.json must be a string.")]
    [InlineData(
        """{"stack":{"runtime":"python","language":5}}""",
        "The 'stack.language' property in .func/config.json must be a string.")]
    public async Task InitCommand_MalformedProjectConfig_FailsBeforeWritingAndForceRecovers(
        string config, string expectedError)
    {
        string project = Directory.CreateTempSubdirectory("func-init-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(project, ".func"));
            File.WriteAllText(Path.Combine(project, ".func", "config.json"), config);
            Dictionary<string, byte[]> before = SnapshotTree(project);
            FakeProjectStack selectedStack = new("python");

            int exitCode = await RunInitAsync(project, selectedStack, language: null, stack: "python");

            exitCode.Should().Be(1);
            SnapshotTree(project).Should().BeEquivalentTo(before);
            _interaction.AllOutput.Should().Contain(expectedError);

            int forceExitCode = await RunInitAsync(project, selectedStack, language: null, stack: "python", force: true);

            forceExitCode.Should().Be(0, string.Join(Environment.NewLine, _interaction.Lines));
            AssertConfigJsonHasShape(project, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(project);
        }
    }

    private static Dictionary<string, byte[]> SnapshotTree(string path) =>
        Directory.Exists(path)
            ? Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories).ToDictionary(
                entry => Path.GetRelativePath(path, entry),
                entry => File.Exists(entry) ? File.ReadAllBytes(entry) : [])
            : [];

    [Fact]
    public async Task InitCommand_ScaffoldsCliConfigurationFile_OnSuccess()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");

        try
        {
            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "python");

            exitCode.Should().Be(0);

            string configPath = Path.Combine(newDir, ".func", "config.json");
            File.Exists(configPath).Should().BeTrue($"Expected .func/config.json at {configPath}.");

            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            JsonElement stack = doc.RootElement.GetProperty("stack");
            stack.GetProperty("runtime").GetString().Should().Be("python");
            stack.TryGetProperty("language", out _).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(newDir))
            {
                Directory.Delete(newDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InitCommand_PreviewChannelBundle_NoInstalledBundle_WarnsWithSearchHint()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");

        try
        {
            _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
                .Returns(new HostJsonBundleSection(BundleHelpers.PreviewBundleId, "[4.0.0, 5.0.0)"));

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "python");

            exitCode.Should().Be(0);
            _interaction.Lines.Should().Contain(line => line.Contains("func workload search bundles --prerelease", StringComparison.Ordinal));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_PreviewChannelBundle_InstalledBundle_DoesNotWarn()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");

        try
        {
            _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
                .Returns(new HostJsonBundleSection(BundleHelpers.PreviewBundleId, "[4.0.0, 5.0.0)"));
            _installedBundles.ListInstalledAsync(Arg.Any<CancellationToken>())
                .Returns(new InstalledBundleWorkload[] { new("4.11.0-preview.1", newDir) });

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "python");

            exitCode.Should().Be(0);
            _interaction.Lines.Should().NotContain(line => line.Contains("func workload search bundles --prerelease", StringComparison.Ordinal));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_StableChannelBundle_DoesNotWarn()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");

        try
        {
            _bundleReader.ReadAsync(Arg.Any<DirectoryInfo>(), Arg.Any<CancellationToken>())
                .Returns(new HostJsonBundleSection(BundleHelpers.StableBundleId, "[4.0.0, 5.0.0)"));

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "python");

            exitCode.Should().Be(0);
            _interaction.Lines.Should().NotContain(line => line.Contains("func workload search bundles --prerelease", StringComparison.Ordinal));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_DoesNotOverwriteExistingCliConfigurationFile()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(Path.Combine(newDir, ".func"));
            string configPath = Path.Combine(newDir, ".func", "config.json");
            const string existingContent = """{"stack":"node","language":"typescript"}""";
            File.WriteAllText(configPath, existingContent);

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "python");

            // Folder is already a Functions project (.func/config.json present);
            // command refuses without --force, selectedStack never runs.
            exitCode.Should().Be(1);
            File.ReadAllText(configPath).Should().Be(existingContent);
        }
        finally
        {
            if (Directory.Exists(newDir))
            {
                Directory.Delete(newDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InitCommand_OmitsLanguageWhenNotSpecified()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");

        try
        {
            var selectedStack = new FakeProjectStack("dotnet");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "dotnet");

            exitCode.Should().Be(0);

            string configPath = Path.Combine(newDir, ".func", "config.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            JsonElement stack = doc.RootElement.GetProperty("stack");
            stack.GetProperty("runtime").GetString().Should().Be("dotnet");
            stack.TryGetProperty("language", out _).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(newDir))
            {
                Directory.Delete(newDir, recursive: true);
            }
        }
    }

    private async Task<int> RunInitAsync(
        string path,
        IProjectStack selectedStack,
        string? language,
        string? stack = null,
        bool force = false,
        IReadOnlyList<string>? extraArgs = null,
        ITemplaterFactory? templaterFactory = null)
    {
        return await RunInitAsync(path, [selectedStack], language, stack, force, extraArgs, templaterFactory);
    }

    private async Task<int> RunInitAsync(
        string path,
        IReadOnlyList<IProjectStack> selectedStacks,
        string? language = null,
        string? stack = null,
        bool force = false,
        IReadOnlyList<string>? extraArgs = null,
        ITemplaterFactory? templaterFactory = null)
    {
        var cmd = CreateCommand(selectedStacks, templaterFactory: templaterFactory);
        var root = new RootCommand { cmd };
        var args = new List<string> { "init", "--output", path };
        if (stack is not null)
        {
            args.Add("--stack");
            args.Add(stack);
        }
        if (language is not null)
        {
            args.Add("--language");
            args.Add(language);
        }
        if (force)
        {
            args.Add("--force");
        }
        if (extraArgs is not null)
        {
            args.AddRange(extraArgs);
        }
        ParseResult result = root.Parse(args.ToArray());
        return await result.InvokeAsync();
    }

    [Fact]
    public async Task InitCommand_FreshStack_RejectsUnknownOptionBeforeCreatingDestination()
    {
        string path = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            FakeProjectStack python = new("python", [_python]);
            int exitCode = await RunInitAsync(
                path, python, language: "python", stack: "python", extraArgs: ["--does-not-exist"]);

            exitCode.Should().Be(1);
            _interaction.Lines.Should().Equal("ERROR: Unrecognized option '--does-not-exist'.");
            Directory.Exists(path).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(path);
        }
    }

    [Fact]
    public async Task InitCommand_NoWorkloadsInstalled_ExitsWithHint()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            int exitCode = await RunInitAsync(newDir, selectedStacks: []);

            exitCode.Should().Be(1);

            _hintRenderer.Hints.Should().ContainSingle().Which.Kind.Should().Be(WorkloadHintKind.NoWorkloadsInstalled);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_StackProvidedButNoMatch_ExitsWithHint()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "ruby");

            exitCode.Should().Be(1);

            WorkloadHint hint = _hintRenderer.Hints.Should().ContainSingle().Subject;
            hint.Kind.Should().Be(WorkloadHintKind.NoMatchingStack);
            hint.RequestedStack.Should().Be("ruby");
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_MultipleWorkloads_NoStack_NonInteractive_ExitsWithHint()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var python = new FakeProjectStack("python");
            var node = new FakeProjectStack("node");
            int exitCode = await RunInitAsync(newDir, [python, node]);

            exitCode.Should().Be(1);

            _hintRenderer.Hints.Should().ContainSingle().Which.Kind.Should().Be(WorkloadHintKind.AmbiguousStackChoice);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_ExplicitHostRuntime_IsNotAStackSelector()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var dotnet = new FakeProjectStack("dotnet", workerRuntime: "dotnet-isolated");
            int exitCode = await RunInitAsync(newDir, dotnet, language: null, stack: "dotnet-isolated");

            exitCode.Should().Be(1);
            _hintRenderer.Hints.Should().ContainSingle().Which.Kind.Should().Be(WorkloadHintKind.NoMatchingStack);
            Directory.Exists(newDir).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_SingleWorkload_NoStack_AutoSelectsAndRuns()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null);

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);

            WorkloadHint hint = _hintRenderer.Hints.Should().ContainSingle().Subject;
            hint.Kind.Should().Be(WorkloadHintKind.AutoSelectedSoleWorkload);
            hint.RequestedStack.Should().Be("python");
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_StackProvided_WritesConfigAndInvokesStack()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "python");

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);

            // No hint rendered when --stack matched directly.
            _hintRenderer.Hints.Should().BeEmpty();
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_AdoptsExistingProject_WhenOnlyHostJsonPresent()
    {
        // host.json without .func/config.json means a pre-v5 project. `func init`
        // should adopt it: write .func/config.json, preserve host.json and any
        // user source, and skip scaffolding.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            string hostPath = Path.Combine(newDir, "host.json");
            const string existingContent = "{\"version\":\"2.0\",\"customMarker\":true}";
            File.WriteAllText(hostPath, existingContent);
            string userFile = Path.Combine(newDir, "MyFunction.cs");
            File.WriteAllText(userFile, "// user code");

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "python");

            exitCode.Should().Be(0);
            // Scaffolding is skipped: existing files survive untouched and the
            // selectedStack is not invoked.
            File.ReadAllText(hostPath).Should().Be(existingContent);
            File.Exists(userFile).Should().BeTrue();
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_RefusesEarly_WhenFullyInitialized()
    {
        // A directory that already has .func/config.json (a v5 project) is
        // refused without --force: no overwrite, no scaffolding, exit 1.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(newDir, ".func"));
            File.WriteAllText(Path.Combine(newDir, ".func", "config.json"), "{}");

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "python");

            exitCode.Should().Be(1);
            File.ReadAllText(Path.Combine(newDir, ".func", "config.json")).Should().Be("{}");
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_OverwritesExistingProject_WhenForceIsSet()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            string hostPath = Path.Combine(newDir, "host.json");
            File.WriteAllText(hostPath, "{\"version\":\"2.0\",\"customMarker\":true}");

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "python", force: true);

            exitCode.Should().Be(0);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitCommand_Force_ClearsDirectoryButPreservesDotGit(bool gitIsFile)
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            // Pre-existing junk from a prior stack.
            File.WriteAllText(Path.Combine(newDir, "package.json"), "{}");
            File.WriteAllText(Path.Combine(newDir, "requirements.txt"), "azure-functions");
            Directory.CreateDirectory(Path.Combine(newDir, "node_modules"));
            File.WriteAllText(Path.Combine(newDir, "node_modules", "marker"), "x");

            string gitEntry = Path.Combine(newDir, ".git");
            string gitContentPath = gitIsFile ? gitEntry : Path.Combine(gitEntry, "HEAD");
            string gitContent = gitIsFile ? "gitdir: ../repo/.git/worktrees/app" : "ref: refs/heads/main";
            if (!gitIsFile)
            {
                Directory.CreateDirectory(gitEntry);
            }

            File.WriteAllText(gitContentPath, gitContent);
            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "python", force: true);

            exitCode.Should().Be(0);
            File.Exists(Path.Combine(newDir, "package.json")).Should().BeFalse();
            File.Exists(Path.Combine(newDir, "requirements.txt")).Should().BeFalse();
            Directory.Exists(Path.Combine(newDir, "node_modules")).Should().BeFalse();
            File.ReadAllText(gitContentPath).Should().Be(gitContent);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Force_WritesWarningBeforeClearing()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "leftover.txt"), "x");

            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "python", force: true);

            exitCode.Should().Be(0);
            _interaction.Lines.Should().Contain(l => l.StartsWith("WARNING:") && l.Contains("--force will delete"));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_ConvertsHostRuntimeToCliId()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("dotnet-isolated");

            var dotnet = new FakeProjectStack("dotnet", workerRuntime: "dotnet-isolated");
            int exitCode = await RunInitAsync(newDir, [dotnet], language: null, stack: null);

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "dotnet", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_ExplicitStackAgreesWithHostRuntime()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("dotnet-isolated");

            var dotnet = new FakeProjectStack("dotnet", workerRuntime: "dotnet-isolated");
            int exitCode = await RunInitAsync(newDir, dotnet, language: null, stack: "dotnet");

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "dotnet", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_ExplicitRuntimeRejectedEvenWithMatchingLocalSignal()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");

            StubLocalSettingsRuntime("dotnet-isolated");
            var dotnet = new FakeProjectStack("dotnet", workerRuntime: "dotnet-isolated");
            var command = CreateCommand([dotnet], new InteractiveTestInteractionService());
            var root = new RootCommand { command };

            int exitCode = await root.Parse(["init", "--output", newDir, "--stack", "dotnet-isolated"]).InvokeAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            Directory.Exists(Path.Combine(newDir, ".func")).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_SnapsStackFromLocalSettings()
    {
        // host.json + local.settings.json FUNCTIONS_WORKER_RUNTIME=python → snap
        // to python, selectedStack is not invoked (existing project), config
        // records python.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("python");

            var python = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, [python], language: null, stack: null);

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_UnknownHostRuntime_ReportsSourceAndDoesNotWrite()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("ruby");

            var python = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, [python], language: null, stack: null);

            exitCode.Should().Be(1);
            File.Exists(Path.Combine(newDir, ".func", "config.json")).Should().BeFalse();
            _interaction.Lines.Should().Contain(l =>
                l.StartsWith("ERROR:")
                && l.Contains("'ruby'")
                && l.Contains("FUNCTIONS_WORKER_RUNTIME in local.settings.json"));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_RefusesWhenStackOptionConflictsWithProjectRuntime()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("python");

            var python = new FakeProjectStack("python");
            var node = new FakeProjectStack("node");
            int exitCode = await RunInitAsync(newDir, [python, node], language: null, stack: "node");

            exitCode.Should().Be(1);
            File.Exists(Path.Combine(newDir, ".func", "config.json")).Should().BeFalse();
            _interaction.Lines.Should().Contain(l => l.Contains("conflicts") && l.Contains("python") && l.Contains("node"));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_AllowsStackOptionWhenItMatchesProjectRuntime()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("python");

            var python = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, python, language: null, stack: "python");

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_NoProjectSignal_NonInteractive_Refuses()
    {
        // In adopt mode with no --stack and no FUNCTIONS_WORKER_RUNTIME, we
        // don't auto-select even when only one selectedStack is installed:
        // writing the wrong stack into an existing project's config is worse
        // than failing fast. Non-interactive callers (CI, piped) get an
        // actionable error.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");

            var python = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, python, language: null);

            exitCode.Should().Be(1);
            File.Exists(Path.Combine(newDir, ".func", "config.json")).Should().BeFalse();
            _interaction.Lines.Should().Contain(l =>
                l.StartsWith("ERROR:") && l.Contains("Couldn't detect the project's stack"));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Theory]
    [InlineData(new[] { "--does-not-exist" },
        "ERROR: Option '--does-not-exist' is not supported for an existing project because no project template was selected. Remove it, or pass --force to re-initialize.")]
    [InlineData(
        new[] { "-tfm", "net11.0" },
        "ERROR: Option '-tfm' is not supported for an existing project "
            + "because no project template was selected. Remove it, or pass --force to re-initialize.")]
    [InlineData(
        new[] { "--target-framework=net11.0" },
        "ERROR: Option '--target-framework' is not supported for an existing project "
            + "because no project template was selected. Remove it, or pass --force to re-initialize.")]
    [InlineData(
        new[] { "--no-bundles" },
        "ERROR: Option '--no-bundles' is not supported for an existing project "
            + "because no project template was selected. Remove it, or pass --force to re-initialize.")]
    public async Task InitCommand_Adopt_RejectsUnusedOptionAfterStackSelection(string[] extraArgs,
        string expectedError)
    {
        string path = Directory.CreateTempSubdirectory("func-init-").FullName;
        try
        {
            string host = Path.Combine(path, "host.json");
            File.WriteAllText(host, """{ "version": "2.0" }""");
            byte[] original = File.ReadAllBytes(host);
            InteractiveTestInteractionService interactive = new();
            FakeProjectStack python = new("python", [_python]);
            RootCommand root = [CreateCommand([python], interaction: interactive)];

            int exitCode = await root.Parse(["init", "--output", path, .. extraArgs]).InvokeAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            interactive.Lines.Should().Contain(expectedError);
            Directory.GetFileSystemEntries(path).Should().Equal(host);
            File.ReadAllBytes(host).Should().Equal(original);
        }
        finally
        {
            CleanupDirectory(path);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_NoProjectSignal_Interactive_PromptsForStack()
    {
        // Interactive callers get a prompt that names adoption explicitly so
        // they know what they're answering for. The prompt's first choice is
        // selected by the test interaction service.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");

            var interactive = new InteractiveTestInteractionService();
            var python = new FakeProjectStack("python");
            var command = CreateCommand([python], interactive);
            var root = new RootCommand { command };

            int exitCode = await root.Parse(["init", "--output", newDir]).InvokeAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);
            interactive.Lines.Should().Contain(l =>
                l.StartsWith("SELECT:") && l.Contains("Adopting an existing project"));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_StackOption_UninstalledStack_Refuses()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");

            var python = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, [python], language: null, stack: "ruby");

            exitCode.Should().Be(1);
            File.Exists(Path.Combine(newDir, ".func", "config.json")).Should().BeFalse();
            WorkloadHint hint = _hintRenderer.Hints.Should().ContainSingle().Subject;
            hint.Kind.Should().Be(WorkloadHintKind.NoMatchingStack);
            hint.RequestedStack.Should().Be("ruby");
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_ForceOverridesConflict()
    {
        // --force is the documented escape hatch: it wipes the directory and
        // re-scaffolds with the requested stack, regardless of project signal.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");
            StubLocalSettingsRuntime("python");

            var node = new FakeProjectStack("node");
            int exitCode = await RunInitAsync(newDir, node, language: null, stack: "node", force: true);

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "node", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    private void StubLocalSettingsRuntime(string runtime)
    {
        var snapshot = new LocalSettingsSnapshot
        {
            Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["FUNCTIONS_WORKER_RUNTIME"] = runtime,
            },
        };
        _localSettings.Get(Arg.Any<DirectoryInfo>()).Returns(snapshot);
    }

    private static void AssertConfigJsonHasShape(string directory, string? expectedStack, string? expectedLanguage)
    {
        string configPath = Path.Combine(directory, ".func", "config.json");
        File.Exists(configPath).Should().BeTrue($"Expected .func/config.json at {configPath}.");

        using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
        if (expectedStack is null)
        {
            doc.RootElement.TryGetProperty("stack", out _).Should().BeFalse();
        }
        else
        {
            doc.RootElement.GetProperty("stack").GetProperty("runtime").GetString().Should().Be(expectedStack);
        }
        if (expectedLanguage is null)
        {
            if (doc.RootElement.TryGetProperty("stack", out JsonElement stack))
            {
                stack.TryGetProperty("language", out _).Should().BeFalse();
            }
        }
        else
        {
            doc.RootElement.GetProperty("stack").GetProperty("language").GetString().Should().Be(expectedLanguage);
        }
    }

    private string AssertStartOverReported(string errorPrefix, string projectFolder, bool force)
    {
        List<string> lines = [.. _interaction.Lines];
        int index = lines.FindIndex(line => line.StartsWith(errorPrefix, StringComparison.Ordinal));
        index.Should().BeGreaterThanOrEqualTo(0, _interaction.AllOutput);
        lines.Should().HaveCountGreaterThan(index + 2);
        string rerun = force
            ? "run your original func init command again"
            : "run your original func init command again with --force added";
        lines[index + 1].Should().Be(
            $"The project folder may now hold a partly created project: {Path.GetFullPath(projectFolder)}");
        lines[index + 2].Should().Be(
            $"HINT: To start over, {rerun}. --force deletes everything in the folder except .git.");
        lines.Should().NotContain(line => line.Contains("unexpected error", StringComparison.OrdinalIgnoreCase));
        lines.Should().NotContain(line => line.TrimStart().StartsWith("func init", StringComparison.Ordinal));
        return lines[index];
    }

    private void AssertFolderFailureReported(string errorPrefix, string hint)
    {
        List<string> lines = [.. _interaction.Lines];
        int index = lines.FindIndex(line => line.StartsWith(errorPrefix, StringComparison.Ordinal));
        index.Should().BeGreaterThanOrEqualTo(0, _interaction.AllOutput);
        lines.Should().HaveCountGreaterThan(index + 1);
        lines[index + 1].Should().Be(hint);
        lines.Should().NotContain(line => line.Contains("unexpected error", StringComparison.OrdinalIgnoreCase));
        lines.Should().NotContain(line => line.Contains("partly created"));
        lines.Should().NotContain(line => line.Contains("Project initialized for"));
    }

    // Both cases now use templates; the false case exercises the shared test package.
    private static async Task<ITemplaterFactory?> CreateInitTemplaterFactoryAsync(string root, bool useTemplate)
    {
        if (!useTemplate)
        {
            return null;
        }

        string home = Path.Combine(root, "home");
        string package = TemplateFixtures.WriteInitProjectPackage(root);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        return TemplateFixtures.CreateTemplaterFactory(home);
    }

    // Asserts that the run whose output starts at firstLine stopped at an existing .func/config.json.
    private void AssertExistingProjectRefused(int firstLine)
    {
        List<string> lines = [.. _interaction.Lines.Skip(firstLine)];
        lines.Should().Contain(
            "ERROR: This directory already contains a Functions project " +
            $"('{CliConfigurationPathsOptions.ProjectConfigDisplayPath}' is present). " +
            "Pass --force to re-initialize.",
            _interaction.AllOutput);
        lines.Should().NotContain(line => line.Contains("adopted", StringComparison.OrdinalIgnoreCase));
        lines.Should().NotContain(line => line.Contains("Project initialized for"));
    }

    private void AssertConfigSaveFailureReported(bool force)
    {
        string prefix = $"ERROR: Couldn't save '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}': ";
        List<string> lines = [.. _interaction.Lines];
        int index = lines.FindIndex(line => line.StartsWith(prefix, StringComparison.Ordinal));
        index.Should().BeGreaterThanOrEqualTo(0, _interaction.AllOutput);
        lines[index].Should().EndWith(".").And.NotEndWith("..").And.NotContain("Could not create");
        lines[index].Length.Should().BeGreaterThan(prefix.Length + 1);
        lines.Should().HaveCountGreaterThan(index + 1);
        lines[index + 1].Should().Be(force
            ? "HINT: The folder was cleared, but no project files were created. Fix the problem, then run the same " +
                "command again."
            : "HINT: No project files were created. Fix the problem, then run the same command again.");
        lines.Should().NotContain(line => line.Contains("unexpected error", StringComparison.OrdinalIgnoreCase));
        lines.Should().NotContain(line => line.Contains("partly created"));
        lines.Should().NotContain(line => line.Contains("Wrote"));
        lines.Should().NotContain(line => line.Contains("Project initialized for"));
    }

    private static void CleanupDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Fact]
    public async Task InitCommand_RejectsLanguageNotInSupportedList()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var selectedStack = new FakeProjectStack("node", [_javascript, _typescript]);
            int exitCode = await RunInitAsync(newDir, selectedStack, language: "python", stack: "node");

            exitCode.Should().Be(1);
            _interaction.Lines.Should().Contain(l => l.Contains("not supported", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_OmitsLanguageWhenStackHasOnlySupportedLanguage()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var selectedStack = new FakeProjectStack("python");
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "python");

            exitCode.Should().Be(0);

            // With a single supported language, the stack runtime implies the
            // language; the config skips the redundant 'language' field.
            AssertConfigJsonHasShape(newDir, expectedStack: "python", expectedLanguage: null);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_ErrorsWhenMultipleLanguagesAndNonInteractive()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            var selectedStack = new FakeProjectStack("node", [_javascript, _typescript]);
            int exitCode = await RunInitAsync(newDir, selectedStack, language: null, stack: "node");

            exitCode.Should().Be(1);
            _interaction.Lines.Should().Contain(l => l.Contains("--language", StringComparison.Ordinal));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_DetectsLanguageViaResolver_PersistsToConfig()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");

            _projectResolver
                .ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
                .Returns(ProjectResolutionResults.Resolved(new StubFunctionsProject("dotnet", _csharp), "stub"));

            var dotnet = new FakeProjectStack("dotnet", [_csharp, _fsharp]);

            int exitCode = await RunInitAsync(newDir, dotnet, language: null, stack: "dotnet");

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "dotnet", expectedLanguage: "csharp");
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Adopt_NoLanguageNonInteractive_RequiresLanguageBeforeWriting()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        StubLocalSettingsRuntime("node");
        var node = new FakeProjectStack("node", [_javascript, _typescript]);

        int exitCode = await RunInitAsync(directory.Path, node, language: null);

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("--language <javascript|typescript>");
        Directory.Exists(Path.Combine(directory.Path, ".func")).Should().BeFalse();
    }

    [Fact]
    public async Task InitCommand_Adopt_CancelLanguagePicker_DoesNotWriteOrScaffold()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var node = new FakeProjectStack("node", [_javascript, _typescript]);
        var interaction = Substitute.For<IInteractionService>();
        interaction.IsInteractive.Returns(true);
        interaction.PromptForSelectionAsync(Arg.Any<string>(), Arg.Any<IEnumerable<LanguageDescriptor>>(), Arg.Any<Func<LanguageDescriptor, string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<LanguageDescriptor>(call.Arg<CancellationToken>());
            });
        var root = new RootCommand { CreateCommand([node], interaction) };
        var result = root.Parse(["init", "--output", directory.Path, "--stack", "node"]);

        await FluentActions.Awaiting(() => result.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(Path.Combine(directory.Path, ".func")).Should().BeFalse();
    }

    [Fact]
    public async Task InitCommand_Adopt_ExplicitLanguageConflictsWithResolvedProject_DoesNotWrite()
    {
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(newDir);
            File.WriteAllText(Path.Combine(newDir, "host.json"), "{}");

            _projectResolver
                .ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
                .Returns(ProjectResolutionResults.Resolved(new StubFunctionsProject("dotnet", _csharp), "stub"));

            var dotnet = new FakeProjectStack("dotnet", [_csharp, _fsharp]);

            int exitCode = await RunInitAsync(newDir, dotnet, language: "F#", stack: "dotnet");

            exitCode.Should().Be(1);
            _interaction.AllOutput.Should().Contain("--language 'F#'").And.Contain("detected project language 'csharp'");
            Directory.Exists(Path.Combine(newDir, ".func")).Should().BeFalse();
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Theory]
    [InlineData(new[] { "--does-not-exist" },
        "ERROR: Option '--does-not-exist' is not supported for an existing project because no project template was selected. Remove it, or pass --force to re-initialize.")]
    [InlineData(
        new[] { "--target-framework", "net11.0" },
        "ERROR: Option '--target-framework' is not supported for an existing project "
            + "because no project template was selected. Remove it, or pass --force to re-initialize.")]
    [InlineData(
        new[] { "-tfm=net11.0" },
        "ERROR: Option '-tfm' is not supported for an existing project "
            + "because no project template was selected. Remove it, or pass --force to re-initialize.")]
    [InlineData(
        new[] { "--no-bundles" },
        "ERROR: Option '--no-bundles' is not supported for an existing project "
            + "because no project template was selected. Remove it, or pass --force to re-initialize.")]
    public async Task InitCommand_Heal_RejectsUnusedOptionBeforeUpdatingConfig(string[] extraArgs, string expectedError)
    {
        string path = Directory.CreateTempSubdirectory("func-init-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(path, ".func"));
            string config = Path.Combine(path, ".func", "config.json");
            File.WriteAllText(config, """{ "stack": { "runtime": "dotnet" }, "profiles": { "keep": true } }""");
            byte[] original = File.ReadAllBytes(config);
            InteractiveTestInteractionService interactive = new();
            FakeProjectStack dotnet = new("dotnet", [_csharp, _fsharp]);
            RootCommand root = [CreateCommand([dotnet], interaction: interactive)];

            int exitCode = await root.Parse(["init", "--output", path, .. extraArgs]).InvokeAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            exitCode.Should().Be(1);
            interactive.Lines.Should().Contain(expectedError);
            File.ReadAllBytes(config).Should().Equal(original);
        }
        finally
        {
            CleanupDirectory(path);
        }
    }

    [Fact]
    public async Task InitCommand_Heal_FillsMissingLanguageWithoutForce()
    {
        // Config with runtime but no language on a multi-language stack heals
        // in place: detector fills language, all other keys are preserved.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(newDir, ".func"));
            File.WriteAllText(
                Path.Combine(newDir, ".func", "config.json"),
                "{\"stack\":{\"runtime\":\"dotnet\"},\"profiles\":{\"keep\":true}}");

            _projectResolver
                .ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
                .Returns(ProjectResolutionResults.Resolved(new StubFunctionsProject("dotnet", _csharp), "stub"));

            var dotnet = new FakeProjectStack("dotnet", [_csharp, _fsharp]);

            int exitCode = await RunInitAsync(newDir, dotnet, language: null, stack: null);

            exitCode.Should().Be(0);
            AssertConfigJsonHasShape(newDir, expectedStack: "dotnet", expectedLanguage: "csharp");

            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(newDir, ".func", "config.json")));
            doc.RootElement.TryGetProperty("profiles", out JsonElement profiles).Should().BeTrue();
            profiles.GetProperty("keep").GetBoolean().Should().BeTrue();
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Heal_SingleLanguageStack_StillRefuses()
    {
        // Single-language stacks (e.g. python) don't persist 'language' even on
        // a fresh init, so a config with only 'runtime' is the correct shape.
        // Heal must not trigger; behaviour falls back to the existing refuse.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(newDir, ".func"));
            File.WriteAllText(
                Path.Combine(newDir, ".func", "config.json"),
                "{\"stack\":{\"runtime\":\"python\"}}");

            var python = new FakeProjectStack("python");

            int exitCode = await RunInitAsync(newDir, python, language: null, stack: null);

            exitCode.Should().Be(1);
            _interaction.Lines.Should().Contain(l => l.Contains("already contains a Functions project", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task InitCommand_Heal_ConfigAlreadyHasLanguage_StillRefuses()
    {
        // Nothing to heal: config already has both keys. The refuse path runs.
        var newDir = Path.Combine(Path.GetTempPath(), $"func-init-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(newDir, ".func"));
            File.WriteAllText(
                Path.Combine(newDir, ".func", "config.json"),
                "{\"stack\":{\"runtime\":\"dotnet\",\"language\":\"C#\"}}");

            var dotnet = new FakeProjectStack("dotnet", [_csharp, _fsharp]);

            int exitCode = await RunInitAsync(newDir, dotnet, language: null, stack: null);

            exitCode.Should().Be(1);
        }
        finally
        {
            CleanupDirectory(newDir);
        }
    }

    [Fact]
    public async Task Adopt_NativeFromDisk_PersistsGoAndLaterLocalChangesDoNotReadopt()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        string settings = Path.Combine(directory.Path, "local.settings.json");
        File.WriteAllText(settings, """{"Values":{"FUNCTIONS_WORKER_RUNTIME":"native"}}""");
        var go = new FakeProjectStack("go", workerRuntime: "native");
        var other = new FakeProjectStack("native", workerRuntime: "other-host");
        var factory = Substitute.For<IFunctionsProjectFactory>();
        var project = Substitute.For<FunctionsProject>();
        project.Stack.Returns(go);
        factory.TryCreateProjectAsync(Arg.Any<ProjectCreationContext>(), Arg.Any<CancellationToken>()).Returns(ProjectCreationResults.Created(project, "Go project"));
        var owner = TestWorkloads.CreateInfo("Contoso.DevKit") with { Stack = go.Descriptor };
        var catalog = new InstalledProjectStackCatalog([other, go], [owner]);
        var local = new LocalSettingsProvider();
        var resolver = new FunctionsProjectResolver([new(owner, factory)], catalog, new ProjectStackConfiguration(new PhysicalFileSystem(), local));
        var root = new RootCommand { CreateCommand([other, go], localSettings: local, projectResolver: resolver) };

        int adopted = await root.Parse(["init", "--output", directory.Path]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        adopted.Should().Be(0);
        AssertConfigJsonHasShape(directory.Path, "go", null);
        string configPath = Path.Combine(directory.Path, ".func", "config.json");
        byte[] original = File.ReadAllBytes(configPath);
        File.WriteAllText(settings, """{"Values":{"FUNCTIONS_WORKER_RUNTIME":"other-host"}}""");
        ProjectResolutionResult subsequentResolution = await resolver.ResolveProjectAsync(new(WorkingDirectory.FromExplicit(directory.Path)), TestContext.Current.CancellationToken);
        var subsequent = new RootCommand { CreateCommand([other, go], localSettings: new LocalSettingsProvider()) };
        int conflict = await subsequent.Parse(["init", "--output", directory.Path, "--stack", "native"]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        subsequentResolution.Should().BeOfType<ProjectResolutionResult.Resolved>().Which.Project.Should().BeSameAs(project);
        conflict.Should().Be(1);
        _interaction.AllOutput.Should().Contain("--stack 'native'").And.Contain("stack.runtime in .func/config.json 'go'");
        File.ReadAllBytes(configPath).Should().Equal(original);
    }

    [Theory]
    [InlineData("unknown", "go", "FUNCTIONS_WORKER_RUNTIME")]
    [InlineData("go", "go", "FUNCTIONS_WORKER_RUNTIME")]
    [InlineData("native", "typo", "--stack")]
    [InlineData("native", "native", "--stack")]
    [InlineData("native", null, "multiple stacks")]
    [InlineData(" ", "go", "FUNCTIONS_WORKER_RUNTIME")]
    public async Task Adopt_InvalidOrAmbiguousSignals_DoNotCreateConfig(string runtime, string? requested, string expectedMessage)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        StubLocalSettingsRuntime(runtime);
        var go = new FakeProjectStack("go", workerRuntime: "native");
        var comet = new FakeProjectStack("comet", workerRuntime: "native");

        int exitCode = await RunInitAsync(directory.Path, [go, comet], stack: requested);

        exitCode.Should().Be(1);
        if (expectedMessage == "--stack")
        {
            WorkloadHint hint = _hintRenderer.Hints.Should().ContainSingle().Subject;
            hint.Kind.Should().Be(WorkloadHintKind.NoMatchingStack);
            hint.RequestedStack.Should().Be(requested);
        }
        else
        {
            _interaction.AllOutput.Should().Contain(expectedMessage);
        }
        Directory.Exists(Path.Combine(directory.Path, ".func")).Should().BeFalse();
    }

    [Fact]
    public async Task Adopt_ExplicitIdDisambiguatesSharedRuntime_PersistsCanonicalLanguage()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        StubLocalSettingsRuntime("native");
        var go = new FakeProjectStack("go", workerRuntime: "native");
        var comet = new FakeProjectStack("comet", [_javascript, _typescript], workerRuntime: "native");

        int exitCode = await RunInitAsync(directory.Path, [go, comet], language: " TS ", stack: "COMET");

        exitCode.Should().Be(0);
        AssertConfigJsonHasShape(directory.Path, "comet", "typescript");
    }

    [Theory]
    [InlineData("Fresh")]
    [InlineData("Adopt")]
    public async Task Picker_IdenticalLabels_ReturnsTheStackAndLanguageIdEvenIfLabelsAreNotAliases(string mode)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        if (mode == "Adopt")
        {
            File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        }

        var left = new FakeProjectStack("left", displayName: "Comet");
        var right = new FakeProjectStack("right", [new("type-a", "Script"), new("type-b", "Script")], displayName: "Comet");
        var interaction = Substitute.For<IInteractionService>();
        interaction.IsInteractive.Returns(true);
        string[] stackLabels = [];
        string[] languageLabels = [];
        interaction.PromptForSelectionAsync(Arg.Any<string>(), Arg.Any<IEnumerable<StackDescriptor>>(), Arg.Any<Func<StackDescriptor, string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var choices = call.Arg<IEnumerable<StackDescriptor>>().ToList();
                stackLabels = [.. choices.Select(call.Arg<Func<StackDescriptor, string>>())];
                return choices[1];
            });
        interaction.PromptForSelectionAsync(Arg.Any<string>(), Arg.Any<IEnumerable<LanguageDescriptor>>(), Arg.Any<Func<LanguageDescriptor, string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var choices = call.Arg<IEnumerable<LanguageDescriptor>>().ToList();
                languageLabels = [.. choices.Select(call.Arg<Func<LanguageDescriptor, string>>())];
                return choices[1];
            });
        var root = new RootCommand { CreateCommand([left, right], interaction) };

        int result = await root.Parse(["init", "--output", directory.Path]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.Should().Be(0);
        stackLabels.Should().Equal("Comet (left)", "Comet (right)");
        languageLabels.Should().Equal("Script (type-a)", "Script (type-b)");
        AssertConfigJsonHasShape(directory.Path, "right", "type-b");
        right.Selections.Should().ContainSingle().Which.Language.Should().BeSameAs(right.SupportedLanguages[1]);
    }

    [Fact]
    public async Task Init_DuplicateStackRegistration_RefusesBeforeWriting()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        var go = new FakeProjectStack("go", workerRuntime: "native");
        var other = new TestProjectStack("GO", "Renamed", "native", new LanguageDescriptor("go", "Go"));
        var root = new RootCommand { CreateCommand([go], stacks: [go, other]) };

        int result = await root.Parse(["init", "--output", directory.Path, "--stack", "go"]).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Multiple installed workloads");
        Directory.GetFileSystemEntries(directory.Path).Should().BeEmpty();
    }

    [Theory]
    [InlineData("script")]
    [InlineData("Display Only")]
    [InlineData(" ")]
    public async Task Init_ConflictingAliasesOrUnmatchedLanguage_ForceDoesNotModifyExistingConfig(string token)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string path = Path.Combine(directory.Path, ".func", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string original = """{"stack":{"runtime":"go"},"keep":true}""";
        File.WriteAllText(path, original);
        var comet = new FakeProjectStack("comet", [new("left", "Display Only", "script"), new("right", "Right", "SCRIPT")]);

        int result = await RunInitAsync(directory.Path, comet, language: token, stack: "comet", force: true);

        result.Should().Be(1);
        File.ReadAllText(path).Should().Be(original);
    }

    [Theory]
    [InlineData("create", false)]
    [InlineData("create", true)]
    [InlineData("adopt", false)]
    [InlineData("complete", false)]
    public async Task Init_SelectsOnceWithResolvedContextBeforeWrites(string mode, bool force)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        if (mode == "adopt")
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "host.json"), "{}");
        }
        else if (mode == "complete")
        {
            Directory.CreateDirectory(Path.Combine(output, ".func"));
            File.WriteAllText(Path.Combine(output, ".func", "config.json"),
                """{"stack":{"runtime":"python"},"keep":true}""");
        }

        Dictionary<string, byte[]> before = SnapshotTree(output);
        using CancellationTokenSource cancellation = new();
        FakeProjectStack stack = new("python", [_python, _typescript]);
        stack.Selector = (context, token) =>
        {
            token.CanBeCanceled.Should().BeTrue();
            SnapshotTree(output).Should().BeEquivalentTo(before);
            context.Operation.Should().Be(mode == "create" ? ProjectInitOperation.Create : ProjectInitOperation.Adopt);
            context.Language.Should().BeSameAs(_python);
            context.WorkingDirectory.Info.FullName.Should().Be(output);
            context.ProjectName.Should().Be("NamedApp");
            return new(mode == "create" ? $"{TemplateFixtures.InitProjectTemplateIdentity}.python" : null);
        };
        RootCommand root = [CreateCommand([stack])];

        int exitCode = await root.Parse(
                ["init", "--output", output, "--stack", "python", "--language", "py", "--name", "NamedApp", .. force ? new[] { "--force" } : []])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        exitCode.Should().Be(0, _interaction.AllOutput);
        stack.Selections.Should().ContainSingle();
        AssertConfigJsonHasShape(output, "python", "python");
        if (mode == "complete")
        {
            JsonNode.Parse(File.ReadAllText(Path.Combine(output, ".func", "config.json")))!["keep"]!.GetValue<bool>()
                .Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Init_CreateWithoutValidIdentityPreservesForcedDestination(string? identity)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(directory.Path);
        FakeProjectStack stack = new("python", [_python]) { Selector = (_, _) => new(identity) };

        int exitCode = await RunInitAsync(directory.Path, stack, "python", "python", force: true);

        exitCode.Should().Be(1);
        SnapshotTree(directory.Path).Should().BeEquivalentTo(before);
        stack.Selections.Should().ContainSingle();
        _interaction.AllOutput.Should().Contain("did not select a valid template identity");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_SelectorCancellationPropagatesBeforeAnyWrites(bool throwOnCancellation)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(directory.Path);
        using CancellationTokenSource cancellation = new();
        FakeProjectStack stack = new("python", [_python])
        {
            Selector = (_, token) =>
            {
                cancellation.Cancel();
                if (throwOnCancellation)
                {
                    token.ThrowIfCancellationRequested();
                }

                return new(TemplateFixtures.InitProjectTemplateIdentity);
            },
        };
        RootCommand root = [CreateCommand([stack])];

        await FluentActions.Awaiting(() => root.Parse(["init", "--output", directory.Path, "--stack", "python", "--force"])
                .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        SnapshotTree(directory.Path).Should().BeEquivalentTo(before);
        _interaction.AllOutput.Should().NotContain("Project initialized for");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_AdoptionWithoutTemplateDoesNotCreateEngine(bool complete)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        if (complete)
        {
            Directory.CreateDirectory(Path.Combine(directory.Path, ".func"));
            File.WriteAllText(Path.Combine(directory.Path, ".func", "config.json"),
                """{"stack":{"runtime":"python"},"keep":true}""");
        }

        FakeProjectStack stack = new("python", [_python, _typescript]);
        var factory = Substitute.For<ITemplaterFactory>();

        int exitCode = await RunInitAsync(directory.Path, stack, "python", "python", templaterFactory: factory);

        exitCode.Should().Be(0, _interaction.AllOutput);
        stack.Selections.Should().ContainSingle().Which.Operation.Should().Be(ProjectInitOperation.Adopt);
        stack.AttributeRequests.Should().BeEmpty();
        factory.DidNotReceiveWithAnyArgs().Create(default!);
        File.ReadAllText(Path.Combine(directory.Path, "host.json")).Should().Be("{}");
        AssertConfigJsonHasShape(directory.Path, "python", "python");
    }

    [Theory]
    [InlineData(false, "success")]
    [InlineData(false, "conflict")]
    [InlineData(false, "post-action-failure")]
    [InlineData(true, "success")]
    [InlineData(true, "conflict")]
    [InlineData(true, "post-action-failure")]
    public async Task Init_AdoptionTemplateOnlyAddsFilesAndRunsPostActions(bool complete, string outcome)
    {
        bool conflict = outcome == "conflict";
        bool actionFailure = outcome == "post-action-failure";
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "host.json"), "{}");
        if (complete)
        {
            Directory.CreateDirectory(Path.Combine(output, ".func"));
            File.WriteAllText(Path.Combine(output, ".func", "config.json"),
                """{"stack":{"runtime":"python"},"profiles":{"keep":true}}""");
        }

        if (conflict)
        {
            File.WriteAllText(Path.Combine(output, "Program.cs"), "existing project code");
        }

        Dictionary<string, byte[]> before = SnapshotTree(output);
        string home = Path.Combine(directory.Path, "home");
        var actionId = Guid.NewGuid();
        string package = TemplateFixtures.WriteInitProjectPackage(directory.Path, postActionId: actionId);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        var processor = Substitute.For<ICorePostActionProcessor>();
        processor.Id.Returns(actionId);
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(!actionFailure);
        var component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
        component.Instance.Returns(processor);
        FakeProjectStack stack = new("python", [_python, _typescript])
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
        };

        int exitCode = await RunInitAsync(output, stack, "python", "python",
            extraArgs: ["--target-framework", "net11.0"],
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component], _interaction));

        exitCode.Should().Be(conflict || actionFailure ? 1 : 0, _interaction.AllOutput);
        stack.Selections.Should().ContainSingle().Which.Operation.Should().Be(ProjectInitOperation.Adopt);
        await processor.Received(conflict ? 0 : 1).ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>());
        if (conflict)
        {
            SnapshotTree(output).Should().BeEquivalentTo(before);
            _interaction.AllOutput.Should().Contain("existing project files must be preserved").And.NotContain("Use --force");
        }
        else
        {
            File.ReadAllText(Path.Combine(output, "host.json")).Should().Be("{}");
            File.ReadAllText(Path.Combine(output, "App.txt")).Should().Be("net11.0");
            AssertConfigJsonHasShape(output, "python", "python");
            if (complete)
            {
                JsonNode.Parse(File.ReadAllText(Path.Combine(output, ".func", "config.json")))!["profiles"]!["keep"]!.GetValue<bool>()
                    .Should().BeTrue();
            }

            if (actionFailure)
            {
                _interaction.AllOutput.Should().Contain("post-creation actions did not complete successfully")
                    .And.NotContain("Existing project adopted").And.NotContain("Existing project completed").And.NotContain("--force");
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not-installed")]
    public async Task Init_AdoptionWithInvalidOrMissingTemplatePreservesProject(string identity)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        Dictionary<string, byte[]> before = SnapshotTree(directory.Path);
        FakeProjectStack stack = new("python", [_python]) { Selector = (_, _) => new(identity) };

        int exitCode = await RunInitAsync(directory.Path, stack, "python", "python");

        exitCode.Should().Be(1);
        SnapshotTree(directory.Path).Should().BeEquivalentTo(before);
        stack.Selections.Should().ContainSingle().Which.Operation.Should().Be(ProjectInitOperation.Adopt);
        _interaction.AllOutput.Should().Contain("Install a compatible").And.NotContain("--force");
    }

    [Theory]
    [InlineData("--unknown", "Unrecognized option")]
    [InlineData("--target-framework=invalid", "Invalid value")]
    public async Task Init_AdoptionTemplateInvalidArgumentsLeaveProjectUntouched(string option, string error)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "host.json"), "{}");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(TemplateFixtures.WriteInitProjectPackage(directory.Path), Path.Combine(home, "templates"));
        FakeProjectStack stack = new("python", [_python]) { Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity) };

        int exitCode = await RunInitAsync(output, stack, "python", "python", extraArgs: [option],
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        exitCode.Should().Be(1);
        SnapshotTree(output).Should().BeEquivalentTo(before);
        _interaction.AllOutput.Should().Contain(error);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("adopt")]
    [InlineData("complete")]
    public async Task Init_TemplateAttributes_AreDetectedButNeverPersisted(string operation)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string project = Path.Combine(root.Path, "app");
        string home = Path.Combine(root.Path, "home");
        if (operation != "create")
        {
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "host.json"), "{}");
        }

        if (operation == "complete")
        {
            Directory.CreateDirectory(Path.Combine(project, ".func"));
            File.WriteAllText(Path.Combine(project, ".func", "config.json"), """{"stack":{"runtime":"python"}}""");
        }

        string package = TemplateFixtures.WriteInitProjectPackage(root.Path,
            constraints: """{"stack":{"type":"func-stack","args":{"name":"python","attributes":{"model":"v4"}}}}""");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))));
        FakeProjectStack stack = new("python", [_python, _typescript], attributes: new Dictionary<string, string> { ["model"] = "v4" })
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
        };

        int result = await RunInitAsync(project, stack, "python", "python",
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component]));

        result.Should().Be(0, _interaction.AllOutput);
        stack.AttributeRequests.Should().ContainSingle().Which.FullName.Should().Be(project);
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, ".func", "config.json")));
        config.RootElement.GetProperty("stack").TryGetProperty("attributes", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Init_TemplateAttributes_AreRefreshedBetweenRuns()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string project = Path.Combine(root.Path, "app");
        string home = Path.Combine(root.Path, "home");
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path,
            constraints: """{"stack":{"type":"func-stack","args":{"name":"python","attributes":{"model":"v4"}}}}""");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))));
        var attributes = new Dictionary<string, string> { ["model"] = "v3" };
        FakeProjectStack stack = new("python", [_python], attributes: attributes);
        RootCommand command = [CreateCommand([stack], TemplateFixtures.CreateTemplaterFactory(home, [component]))];

        int first = await command.Parse(["init", "--output", project, "--stack", "python"]).InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        attributes["model"] = "v4";
        int second = await command.Parse(["init", "--output", project, "--stack", "python"]).InvokeAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        first.Should().Be(1);
        second.Should().Be(0, _interaction.AllOutput);
        stack.AttributeRequests.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("v4", false, 0)]
    [InlineData("v3", false, 1)]
    [InlineData(null, false, 1)]
    [InlineData("v3", true, 1)]
    [InlineData("v4", true, 0)]
    [InlineData(null, true, 1)]
    public async Task Init_ProjectConstraint_IsCheckedBeforeCreationAndForceCleanup(string? value, bool force, int expectedExit)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        Directory.CreateDirectory(project);
        string keep = Path.Combine(project, "keep.txt");
        File.WriteAllText(keep, "keep");
        const string constraint = """
            {"stack":{"type":"func-stack","args":{"name":"python","attributes":{"model":"v4"}}}}
            """;
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, constraints: constraint);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        Dictionary<string, string> attributes = value is null ? [] : new() { ["model"] = value };
        FakeProjectStack initializer = new("python", [_python], attributes: attributes);
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))));
        ITemplaterFactory factory = TemplateFixtures.CreateTemplaterFactory(home, [component]);

        int result = await RunInitAsync(project, [initializer], stack: "python", force: force, templaterFactory: factory);

        result.Should().Be(expectedExit, _interaction.AllOutput);
        if (force && expectedExit == 0)
        {
            File.Exists(keep).Should().BeFalse();
        }
        else
        {
            File.ReadAllText(keep).Should().Be("keep");
        }
        File.Exists(Path.Combine(project, ".func", "config.json")).Should().Be(expectedExit == 0);
        initializer.AttributeRequests.Should().ContainSingle();
        if (expectedExit != 0)
        {
            _interaction.AllOutput.Should().Contain(value is null ? "NotEvaluated" : "Restricted");
        }
    }

    [Theory]
    [InlineData(false, "v4", 0)]
    [InlineData(false, "v3", 1)]
    [InlineData(true, "v4", 0)]
    [InlineData(true, "v3", 1)]
    public async Task Init_AdoptionTemplateConstraint_UsesDetectedAttributes(bool complete, string model, int expectedExit)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string project = Path.Combine(root.Path, "App");
        string home = Path.Combine(root.Path, "home");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "host.json"), "{}");
        if (complete)
        {
            Directory.CreateDirectory(Path.Combine(project, ".func"));
            File.WriteAllText(Path.Combine(project, ".func", "config.json"),
                """{"stack":{"runtime":"python"}}""");
        }

        Dictionary<string, byte[]> before = SnapshotTree(project);
        var detected = new Dictionary<string, string> { ["model"] = model };
        _projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(new StubFunctionsProject("python", _python), "test"));
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path,
            constraints: """{"stack":{"type":"func-stack","args":{"name":"python","attributes":{"model":"v4"}}}}""");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))));
        FakeProjectStack stack = new("python", [_python, _typescript], attributes: detected)
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
        };

        int exitCode = await RunInitAsync(project, stack, "python", "python",
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component]));

        exitCode.Should().Be(expectedExit, _interaction.AllOutput);
        stack.AttributeRequests.Should().ContainSingle();
        if (expectedExit != 0)
        {
            SnapshotTree(project).Should().BeEquivalentTo(before);
            _interaction.AllOutput.Should().Contain("Restricted");
        }
        else
        {
            File.Exists(Path.Combine(project, "App.txt")).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData("--output", false)]
    [InlineData("-o", true)]
    public async Task Init_NamedTemplateInfersStackAndUsesFinalContext(string outputOption, bool optionsFirst)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "func-python", "python", "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        string output = Path.Combine(directory.Path, "App");
        FakeProjectStack python = new("python", [_python]);
        FakeProjectStack node = new("node", [_typescript]);
        ITemplaterFactory actual = TemplateFixtures.CreateTemplaterFactory(home);
        ITemplaterFactory factory = Substitute.For<ITemplaterFactory>();
        List<TemplateEngineContext> contexts = [];
        factory.Create(Arg.Any<TemplateEngineContext>()).Returns(call =>
        {
            TemplateEngineContext context = call.Arg<TemplateEngineContext>();
            contexts.Add(context);
            return actual.Create(context);
        });
        RootCommand root = [CreateCommand([python, node], templaterFactory: factory)];
        string outputArgument = optionsFirst ? Path.GetRelativePath(Environment.CurrentDirectory, output) : output;
        string[] args = optionsFirst
            ? ["init", "--name", "NamedApp", outputOption, outputArgument, "FuNc-PyThOn", "--target-framework", "net11.0"]
            : ["init", "FuNc-PyThOn", "--target-framework", "net11.0", outputOption, outputArgument, "--name", "NamedApp"];

        int exitCode = await root.Parse(args).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(output, "NamedApp.txt")).Should().Be("net11.0");
        AssertConfigJsonHasShape(output, "python", null);
        python.Selections.Should().BeEmpty();
        node.Selections.Should().BeEmpty();
        contexts.Should().HaveCount(2);
        contexts[0].Project.Should().BeNull();
        contexts[1].CommandDirectory.WasExplicit.Should().BeTrue();
        contexts[1].CommandDirectory.OriginalPath.Should().Be(outputArgument);
        contexts[1].Project.Should().NotBeNull();
        contexts[1].Project!.RootDirectory.Info.FullName.Should().Be(output);
        contexts[1].Project!.Stack.Should().Be("python");
        contexts[1].Project!.Language.Should().Be("Python");
    }

    [Fact]
    public async Task Init_WithoutOutputUsesCurrentDirectoryWithoutMarkingItExplicit()
    {
        FakeProjectStack stack = new("python", [_python]) { Selector = (_, _) => new(string.Empty) };
        IProjectStackConfiguration configuration = Substitute.For<IProjectStackConfiguration>();
        configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings());
        RootCommand root = [CreateCommand([stack], configuration: configuration)];

        int exitCode = await root.Parse(["init", "--stack", "python"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        WorkingDirectory workingDirectory = stack.Selections.Should().ContainSingle().Subject.WorkingDirectory;
        workingDirectory.Info.FullName.Should().Be(Environment.CurrentDirectory);
        workingDirectory.WasExplicit.Should().BeFalse();
        workingDirectory.OriginalPath.Should().BeNull();
    }

    [Theory]
    [InlineData("--output", "")]
    [InlineData("-o", " ")]
    public void Init_EmptyOutputIsAParseError(string option, string value)
    {
        InitCommand command = CreateCommand([]);

        ParseResult result = command.Parse([option, value]);

        result.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Init_EmptyTemplateNameIsAParseError(string name)
    {
        InitCommand command = CreateCommand([]);

        ParseResult result = command.Parse([name]);

        result.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Init_PositionalValueIsTemplateNameNotOutput()
    {
        InitCommand command = CreateCommand([]);

        ParseResult result = command.Parse(["my-app"]);

        result.GetValue(command.TemplateArgument).Should().Be("my-app");
        result.GetValue(command.OutputOption)!.WasExplicit.Should().BeFalse();
    }

    [Fact]
    public async Task Init_InvalidForceValueDoesNotCreateNamedTemplateOrClearOutput()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "invalid", "python", "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        FakeProjectStack stack = new("python", [_python]);
        RootCommand root = [CreateCommand([stack], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];

        Func<Task> invoke = () => Parser.Parse(root, ["init", "--force=invalid", "--output", output])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        await FluentActions.Awaiting(invoke).Should().ThrowExactlyAsync<CommandParsingException>()
            .WithMessage("Invalid value 'invalid' for option '--force'. Expected 'true' or 'false'.");
        SnapshotTree(output).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(null, false, 1, null)]
    [InlineData("csharp", false, 0, "csharp")]
    [InlineData("F#", false, 0, "fsharp")]
    [InlineData(null, true, 0, null)]
    public async Task Init_NamedVariantsRequireDisambiguationOrPrompt(
        string? language, bool interactive, int expectedExitCode, string? expectedLanguage)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.CSharp", "func-dotnet", "dotnet", "C#");
        AddNamedTemplate(packages, "Named.FSharp", "func-dotnet", "dotnet", "F#");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        string output = Path.Combine(directory.Path, "App");
        FakeProjectStack stack = new("dotnet", [_csharp, _fsharp]);
        TestInteractionService interaction = interactive ? new InteractiveTestInteractionService() : _interaction;
        RootCommand root = [CreateCommand([stack], interaction: interaction,
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];
        List<string> args = ["init", "func-dotnet", "--output", output];
        if (language is not null)
        {
            args.AddRange(["--language", language]);
        }

        int exitCode = await root.Parse(args.ToArray()).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(expectedExitCode, interaction.AllOutput);
        stack.Selections.Should().BeEmpty();
        if (expectedExitCode != 0)
        {
            Directory.Exists(output).Should().BeFalse();
            interaction.AllOutput.Should().Contain("Multiple project templates").And.Contain("--language");
        }
        else
        {
            string actualLanguage = JsonNode.Parse(File.ReadAllText(Path.Combine(output, ".func", "config.json")))!
                ["stack"]!["language"]!.GetValue<string>();
            if (expectedLanguage is not null)
            {
                actualLanguage.Should().Be(expectedLanguage);
            }
            else
            {
                actualLanguage.Should().BeOneOf("csharp", "fsharp");
                interaction.AllOutput.Should().Contain("SELECT: Select a project template");
            }
        }
    }

    [Fact]
    public async Task Init_NamedTemplatesCanBeDisambiguatedByStack()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.First", "shared", "first", "Python");
        AddNamedTemplate(packages, "Named.Second", "shared", "second", "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        string output = Path.Combine(directory.Path, "App");
        FakeProjectStack first = new("first", [_python]);
        FakeProjectStack second = new("second", [_python]);
        RootCommand root = [CreateCommand([first, second], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];

        int exitCode = await root.Parse(["init", "shared", "--output", output, "--stack", "second"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, _interaction.AllOutput);
        AssertConfigJsonHasShape(output, "second", null);
        first.Selections.Should().BeEmpty();
        second.Selections.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_NamedTemplateWithoutStackTagUsesNormalStackSelection(bool specifyStack)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", null, "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        string output = Path.Combine(directory.Path, "App");
        FakeProjectStack python = new("python", [_python]);
        FakeProjectStack other = new("other", [_python]);
        FakeProjectStack node = new("node", [_typescript]);
        RootCommand root = [CreateCommand([python, other, node], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];
        string[] args = specifyStack
            ? ["init", "custom", "--output", output, "--stack", "python"]
            : ["init", "custom", "--output", output];

        int exitCode = await root.Parse(args).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(specifyStack ? 0 : 1, _interaction.AllOutput);
        if (specifyStack)
        {
            AssertConfigJsonHasShape(output, "python", null);
        }
        else
        {
            Directory.Exists(output).Should().BeFalse();
            WorkloadHint hint = _hintRenderer.Hints.Should().ContainSingle().Subject;
            hint.Kind.Should().Be(WorkloadHintKind.AmbiguousStackChoice);
            hint.InstalledStacks.Should().BeEquivalentTo(["python", "other"]);
        }
    }

    [Fact]
    public async Task Init_NamedTemplateWithoutStackTagAutoSelectsOnlyLanguageCompatibleStack()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", null, "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        string output = Path.Combine(directory.Path, "App");
        FakeProjectStack python = new("python", [_python]);
        FakeProjectStack node = new("node", [_typescript]);
        RootCommand root = [CreateCommand([node, python], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];

        int exitCode = await root.Parse(["init", "custom", "--output", output])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, _interaction.AllOutput);
        AssertConfigJsonHasShape(output, "python", null);
        WorkloadHint hint = _hintRenderer.Hints.Should().ContainSingle().Subject;
        hint.Kind.Should().Be(WorkloadHintKind.AutoSelectedSoleWorkload);
        hint.RequestedStack.Should().Be("python");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_InvalidDetectedAttributes_StopBeforeDestinationChanges(bool force)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string project = Path.Combine(root.Path, "app");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "keep.txt"), "keep");
        FakeProjectStack stack = new("python", [_python], attributes: new Dictionary<string, string> { ["2model"] = "v4" });

        int exitCode = await RunInitAsync(project, stack, "python", "python", force: force);

        exitCode.Should().Be(1);
        stack.AttributeRequests.Should().ContainSingle().Which.FullName.Should().Be(project);
        File.ReadAllText(Path.Combine(project, "keep.txt")).Should().Be("keep");
        Directory.Exists(Path.Combine(project, ".func")).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_NativeOsRestriction_DoesNotSuggestAnAuthoringProblem(bool force)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        string otherOs = OperatingSystem.IsWindows() ? "Linux" : "Windows";
        string constraints = $$$"""{"platform":{"type":"os","args":"{{{otherOs}}}"}}""";
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, constraints: constraints);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);

        int result = await RunInitAsync(project, [initializer], stack: "python", force: force,
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        result.Should().Be(1, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("os (Restricted)").And.ContainEquivalentOf(otherOs)
            .And.NotContain("Report this to the template author.");
        Directory.Exists(project).Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"python","version":"v4"}}}""", "Unknown argument 'version'")]
    [InlineData("""{"stack":{"type":"func-unknown","args":{"name":"python"}}}""", "(NotEvaluated)")]
    public async Task Init_MalformedProjectConstraint_BlocksWithoutLegacyFallback(string constraints, string expectedError)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, constraints: constraints);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))));
        ITemplaterFactory factory = TemplateFixtures.CreateTemplaterFactory(home, [component]);

        int result = await RunInitAsync(project, [initializer], stack: "python", force: true, templaterFactory: factory);

        result.Should().Be(1, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain(expectedError).And.Contain("Report this to the template author.");
        Directory.Exists(project).Should().BeFalse();
    }

    [Theory]
    [InlineData(".func/config.json", false)]
    [InlineData(".func/config.json", true)]
    [InlineData(".Func/notes.txt", true)]
    public async Task Init_TemplateOutputUnderCliFolder_BlocksBeforeAnyChange(string output, bool force)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "keep.txt"), "keep");
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, extraOutput: output);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);

        int result = await RunInitAsync(
            project, [initializer], stack: "python", force: force, templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        result.Should().Be(1, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("under .func/").And.Contain("Report this to the template author.");
        Directory.EnumerateFileSystemEntries(project).Select(Path.GetFileName).Should().Equal("keep.txt");
    }

    [Theory]
    [InlineData("safe/../.func", false)]
    [InlineData("safe/../.func", true)]
    [InlineData("./x/../.func", false)]
    [InlineData("./x/../.func", true)]
    [InlineData(@"x\..\.FUNC", true)]
    public async Task Init_TemplateTargetResolvingUnderCliFolder_BlocksBeforeAnyChange(string target, bool force)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "keep.txt"), "keep");
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, target: target);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);

        int result = await RunInitAsync(
            project, [initializer], stack: "python", force: force, templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        result.Should().Be(1, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("under .func/").And.Contain("Report this to the template author.");
        Directory.EnumerateFileSystemEntries(project).Select(Path.GetFileName).Should().Equal("keep.txt");
        File.ReadAllText(Path.Combine(project, "keep.txt")).Should().Be("keep");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Init_TemplateTargetOutsideProject_BlocksBeforeAnyChange(bool force)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "keep.txt"), "keep");
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, target: "../outside");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);

        int result = await RunInitAsync(
            project, [initializer], stack: "python", force: force, templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        result.Should().Be(1, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("outside the project folder").And.Contain("Report this to the template author.");
        Directory.Exists(Path.Combine(root.Path, "outside")).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(project).Select(Path.GetFileName).Should().Equal("keep.txt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Init_FailedOrUnsupportedPostAction_ExitsOneAndPlainRerunIsRefused(bool supported)
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        string config = Path.Combine(project, ".func", "config.json");
        var actionId = Guid.NewGuid();
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, postActionId: actionId);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);
        ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
        processor.Id.Returns(actionId);
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(false);
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
        component.Instance.Returns(processor);
        ITemplaterFactory factory = TemplateFixtures.CreateTemplaterFactory(home, supported ? [component] : [], _interaction);

        int result = await RunInitAsync(project, [initializer], stack: "python", templaterFactory: factory);

        result.Should().Be(1, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(project, "app.txt")).Should().Be("net10.0");
        string written = File.ReadAllText(config);
        _interaction.AllOutput.Should().Contain("Restore dependencies manually.")
            .And.Contain("The template ran, but post-creation actions did not complete successfully.")
            .And.NotContain("Project initialized for");

        int nextLine = _interaction.Lines.Count;
        int rerun = await RunInitAsync(project, [initializer], stack: "python", templaterFactory: factory);

        rerun.Should().Be(1, _interaction.AllOutput);
        File.ReadAllText(config).Should().Be(written);
        AssertExistingProjectRefused(nextLine);
    }

    [Fact]
    public async Task Init_CancelledPostAction_PlainRerunIsRefused()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        string config = Path.Combine(project, ".func", "config.json");
        var actionId = Guid.NewGuid();
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path, postActionId: actionId);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python]);
        using CancellationTokenSource cancellation = new();
        ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
        processor.Id.Returns(actionId);
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            File.Exists(config).Should().BeTrue();
            cancellation.Cancel();
            return true;
        });
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ICorePostActionProcessor));
        component.Instance.Returns(processor);
        RootCommand command = [CreateCommand([initializer], TemplateFixtures.CreateTemplaterFactory(home, [component], _interaction))];

        Func<Task> invoke = () => command.Parse(["init", "--output", project, "--stack", "python"])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await invoke.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllText(Path.Combine(project, "app.txt")).Should().Be("net10.0");
        string written = File.ReadAllText(config);
        _interaction.AllOutput.Should().NotContain("Project initialized for");

        int nextLine = _interaction.Lines.Count;
        int rerun = await command.Parse(["init", "--output", project, "--stack", "python"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        rerun.Should().Be(1, _interaction.AllOutput);
        File.ReadAllText(config).Should().Be(written);
        AssertExistingProjectRefused(nextLine);
    }

    [Fact]
    public async Task Init_AttributeDetectionReadFailure_ReportsAndDoesNotAdopt()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "host.json"), """{"version":"2.0"}""");
        FakeProjectStack initializer = new("python", [_python])
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
            AttributeSelector = _ => throw new ProjectAttributeResolutionException("project data unreadable"),
        };

        int result = await RunInitAsync(root.Path, [initializer], stack: "python");

        result.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Could not detect project attributes")
            .And.Contain(root.Path).And.Contain("project data unreadable");
        File.Exists(Path.Combine(root.Path, ".func", "config.json")).Should().BeFalse();
    }

    [Fact]
    public async Task Init_InvalidDetectedAttribute_ReportsAndDoesNotAdopt()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "host.json"), """{"version":"2.0"}""");
        FakeProjectStack initializer = new("python", [_python], attributes: new Dictionary<string, string> { ["model"] = "v 2" })
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
        };

        int result = await RunInitAsync(root.Path, [initializer], stack: "python");

        result.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Attribute 'model' in 'stack 'python'' has an invalid value.")
            .And.NotContain("Could not detect project attributes");
        File.Exists(Path.Combine(root.Path, ".func", "config.json")).Should().BeFalse();
    }

    [Fact]
    public async Task Init_UnexpectedAttributeDetectionFailure_IsNotReportedAsUserError()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "host.json"), """{"version":"2.0"}""");
        FakeProjectStack initializer = new("python", [_python])
        {
            Selector = (_, _) => new(TemplateFixtures.InitProjectTemplateIdentity),
            AttributeSelector = _ => throw new IOException("project data unreadable"),
        };
        RootCommand command = [CreateCommand([initializer])];

        Func<Task> invoke = () => command.Parse(["init", "--output", root.Path, "--stack", "python"])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });

        await invoke.Should().ThrowAsync<IOException>().WithMessage("project data unreadable");
        File.Exists(Path.Combine(root.Path, ".func", "config.json")).Should().BeFalse();
    }

    [Fact]
    public async Task Init_ForcedCreation_DetectsAttributesBeforeReplacingContent()
    {
        using TempDirectory root = new PhysicalFileSystem().CreateTempDirectory();
        string home = Path.Combine(root.Path, "home");
        string project = Path.Combine(root.Path, "app");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "old.txt"), "old");
        string package = TemplateFixtures.WriteInitProjectPackage(root.Path);
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));
        FakeProjectStack initializer = new("python", [_python])
        {
            AttributeSelector = _ => new(new Dictionary<string, string> { ["model"] = "v4" }),
        };

        int result = await RunInitAsync(project, [initializer], stack: "python", force: true,
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home));

        result.Should().Be(0, _interaction.AllOutput);
        initializer.AttributeRequests.Should().ContainSingle().Which.FullName.Should().Be(project);
        File.Exists(Path.Combine(project, "old.txt")).Should().BeFalse();
        File.Exists(Path.Combine(project, ".func", "config.json")).Should().BeTrue();
    }

    [Fact]
    public async Task Init_CancellationDuringAttributeDetection_DoesNotChangeDestination()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        using CancellationTokenSource cancellation = new();
        string project = Path.Combine(directory.Path, "app");
        FakeProjectStack stack = new("python", [_python])
        {
            AttributeSelector = token =>
            {
                cancellation.Cancel();
                token.IsCancellationRequested.Should().BeTrue();
                return new(ReadOnlyDictionary<string, string>.Empty);
            },
        };
        ITemplaterFactory factory = Substitute.For<ITemplaterFactory>();
        RootCommand command = [CreateCommand([stack], factory)];

        Func<Task> invoke = () => command.Parse(["init", "--output", project, "--stack", "python"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await invoke.Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(project).Should().BeFalse();
        factory.DidNotReceiveWithAnyArgs().Create(default!);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("stack-conflict")]
    [InlineData("language-conflict")]
    [InlineData("uninstalled-stack")]
    [InlineData("missing-language")]
    [InlineData("unknown-option")]
    public async Task Init_InvalidNamedTemplatePreservesForcedDestination(string failure)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom",
            failure == "uninstalled-stack" ? "missing" : "python",
            failure == "missing-language" ? null : "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        FakeProjectStack python = new("python", [_python]);
        FakeProjectStack node = new("node", [_typescript]);
        RootCommand root = [CreateCommand([python, node], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];
        List<string> args = ["init", failure == "unknown" ? "not-installed" : "custom", "--output", output, "--force"];
        if (failure == "stack-conflict")
        {
            args.AddRange(["--stack", "node"]);
        }
        else if (failure == "language-conflict")
        {
            args.AddRange(["--language", "typescript"]);
        }
        else if (failure == "unknown-option")
        {
            args.Add("--unknown");
        }

        int exitCode = await root.Parse(args.ToArray()).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        SnapshotTree(output).Should().BeEquivalentTo(before);
        _interaction.AllOutput.Should().Contain(failure switch
        {
            "unknown" => "No installed project template",
            "unknown-option" => "Unrecognized option",
            _ => "No project template named 'custom' is compatible",
        });
        python.Selections.Should().BeEmpty();
        node.Selections.Should().BeEmpty();
    }

    [Theory]
    [InlineData("adopt")]
    [InlineData("complete")]
    [InlineData("configured")]
    public async Task Init_NamedTemplateRejectsExistingProjectBeforeDiscovery(string mode)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "host.json"), "{}");
        if (mode != "adopt")
        {
            Directory.CreateDirectory(Path.Combine(directory.Path, ".func"));
            string config = mode == "complete"
                ? """{"stack":{"runtime":"python"}}"""
                : """{"stack":{"runtime":"python","language":"python"}}""";
            File.WriteAllText(Path.Combine(directory.Path, ".func", "config.json"), config);
        }

        Dictionary<string, byte[]> before = SnapshotTree(directory.Path);
        FakeProjectStack stack = new("python", [_python, _typescript]);
        ITemplaterFactory factory = Substitute.For<ITemplaterFactory>();
        RootCommand root = [CreateCommand([stack], templaterFactory: factory)];

        int exitCode = await root.Parse(["init", "custom", "--output", directory.Path])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("named template").And.Contain("--force");
        SnapshotTree(directory.Path).Should().BeEquivalentTo(before);
        factory.DidNotReceiveWithAnyArgs().Create(default!);
        stack.Selections.Should().BeEmpty();
    }

    [Fact]
    public async Task Init_NamedTemplateWithForceReinitializesExistingProject()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(Path.Combine(output, ".func"));
        Directory.CreateDirectory(Path.Combine(output, ".git"));
        File.WriteAllText(Path.Combine(output, ".func", "config.json"), """{"stack":{"runtime":"python"}}""");
        File.WriteAllText(Path.Combine(output, "host.json"), "{}");
        File.WriteAllText(Path.Combine(output, "keep.txt"), "remove");
        File.WriteAllText(Path.Combine(output, ".git", "keep.txt"), "git");
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", "python", "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        FakeProjectStack stack = new("python", [_python, _typescript]);
        RootCommand root = [CreateCommand([stack], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];

        int exitCode = await root.Parse(["init", "custom", "--output", output, "--force"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.Exists(Path.Combine(output, "keep.txt")).Should().BeFalse();
        File.ReadAllText(Path.Combine(output, ".git", "keep.txt")).Should().Be("git");
        AssertConfigJsonHasShape(output, "python", "python");
        stack.Selections.Should().BeEmpty();
    }

    [Theory]
    [InlineData("v4", 0)]
    [InlineData("v3", 1)]
    public async Task Init_NamedTemplateConstraint_IsCheckedBeforeForceCleanup(string model, int expectedExit)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        string sentinel = Path.Combine(output, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", "python", "Python",
            constraints: """{"stack":{"type":"func-stack","args":{"name":"python","attributes":{"model":"v4"}}}}""");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))));
        FakeProjectStack stack = new("python", [_python], attributes: new Dictionary<string, string> { ["model"] = model });
        RootCommand root = [CreateCommand([stack], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home, [component]))];

        int exitCode = await root.Parse(["init", "custom", "--output", output, "--force"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(expectedExit, _interaction.AllOutput);
        File.Exists(sentinel).Should().Be(expectedExit != 0);
        if (expectedExit != 0)
        {
            _interaction.AllOutput.Should().Contain("Restricted");
        }
    }

    [Theory]
    [InlineData("output", "tfm")]
    [InlineData("target-framework", "o")]
    public async Task Init_TemplateCannotShadowOutputAliasesBeforeForce(string longName, string shortName)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", "python", "Python", longName, shortName);
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        FakeProjectStack stack = new("python", [_python]);
        RootCommand root = [CreateCommand([stack], templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];

        int exitCode = await root.Parse(["init", "custom", "--output", output, "--force"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        SnapshotTree(output).Should().BeEquivalentTo(before);
        _interaction.AllOutput.Should().Contain("conflicts with a built-in option");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("stack")]
    [InlineData("name")]
    public async Task Init_NamedTemplateRevalidatesSelectionBeforeForceCleanup(string change)
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", "python", "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        ITemplaterFactory discovery = TemplateFixtures.CreateTemplaterFactory(home);
        string secondHome = Path.Combine(directory.Path, "second-home");
        if (change != "missing")
        {
            string secondPackages = Path.Combine(directory.Path, "second-packages");
            AddNamedTemplate(secondPackages, "Named.Python", change == "name" ? "renamed" : "custom",
                change == "stack" ? "node" : "python", "Python");
            await TemplateFixtures.InstallAsync(secondPackages, Path.Combine(secondHome, "templates"));
        }

        ITemplaterFactory changed = TemplateFixtures.CreateTemplaterFactory(secondHome);
        ITemplaterFactory factory = Substitute.For<ITemplaterFactory>();
        int calls = 0;
        factory.Create(Arg.Any<TemplateEngineContext>()).Returns(call =>
            (++calls == 1 ? discovery : changed).Create(call.Arg<TemplateEngineContext>()));
        FakeProjectStack stack = new("python", [_python]);
        RootCommand root = [CreateCommand([stack], templaterFactory: factory)];

        int exitCode = await root.Parse(["init", "custom", "--output", output, "--force"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        calls.Should().Be(2);
        SnapshotTree(output).Should().BeEquivalentTo(before);
        _interaction.AllOutput.Should().Contain(change == "missing"
            ? "Expected one installed project template with identity 'Named.Python'"
            : "changed or is no longer compatible");
    }

    [Fact]
    public async Task Init_NamedTemplateDiscoveryCancellationPreservesDestination()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        using CancellationTokenSource cancellation = new();
        ITemplaterFactory actual = TemplateFixtures.CreateTemplaterFactory(Path.Combine(directory.Path, "home"));
        ITemplaterFactory factory = Substitute.For<ITemplaterFactory>();
        factory.Create(Arg.Any<TemplateEngineContext>()).Returns(call =>
        {
            cancellation.Cancel();
            return actual.Create(call.Arg<TemplateEngineContext>());
        });
        FakeProjectStack stack = new("python", [_python]);
        RootCommand root = [CreateCommand([stack], templaterFactory: factory)];

        await FluentActions.Awaiting(() => root.Parse(["init", "custom", "--output", output, "--force"])
                .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        SnapshotTree(output).Should().BeEquivalentTo(before);
        stack.Selections.Should().BeEmpty();
    }

    [Fact]
    public async Task Init_NamedTemplateRespectsExistingRuntimeSignal()
    {
        using TempDirectory directory = new PhysicalFileSystem().CreateTempDirectory();
        string output = Path.Combine(directory.Path, "App");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        Dictionary<string, byte[]> before = SnapshotTree(output);
        string packages = Path.Combine(directory.Path, "packages");
        AddNamedTemplate(packages, "Named.Python", "custom", "python", "Python");
        string home = Path.Combine(directory.Path, "home");
        await TemplateFixtures.InstallAsync(packages, Path.Combine(home, "templates"));
        IProjectStackConfiguration configuration = Substitute.For<IProjectStackConfiguration>();
        configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings(WorkerRuntime: "node"));
        FakeProjectStack python = new("python", [_python]);
        FakeProjectStack node = new("node", [_typescript]);
        RootCommand root = [CreateCommand([python, node], configuration: configuration,
            templaterFactory: TemplateFixtures.CreateTemplaterFactory(home))];

        int exitCode = await root.Parse(["init", "custom", "--output", output])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(1);
        SnapshotTree(output).Should().BeEquivalentTo(before);
        _interaction.AllOutput.Should().Contain("conflicts with").And.Contain("node");
    }

    private static void AddNamedTemplate(
        string packages, string identity, string shortName, string? stack, string? language,
        string targetFrameworkAlias = "target-framework", string targetFrameworkShortName = "tfm", string? constraints = null)
    {
        string package = TemplateFixtures.WriteInitProjectPackage(
            Path.Combine(packages, identity), shortName: shortName, language: language ?? "Python",
            alternateIdentity: $"{identity}.Alternative", targetFrameworkAlias: targetFrameworkAlias,
            targetFrameworkShortName: targetFrameworkShortName, constraints: constraints);
        string path = Path.Combine(package, "project", ".template.config", "template.json");
        JsonNode template = JsonNode.Parse(File.ReadAllText(path))!;
        template["identity"] = identity;
        JsonObject tags = template["tags"]!.AsObject();
        if (stack is not null)
        {
            tags["stack"] = stack;
        }

        if (language is null)
        {
            tags.Remove("language");
        }

        File.WriteAllText(path, template.ToJsonString());
    }

    private sealed class StubFunctionsProject(string stackName, LanguageDescriptor? language) : FunctionsProject
    {
        private readonly WorkingDirectory _workingDirectory = WorkingDirectory.FromExplicit(Environment.CurrentDirectory);
        private readonly FunctionsWorkerReference _workerReference = FunctionsWorkerReference.FromWorkload(stackName);

        public override WorkingDirectory WorkingDirectory => _workingDirectory;

        public override IProjectStack Stack { get; } = new TestProjectStack(stackName, stackName, languages: language is null ? [] : [language]);

        public override LanguageDescriptor? Language { get; } = language;

        public override bool SupportsExtensionBundles => false;

        public override FunctionsWorkerReference WorkerReference => _workerReference;
    }

    private sealed class FakeProjectStack(
        string stack,
        LanguageDescriptor[]? supportedLanguages = null,
        string? workerRuntime = null,
        string? displayName = null,
        IReadOnlyDictionary<string, string>? attributes = null) : IProjectStack
    {
        public StackDescriptor Descriptor { get; } = new(stack, workerRuntime ?? stack, displayName ?? stack);
        public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = supportedLanguages ?? [new(stack, stack)];
        public bool UseDefaultTemplates { get; set; }
        public Func<ProjectInitContext, CancellationToken, ValueTask<string?>>? Selector { get; set; }
        public List<ProjectInitContext> Selections { get; } = [];
        public List<DirectoryInfo> AttributeRequests { get; } = [];
        public Func<CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>>? AttributeSelector { get; set; }

        public ValueTask<IEnumerable<KeyValuePair<string, string>>> ReadProjectAttributesAsync(
            DirectoryInfo projectDirectory, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttributeRequests.Add(projectDirectory);
            return AttributeSelector is null
                ? new(attributes ?? ReadOnlyDictionary<string, string>.Empty)
                : GetAttributesAsync(cancellationToken);
        }

        private async ValueTask<IEnumerable<KeyValuePair<string, string>>> GetAttributesAsync(CancellationToken cancellationToken)
            => await AttributeSelector!(cancellationToken);

        public ValueTask<string?> GetInitTemplateAsync(ProjectInitContext context, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Selections.Add(context);
            return Selector is not null ? Selector(context, cancellationToken)
                : new(context.Operation == ProjectInitOperation.Adopt ? null
                    : UseDefaultTemplates ? $"{TemplateFixtures.InitProjectTemplateIdentity}.{context.Language.LanguageIdentifier}"
                    : TemplateFixtures.InitProjectTemplateIdentity);
        }
    }

    private sealed class InteractiveTestInteractionService : TestInteractionService
    {
        public override bool IsInteractive => true;
    }

    private sealed class ScriptConsentInteractionService(bool interactive, bool consent) : TestInteractionService
    {
        public override bool IsInteractive => interactive;

        public override async Task<bool> ConfirmAsync(
            string prompt, bool defaultValue, bool whenInputUnavailable, CancellationToken cancellationToken = default)
        {
            await base.ConfirmAsync(prompt, defaultValue, whenInputUnavailable, cancellationToken);
            return consent;
        }
    }

    /// <summary>
    /// Bind symbol source that runs <c>onCreation</c> on its second evaluation, which is the real creation's
    /// effects pass after the preflight dry run has passed.
    /// </summary>
    private sealed class SentinelBindSymbolSource(Action onCreation) : IBindSymbolSource
    {
        public const string Prefix = "funcTestsSentinel";

        public int CallCount { get; private set; }

        public string DisplayName => "Func tests sentinel";

        public string? SourcePrefix => Prefix;

        public bool RequiresPrefixMatch => true;

        public int Priority => 0;

        public Guid Id { get; } = Guid.NewGuid();

        public Task<string?> GetBoundValueAsync(
            IEngineEnvironmentSettings settings, string bindName, CancellationToken cancellationToken)
        {
            if (++CallCount == 2)
            {
                onCreation();
            }

            return Task.FromResult<string?>("value");
        }
    }
}
