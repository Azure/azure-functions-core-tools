// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using ITemplateMatchInfo = Microsoft.TemplateEngine.Abstractions.TemplateFiltering.ITemplateMatchInfo;
using Microsoft.TemplateEngine.Edge.Template;
using IFileSystem = Azure.Functions.Cli.IO.IFileSystem;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// <c>azfunc new create</c>: creates a project or a function from an explicitly named template.
/// </summary>
/// <remarks>
/// Also runs template creation for <c>azfunc new &lt;template&gt;</c>, which binds its own copy of the same options.
/// Options this command does not own belong to the selected template and are bound once it is selected.
/// </remarks>
internal sealed class NewCreateCommand : TemplateCommand
{
    private readonly TemplateCreationOptions _options = new("Name of the template to run.");
    private readonly IInteractionService _interaction;
    private readonly IFunctionsProjectResolver _projectResolver;
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IProjectStackConfiguration _configuration;
    private readonly NewAppTemplateHandler _appTemplateHandler;
    private readonly InstalledProjectStackCatalog _catalog;
    private readonly IFileSystem _fileSystem;

    public NewCreateCommand(
        IInteractionService interaction,
        IFunctionsProjectResolver projectResolver,
        ITemplaterFactory templaterFactory,
        IProjectStackConfiguration configuration,
        NewAppTemplateHandler appTemplateHandler,
        InstalledProjectStackCatalog catalog,
        IFileSystem fileSystem)
        : base("create", "Create from an explicitly named template.", addTemplateNameArgument: false)
    {
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _projectResolver = projectResolver ?? throw new ArgumentNullException(nameof(projectResolver));
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _appTemplateHandler = appTemplateHandler ?? throw new ArgumentNullException(nameof(appTemplateHandler));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

        _options.AddTo(this);
    }

    public new Argument<string?> TemplateArgument => _options.TemplateArgument;

