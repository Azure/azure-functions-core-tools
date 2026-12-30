// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Invocation;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Constraints;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Tests.Console;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Workers;
using Azure.Functions.Cli.Workloads;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Orchestrator.RunnableProjects.Abstractions;
using NSubstitute;
using IDirectory = Azure.Functions.Cli.IO.IDirectory;
using SystemFileSystem = Azure.Functions.Cli.IO.SystemFileSystem;

namespace Azure.Functions.Cli.Tests.Commands.New;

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
    private readonly Cli.IO.IFileSystem _fileSystem = Substitute.For<Cli.IO.IFileSystem>();

    public NewCommandTests()
    {
        _home = Path.Combine(_root, "home");
        _packages = Path.Combine(_root, "templates");
        _project = Path.Combine(_root, "project");
        Directory.CreateDirectory(_project);
        _configuration.Read(Arg.Any<DirectoryInfo>()).Returns(new ProjectStackSettings(HasProjectConfig: true));

        // Run as if the user invoked the command from the project folder.
        SystemFileSystem system = new();
        _fileSystem.CurrentDirectory.Returns(system.GetDirectory(_project));
        _fileSystem.GetDirectory(Arg.Any<string>()).Returns(call => system.GetDirectory(call.Arg<string>()));
        _fileSystem.GetFile(Arg.Any<string>()).Returns(call => system.GetFile(call.Arg<string>()));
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
            .Contain(["--output", "--name", "--force", "--non-interactive", "--language", "--stack"])
            .And.NotContain(["--template", "--list", "--format"]);
        command.Options.Should().ContainSingle(option => option.Name == "--force").Which.Hidden.Should().BeTrue();
    }

    [Fact]
    public void NewCommand_HasTemplateArgument()
    {
        NewCommand command = CreateCommand();

        command.Arguments.Select(argument => argument.Name).Should().Equal("template");
    }

    [Fact]
    public async Task NewCommand_HelpShowsCommandAndTemplateUsageForms()
    {
        int exitCode = await InvokeWithParserAsync("new", "-?");

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should()
            .Contain("azfunc new <command> [arguments] [options]")
            .And.Contain("azfunc new <template> [options]")
            .And.NotContain("azfunc new [template] <command>");
    }

    [Theory]
    [InlineData("new template", false)]
    [InlineData("new create template", false)]
    [InlineData("new app", true)]
    public void StackOption_ShortFormOnlyBindsForApp(string commandLine, bool supportsShortForm)
    {
        var root = TestParser.CreateRoot(_interaction);

        var shortForm = root.Parse($"{commandLine} -s python");
        var longForm = root.Parse($"{commandLine} --stack python");
        var stackOption = longForm.CommandResult.Command.Options.OfType<Option<string?>>().Single(option => option.Name == "--stack");

        shortForm.GetValue(stackOption).Should().Be(supportsShortForm ? "python" : null);
        longForm.GetValue(stackOption).Should().Be("python");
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
    [InlineData("appTemplateHandler")]
    [InlineData("catalog")]
    [InlineData("fileSystem")]
    public void NewCreateCommand_NullDependency_Throws(string parameterName)
    {
        Action act = () => _ = new NewCreateCommand(
            parameterName == "interaction" ? null! : _interaction,
            parameterName == "projectResolver" ? null! : _projectResolver,
            parameterName == "templaterFactory" ? null! : TemplateFixtures.CreateTemplaterFactory(_home),
            parameterName == "configuration" ? null! : _configuration,
            parameterName == "appTemplateHandler" ? null! : CreateAppTemplateHandler(_interaction, TemplateFixtures.CreateTemplaterFactory(_home)),
            parameterName == "catalog" ? null! : new InstalledProjectStackCatalog([]),
            parameterName == "fileSystem" ? null! : new SystemFileSystem());

        act.Should().Throw<ArgumentNullException>().WithParameterName(parameterName);
    }

    [Fact]
    public void NewCommand_RegistersSubcommandsInOrder()
    {
        NewCommand command = CreateCommand();

        command.Subcommands.Select(subcommand => subcommand.Name).Should()
            .Equal("app", "create", "list", "search", "details", "install", "uninstall", "update");
    }

    [Theory]
    [InlineData("--output", false)]
    [InlineData("-o", false)]
    [InlineData("--output", true)]
    public async Task Output_SelectsProjectDirectory(string option, bool afterName)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        string[] args = afterName
            ? ["http", "--name", "Orders", option, _project]
            : ["http", option, _project, "--name", "Orders"];

        int exitCode = await InvokeAsync(CreateCommand(), args);

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        await _projectResolver.Received(1).ResolveProjectAsync(
            Arg.Is<ProjectResolutionContext>(context => context.WorkingDirectory.Info.FullName == _project),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("list")]
    [InlineData("app")]
    public async Task SubcommandName_AsOptionValue_IsNotTreatedAsSubcommand(string functionName)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await InvokeAsync(CreateCommand(), ["http", "--output", _project, "--name", functionName]);

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.Exists(Path.Combine(_project, $"{functionName}.cs")).Should().BeTrue();
    }

    [Theory]
    [InlineData("list")]
    [InlineData("update")]
    public async Task SubcommandName_AsTemplateOptionValue_DoesNotDispatchSubcommand(string value)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(_interaction, collection =>
        {
            collection.AddSingleton(_projectResolver);
            collection.AddSingleton(_configuration);
            collection.AddSingleton(TemplateFixtures.CreateTemplaterFactory(_home));
        });
        var root = Parser.CreateCommand(services);
        ParseResult parseResult = Parser.Parse(root,
            ["new", "http", "--auth-level", value, "--output", _project, "--name", "Orders"]);

        int exitCode = await parseResult.InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be($"class Orders {{ {value} }}");
        Parser.Parse(root, ["new", "list", "--format", "json"]).CommandResult.Command.Should().BeOfType<NewListCommand>();
    }

    [Fact]
    public async Task Create_UsesAppAsLiteralItemTemplateName()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", shortName: "app");
        await InstallAsync();
        ResolveProject();

        int exitCode = await InvokeAsync(CreateCommand(), ["create", "app", "--output", _project, "--name", "Orders"]);

        exitCode.Should().Be(0, _interaction.AllOutput);
        File.Exists(Path.Combine(_project, "Orders.cs")).Should().BeTrue();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Output_KeepsRequestedDestinationSeparateFromNearestProjectRoot(bool nested, bool exists)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject(language: null);
        Directory.CreateDirectory(Path.Combine(_root, ".func"));
        File.WriteAllText(Path.Combine(_root, ".func", "config.json"), "{}");
        _configuration.Read(Arg.Is<DirectoryInfo>(directory => directory.FullName == _project))
            .Returns(new ProjectStackSettings(HasProjectConfig: true, Language: "csharp"));
        string destination = nested ? Path.Combine(_project, "src", "functions") : _project;
        if (exists)
        {
            Directory.CreateDirectory(destination);
        }

        string suppliedPath = Path.Combine(destination, ".");
        TemplateEngineContext? capturedContext = null;
        ITemplaterFactory actualFactory = TemplateFixtures.CreateTemplaterFactory(_home);
        ITemplaterFactory templaterFactory = Substitute.For<ITemplaterFactory>();
        templaterFactory.Create(Arg.Do<TemplateEngineContext>(context => capturedContext = context))
            .Returns(callInfo => actualFactory.Create(callInfo.Arg<TemplateEngineContext>()));
        NewCommand command = CreateCommand(templaterFactory: templaterFactory);

        int exitCode = await InvokeAsync(command, ["http", "--output", suppliedPath, "--name", "Orders"]);

        exitCode.Should().Be(0, _interaction.AllOutput);
        TemplateEngineContext context = capturedContext!;
        context.CommandDirectory.Info.FullName.Should().Be(destination);
        context.CommandDirectory.OriginalPath.Should().Be(suppliedPath);
        context.CommandDirectory.WasExplicit.Should().BeTrue();
        context.Project!.RootDirectory.Info.FullName.Should().Be(_project);
        context.Project.RootDirectory.OriginalPath.Should().Be(nested ? null : suppliedPath);
        context.Project.RootDirectory.WasExplicit.Should().Be(!nested);
        await _projectResolver.Received(1).ResolveProjectAsync(
            Arg.Is<ProjectResolutionContext>(resolution => resolution.WorkingDirectory.Info.FullName == _project),
            Arg.Any<CancellationToken>());
        File.ReadAllText(Path.Combine(destination, "Orders.cs")).Should().Be("class Orders { Function }");
        File.Exists(Path.Combine(_project, "Orders.cs")).Should().Be(!nested);
    }

    [Theory]
    [InlineData("--help", false)]
    [InlineData("-h", false)]
    [InlineData("-?", true)]
    public async Task NamedItemHelp_UsesAncestorProjectWithoutCreatingMissingOutput(string helpOption, bool explicitCreate)
    {
        string shortName = explicitCreate ? "app" : "http";
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", name: "HTTP trigger",
            shortName: shortName, authLevelChoices: ["Anonymous", "Function"],
            postActionId: _postActionId,
            hostJson: """
            {"symbolInfo":{"AuthLevel":{"longName":"auth-level","shortName":"a"}},"usageExamples":["azfunc new http --auth-level Anonymous"]}
            """);
        await InstallAsync();
        ResolveProject();
        string destination = Path.Combine(_project, "src", "functions");
        string[] command = explicitCreate ? ["new", "create"] : ["new"];

        int exitCode = await InvokeWithParserAsync([.. command, shortName, "-o", destination, helpOption]);

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("HTTP trigger").And.Contain("Template Options").And.Contain("--auth-level")
            .And.Contain("Choices: Anonymous, Function. Default: Function.")
            .And.Contain("Examples").And.Contain("azfunc new http --auth-level Anonymous").And.NotContain("<command>");
        Directory.Exists(destination).Should().BeFalse();
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task PositionalPath_IsRejectedWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        NewCommand command = CreateCommand();
        command.OutputOption.DefaultValueFactory = _ => WorkingDirectory.FromExplicit(_project);

        int exitCode = await InvokeAsync(command, ["http", _project, "--name", "Orders"]);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal($"ERROR: Unrecognized argument '{_project}'. Specify the template before template options.");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData(".")]
    [InlineData("./app")]
    public async Task PathLikeFirstToken_IsReadAsTemplate(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: No installed template has the name or identity '{reference}' for the project language 'C#'. Run 'azfunc new list' to find installed templates.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task RemovedJsonOption_FailsWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--format", "json", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Unrecognized option '--format'").And.NotContain("JSON:");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task MissingPath_FailsWithoutResolvingProject()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        string missing = Path.Combine(_root, "missing");

        int exitCode = await InvokeAsync(CreateCommand(), ["http", "--output", missing, "--name", "Orders"]);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal($"ERROR: Missing '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}'. "
            + "Run 'azfunc new app' in the project directory first to create a function.");
        await _projectResolver.DidNotReceiveWithAnyArgs()
            .ResolveProjectAsync(default!, TestContext.Current.CancellationToken);
        Directory.Exists(missing).Should().BeFalse();
    }

    [Fact]
    public async Task UnresolvedProject_ReportsResolverMessage()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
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
        _interaction.Lines.Should().Equal($"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'.");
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
            $"ERROR: No installed template has the name or identity '{reference}' for the project language 'C#'. Run 'azfunc new list' to find installed templates.");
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
        _interaction.AllOutput.Should().Contain("No installed template has the name or identity 'http' for the project language 'C#'.");
    }

    [Theory]
    [InlineData("FUNC-TESTS-PROJECT", true)]
    [InlineData(TemplateFixtures.ProjectTemplateIdentity, false)]
    public async Task ProjectTemplateReference_RejectsExistingProject(string reference, bool hasCSharpItem)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, hasCSharpItem ? CSharpHttp : FSharpHttp, hasCSharpItem ? "C#" : "F#");
        TemplateFixtures.WriteListedTemplate(_packages, TemplateFixtures.ProjectTemplateIdentity, "Functions project",
            [TemplateFixtures.ProjectTemplateShortName], language: "C#", type: "project");
        await InstallAsync();
        ResolveProject("C#");

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            "ERROR: A named template cannot be applied to an existing project. Use --output <empty-directory> to create a fresh project, "
                + "or run 'azfunc new app' to adopt or repair an eligible project.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task NullProjectLanguage_UsesSingleLanguageStack()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject(language: null, CreateStack("dotnet", "C#"));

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

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "-l", "fsharp", "--name", "Orders");

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain($"from template '{FSharpHttp}'");
    }

    [Fact]
    public async Task NullProjectLanguage_UnknownConfiguredLanguage_Fails()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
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
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject(language: null, CreateStack(stack, languages));

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: Cannot determine the language of this {stack} project, "
                + "so no function item template can be selected.");
    }

    [Fact]
    public async Task Template_IdentityAndShortNameMatch_IsAmbiguous()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteFunctionTemplate(_packages, "http", "C#", name: "Exact", shortName: "exact");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), " HTTP ", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Multiple templates match 'HTTP':")
            .And.Contain("ROW: [C#, Exact, item, http]")
            .And.Contain("Func.Tests.Http.CSharp");
        AssertOnlyProjectConfig();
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

        int exitCode = await InvokeAsync(CreateCommand(interaction), [.. args, "--output", _project]);

        exitCode.Should().Be(1);
        interaction.Lines.Should().Equal($"ERROR: Unrecognized option '{option}'. Specify the template before template options, "
            + "or run 'azfunc new list' to find installed templates.");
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
    public async Task Template_PartialReference_IsNotAvailable(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: No installed template has the name or identity '{reference}' for the project language 'C#'. Run 'azfunc new list' to find installed templates.");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData("http")]
    [InlineData("HtTp")]
    public async Task Template_AmbiguousShortName_ListsIdentities(string reference)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Azure.Functions.Cli.Func.Tests.B", "C#", name: "http");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Azure.Functions.Cli.Func.Tests.A", "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: Multiple templates match '{reference}':",
            "TABLE: [Language, Name, Type, Identity]",
            "  ROW: [C#, http, item, Azure.Functions.Cli.Func.Tests.B]",
            "  ROW: [C#, HTTP trigger, item, Azure.Functions.Cli.Func.Tests.A]",
            "HINT: Tip: copy an identity from the Identity column and run `azfunc new \"<identity>\"`.");
        AssertOnlyProjectConfig();

        int selectedExitCode = await RunTemplateAsync(CreateCommand(), "Azure.Functions.Cli.Func.Tests.A", "--name", "Orders");

        selectedExitCode.Should().Be(0, _interaction.AllOutput);
        File.Exists(Path.Combine(_project, "Orders.cs")).Should().BeTrue();
    }

    [Fact]
    public async Task NamedItemHelp_LanguageDifferentFromProject_ShowsThatLanguagesTemplate()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", name: "C# HTTP trigger");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Http.FSharp", "F#", name: "F# HTTP trigger");
        await InstallAsync();
        ResolveProject();

        int exitCode = await InvokeWithParserAsync("new", "http", "--language", "F#", "--output", _project, "-?");

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("F# HTTP trigger").And.NotContain("C# HTTP trigger");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task NamedItemHelp_OutsideProject_ShowsTemplate()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", name: "C# HTTP trigger");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Http.FSharp", "F#", name: "F# HTTP trigger");
        await InstallAsync();

        int exitCode = await InvokeWithParserAsync("new", "http", "--language", "F#", "--output", _project, "-?");

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("F# HTTP trigger").And.NotContain("C# HTTP trigger");
        Directory.EnumerateFileSystemEntries(_project).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedTemplateHelp_MissingOutputValue_ReportsParseError(bool useCreateSubcommand)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        string[] args = useCreateSubcommand
            ? ["new", "create", "http", "--help", "--output"]
            : ["new", "http", "--help", "--output"];

        int exitCode = await InvokeWithParserAsync(args);

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("Required argument missing for option: '--output'.");
    }

    [Fact]
    public async Task NamedItemHelp_WithStack_StillFails()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await InvokeWithParserAsync("new", "http", "--stack", "dotnet", "--output", _project, "-?");

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("--stack can only be used when creating a project.");
    }

    [Fact]
    public async Task NamedItemHelp_Ambiguous_ListsMatchingTemplates()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.B", "C#", name: "Other HTTP");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.A", "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await InvokeWithParserAsync("new", "http", "--output", _project, "-?");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            "ERROR: Multiple templates match 'http':",
            "TABLE: [Language, Name, Type, Identity]",
            "  ROW: [C#, HTTP trigger, item, Func.Tests.A]",
            "  ROW: [C#, Other HTTP, item, Func.Tests.B]",
            "HINT: Tip: copy an identity from the Identity column and run `azfunc new \"<identity>\"`.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task NamedProjectHelp_Ambiguous_ListsLanguagesFirstAndSuggestsLanguage()
    {
        TemplateFixtures.WriteListedTemplate(
            _packages, "Azure.Functions.Cli.Node.Project.TypeScript", "Functions project", ["func-proj"],
            language: "TypeScript", type: "project");
        TemplateFixtures.WriteListedTemplate(
            _packages, "Azure.Functions.Cli.DotNet.Project.CSharp", "Functions project", ["func-proj"],
            language: "C#", type: "project");
        await InstallAsync();

        int exitCode = await InvokeWithParserAsync("new", "func-proj", "--output", _project, "-?");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            "ERROR: Multiple templates match 'func-proj':",
            "TABLE: [Language, Name, Type, Identity]",
            "  ROW: [C#, Functions project, project, Azure.Functions.Cli.DotNet.Project.CSharp]",
            "  ROW: [TypeScript, Functions project, project, Azure.Functions.Cli.Node.Project.TypeScript]",
            "HINT: Tip: pass --language <language> to narrow the matches.");
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Template_MatchingProjectAndItem_PromptsOnlyWhenInteractive(bool interactive, int expected)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        TemplateFixtures.WriteListedTemplate(_packages, "Func.Tests.Project", "App", ["http"], language: "C#", type: "project");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new(selections: [$"C#  HTTP trigger (item) ({CSharpHttp})"]);
        string[] args = interactive ? ["http", "--name", "Orders"] : ["http", "--name", "Orders", "--non-interactive"];

        int exitCode = await InvokeAsync(CreateCommand(interaction), [.. args, "--output", _project]);

        exitCode.Should().Be(expected, interaction.AllOutput);
        if (interactive)
        {
            interaction.AllOutput.Should().Contain("SELECT: Multiple templates match 'http'. Select one:")
                .And.Contain("C#  App")
                .And.Contain("C#  HTTP trigger")
                .And.Contain("Func.Tests.Project")
                .And.Contain(CSharpHttp);
        }
        else
        {
            interaction.AllOutput.Should().Contain("Multiple templates match 'http'");
        }
        interaction.AllOutput.Should().Contain(interactive
            ? "Tip: run 'azfunc new details <template>' to see full template identities."
            : "Tip: copy an identity from the Identity column and run `azfunc new \"<identity>\"`.");
        File.Exists(Path.Combine(_project, "Orders.cs")).Should().Be(interactive);
    }

    [Fact]
    public async Task NamedTemplate_Interactive_PromptsForName()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();

        int exitCode = await RunTemplateAsync(CreateCommand(interaction), "http");

        exitCode.Should().Be(0, interaction.AllOutput);
        interaction.Lines.Should().Equal(
            "INPUT: Function name (default: HttpFunction)",
            $"SUCCESS: Created function 'HttpFunction' from template '{CSharpHttp}'.");
    }

    [Fact]
    public async Task BareCommand_ShowsSameLimitedOverviewWithOrWithoutOutput()
    {
        WriteHiddenTemplate();
        for (int i = 0; i < 8; i++)
        {
            TemplateFixtures.WriteFunctionTemplate(
                _packages, $"Func.Tests.Overview{i}", "C#", name: $"Example {i}", shortName: $"example{i}");
        }

        // The project templates sort after the row cap, and share their usable short name.
        TemplateFixtures.WriteListedTemplate(
            _packages, "Func.Tests.ZetaProject.CSharp", "Zeta project", ["list", "zeta-proj"], language: "C#", type: "project");
        TemplateFixtures.WriteListedTemplate(
            _packages, "Func.Tests.ZetaProject.FSharp", "Zeta project", ["zeta-proj"], language: "F#", type: "project");

        await InstallAsync();
        ScriptedInteractionService withOutput = new();
        string destination = Path.Combine(_root, "missing");

        int bareExit = await InvokeAsync(CreateCommand(_interaction), []);
        int outputExit = await InvokeAsync(CreateCommand(withOutput), ["-o", destination]);

        bareExit.Should().Be(0);
        outputExit.Should().Be(0);
        withOutput.Lines.Should().Equal(_interaction.Lines);
        _interaction.Lines.Count(line => line.StartsWith("  ROW:", StringComparison.Ordinal)).Should().Be(6);
        _interaction.Lines.Should().ContainInOrder(
            "HINT: Create from a specific template outside any existing Functions project.",
            "  azfunc new zeta-proj --language C# --output <new-or-empty-directory>",
            "HINT: Add an item inside an initialized project using that language.",
            "  azfunc new example0 --language C#");
        _interaction.AllOutput.Should().NotContain("Hidden trigger").And.NotContain("Example 6")
            .And.NotContain("Zeta project").And.NotContain("INPUT:");
        await _projectResolver.DidNotReceiveWithAnyArgs().ResolveProjectAsync(default!, TestContext.Current.CancellationToken);
        Directory.Exists(destination).Should().BeFalse();
    }

    [Fact]
    public async Task BareCommand_AliasAlsoMatchesHiddenTemplateInSameLanguage_ShowsPlaceholder()
    {
        TemplateFixtures.WriteListedTemplate(
            _packages, "Func.Tests.Project", "Example project", ["example"], language: "C#", type: "project");
        TemplateFixtures.WriteFunctionTemplate(
            _packages, "Func.Tests.Hidden", "C#", name: "example", shortName: "hidden", hostJson: """{"isHidden":true}""");
        await InstallAsync();

        int exitCode = await InvokeAsync(CreateCommand(_interaction), []);

        exitCode.Should().Be(0);
        _interaction.AllOutput.Should().Contain("azfunc new <project-template> --language <language> --output <new-or-empty-directory>")
            .And.NotContain("azfunc new example --language C#");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BareCommand_WithoutAvailableExamples_ShowsStaticGuidance(bool unreadable)
    {
        ScriptedInteractionService interaction = new();
        ITemplaterFactory factory = TemplateFixtures.CreateTemplaterFactory(_home);
        if (unreadable)
        {
            factory = Substitute.For<ITemplaterFactory>();
            factory.CreateForCheckOnly(Arg.Any<TemplateEngineContext>()).Returns(_ => throw new IOException("Template data unavailable."));
        }

        int exitCode = await InvokeAsync(CreateCommand(interaction, factory), []);

        exitCode.Should().Be(0);
        interaction.AllOutput.Should().Contain("azfunc new <project-template> --language <language> --output <new-or-empty-directory>")
            .And.Contain("azfunc new <item-template> --language <language>")
            .And.Contain("azfunc new <template> --help")
            .And.Contain("azfunc new list").And.Contain("azfunc new search <term>").And.Contain("azfunc new --help");
        if (!unreadable)
        {
            interaction.AllOutput.Should().Contain("Install templates with 'azfunc workload install <id>' or 'azfunc new install <package-id>'.");
        }

        interaction.AllOutput.Contains("WARNING:", StringComparison.Ordinal).Should().Be(unreadable);
        Directory.Exists(_home).Should().BeFalse();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task WithoutTemplate_FailsWithoutPromptOrDiscovery(bool create, bool nonInteractive, bool existingProject)
    {
        if (existingProject)
        {
            WriteProjectConfig();
        }

        ScriptedInteractionService interaction = new();
        ITemplaterFactory templaterFactory = Substitute.For<ITemplaterFactory>();
        string output = existingProject ? _project : Path.Combine(_root, "missing");
        string[] args = [.. (create ? (string[])["create"] : []), "--output", output,
            .. (nonInteractive ? (string[])["--non-interactive=false"] : ["--name", "Example"])];

        int exitCode = await InvokeAsync(CreateCommand(interaction, templaterFactory), args);

        exitCode.Should().Be(1);
        interaction.Lines.Should().Equal(create
            ? "ERROR: Specify a template name after 'azfunc new create'. Run 'azfunc new list' to find installed templates."
            : "ERROR: Specify a template name after 'azfunc new'. Run 'azfunc new list' to find installed templates.");
        await _projectResolver.DidNotReceiveWithAnyArgs().ResolveProjectAsync(default!, TestContext.Current.CancellationToken);
        templaterFactory.DidNotReceiveWithAnyArgs().Create(default!);
        templaterFactory.DidNotReceiveWithAnyArgs().CreateForCheckOnly(default!);
        if (existingProject)
        {
            AssertOnlyProjectConfig();
        }
        else
        {
            Directory.Exists(output).Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("Func.Tests.Hidden")]
    public async Task HiddenTemplate_ExplicitReference_CreatesFunction(string reference)
    {
        WriteHiddenTemplate();
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), reference, "--name", "Hidden");

        exitCode.Should().Be(0, _interaction.AllOutput);
        _interaction.Lines[0].Should().Be("SUCCESS: Created function 'Hidden' from template 'Func.Tests.Hidden'.");
        File.Exists(Path.Combine(_project, "Hidden.cs")).Should().BeTrue();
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
            $"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'.");
    }

    [Theory]
    [InlineData("--name", "---", false)]
    [InlineData("-n", "123", true)]
    public async Task PythonInvalidExplicitName_FailsWithoutWriting(string option, string name, bool defaultFileExists)
    {
        await InstallPythonTemplatesAsync();
        string fallback = Path.Combine(_project, "functions", "function_http_trigger.py");
        if (defaultFileExists)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            File.WriteAllText(fallback, "existing");
        }

        int exitCode = await RunTemplateAsync(CreateCommand(templaterFactory: CreatePythonTemplaterFactory()),
            "httptrigger", option, name, "--non-interactive");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle().Which.Should().StartWith(
            $"ERROR: '{name}' cannot be used as a function name. Use 2-128 ASCII letters");
        if (defaultFileExists)
        {
            Directory.EnumerateFiles(Path.GetDirectoryName(fallback)!).Should().Equal(fallback);
            File.ReadAllText(fallback).Should().Be("existing");
        }
        else
        {
            AssertOnlyProjectConfig();
        }
    }

    [Fact]
    public async Task PythonInvalidPromptedName_RepromptsAndCreatesFunctionWithValidName()
    {
        await InstallPythonTemplatesAsync();
        ScriptedInteractionService interaction = new(inputs: ["---", "My-Func"]);

        int exitCode = await RunTemplateAsync(CreateCommand(interaction, CreatePythonTemplaterFactory(interaction)), "httptrigger");

        exitCode.Should().Be(0, interaction.AllOutput);
        interaction.Lines.Should().ContainInOrder(
            "INPUT: Function name (default: http_trigger)",
            "WARNING: '---' cannot be used as a function name. Use 2-128 ASCII letters, digits, or underscores. Start with a letter and end with a letter or digit.",
            "INPUT: Function name (default: http_trigger)");
        string functions = Path.Combine(_project, "functions");
        string output = Path.Combine(functions, "function_My_Func.py");
        Directory.EnumerateFiles(functions).Should().Equal(output);
        File.ReadAllText(output).Should().ContainAll("name=\"My_Func\"", "route=\"My_Func\"");
    }

    [Fact]
    public async Task PythonNormalizedName_ReportsCreatedNameAndRejectsCollision()
    {
        await InstallPythonTemplatesAsync();
        NewCommand command = CreateCommand(templaterFactory: CreatePythonTemplaterFactory());

        int created = await RunTemplateAsync(command, "httptrigger", "--name", "1my.-func-", "--non-interactive");
        int collision = await RunTemplateAsync(command, "httptrigger", "--name", "my func", "--non-interactive", "--auth-level", "admin");

        created.Should().Be(0);
        collision.Should().Be(1);
        _interaction.Lines.Where(line => line.Contains("Normalized function name")).Should()
            .ContainSingle().Which.Should().Contain("Normalized function name '1my.-func-' to 'my_func'.");
        _interaction.Lines.Should().Contain(line => line.StartsWith("SUCCESS: Created function 'my_func' from"));
        _interaction.Lines.Should().Contain(line => line.StartsWith("ERROR: Cannot create function 'my_func' because these files already exist"));
        string path = Path.Combine(_project, "functions", "function_my_func.py");
        Directory.EnumerateFiles(Path.GetDirectoryName(path)!).Should().Equal(path);
        File.ReadAllText(path).Should().ContainAll("name=\"my_func\"", "route=\"my_func\"", "func.AuthLevel.FUNCTION");
    }

    [Fact]
    public async Task PythonReservedNormalizedName_ExplainsFailureWithoutWriting()
    {
        await InstallPythonTemplatesAsync();

        int exitCode = await RunTemplateAsync(CreateCommand(templaterFactory: CreatePythonTemplaterFactory()),
            "httptrigger", "--name", "1HOST-", "--non-interactive");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().ContainSingle().Which.Should().Contain("The name 'host' is reserved.");
        AssertOnlyProjectConfig();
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
    public async Task MalformedHostConfiguration_OnSelectedTemplate_FailsWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", hostJson: "{ not json");
        TemplateFixtures.WriteFunctionTemplate(_packages, "Func.Tests.Other", "C#", shortName: "other");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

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
    [InlineData("Unrecognized argument 'extra'. Specify the template before template options.", "extra")]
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplateOption_RedefiningBuiltInOption_FailsWithoutWriting(bool help)
    {
        TemplateFixtures.WriteFunctionTemplate(
            _packages, CSharpHttp, "C#", hostJson: """{"symbolInfo":{"AuthLevel":{"longName":"name"}}}""");
        await InstallAsync();
        ResolveProject();

        int exitCode = help
            ? await InvokeWithParserAsync("new", "http", "--output", _project, "--help")
            : await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders");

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
        _interaction.Lines.Should().Equal("ERROR: The '--force' option of 'azfunc new' is reserved for future use.");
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
            "ERROR: Cannot create function 'Orders' because these files already exist: Orders.cs. "
                + "Choose a different function name or move the existing files.");
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("existing");
        File.ReadAllText(Path.Combine(_project, "keep.txt")).Should().Be("keep");
        Directory.EnumerateFileSystemEntries(_project).Should().HaveCount(3);
    }

    [Fact]
    public async Task ExistingFile_InOutputSubdirectory_ReportsPathRelativeToCurrentDirectory()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        string output = Path.Combine(_project, "Http");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "Orders.cs"), "existing");

        int exitCode = await InvokeAsync(CreateCommand(), ["http", "--output", output, "--name", "Orders"]);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal(
            $"ERROR: Cannot create function 'Orders' because these files already exist: {Path.Combine("Http", "Orders.cs")}. "
                + "Choose a different function name or move the existing files.");
        File.ReadAllText(Path.Combine(output, "Orders.cs")).Should().Be("existing");
    }

    [Theory]
    [InlineData("--force")]
    [InlineData("--force=true")]
    [InlineData("--force=false")]
    public async Task ExistingFile_ForceIsReservedAndLeavesProjectUnchanged(string force)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        File.WriteAllText(Path.Combine(_project, "Orders.cs"), "existing");
        File.WriteAllText(Path.Combine(_project, "keep.txt"), "keep");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", "Orders", force);

        exitCode.Should().Be(1, _interaction.AllOutput);
        _interaction.AllOutput.Should().Contain("reserved for future use");
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("existing");
        File.ReadAllText(Path.Combine(_project, "keep.txt")).Should().Be("keep");
        Directory.EnumerateFileSystemEntries(_project).Should().HaveCount(3);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData(@"..\escape")]
    [InlineData("sub/../../escape")]
    public async Task NameWritingOutsideProject_FailsWithoutWritingFiles(string name)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        string outside = Path.Combine(_root, "escape.cs");
        File.WriteAllText(outside, "existing");

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", name);

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal($"ERROR: Cannot create function '{name}': template '{CSharpHttp}' would write './{name}.cs' outside the project folder.");
        File.ReadAllText(outside).Should().Be("existing");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData(".func/config")]
    [InlineData(@"x\..\.FUNC\new")]
    public async Task NameWritingUnderCliFolder_FailsWithoutWritingFiles(string name)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();

        int exitCode = await RunTemplateAsync(CreateCommand(), "http", "--name", name);

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("under .func/, which the CLI owns.");
        AssertOnlyProjectConfig();
        File.ReadAllText(Path.Combine(_project, ".func", "config.json")).Should().Be("{}");
    }

    [Theory]
    [InlineData(".func", "Orders", "under .func/")]
    [InlineData("functions", "../.func/Orders", "under .func/")]
    [InlineData("functions", "../../escape", "outside the project folder")]
    public async Task NestedOutput_PreflightRejectsDisallowedFiles(string subdirectory, string name, string diagnostic)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        string destination = Path.Combine(_project, subdirectory);

        int exitCode = await InvokeAsync(CreateCommand(), ["http", "-o", destination, "--name", name]);

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain(diagnostic);
        Directory.Exists(destination).Should().Be(subdirectory == ".func");
        AssertOnlyProjectConfig();
        File.Exists(Path.Combine(_root, "escape.cs")).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThrowingPostAction_PropagatesAfterFileCreation(bool processorTimeout)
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
        NewCommand command = CreateCommand(templaterFactory: CreatePostActionTemplaterFactory(processor));

        Func<Task> invoke = () => RunTemplateAsync(command, "http", ["--name", "Orders"]);

        (await invoke.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        _interaction.Lines.Should().NotContain(line => line.StartsWith("ERROR:", StringComparison.Ordinal))
            .And.NotContain(line => line.StartsWith("JSON:", StringComparison.Ordinal));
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
            .Parse(["http", "--output", _project, "--name", "Orders"], _parserConfiguration)
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await invoke.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        _interaction.AllOutput.Should().NotContain("SUCCESS:");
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
                .And.EndWith([$"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'."]);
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
    [InlineData("--allow-scripts", "no")]
    [InlineData("--allow-scripts", "prompt", "--non-interactive")]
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

        // As with azfunc new app, the declined script leaves its manual instructions and the command still succeeds.
        exitCode.Should().Be(0, interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Orders.cs")).Should().Be("class Orders { Function }");
        interaction.Lines.Should().NotContain(line => line.StartsWith("ERROR:", StringComparison.Ordinal))
            .And.Contain(line => line.StartsWith("WARNING: Execution of 'Run script' post action", StringComparison.Ordinal))
            .And.Contain("Manual instructions: Register the function manually.");
        interaction.Lines.Should().EndWith([$"SUCCESS: Created function 'Orders' from template '{CSharpHttp}'."]);
    }

    [Theory]
    [InlineData]
    [InlineData("--non-interactive")]
    public async Task RunScript_AllowScriptsYes_RunsWithoutPrompting(params string[] options)
    {
        Guid actionId = PostActionDispatcher.RunScriptActionId;
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", postActionId: actionId);
        await InstallAsync();
        ResolveProject();
        ScriptedInteractionService interaction = new();
        ICorePostActionProcessor processor = CreatePostActionProcessor(succeeds: true);
        processor.Id.Returns(actionId);
        NewCommand command = CreateCommand(interaction, CreatePostActionTemplaterFactory(processor, interaction));

        int exitCode = await RunTemplateAsync(command, "http", ["--name", "Orders", "--allow-scripts", "yes", .. options]);

        exitCode.Should().Be(0, interaction.AllOutput);
        interaction.Lines.Should().NotContain(line => line.StartsWith("CONFIRM:", StringComparison.Ordinal));
        await processor.Received(1).ProcessAsync(
            Arg.Is<EnginePostActionContext>(context => context.Action.ActionId == actionId),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("--allow-scripts")]
    [InlineData("--allow-scripts=maybe")]
    public async Task InvalidAllowScripts_RejectsBeforeCreatingFunction(string option)
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        ResolveProject();
        NewCommand command = CreateCommand();
        ParseResult result = command.Parse(["http", "--output", _project, "--name", "Orders", option], _parserConfiguration);

        int exitCode = await result.InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);

        result.Errors.Should().NotBeEmpty();
        exitCode.Should().NotBe(0);
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData("v3")]
    [InlineData(null)]
    public async Task Constraints_RefuseBeforeWritingOrPrompting(string? detected)
    {
        WriteConstrainedTemplate();
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<KeyValuePair<string, string>>>(detected is null
                ? [] : new Dictionary<string, string> { ["programmingModel"] = detected }));
        File.WriteAllText(Path.Combine(_project, ".func", "config.json"),
            """{"stack":{"attributes":{"programmingModel":"v4"}}}""");
        File.WriteAllText(Path.Combine(_project, "keep.txt"), "unchanged");
        Dictionary<string, byte[]> before = Directory.GetFiles(_project, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        ScriptedInteractionService interaction = new();
        NewCommand command = CreateConstraintCommand(interaction);

        int exitCode = await RunTemplateAsync(command, "http");

        exitCode.Should().Be(1);
        interaction.AllOutput.Should().Contain(detected is null ? "NotEvaluated" : "Restricted")
            .And.Contain("programmingModel").And.NotContain("Run 'azfunc new app'");
        Directory.GetFiles(_project, "*", SearchOption.AllDirectories).Should().BeEquivalentTo(before.Keys);
        foreach ((string path, byte[] bytes) in before)
        {
            File.ReadAllBytes(path).Should().Equal(bytes);
        }

        await stack.Received(1).ReadProjectAttributesAsync(
            Arg.Is<IDirectory>(directory => directory.FullName == _project), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Constraints_MultipleFailures_PrintEachError()
    {
        string os = OperatingSystem.IsWindows() ? "Linux" : "Windows";
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#", constraints: $$"""
            {
              "platform": { "type": "os", "args": "{{os}}" },
              "model": { "type": "func-stack", "args": { "name": "dotnet", "attributes": { "programmingModel": "v4" } } }
            }
            """);
        await InstallAsync();
        ResolveProject();
        NewCommand command = CreateConstraintCommand();

        int exitCode = await RunTemplateAsync(command, "http", "--name", "Refused");

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().Contain("os (Restricted)").And.Contain("func-stack (NotEvaluated)");
        _interaction.Lines.Should().HaveCount(2).And.OnlyContain(line => line.StartsWith("ERROR:", StringComparison.Ordinal));
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task Constraints_ReadOncePerCommandAndRefreshAfterProjectChanges()
    {
        WriteConstrainedTemplate();
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        string modelFile = Path.Combine(_project, "model.txt");
        File.WriteAllText(modelFile, "v4");
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>()).Returns(_ =>
            new ValueTask<IEnumerable<KeyValuePair<string, string>>>(
                new Dictionary<string, string> { ["programmingModel"] = File.ReadAllText(modelFile) }));
        NewCommand command = CreateConstraintCommand();

        int allowed = await RunTemplateAsync(command, "http", "--name", "Allowed");
        File.WriteAllText(modelFile, "v3");
        int refused = await RunTemplateAsync(command, "http", "--name", "Refused");

        allowed.Should().Be(0, _interaction.AllOutput);
        File.ReadAllText(Path.Combine(_project, "Allowed.cs")).Should().Be("class Allowed { Function }");
        refused.Should().Be(1);
        _interaction.AllOutput.Should().Contain("this project has 'v3'");
        File.Exists(Path.Combine(_project, "Refused.cs")).Should().BeFalse();
        await stack.Received(2).ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AttributeReadFailure_UsesExistingErrorPathWithoutWriting()
    {
        WriteConstrainedTemplate();
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns<IEnumerable<KeyValuePair<string, string>>>(_ =>
                throw new ProjectAttributeResolutionException("Cannot read model.txt."));
        NewCommand command = CreateConstraintCommand();

        int exitCode = await RunTemplateAsync(command, "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal($"ERROR: Could not detect project attributes in '{_project}': Cannot read model.txt.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task InvalidAttribute_UsesExistingErrorPathWithoutWriting()
    {
        WriteConstrainedTemplate();
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns(new ValueTask<IEnumerable<KeyValuePair<string, string>>>(
                new Dictionary<string, string> { ["programming model"] = "v4" }));
        NewCommand command = CreateConstraintCommand();

        int exitCode = await RunTemplateAsync(command, "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.AllOutput.Should().StartWith("ERROR: Attribute 'programming model' in 'stack 'dotnet'' has an invalid name.");
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task DuplicateAttribute_UsesExistingErrorPathWithoutWriting()
    {
        WriteConstrainedTemplate();
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        KeyValuePair<string, string>[] attributes = [new("programmingModel", "v4"), new("programmingModel", "v4")];
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>()).Returns(new ValueTask<IEnumerable<KeyValuePair<string, string>>>(attributes));
        NewCommand command = CreateConstraintCommand();

        int exitCode = await RunTemplateAsync(command, "http", "--name", "Orders");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Equal("ERROR: Attribute 'programmingModel' in 'stack 'dotnet'' is declared more than once. Names are case-insensitive; remove the duplicate declaration.");
        AssertOnlyProjectConfig();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttributeReadCancellation_PropagatesWithoutWriting(bool readerThrows)
    {
        WriteConstrainedTemplate();
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            CancellationToken commandToken = call.Arg<CancellationToken>();
            commandToken.CanBeCanceled.Should().BeTrue();
            cancellation.Cancel();
            if (readerThrows)
            {
                commandToken.ThrowIfCancellationRequested();
            }

            return new ValueTask<IEnumerable<KeyValuePair<string, string>>>(
                new Dictionary<string, string> { ["programmingModel"] = "v4" });
        });
        NewCommand command = CreateConstraintCommand();

        Func<Task> invoke = () => command.Parse(["http", "--output", _project, "--name", "Orders"], _parserConfiguration)
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await invoke.Should().ThrowAsync<OperationCanceledException>();
        AssertOnlyProjectConfig();
    }

    [Fact]
    public async Task UnexpectedAttributeFailure_PropagatesWithoutWriting()
    {
        TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#");
        await InstallAsync();
        IProjectStack stack = ResolveAttributeProject();
        stack.ReadProjectAttributesAsync(Arg.Any<IDirectory>(), Arg.Any<CancellationToken>())
            .Returns<IEnumerable<KeyValuePair<string, string>>>(_ => throw new InvalidOperationException("Workload defect."));
        NewCommand command = CreateConstraintCommand();

        Func<Task> invoke = () => RunTemplateAsync(command, "http", "--name", "Orders");

        await invoke.Should().ThrowAsync<InvalidOperationException>().WithMessage("Workload defect.");
        AssertOnlyProjectConfig();
    }

    private void WriteConstrainedTemplate()
        => TemplateFixtures.WriteFunctionTemplate(_packages, CSharpHttp, "C#",
            constraints: """{"model":{"type":"func-stack","args":{"name":"dotnet","attributes":{"programmingModel":"v4"}}}}""");

    private IProjectStack ResolveAttributeProject()
    {
        IProjectStack stack = Substitute.For<IProjectStack>();
        stack.Descriptor.Returns(new StackDescriptor("dotnet", "dotnet-isolated", ".NET"));
        stack.SupportedLanguages.Returns([new LanguageDescriptor("csharp", "C#")]);
        ResolveProject(stack: stack);
        return stack;
    }

    private NewCommand CreateConstraintCommand(IInteractionService? interaction = null)
        => CreateCommand(interaction, TemplateFixtures.CreateTemplaterFactory(_home,
            [CreateComponent(typeof(ITemplateConstraintFactory), new FuncStackConstraintFactory(new(() => new InstalledProjectStackCatalog([]))))]));

    private NewCommand CreateCommand(IInteractionService? interaction = null, ITemplaterFactory? templaterFactory = null)
    {
        IInteractionService console = interaction ?? _interaction;
        ITemplaterFactory factory = templaterFactory ?? TemplateFixtures.CreateTemplaterFactory(_home);
        NewAppTemplateHandler handler = CreateAppTemplateHandler(console, factory);
        return NewCommandBuilder.Create(console, _projectResolver, factory, _configuration, handler, fileSystem: _fileSystem);
    }

    private NewAppTemplateHandler CreateAppTemplateHandler(IInteractionService console, ITemplaterFactory factory)
        => new(new NewAppWorkflow(console, Substitute.For<IWorkloadHintRenderer>(), _configuration, new InstalledProjectStackCatalog([]),
            _projectResolver, Substitute.For<IHostJsonBundleSectionReader>(), new InstalledBundleScanner(Substitute.For<IInstalledBundleWorkloads>())),
            factory, _fileSystem);

    private async Task InstallAsync(bool includeBasicPackage = false)
    {
        string settingsLocation = Path.Combine(_home, "templates");
        await TemplateFixtures.InstallAsync(_packages, settingsLocation);
        if (includeBasicPackage)
        {
            await TemplateFixtures.InstallAsync(TemplateFixtures.WriteBasicPackage(_root), settingsLocation);
        }
    }

    private async Task InstallPythonTemplatesAsync()
    {
        await TemplateFixtures.InstallAsync(
            Path.Combine(AppContext.BaseDirectory, "test-templates", "python"),
            Path.Combine(_home, "templates"));
        ResolveProject("Python", CreateStack("python", "Python"));
    }

    private void WriteHiddenTemplate()
        => TemplateFixtures.WriteFunctionTemplate(
            _packages, "Func.Tests.Hidden", "C#", name: "Hidden trigger", shortName: "hidden", hostJson: """{"isHidden":true}""");

    private void ResolveProject(string? language = "C#", IProjectStack? stack = null)
    {
        WriteProjectConfig();
        stack ??= CreateStack("dotnet", "C#", "F#");
        LanguageDescriptor? descriptor = language is null
            ? null
            : stack.SupportedLanguages.Single(l => l.DisplayName == language);
        var result = ProjectResolutionResults.Resolved(new StubFunctionsProject(_project, stack, descriptor), "Test project.");
        _projectResolver.ResolveProjectAsync(Arg.Any<ProjectResolutionContext>(), Arg.Any<CancellationToken>()).Returns(result);
    }

    private void WriteProjectConfig()
    {
        Directory.CreateDirectory(Path.Combine(_project, ".func"));
        File.WriteAllText(Path.Combine(_project, ".func", "config.json"), "{}");
    }

    private void AssertOnlyProjectConfig()
        => Directory.EnumerateFiles(_project, "*", SearchOption.AllDirectories)
            .Should().Equal(Path.Combine(_project, ".func", "config.json"));

    private Task<int> RunTemplateAsync(NewCommand command, string template, params string[] args)
        => InvokeAsync(command, [template, "--output", _project, .. args]);

    private async Task<int> InvokeWithParserAsync(params string[] args)
    {
        using var services = (ServiceProvider)TestParser.BuildServiceProviderWith(_interaction, collection =>
        {
            collection.AddSingleton(_projectResolver);
            collection.AddSingleton(_configuration);
            collection.AddSingleton(TemplateFixtures.CreateTemplaterFactory(_home));
        });
        return await Parser.CreateCommand(services).Parse(args).InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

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
            new CliConfigurationPathsOptions(_home), new FuncTemplateComponentsProvider(components, [], interaction),
            new Cli.IO.SystemFileSystem());
    }

    private ITemplaterFactory CreatePythonTemplaterFactory(IInteractionService? interaction = null)
    {
        interaction ??= _interaction;
        SafeFunctionNameMacro macro = new(interaction);
        ICoreTemplateComponent[] components =
        [
            CreateComponent(typeof(IMacro), macro),
            CreateComponent(typeof(IGeneratedSymbolMacro), macro),
        ];
        return TemplateFixtures.CreateTemplaterFactory(_home, components, interaction);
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

        public override async Task<T> PromptForSelectionAsync<T>(
            string title, IEnumerable<T> choices, Func<T, string> display, CancellationToken cancellationToken = default)
        {
            List<T> values = [.. choices];
            T selected = await base.PromptForSelectionAsync(title, values, display, cancellationToken);
            return _selections.TryDequeue(out string? scripted) ? values.Single(value => display(value) == scripted) : selected;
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
        public override IDirectory WorkingDirectory { get; } = new SystemFileSystem().GetDirectory(directory);

        public override IProjectStack Stack { get; } = stack;

        public override LanguageDescriptor? Language { get; } = language;

        public override bool SupportsExtensionBundles => false;

        public override FunctionsWorkerReference WorkerReference { get; } =
            FunctionsWorkerReference.FromWorkload(stack.Descriptor.Identifier);
    }

    private static TestProjectStack CreateStack(string stack, params string[] languages)
        => new(stack, stack, languages: [.. languages.Select(l => new LanguageDescriptor(l.ToLowerInvariant().Replace("#", "sharp"), l))]);
}
