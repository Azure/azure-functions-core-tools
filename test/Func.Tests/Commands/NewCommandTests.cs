// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text.Json;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Constraints;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Workers;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands;

public sealed class NewCommandTests : IDisposable
{
    private const string CSharpHttp = "Func.Tests.Http.CSharp";
    private const string FSharpHttp = "Func.Tests.Http.FSharp";
    private static readonly Guid _postActionId = Guid.NewGuid();
    private static readonly ParserConfiguration _parserConfiguration = new() { EnablePosixBundling = false };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-new-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _home;
    private readonly string _packages;
    private readonly string _project;
    private readonly TestInteractionService _interaction = new();
    private readonly IFunctionsProjectResolver _projectResolver = Substitute.For<IFunctionsProjectResolver>();
    private readonly IProjectStackConfiguration _configuration = Substitute.For<IProjectStackConfiguration>();

    public NewCommandTests()
    {
        _home = Path.Combine(_root, "home");
        _packages = Path.Combine(_root, "templates");
        _project = Path.Combine(_root, "project");
        Directory.CreateDirectory(_project);
        _configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings(HasProjectConfig: true));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; a leftover temp directory doesn't affect test results.
        }
    }

    [Fact]
    public void NewCommand_HasExpectedOptions()
    {
        NewCommand command = CreateCommand();

        command.Options.Select(option => option.Name).Should()
            .Contain(["--name", "--force", "--non-interactive", "--list", "--format"])
            .And.NotContain(["--output", "--template"]);
    }

    [Fact]
    public void NewCommand_HasTemplateAndPathArguments()
    {
        NewCommand command = CreateCommand();

        command.Arguments.Select(argument => argument.Name).Should().Equal("template", "path");
    }

    [Fact]
    public void NewCommand_RegisteredInParser()
    {
        var root = TestParser.CreateRoot(_interaction);

        root.Subcommands.Should().ContainSingle(command => command.Name == "new").Which.Should().BeOfType<NewCommand>();
    }

    [Theory]
    [InlineData("interaction")]
    [InlineData("projectResolver")]
    [InlineData("templaterFactory")]
    [InlineData("configuration")]
    public void Constructor_NullDependency_Throws(string parameterName)
    {
        Action act = () => _ = new NewCommand(
            parameterName == "interaction" ? null! : _interaction,
            parameterName == "projectResolver" ? null! : _projectResolver,
            parameterName == "templaterFactory" ? null! : TemplateFixtures.CreateTemplaterFactory(_home),
            parameterName == "configuration" ? null! : _configuration);

        act.Should().Throw<ArgumentNullException>().WithParameterName(parameterName);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("json")]
    public async Task List_FailsWithMigrationDiagnosticWithoutResolvingProject(string format)
    {
        int exitCode = await RunAsync(CreateCommand(), "--list", "--format", format);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle().Which.Should().StartWith("ERROR:")
            .And.Contain("temporarily unavailable");
        await _projectResolver.DidNotReceiveWithAnyArgs()
            .ResolveProjectAsync(default!, TestContext.Current.CancellationToken);
        Directory.EnumerateFileSystemEntries(_project).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "--output", "json")]
    [InlineData(false, "--output=json")]
    [InlineData(false, "--output:json")]
    [InlineData(true, "--output", "json")]
    [InlineData(true, "--output=json")]
    [InlineData(true, "--output:json")]
    public async Task List_RemovedOutputOption_ReportsUnrecognizedOption(bool explicitPath, params string[] args)
    {
        WriteProjectConfig();
        NewCommand command = CreateCommand();
        command.PathArgument!.DefaultValueFactory = _ => WorkingDirectory.FromExplicit(_project);
        string[] tokens = explicitPath ? [_project, "--list", .. args] : ["--list", .. args];

        int exitCode = await InvokeAsync(command, tokens);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle().Which.Should().StartWith("ERROR: Unrecognized option '--output");
    }

    [Fact]
    public async Task InvalidFormat_FailsBeforeResolvingProject()
    {
        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--format", "xml", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: --format must be one of: plain, json. Got 'xml'.");
        await _projectResolver.DidNotReceiveWithAnyArgs()
            .ResolveProjectAsync(default!, TestContext.Current.CancellationToken);
        Directory.EnumerateFileSystemEntries(_project).Should().BeEmpty();
    }

    [Fact]
    public async Task MissingPath_FailsWithoutResolvingProject()
    {
        string missing = Path.Combine(_root, "missing");

        int exitCode = await InvokeAsync(CreateCommand(), ["http", missing, "--name", "Orders"]);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal($"ERROR: The specified path does not exist: '{missing}'");
        await _projectResolver.DidNotReceiveWithAnyArgs()
            .ResolveProjectAsync(default!, TestContext.Current.CancellationToken);
        Directory.Exists(missing).Should().BeFalse();
    }

    [Fact]
    public async Task UnresolvedProject_ReportsResolverMessage()
    {
        WriteProjectConfig();
        _projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.NotResolved("Not a Functions project."));

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: Not a Functions project.");
        await _projectResolver.Received(1).ResolveProjectAsync(
            Arg.Is<ProjectResolutionContext>(context => context.WorkingDirectory.Info.FullName == _project),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Template_IsSelectedFromProjectLanguageOnly()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteFunctionTemplate(_packages, "http", "F#", shortName: "fsharp-http");
        await InstallAsync(includeBasicPackage: true);
        ResolveProject("C#");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", "--non-interactive");

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.Lines.Should().Equal($"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'.", "  ./Orders.cs");
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
    }

    [Theory]
    [InlineData(FSharpHttp)]
    [InlineData("fsharp-http")]
    [InlineData(TemplateFixtures.ItemTemplateIdentity)]
    [InlineData(TemplateFixtures.ItemTemplateShortName)]
    public async Task Template_FromAnotherOrNoLanguage_IsNotAvailable(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteFunctionTemplate(_packages, FSharpHttp, "F#", shortName: "fsharp-http");
        await InstallAsync(includeBasicPackage: true);
        ResolveProject("C#");

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: No function item template '{reference}' is available for this dotnet (C#) project. "
                + $"Available templates: {CSharpHttp}.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task NoTemplatesForLanguage_Fails()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, FSharpHttp, "F#");
        await InstallAsync(includeBasicPackage: true);
        ResolveProject("C#");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: No function item templates are available for this dotnet (C#) project.");
    }

    [Fact]
    public async Task NullProjectLanguage_UsesSingleLanguageStack()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject(language: null, new TestStack("dotnet", "C#"));

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
    }

    [Fact]
    public async Task NullProjectLanguage_UsesConfiguredStackLanguage()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteFunctionTemplate(_packages, FSharpHttp, "F#");
        await InstallAsync();
        ResolveProject(language: null);
        _configuration.Read(Arg.Any<DirectoryInfo>())
            .Returns(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "dotnet", Language: "fsharp"));

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--format", "json", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        using var document = JsonDocument.Parse(
            _interaction.Lines.Single(line => line.StartsWith("JSON: ", StringComparison.Ordinal))[6..]);
        document.RootElement.GetProperty("template").GetString().Should().Be(FSharpHttp);
        document.RootElement.GetProperty("language").GetString().Should().Be("fsharp");
    }

    [Fact]
    public async Task NullProjectLanguage_UnknownConfiguredLanguage_Fails()
    {
        ResolveProject(language: null);
        _configuration.Read(Arg.Any<DirectoryInfo>())
            .Returns(new ProjectStackSettings(HasProjectConfig: true, StackIdentifier: "dotnet", Language: "cobol"));

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle().Which.Should().Contain("cobol");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData("dotnet", "C#", "F#")]
    [InlineData("node")]
    public async Task NullProjectLanguage_WithoutSingleLanguageStack_Fails(string stack, params string[] languages)
    {
        ResolveProject(language: null, new TestStack(stack, languages));

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: Cannot determine the language of this {stack} project, "
                + "so no function item template can be selected.");
    }

    [Fact]
    public async Task Template_PrefersIdentityOverShortName()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteFunctionTemplate(_packages, "http", "C#", name: "Exact", shortName: "exact");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), " HTTP ", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.Lines[0].Should().Be("SUCCESS: Created function 'Orders' from template 'http'.");
    }

    [Theory]
    [InlineData("--template", false)]
    [InlineData("-t", false)]
    [InlineData("--template", true)]
    [InlineData("-t", true)]
    public async Task RemovedTemplateOption_FailsWithoutWriting(string option, bool interactive)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();
        string[] args = interactive ? [option, "http", "--name", "Orders"] : [option, "http", "--name", "Orders", "--non-interactive"];

        int exitCode = await RunAsync(CreateCommand(interaction), args);

        exitCode.Should().Be(1);
        interaction.Lines.Should().Equal(interactive
            ? ["SELECT: Select a template [HTTP trigger]",
                $"ERROR: Unrecognized option '{option}'. Options for template '{CSharpHttp}': --auth-level (-a)."]
            : ["ERROR: Specify a function template, for example 'func new http'. Available templates: http."]);
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData("--template")]
    [InlineData("-t")]
    public async Task TemplateDefinedTemplateOption_IsBoundToSelectedTemplate(string option)
    {
        TemplateFixtures.WriteFunctionTemplate(
            _packages, CSharpHttp, "C#", hostJson: """{"symbolInfo":{"AuthLevel":{"longName":"template","shortName":"t"}}}""");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", option, "Anonymous", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Anonymous }");
    }

    [Theory]
    [InlineData("Func.Tests.Http")]
    [InlineData("htt")]
    [InlineData("HTTP trigger")]
    public async Task Template_PartialReferenceOrDisplayName_IsNotAvailable(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: No function item template '{reference}' is available for this dotnet (C#) project. "
                + $"Available templates: {CSharpHttp}.");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData("http")]
    [InlineData("HtTp")]
    public async Task Template_AmbiguousShortName_ListsIdentities(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.B", "C#", name: "http");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.A", "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: Multiple function item templates match '{reference}': Func.Tests.A, Func.Tests.B. "
                + "Specify a template identity instead.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task Interactive_PromptsForTemplateAndName()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();

        int exitCode = await RunAsync(CreateCommand(interaction));

        exitCode.Should().Be(0, interaction.AllOutput);
        interaction.Lines.Should().Equal(
            "SELECT: Select a template [HTTP trigger]",
            "INPUT: Function name (default: HttpFunction)",
            $"SUCCESS: Created function 'HttpFunction' from template '{CSharpHttp}'.",
            "  ./HttpFunction.cs");
    }

    [Fact]
    public async Task Picker_UsesUniqueLabelsAndCreatesSelectedTemplate()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.B", "C#", shortName: "b");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.A", "C#", shortName: "a");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.C", "C#", name: "HTTP trigger (Func.Tests.A)", shortName: "c");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new(selections: ["HTTP trigger (Func.Tests.A) #2"]);

        int exitCode = await RunAsync(CreateCommand(interaction), "--name", "Orders");

        exitCode.Should().Be(0, interaction.AllOutput);
        interaction.Lines[0].Should().Be(
            "SELECT: Select a template "
                + "[HTTP trigger (Func.Tests.A), HTTP trigger (Func.Tests.B), HTTP trigger (Func.Tests.A) #2]");
        interaction.Lines[1].Should().Be("SUCCESS: Created function 'Orders' from template 'Func.Tests.C'.");
    }

    [Fact]
    public async Task NonInteractive_WithoutTemplate_ListsTemplates()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Timer", "C#", name: "Timer", shortName: "timer");
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();

        int exitCode = await RunAsync(CreateCommand(interaction), "--non-interactive", "--name", "Orders");

        exitCode.Should().Be(1);
        interaction.Lines.Should().Equal(
            "ERROR: Specify a function template, for example 'func new http'. Available templates: http, timer.");
    }

    [Fact]
    public async Task BlankPromptedName_PromptsAgain()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new(inputs: ["  ", "Orders"]);

        int exitCode = await RunTemplateAsync(CreateCommand(interaction), "http", "--name", " ");

        exitCode.Should().Be(0, interaction.AllOutput);
        interaction.Lines.Should().Equal(
            "INPUT: Function name (default: HttpFunction)",
            "WARNING: The function name cannot be blank.",
            "INPUT: Function name (default: HttpFunction)",
            $"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'.",
            "  ./Orders.cs");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task BlankName_WhenPromptingUnavailable_Fails(string? name)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        string[] args = name is null ? [] : ["--name", name];

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", args);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: Specify a function name with --name when prompting is unavailable.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task JsonFormat_WithoutPostActions_WritesOneSuccessDocument()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();

        int exitCode = await RunTemplateAsync(CreateCommand(interaction), "http", "--format", "JSON", "--name", "Orders");

        exitCode.Should().Be(0, interaction.AllOutput);
        string line = interaction.Lines.Should().ContainSingle().Subject;
        line.Should().StartWith("JSON: ");
        using var document = JsonDocument.Parse(line["JSON: ".Length..]);
        JsonElement root = document.RootElement;
        root.EnumerateObject().Select(property => property.Name).Should().Equal(
            "success", "exit_code", "template", "name", "language", "output_path", "files", "post_action_status");
        root.GetProperty("success").GetBoolean().Should().BeTrue();
        root.GetProperty("exit_code").GetInt32().Should().Be(0);
        root.GetProperty("post_action_status").GetString().Should().Be("success");
        root.GetProperty("template").GetString().Should().Be(CSharpHttp);
        root.GetProperty("name").GetString().Should().Be("Orders");
        root.GetProperty("language").GetString().Should().Be("csharp");
        root.GetProperty("output_path").GetString().Should().Be(_project);
        root.GetProperty("files").EnumerateArray().Select(file => file.GetString()).Should().Equal("./Orders.cs");
    }

    [Fact]
    public async Task JsonFormat_NeverPrompts()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();

        int exitCode = await RunTemplateAsync(CreateCommand(interaction), "http", "--format", "json");

        exitCode.Should().Be(1);
        interaction.Lines.Should().Equal("ERROR: Specify a function name with --name when prompting is unavailable.");
    }

    [Theory]
    [InlineData("http")]
    [InlineData("other")]
    public async Task MalformedHostConfiguration_FailsWithoutWriting(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", hostJson: "{ not json");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Other", "C#", shortName: "other");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle().Which.Should()
            .StartWith($"ERROR: Invalid host configuration for template '{CSharpHttp}'");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task MalformedHostConfiguration_InAnotherLanguage_DoesNotBlockCreation()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteFunctionTemplate(_packages, FSharpHttp, "F#", hostJson: "{ not json");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
    }

    [Theory]
    [InlineData("--auth-level")]
    [InlineData("-a")]
    public async Task TemplateOption_IsBoundToSelectedTemplate(string option)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", option, "Anonymous", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Anonymous }");
    }

    [Theory]
    [InlineData(
        "Unrecognized option '--does-not-exist'. Options for template 'Func.Tests.Http.CSharp': --auth-level (-a).",
        "--does-not-exist", "value")]
    [InlineData("Unrecognized option '-name'. Options for template 'Func.Tests.Http.CSharp': --auth-level (-a).", "-name", "ttpt")]
    [InlineData("Unrecognized argument 'extra'. Specify the project path before template options.", "extra")]
    public async Task UnrecognizedToken_FailsWithoutWriting(string expectedError, params string[] args)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", ["--name", "Orders", .. args]);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal($"ERROR: {expectedError}");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task TemplateWithoutOptions_RejectsOptionWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", hostJson: "{}");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", "--auth-level", "Anonymous");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: Unrecognized option '--auth-level'. Template 'Func.Tests.Http.CSharp' has no options.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task TemplateWithoutOptions_CreatesFunctionWithTemplateDefaults()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", hostJson: "{}");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
    }

    [Fact]
    public async Task TemplateOption_WrongType_FailsWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", authLevelDataType: "integer");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", "--auth-level", "Anonymous");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: Invalid value 'Anonymous' for option '--auth-level'.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task TemplateOption_RedefiningBuiltInOption_FailsWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(
            _packages, CSharpHttp, "C#", hostJson: """{"symbolInfo":{"AuthLevel":{"longName":"name"}}}""");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            "ERROR: Template 'Func.Tests.Http.CSharp' has func.host.json option '--name' "
                + "that conflicts with a built-in option.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task InvalidForce_AfterTemplateOption_DoesNotAuthorizeOverwrite()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        string file = Path.Combine(_project, "Orders.cs");
        File.WriteAllText(file, "existing");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", "--auth-level", "--force=garbage");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: Invalid value 'garbage' for option '--force'. Expected 'true' or 'false'.");
        File.ReadAllText(file).Should().Be("existing");
    }

    [Theory]
    [InlineData("--auth-level")]
    [InlineData("-a")]
    public async Task EmptyChoiceValue_IsPassedToTemplateEngine(string option)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", authLevelChoices: ["Anonymous", "Function", "Admin"]);
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", option, "", "--non-interactive");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders {  }");
        File.ReadAllText(Path.Combine(_project, ".func", "config.json")).Should().Be("{}");
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("Bogus")]
    public async Task InvalidChoiceValue_ListsValidValuesWithoutWriting(string value)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", authLevelChoices: ["Anonymous", "Function", "Admin"]);
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", "--auth-level", value);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: Invalid value '{value}' for option '--auth-level'. Valid values: Anonymous, Function, Admin.");
        AssertOnlyProjectConfig();
        File.ReadAllText(Path.Combine(_project, ".func", "config.json")).Should().Be("{}");
    }

    [Fact]
    public async Task ExistingFile_WithoutForce_FailsWithoutChangingProject()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        File.WriteAllText(Path.Combine(_project, "Orders.cs"), "existing");
        File.WriteAllText(Path.Combine(_project, "keep.txt"), "keep");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            "ERROR: Cannot create function 'Orders' because these files already exist: ./Orders.cs. "
                + "Use --force to overwrite them.");
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("existing");
        File.ReadAllText(Path.Combine(_project, "keep.txt")).Should().Be("keep");
        Directory.EnumerateFileSystemEntries(_project).Should().HaveCount(3);
    }

    [Fact]
    public async Task ExistingFile_WithForce_OverwritesOnlyTemplateFiles()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        File.WriteAllText(Path.Combine(_project, "Orders.cs"), "existing");
        File.WriteAllText(Path.Combine(_project, "keep.txt"), "keep");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", "--force");

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        File.ReadAllText(Path.Combine(_project, "keep.txt")).Should().Be("keep");
        Directory.EnumerateFileSystemEntries(_project).Should().HaveCount(3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JsonFormat_PostActions_ReportsOverallResultAndCreatedFiles(bool succeeds)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: _postActionId);
        await InstallAsync();
        ResolveProject();
        ICorePostActionProcessor processor = CreatePostActionProcessor(succeeds);

        int exitCode = await RunTemplateAsync(
            CreateCommand(templaterFactory: CreatePostActionTemplaterFactory(processor)),
            "http", "--format", "json", "--name", "Orders");

        exitCode.Should().Be(succeeds ? 0 : 1, _interaction.AllOutput);
        using var document = JsonDocument.Parse(
            _interaction.Lines.Single(line => line.StartsWith("JSON: ", StringComparison.Ordinal))[6..]);
        document.RootElement.GetProperty("success").GetBoolean().Should().Be(succeeds);
        document.RootElement.GetProperty("exit_code").GetInt32().Should().Be(exitCode);
        document.RootElement.GetProperty("post_action_status").GetString()
            .Should().Be(succeeds ? "success" : "failure");
        document.RootElement.GetProperty("files").EnumerateArray().Select(file => file.GetString())
            .Should().Equal("./Orders.cs");
        if (succeeds)
        {
            document.RootElement.TryGetProperty("error", out _).Should().BeFalse();
        }
        else
        {
            document.RootElement.EnumerateObject().Select(property => property.Name)
                .Should().StartWith(["success", "exit_code", "error"]);
            document.RootElement.GetProperty("error").GetString()
                .Should().Be("Function 'Orders' was created, but its post-creation actions did not complete.");
        }

        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        await processor.Received(1).ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Success", "success")]
    [InlineData("Failure", "failure")]
    [InlineData("Cancelled", "cancelled")]
    [InlineData("Failure, Cancelled", "failure")]
    public void PostActionStatus_IsReportedAsOneValue(string status, string expected)
        => NewCommand.ToPostActionStatusText(Enum.Parse<PostActionExecutionStatus>(status)).Should().Be(expected);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ThrowingPostAction_KeepsFilesAndReportsFailure(bool json, bool processorTimeout)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: _postActionId);
        await InstallAsync();
        ResolveProject();
        ICorePostActionProcessor processor = CreatePostActionProcessor(succeeds: true);
        Exception failure = processorTimeout
            ? new TaskCanceledException("The package feed timed out.")
            : new InvalidOperationException("The package feed is unavailable.");
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(failure));
        List<string> args = ["--name", "Orders"];
        if (json)
        {
            args.AddRange(["--format", "json"]);
        }

        // Only the non-timeout cases pass --verbose, which adds the exception details.
        bool verbose = !processorTimeout;
        if (verbose)
        {
            args.Add("--verbose");
        }

        NewCommand command = CreateCommand(templaterFactory: CreatePostActionTemplaterFactory(processor));
        command.Options.Add(new Option<bool>("--verbose"));
        int exitCode = await RunTemplateAsync(command, "http", [.. args]);

        string expectedError =
            $"Function 'Orders' was created, but its post-creation actions failed: {failure.Message}";
        exitCode.Should().Be(1, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        _interaction.Lines.Should().Contain($"ERROR: {expectedError}");
        string verboseDetail = $"ERROR: {failure.GetType().FullName}: {failure.Message}";
        _interaction.Lines.Count(line => line.StartsWith(verboseDetail, StringComparison.Ordinal))
            .Should().Be(verbose ? 1 : 0);
        command.FailureMessage.Should().Be(expectedError);
        command.JsonResultWritten.Should().Be(json);
        if (json)
        {
            using var document = JsonDocument.Parse(
            _interaction.Lines.Single(line => line.StartsWith("JSON: ", StringComparison.Ordinal))[6..]);
            JsonElement root = document.RootElement;
            root.GetProperty("success").GetBoolean().Should().BeFalse();
            root.GetProperty("exit_code").GetInt32().Should().Be(1);
            root.GetProperty("error").GetString().Should().Be(expectedError);
            root.GetProperty("post_action_status").GetString().Should().Be("failure");
            root.GetProperty("files").EnumerateArray().Select(file => file.GetString()).Should().Equal("./Orders.cs");
        }
        else
        {
            _interaction.Lines.Should().NotContain(line => line.StartsWith("JSON: ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task PostAction_WithNoRegisteredProcessor_ReportsActionAndLeavesCreatedFile()
    {
        Guid packageAdd = new("B17581D1-C5C9-4489-8F0A-004BE667B814");
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: packageAdd);
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(templaterFactory: CreatePostActionTemplaterFactory()),
            "http", "--name", "Orders");

        exitCode.Should().Be(1);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        _interaction.Lines.Should().Contain($"ERROR: Post action '{packageAdd}' is not supported.")
            .And.Contain("Manual instructions: Register the function manually.")
            .And.EndWith("ERROR: Function 'Orders' was created, but its post-creation actions did not complete.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringPostAction_PropagatesAfterFileCreation(bool processorThrows)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: _postActionId);
        await InstallAsync();
        ResolveProject();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ICorePostActionProcessor processor = CreatePostActionProcessor(succeeds: true);
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            cancellation.Cancel();
            CancellationToken token = call.Arg<CancellationToken>();
            token.IsCancellationRequested.Should().BeTrue();
            if (processorThrows)
            {
                token.ThrowIfCancellationRequested();
            }

            return true;
        });
        NewCommand command = CreateCommand(templaterFactory: CreatePostActionTemplaterFactory(processor));

        Func<Task> invoke = () => command
            .Parse(["http", _project, "--name", "Orders"], _parserConfiguration)
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await invoke.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostActions_AreDispatchedAfterCreation(bool succeeds)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: _postActionId);
        await InstallAsync();
        ResolveProject();
        ICorePostActionProcessor processor = CreatePostActionProcessor(succeeds);

        int exitCode = await RunTemplateAsync(
            CreateCommand(templaterFactory: CreatePostActionTemplaterFactory(processor)),
            "http", "--name", "Orders");

        exitCode.Should().Be(succeeds ? 0 : 1, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        _interaction.Lines.Should().Contain("Processing post-creation actions...");
        await processor.Received(1).ProcessAsync(
            Arg.Is<EnginePostActionContext>(context => context.Action.ActionId == _postActionId),
            Arg.Any<CancellationToken>());
        if (succeeds)
        {
            _interaction.Lines.Should().NotContain(line => line.StartsWith("ERROR:", StringComparison.Ordinal))
                .And.EndWith([$"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'.", "  ./Orders.cs"]);
        }
        else
        {
            _interaction.Lines.Should().NotContain(line => line.StartsWith("SUCCESS:", StringComparison.Ordinal));
            _interaction.Lines.Should().Contain("ERROR: Post action failed.")
                .And.EndWith("ERROR: Function 'Orders' was created, but its post-creation actions did not complete.");
        }
    }

    [Theory]
    [InlineData("--non-interactive")]
    [InlineData("--format", "json")]
    public async Task RunScript_NonPromptingOptionsDeclineEvenOnInteractiveConsole(params string[] options)
    {
        Guid actionId = PostActionDispatcher.RunScriptActionId;
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: actionId);
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();
        ICorePostActionProcessor processor = CreatePostActionProcessor(succeeds: true);
        processor.Id.Returns(actionId);
        NewCommand command = CreateCommand(interaction, CreatePostActionTemplaterFactory(processor, interaction));

        int exitCode = await RunTemplateAsync(command, "http", ["--name", "Orders", .. options]);

        interaction.Lines.Should().NotContain(line => line.StartsWith("CONFIRM:", StringComparison.Ordinal));
        await processor.DidNotReceiveWithAnyArgs().ProcessAsync(default!, TestContext.Current.CancellationToken);
        exitCode.Should().Be(1);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        if (options.Contains("json"))
        {
            string json = interaction.Lines.Single(line => line.StartsWith("JSON: ", StringComparison.Ordinal))[6..];
            using var document = JsonDocument.Parse(json);
            document.RootElement.GetProperty("post_action_status").GetString().Should().Be("cancelled");
        }
    }

    [Theory]
    [InlineData("node", "JavaScript", "v4", "v4", false)]
    [InlineData("python", "Python", "v2", "v2", false)]
    [InlineData("node", "JavaScript", "v3", "v4", false)]
    [InlineData("node", "JavaScript", "v3", "v4", true)]
    public async Task Constraints_UseRecordedModelBeforeCreating(
        string stack, string language, string recorded, string required, bool force)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Timer", language, shortName: "timer",
            constraints: $$"""{ "model": { "type": "func-stack", "args": { "name": "{{stack}}", "attributes": { "programmingModel": "{{required}}" } } } }""");
        await InstallAsync();
        ResolveProject(language, new TestStack(stack, language));
        _configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings(HasProjectConfig: true)
        {
            Attributes = new Dictionary<string, string> { ["programmingModel"] = recorded },
        });
        File.WriteAllText(Path.Combine(_project, "keep.txt"), "preserve");
        Dictionary<string, byte[]> before = Directory.GetFiles(_project, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);

        string[] forceOptions = force ? ["--force"] : [];
        int exitCode = await RunTemplateAsync(CreateCommand(), "timer", ["--name", "Clock", "--non-interactive", .. forceOptions]);

        if (recorded == required)
        {
            exitCode.Should().Be(0, _interaction.AllOutput);
            File.ReadAllText(Path.Combine(_project, "Clock.cs")).Should().Be("class Clock { Function }");
            _configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings(HasProjectConfig: true)
            {
                Attributes = new Dictionary<string, string> { ["programmingModel"] = "other" },
            });

            int refused = await RunTemplateAsync(CreateCommand(), "timer", "--name", "Refused", "--non-interactive");

            refused.Should().Be(1);
            _interaction.Lines.Last().Should().Contain("func-stack (Restricted)");
            Directory.GetFiles(_project, "*", SearchOption.AllDirectories)
                .Should().BeEquivalentTo(before.Keys.Append(Path.Combine(_project, "Clock.cs")));
        }
        else
        {
            exitCode.Should().Be(1);
            _interaction.Lines.Should().ContainSingle().Which.Should().Contain("func-stack (Restricted)")
                .And.Contain($"'programmingModel' = '{required}'").And.Contain($"has '{recorded}'")
                .And.NotContain("Report this to the template author");
            Directory.GetFiles(_project, "*", SearchOption.AllDirectories).Should().BeEquivalentTo(before.Keys);
        }

        foreach ((string path, byte[] bytes) in before)
        {
            File.ReadAllBytes(path).Should().Equal(bytes);
        }
    }

    [Theory]
    [InlineData("unknown", "Report this to the template author.")]
    [InlineData("missing", "add \"programmingModel\": \"v4\"")]
    [InlineData("malformed", "Report this to the template author.")]
    public async Task Constraints_NotEvaluated_ReportsGuidanceBeforePrompting(string kind, string guidance)
    {
        string constraint = kind switch
        {
            "unknown" => """{"rule":{"type":"not-registered"}}""",
            "missing" => """{"rule":{"type":"func-stack","args":{"name":"node","attributes":{"programmingModel":"v4"}}}}""",
            _ => """{"rule":{"type":"func-stack","args":{}}}""",
        };
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Timer", "JavaScript", shortName: "timer", constraints: constraint);
        await InstallAsync();
        ResolveProject("JavaScript", new TestStack("node", "JavaScript"));
        ScriptedInteractionService interaction = new();

        int exitCode = await RunTemplateAsync(CreateCommand(interaction), "timer");

        exitCode.Should().Be(1);
        interaction.Lines.Should().ContainSingle().Which.Should().StartWith("ERROR: Template 'Func.Tests.Timer':")
            .And.Contain("(NotEvaluated)").And.Contain(guidance);
        if (kind == "missing")
        {
            interaction.AllOutput.Should().NotContain("Report this to the template author.");
        }

        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Constraints_OsMismatch_IsRefusedBeforeNamePromptOrWrites(bool force)
    {
        string os = OperatingSystem.IsWindows() ? "Linux" : "Windows";
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#",
            constraints: $$"""{ "platform": { "type": "os", "args": "{{os}}" } }""");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();

        int exitCode = await RunTemplateAsync(CreateCommand(interaction), "http", force ? ["--force"] : []);

        exitCode.Should().Be(1);
        interaction.Lines.Should().ContainSingle().Which.Should().Contain("os (Restricted)")
            .And.ContainEquivalentOf(os).And.NotContain("Report this to the template author.");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData("picker")]
    [InlineData("list")]
    [InlineData("missing-reference")]
    [InlineData("unknown-picker")]
    public async Task Constraints_Discovery_UsesNativeFiltersButDoesNotAuthorizeUnknownConstraints(string mode)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Available", "C#", name: "Available", shortName: "available");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Unknown", "C#", name: "Unknown", shortName: "unknown",
            constraints: """{"rule":{"type":"not-registered"}}""");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Restricted", "C#", shortName: "restricted",
            constraints: """{"rule":{"type":"func-stack","args":{"name":"node"}}}""");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.MissingFact", "C#", shortName: "missing-fact",
            constraints: """{"rule":{"type":"func-stack","args":{"name":"dotnet","attributes":{"model":"v1"}}}}""");
        string os = OperatingSystem.IsWindows() ? "Linux" : "Windows";
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.OtherOs", "C#", shortName: "other-os",
            constraints: $$"""{ "platform": { "type": "os", "args": "{{os}}" } }""");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new(selections: [mode == "unknown-picker" ? "Unknown" : "Available"]);
        NewCommand command = CreateCommand(interaction);

        int exitCode = mode == "missing-reference"
            ? await RunTemplateAsync(command, "not-installed", "--non-interactive")
            : await RunAsync(command, mode == "list" ? ["--non-interactive"] : ["--name", "Orders"]);

        if (mode is "picker" or "unknown-picker")
        {
            interaction.Lines[0].Should().Be("SELECT: Select a template [Available, Unknown]");
            exitCode.Should().Be(mode == "picker" ? 0 : 1);
            if (mode == "unknown-picker")
            {
                interaction.Lines.Should().HaveCount(2);
                interaction.Lines[1].Should().Contain("(NotEvaluated)").And.Contain("Report this to the template author.");
                AssertOnlyProjectConfig();
            }
        }
        else
        {
            exitCode.Should().Be(1);
            interaction.Lines.Should().ContainSingle().Which.Should().EndWith(mode == "list"
                ? "Available templates: available, unknown."
                : "Available templates: Func.Tests.Available, Func.Tests.Unknown.");
            AssertOnlyProjectConfig();
        }
    }

    [Fact]
    public async Task Constraints_InvalidSavedAttributes_FailEvenWhenLanguageWasDetected()
    {
        ResolveProject();
        _configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings(HasProjectConfig: true)
        {
            AttributesReadError = "Invalid stack.attributes in .func/config.json.",
        });
        ScriptedInteractionService interaction = new();

        int exitCode = await RunAsync(CreateCommand(interaction));

        exitCode.Should().Be(1);
        interaction.Lines.Should().Equal("ERROR: Invalid stack.attributes in .func/config.json.");
        AssertOnlyProjectConfig();
    }

    private NewCommand CreateCommand(IInteractionService? interaction = null, ITemplaterFactory? templaterFactory = null)
        => new(
            interaction ?? _interaction,
            _projectResolver,
            templaterFactory ?? TemplateFixtures.CreateTemplaterFactory(_home,
                [CreateComponent(typeof(ITemplateConstraintFactory), new FuncStackConstraintFactory())]),
            _configuration);

    private async Task InstallAsync(bool includeBasicPackage = false)
    {
        string settingsLocation = Path.Combine(_home, "templates");
        await TemplateFixtures.InstallAsync(_packages, settingsLocation);
        if (includeBasicPackage)
        {
            await TemplateFixtures.InstallAsync(TemplateFixtures.WriteBasicPackage(_root), settingsLocation);
        }
    }

    private void ResolveProject(string? language = "C#", TestStack? stack = null)
    {
        WriteProjectConfig();
        stack ??= new TestStack("dotnet", "C#", "F#");
        LanguageDescriptor? descriptor = language is null
            ? null
            : stack.SupportedLanguages.Single(l => l.DisplayName == language);
        _projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>())
            .Returns(ProjectResolutionResults.Resolved(
                new StubFunctionsProject(_project, stack, descriptor), "Test project."));
    }

    private void WriteProjectConfig()
    {
        Directory.CreateDirectory(Path.Combine(_project, ".func"));
        File.WriteAllText(Path.Combine(_project, ".func", "config.json"), "{}");
    }

    private void AssertOnlyProjectConfig()
        => Directory.EnumerateFiles(_project, "*", SearchOption.AllDirectories)
            .Should().Equal(Path.Combine(_project, ".func", "config.json"));

    private Task<int> RunAsync(NewCommand command, params string[] args) => InvokeAsync(command, [_project, .. args]);

    private Task<int> RunTemplateAsync(NewCommand command, string template, params string[] args)
        => InvokeAsync(command, [template, _project, .. args]);

    private static Task<int> InvokeAsync(NewCommand command, string[] args)
        => command.Parse(args, _parserConfiguration).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

    private static ICorePostActionProcessor CreatePostActionProcessor(bool succeeds)
    {
        ICorePostActionProcessor processor = Substitute.For<ICorePostActionProcessor>();
        processor.Id.Returns(_postActionId);
        processor.ProcessAsync(Arg.Any<EnginePostActionContext>(), Arg.Any<CancellationToken>()).Returns(succeeds);
        return processor;
    }

    private TemplaterFactory CreatePostActionTemplaterFactory(ICorePostActionProcessor? processor = null, IInteractionService? interaction = null)
    {
        interaction ??= _interaction;
        List<ICoreTemplateComponent> components =
            [CreateComponent(typeof(PostActionDispatcher), new PostActionDispatcher(interaction))];
        if (processor is not null)
        {
            components.Add(CreateComponent(typeof(ICorePostActionProcessor), processor));
        }

        return new(
            new CliConfigurationPathsOptions(_home), new FuncTemplateComponentsProvider(components, [], interaction));
    }

    private static ICoreTemplateComponent CreateComponent(Type interfaceType, IIdentifiedComponent instance)
    {
        ICoreTemplateComponent component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(interfaceType);
        component.Instance.Returns(instance);
        return component;
    }

    private sealed class ScriptedInteractionService(IEnumerable<string>? inputs = null, IEnumerable<string>? selections = null)
        : TestInteractionService
    {
        private readonly Queue<string> _inputs = new(inputs ?? []);
        private readonly Queue<string> _selections = new(selections ?? []);

        public override bool IsInteractive => true;

        public override async Task<string> PromptForSelectionAsync(
            string title, IEnumerable<string> choices, CancellationToken cancellationToken = default)
        {
            string selected = await base.PromptForSelectionAsync(title, choices, cancellationToken);
            return _selections.TryDequeue(out string? scripted) ? scripted : selected;
        }

        public override async Task<string> PromptForInputAsync(
            string prompt, string? defaultValue = null, CancellationToken cancellationToken = default)
        {
            string value = await base.PromptForInputAsync(prompt, defaultValue, cancellationToken);
            return _inputs.TryDequeue(out string? scripted) ? scripted : value;
        }
    }

    private sealed class StubFunctionsProject(string directory, IProjectStack stack, LanguageDescriptor? language)
        : FunctionsProject
    {
        public override WorkingDirectory WorkingDirectory { get; } = WorkingDirectory.FromExplicit(directory);

        public override IProjectStack Stack { get; } = stack;

        public override LanguageDescriptor? Language { get; } = language;

        public override bool SupportsExtensionBundles => false;

        public override FunctionsWorkerReference WorkerReference { get; } =
            FunctionsWorkerReference.FromWorkload(stack.Descriptor.Identifier);
    }

    private sealed class TestStack(string stack, params string[] languages) : IProjectStack
    {
        public StackDescriptor Descriptor { get; } = new(stack, stack, stack);

        public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } =
            [.. languages.Select(l => new LanguageDescriptor(l.ToLowerInvariant().Replace("#", "sharp"), l))];
    }
}