    protected override string HelpFooterHint =>
        $"Run `{Constants.CliName} new list` to browse installed templates or `{Constants.CliName} new <template> --help` to see template options.";

    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
        if (!HasReservedForceOption(parseResult))
        {
            base.ValidateParseResult(parseResult, originalTokens);
        }
    }

    internal override async Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parseResult.GetValue(TemplateArgument)))
        {
            return await base.ShowHelpAsync(parseResult, help, cancellationToken);
        }

        if (parseResult.Errors.Count > 0)
        {
            WriteError(string.Join(Environment.NewLine, parseResult.Errors.Select(error => error.Message)));
            return 1;
        }

        if (GetMisplacedParentInputError(parseResult) is { } misplacedInput)
        {
            WriteError(misplacedInput);
            return 1;
        }

        if (GetMisplacedTemplateNameError(parseResult, _options.TemplateArgument) is { } misplacedTemplate)
        {
            WriteError(misplacedTemplate);
            return 1;
        }

        return await ShowTemplateHelpAsync(this, Bind(parseResult), help, cancellationToken);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        if (HasReservedForceOption(parseResult))
        {
            WriteError($"The '--force' option of '{Constants.CliName} new create' is reserved for future use.");
            return 1;
        }

        if (GetMisplacedParentInputError(parseResult) is { } misplacedInput)
        {
            WriteError(misplacedInput);
            return 1;
        }

        if (GetMisplacedTemplateNameError(parseResult, _options.TemplateArgument) is { } misplacedTemplate)
        {
            WriteError(misplacedTemplate);
            return 1;
        }

        if (GetInvalidBooleanValueError(parseResult) is { } booleanError)
        {
            WriteError(booleanError);
            return 1;
        }

        TemplateCreationRequest request = Bind(parseResult);
        if (IsBareInvocation(parseResult, request))
        {
            return await base.ExecuteAsync(parseResult, cancellationToken);
        }

        if (string.IsNullOrEmpty(request.Template))
        {
            WriteError($"Specify a template name after '{Constants.CliName} new create'. Run '{Constants.CliName} new list' to find installed templates.");
            return 1;
        }

        return await CreateAsync(request, cancellationToken);
    }

    /// <summary>
    /// Renders help for the template named by <paramref name="request"/> under <paramref name="command"/>'s path.
    /// </summary>
    internal async Task<int> ShowTemplateHelpAsync(
        Command command, TemplateCreationRequest request, HelpCommand help, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(help);

        string reference = request.Template?.Trim() ?? throw new ArgumentException("A template is required.", nameof(request));
        ProjectContext? project = await ResolveProjectContextAsync(request.Output, cancellationToken);
        using Templater templater = CreateTemplater(request.Output, project);
        FuncTemplateInfo? template = await ResolveNamedTemplateAsync(
            templater, reference, request.Language, canPrompt: false, preferRequestedLanguage: true, cancellationToken);
        if (template is null)
        {
            return 1;
        }

        if (template.Type == TemplateType.Project)
        {
            NewAppRequest appRequest = CreateProjectRequest(request with { TemplateTokens = [] }, reference, template);
            template = _appTemplateHandler.GetNamedTemplateForHelp(appRequest, reference);
        }
        // Help only describes the template, so it doesn't require a project or a matching project language.
        else if (GetItemContextError(request, project, template, requireProject: false) is { } itemError)
        {
            WriteError(itemError);
            return 1;
        }

        return template is null ? 1 : RenderTemplateHelp(command, request, help, template, reference);
    }

    /// <summary>
    /// Creates a project from a new or empty directory, or a function inside an initialized project.
    /// </summary>
    internal async Task<int> CreateAsync(TemplateCreationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Template))
        {
            if (request.TemplateTokens.Count > 0)
            {
                WriteError($"Unrecognized option '{request.TemplateTokens[0]}'. Specify the template before template options, "
                    + $"or run '{Constants.CliName} new list' to find installed templates.");
            }
            else
            {
                WriteError($"Specify a template name after '{Constants.CliName} new'. Run '{Constants.CliName} new list' to find installed templates.");
            }

            return 1;
        }

        string reference = request.Template.Trim();
        WorkingDirectory output = request.Output;
        IReadOnlyList<string> templateTokens = request.TemplateTokens;
        ProjectContext? project = await ResolveProjectContextAsync(output, cancellationToken);
        using Templater templater = CreateTemplater(output, project);
        bool canPrompt = !request.NonInteractive && _interaction.IsInteractive;
        FuncTemplateInfo? template = await ResolveNamedTemplateAsync(
            templater, reference, request.Language, canPrompt, preferRequestedLanguage: false, cancellationToken);
        if (template is null)
        {
            return 1;
        }

        if (template.Type == TemplateType.Project)
        {
            if (project is not null)
            {
                WriteError(NewAppWorkflow.ExistingProjectTemplateError);
                return 1;
            }

            return await _appTemplateHandler.RunAsync(CreateProjectRequest(request, reference, template), cancellationToken);
        }

        if (GetItemContextError(request, project, template) is { } itemError)
        {
            WriteError(itemError);
            return 1;
        }

        ItemProject itemProject = project!.Item!;

        string outputPath = output.Info.FullName;
        IReadOnlyList<TemplateConstraintResult> results = await templater.EvaluateConstraintsAsync(template, cancellationToken);
        string[] failures = [.. results
            .Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed)
            .Select(result => DescribeConstraintFailure(template, result))];
        if (failures.Length > 0)
        {
            foreach (string failure in failures)
            {
                _interaction.WriteError(DiagnosticUrlRedactor.RedactText(failure));
            }

            return 1;
        }

        IReadOnlyDictionary<string, string> parameters;
        try
        {
            parameters = TemplateArgumentBinder.Bind(
                template,
                templateTokens,
                request.ReservedOptions,
                out IReadOnlyList<string> unrecognizedTokens);
            if (unrecognizedTokens.Count > 0)
            {
                return RejectUnrecognizedTokens(unrecognizedTokens, template);
            }
        }
        catch (InvalidOperationException ex)
        {
            WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return 1;
        }

        string? requestedName = request.Name?.Trim();
        bool prompted = string.IsNullOrEmpty(requestedName);
        string name;
        string functionName;
        ITemplateCreationResult preflight;
        while (true)
        {
            string? resolvedName = await ResolveNameAsync(template, requestedName, canPrompt, cancellationToken);
            if (resolvedName is null)
            {
                return 1;
            }

            name = resolvedName;
            (preflight, FunctionNameEvaluation? evaluated) = await template.InstantiateItemAsync(
                name, outputPath, parameters, dryRun: true, cancellationToken);
            if (evaluated?.Error is not { } error)
            {
                functionName = evaluated?.Name ?? name;
                break;
            }

            if (!prompted)
            {
                WriteError(error);
                return 1;
            }

            _interaction.WriteWarning(error);
        }

        if (TemplateOutputGuard.DescribeDisallowedOutput(preflight, itemProject.Engine.RootDirectory.Info.FullName, outputPath) is { } disallowedOutput)
        {
            WriteError($"Cannot create function '{functionName}': template '{template.Identity}' would write {disallowedOutput}.");
            return 1;
        }

        if (preflight.Status != CreationResultStatus.Success || HasExistingFileChanges(preflight))
        {
            WriteError(DescribeCreationFailure(template, functionName, parameters, preflight, outputPath));
            return 1;
        }

        ITemplateCreationResult result = await template.InstantiateAsync(
            name, outputPath, parameters, force: false, dryRun: false, cancellationToken);
        if (result.Status != CreationResultStatus.Success)
        {
            WriteError(DescribeCreationFailure(template, functionName, parameters, result, outputPath));
            return 1;
        }

        PostActionExecutionStatus status = PostActionExecutionStatus.Success;
        if (result.CreationResult?.PostActions.Count > 0)
        {
            AllowRunScripts allowRunScripts = request.AllowScripts ?? AllowRunScripts.Prompt;
            if (allowRunScripts == AllowRunScripts.Prompt && !canPrompt)
            {
                allowRunScripts = AllowRunScripts.No;
            }

            status = await templater.ProcessPostActionsAsync(template, result, isDryRun: false, allowRunScripts, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if ((status & PostActionExecutionStatus.Failure) != 0)
        {
            WriteError($"Function '{functionName}' was created, but its post-creation actions did not complete.");
            return 1;
        }

        string requestedNameNote = functionName == name ? string.Empty : $" (requested as '{name}')";
        _interaction.WriteSuccess($"Created function '{functionName}'{requestedNameNote} from template '{template.Identity}'.");
        return 0;
    }

    private WorkingDirectory? FindProjectDirectory(WorkingDirectory output)
    {
        IFile? config = _fileSystem.GetDirectory(output.Info.FullName).FindFileUpward(CliConfigurationPathsOptions.ProjectConfigDisplayPath);
        if (config?.Directory?.Parent is not { } root)
        {
            return null;
        }

        return Path.GetRelativePath(root.FullName, output.Info.FullName) == "."
            ? output
            : new WorkingDirectory(new DirectoryInfo(root.FullName), WasExplicit: false);
    }

    private async Task<ProjectContext?> ResolveProjectContextAsync(WorkingDirectory output, CancellationToken cancellationToken)
    {
        WorkingDirectory? projectDirectory = FindProjectDirectory(output);
        if (projectDirectory is null)
        {
            return null;
        }

        ProjectResolutionResult resolution = await _projectResolver.ResolveProjectAsync(
            new ProjectResolutionContext(projectDirectory), cancellationToken);
        if (resolution is ProjectResolutionResult.NotResolved notResolved)
        {
            return new(null, notResolved.Message);
        }

        FunctionsProject project = ((ProjectResolutionResult.Resolved)resolution).Project;
        IProjectStack stack = project.Stack;
        LanguageDescriptor? language = project.Language;
        try
        {
            language ??= _configuration.Read(projectDirectory.Info).Language is { } configured
                ? InstalledProjectStackCatalog.ResolveLanguage(stack, configured, ProjectStackSettings.LanguageSource)
                : null;
        }
        catch (Exception ex) when (ex is ProjectStackConfigurationException or ProjectStackResolutionException)
        {
            return new(null, ex.Message);
        }

        language ??= stack.SupportedLanguages is [LanguageDescriptor only] ? only : null;
        if (language is null)
        {
            return new(null,
                $"Cannot determine the language of this {stack.Descriptor.DisplayName} project, so no function item template can be selected.");
        }

        IReadOnlyDictionary<string, string> attributes;
        try
        {
            attributes = await ReadValidatedProjectAttributesAsync(stack, project.WorkingDirectory, cancellationToken);
        }
        catch (ProjectAttributeResolutionException ex)
        {
            return new(null, ex.Message);
        }

        TemplateEngineProjectContext engine = new(projectDirectory, stack.Descriptor.Identifier, TemplateLanguage.ToTemplateTag(language), attributes);
        return new(new ItemProject(engine, language), null);
    }

    private static string? GetItemContextError(
        TemplateCreationRequest request, ProjectContext? project, FuncTemplateInfo template, bool requireProject = true)
        => (request, project, template) switch
        {
            (_, _, { Type: not TemplateType.Item }) => GetUnsupportedTemplateError(template),
            ({ Stack: not null }, _, _) =>
                "--stack can only be used when creating a project. Use --output <empty-directory> to create a new project.",
            _ when !requireProject => null,
            (_, null, _) => $"Missing '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}'. "
                + $"Run '{Constants.CliName} new app' in the project directory first to create a function.",
            (_, { Error: { } projectError }, _) => projectError,
            ({ Language: { } requested }, { Item.Language: { } language }, _) when !language.IsMatch(requested) =>
                $"--language '{requested}' does not match the project's language '{language.LanguageIdentifier}'.",
            _ => null,
        };

    private static string GetUnsupportedTemplateError(FuncTemplateInfo template)
        => $"Template '{template.Identity}' is not a supported project or function template.";

    private Templater CreateTemplater(WorkingDirectory output, ProjectContext? project)
        => _templaterFactory.Create(new TemplateEngineContext(output, project?.Item?.Engine));

    // Creation lets the project language win so a conflicting --language reports the mismatch instead of no match;
    // help lets --language win so users can inspect another language's template.
    private (string? Language, bool FromProject) GetLanguageFilter(Templater templater, string? requestedLanguage, bool preferRequested)
    {
        string? projectLanguage = templater.Context.Project?.Language;
        if (projectLanguage is not null && (!preferRequested || string.IsNullOrWhiteSpace(requestedLanguage)))
        {
            return (projectLanguage, true);
        }

        if (string.IsNullOrWhiteSpace(requestedLanguage))
        {
            return (null, false);
        }

        return (TemplateLanguage.ResolveTemplateTag(requestedLanguage, _catalog), false);
    }

    private async Task<FuncTemplateInfo?> ResolveNamedTemplateAsync(
        Templater templater, string reference, string? requestedLanguage, bool canPrompt, bool preferRequestedLanguage,
        CancellationToken cancellationToken)
    {
        try
        {
            (string? language, bool fromProject) = GetLanguageFilter(templater, requestedLanguage, preferRequestedLanguage);
            IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync(reference, language, cancellationToken);
            if (matches.Count == 0)
            {
                WriteError($"No installed template has the name or identity '{reference}'"
                    + (language is null ? string.Empty : fromProject ? $" for the project language '{language}'" : $" for language '{language}'")
                    + $". Run '{Constants.CliName} new list' to find installed templates.");
                return null;
            }

            if (matches is [var only])
            {
                return templater.CreateTemplateInfo(only.Info);
            }

            ITemplateInfo[] candidates = [.. matches.Select(match => match.Info)
                .OrderBy(GetTemplateLanguage, StringComparer.OrdinalIgnoreCase)
                .ThenBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(template => template.Identity, StringComparer.Ordinal)];
            if (!canPrompt)
            {
                WriteAmbiguousTemplates(reference, candidates, languageFiltered: language is not null);
                return null;
            }

            WriteSelectionTip(candidates);
            int languageWidth = candidates.Max(template => GetTemplateLanguage(template).Length);
            int nameWidth = candidates.Max(template => template.Name.Length);
            ITemplateInfo selected = await _interaction.PromptForSelectionWithStyleAsync(
                $"Multiple templates match '{reference}'. Select one:",
                candidates,
                template => CreateTemplateChoiceLabel(template, languageWidth, nameWidth),
                cancellationToken);
            return templater.CreateTemplateInfo(selected);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return null;
        }
    }

    private void WriteAmbiguousTemplates(string reference, IReadOnlyList<ITemplateInfo> candidates, bool languageFiltered)
    {
        WriteError($"Multiple templates match '{reference}':");
        _interaction.WriteTable(
            ["Language", "Name", "Type", "Identity"],
            candidates.Select(template => new[]
            {
                GetTemplateLanguage(template),
                template.Name,
                GetTemplateType(template),
                template.Identity,
            }));

        WriteSelectionTip(candidates, languageFiltered, fullIdentitiesVisible: true);
    }

    private void WriteSelectionTip(
        IReadOnlyList<ITemplateInfo> candidates,
        bool languageFiltered = false,
        bool fullIdentitiesVisible = false)
    {
        bool languagesDiffer = candidates
            .Select(GetTemplateLanguage)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Skip(1)
            .Any();
        _interaction.WriteHint(!languageFiltered && languagesDiffer
            ? "Tip: pass --language <language> to narrow the matches."
            : fullIdentitiesVisible
                ? $"Tip: copy an identity from the Identity column and run `{Constants.CliName} new \"<identity>\"`."
                : $"Tip: run '{Constants.CliName} new details <template>' to see full template identities.");
    }

    private InlineLine CreateTemplateChoiceLabel(ITemplateInfo template, int languageWidth, int nameWidth)
    {
        InlineLine line = new(_interaction.Theme);
        line.Command(GetTemplateLanguage(template).PadRight(languageWidth))
            .Plain("  ")
            .Plain(template.Name.PadRight(nameWidth))
            .Plain($" ({GetTemplateType(template)}) (")
            .Muted(GetShortIdentity(template.Identity))
            .Plain(")");
        return line;
    }

    private static string GetTemplateLanguage(ITemplateInfo template)
        => template.TagsCollection.GetValueOrDefault("language", string.Empty);

    private static string GetTemplateType(ITemplateInfo template)
        => template.TagsCollection.GetValueOrDefault("type", string.Empty);

    private static string GetShortIdentity(string identity)
        => identity.StartsWith("Azure.Functions.Cli.", StringComparison.Ordinal)
            ? identity["Azure.Functions.Cli.".Length..]
            : identity;

    private static NewAppRequest CreateProjectRequest(
        TemplateCreationRequest request, string reference, FuncTemplateInfo template)
        => new(request.Output, reference, request.Name, request.Stack, request.Language, request.AllowScripts,
            request.ReservedOptions, request.TemplateTokens, request.NonInteractive, template);

    private int RenderTemplateHelp(
        Command command, TemplateCreationRequest request, HelpCommand help, FuncTemplateInfo template, string reference)
    {
        IReadOnlyList<Option> generalOptions = request.ReservedOptions;
        IEnumerable<Option> templateOptions;
        try
        {
            templateOptions = TemplateArgumentBinder.CreateOptions(template, generalOptions).Keys;
        }
        catch (InvalidOperationException ex)
        {
            WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return 1;
        }

        help.RenderTemplateHelp(command, template, reference, generalOptions, templateOptions);
        return 0;
    }

    private TemplateCreationRequest Bind(ParseResult parseResult)
        => _options.Bind(parseResult, parseResult.GetValue(OutputOption)!, GetReservedOptions([]));

    private sealed record ItemProject(TemplateEngineProjectContext Engine, LanguageDescriptor Language);

    private sealed record ProjectContext(ItemProject? Item, string? Error);

    private void WriteError(string message) => _interaction.WriteError(message);

    private async Task<string?> ResolveNameAsync(
        FuncTemplateInfo template, string? name, bool canPrompt, CancellationToken cancellationToken)
    {
        name = name?.Trim();

        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }

        if (!canPrompt)
        {
            WriteError("Specify a function name with --name when prompting is unavailable.");
            return null;
        }

        string? defaultName = string.IsNullOrWhiteSpace(template.DefaultName) ? null : template.DefaultName.Trim();
        while (true)
        {
            name = (await _interaction.PromptForInputAsync("Function name", defaultName, cancellationToken)).Trim();
            if (name.Length == 0)
            {
                _interaction.WriteWarning("The function name cannot be blank.");
            }
            else
            {
                return name;
            }
        }
    }

    private int RejectUnrecognizedTokens(IReadOnlyList<string> tokens, FuncTemplateInfo? template = null)
    {
        string token = tokens[0];
        if (!token.StartsWith('-'))
        {
            WriteError($"Unrecognized argument '{token}'. Specify the template before template options.");
            return 1;
        }

        string message = $"Unrecognized option '{token}'.";
        if (template is not null)
        {
            string[] options = [.. template.HostData.SymbolInfo
                .Where(entry => !entry.Value.IsHidden && !string.IsNullOrEmpty(entry.Value.LongName)
                    && template.ParameterDefinitions.ContainsKey(entry.Key))
                .Select(entry => string.IsNullOrEmpty(entry.Value.ShortName)
                    ? $"--{entry.Value.LongName}"
                    : $"--{entry.Value.LongName} (-{entry.Value.ShortName})")];
            message += options.Length == 0
                ? $" Template '{template.Identity}' has no options."
                : $" Options for template '{template.Identity}': {string.Join(", ", options)}.";
        }

        WriteError(message);
        return 1;
    }

    private string DescribeCreationFailure(
        FuncTemplateInfo template,
        string name,
        IReadOnlyDictionary<string, string> parameters,
        ITemplateCreationResult result,
        string outputPath)
    {
        if (HasExistingFileChanges(result) || result.Status == CreationResultStatus.DestructiveChangesDetected)
        {
            string currentDirectory = _fileSystem.CurrentDirectory.FullName;
            IEnumerable<string> existingFiles = result.CreationEffects?.FileChanges
                .Where(change => change.ChangeKind != ChangeKind.Create)
                .Select(change => TemplateOutputPaths.ToDisplayPath(change.TargetRelativePath, outputPath, currentDirectory)) ?? [];
            return $"Cannot create function '{name}' because these files already exist: {string.Join(", ", existingFiles)}. "
                + "Choose a different function name or move the existing files.";
        }

        if (result.Status == CreationResultStatus.InvalidParamValues
            && TemplateArgumentBinder.DescribeInvalidValues(template, parameters, result.ErrorMessage) is { } invalid)
        {
            return invalid;
        }

        return $"Failed to create function '{name}' from template '{template.Identity}': "
            + (result.ErrorMessage ?? result.Status.ToString());
    }

    private static bool HasExistingFileChanges(ITemplateCreationResult result)
        => result.CreationEffects?.FileChanges.Any(change => change.ChangeKind != ChangeKind.Create) == true;

}
