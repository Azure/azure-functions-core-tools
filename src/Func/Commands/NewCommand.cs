// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using Azure.Functions.Cli.Commands.Init;
using Azure.Functions.Cli.Commands.Templating;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Edge.Template;
using IFileSystem = Azure.Functions.Cli.IO.IFileSystem;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Creates a project or a function from an installed template.
/// </summary>
/// <remarks>
/// Options this command does not own belong to the selected template and are bound once it is selected.
/// </remarks>
internal sealed class NewCommand : TemplateCommand, IBuiltInCommand
{
    // A '-'-prefixed token, which may be a template option, is never the template.
    // The argument accepts the whole run of argument tokens and passes the rest on in their original order.
    public new Argument<string?> TemplateArgument { get; } = new("template")
    {
        Description = "Name of the template to run. Optional unless using 'func new create'.",
        Arity = ArgumentArity.ZeroOrMore,
        CustomParser = result => IsMissingTemplateToken(result) ? null : result.Tokens[0].Value,
        Validators = { ValidateTemplate },
    };

    public Option<string?> NameOption { get; } = new("--name", "-n")
    {
        Description = "Project or function name.",
    };

    public Option<bool> ForceOption { get; } = new("--force")
    {
        Description = "Reserved for future use.",
        Hidden = true,
    };

    public Option<bool> NonInteractiveOption { get; } = new("--non-interactive")
    {
        Description = "Refuse to prompt.",
    };

    public Option<AllowRunScripts?> AllowScriptsOption { get; } = CreateAllowScriptsOption();

    public Option<string?> LanguageOption { get; } = new("--language", "-l")
    {
        Description = "Programming language for a project or the language of the existing project.",
    };

    public Option<string?> StackOption { get; } = new("--stack", "-s")
    {
        Description = "Stack to use when creating a project.",
    };

    private readonly IInteractionService _interaction;
    private readonly IFunctionsProjectResolver _projectResolver;
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IProjectStackConfiguration _configuration;

    private readonly TemplatedInitHandler _templatedInit;
    private readonly IFileSystem _fileSystem;
    private readonly bool _requiresTemplate;

    public NewCommand(
        IInteractionService interaction,
        IFunctionsProjectResolver projectResolver,
        ITemplaterFactory templaterFactory,
        IProjectStackConfiguration configuration,
        TemplatedInitHandler templatedInit,
        IFileSystem fileSystem,
        bool requiresTemplate = false)
        : base(requiresTemplate ? "create" : "new",
            requiresTemplate ? "Create from an explicitly named template." : "Create projects and functions or manage templates.",
            addTemplateNameArgument: false)
    {
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _projectResolver = projectResolver ?? throw new ArgumentNullException(nameof(projectResolver));
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _templatedInit = templatedInit ?? throw new ArgumentNullException(nameof(templatedInit));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _requiresTemplate = requiresTemplate;

        Arguments.Add(TemplateArgument);
        Options.Add(NameOption);
        Options.Add(ForceOption);
        Options.Add(NonInteractiveOption);
        Options.Add(AllowScriptsOption);
        Options.Add(LanguageOption);
        Options.Add(StackOption);
    }

    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
        if (!HasReservedForceOption(parseResult))
        {
            base.ValidateParseResult(parseResult, originalTokens);
        }
    }

    protected override string HelpFooterHint =>
        "Run `func new list` to browse installed templates or `func new <template> --help` to see template options.";

    internal override async Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        string? reference = parseResult.GetValue(TemplateArgument)?.Trim();
        if (string.IsNullOrEmpty(reference))
        {
            return await base.ShowHelpAsync(parseResult, help, cancellationToken);
        }

        if (GetMisplacedParentInputError(parseResult) is { } misplacedInput)
        {
            WriteError(misplacedInput);
            return 1;
        }

        WorkingDirectory output = parseResult.GetValue(OutputOption)!;
        WorkingDirectory? projectDirectory = FindProjectDirectory(output);
        if (projectDirectory is null)
        {
            IReadOnlyList<FuncTemplateInfo>? templates = await FindProjectTemplatesAsync(output, reference, cancellationToken);
            if (templates is null)
            {
                return 1;
            }

            if (templates.Count == 0)
            {
                WriteError($"No installed project template has the short name '{reference}'. Run 'func new list' to find installed templates. " +
                    "For function template help, select an initialized project with --output or run 'func new app' first.");
                return 1;
            }

            InitRequest request = CreateProjectRequest(parseResult, output, reference, templates, []);
            FuncTemplateInfo? projectTemplate = _templatedInit.GetNamedTemplateForHelp(request, reference);
            return projectTemplate is null ? 1 : RenderTemplateHelp(help, projectTemplate, reference);
        }

        ItemProject? project = await ResolveItemProjectAsync(parseResult, projectDirectory, cancellationToken);
        if (project is null)
        {
            return 1;
        }

        using Templater templater = CreateItemTemplater(output, projectDirectory, project);
        FuncTemplateInfo? template = await SelectTemplateAsync(
            templater, reference, project.Language, project.Label, canPrompt: false, cancellationToken);
        return template is null ? 1 : RenderTemplateHelp(help, template, reference);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        if (HasReservedForceOption(parseResult))
        {
            string command = _requiresTemplate ? "func new create" : "func new";
            WriteError($"The '--force' option of '{command}' is reserved for future use.");
            return 1;
        }

        if (GetMisplacedParentInputError(parseResult) is { } misplacedInput)
        {
            WriteError(misplacedInput);
            return 1;
        }

        string? reference = parseResult.GetValue(TemplateArgument)?.Trim();
        WorkingDirectory output = parseResult.GetValue(OutputOption)!;

        if (GetInvalidBooleanValueError(parseResult) is { } booleanError)
        {
            WriteError(booleanError);
            return 1;
        }

        IReadOnlyList<string> templateTokens = GetTemplateTokens(parseResult, []);
        if (_requiresTemplate && string.IsNullOrEmpty(reference))
        {
            WriteError("Specify a template name after 'func new create'.");
            return 1;
        }

        WorkingDirectory? projectDirectory = FindProjectDirectory(output);
        if (projectDirectory is null)
        {
            if (!string.IsNullOrEmpty(reference))
            {
                IReadOnlyList<FuncTemplateInfo>? projectTemplates = await FindProjectTemplatesAsync(output, reference, cancellationToken);
                if (projectTemplates is null)
                {
                    return 1;
                }

                if (projectTemplates.Count > 0)
                {
                    return await _templatedInit.RunAsync(
                        CreateProjectRequest(parseResult, output, reference, projectTemplates, templateTokens), cancellationToken);
                }
            }

            if (reference is null && templateTokens.Count > 0)
            {
                WriteError($"Unrecognized option '{templateTokens[0]}'. Specify the template before template options, " +
                    "or run 'func new app' to create a default project.");
                return 1;
            }

            WriteError(
                $"Missing '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}'. "
                    + "Run 'func new app' in the project directory first.");
            if (!string.IsNullOrEmpty(reference))
            {
                _interaction.WriteHint("Run 'func new list' to find installed templates of type 'project'.");
            }

            return 1;
        }

        ItemProject? project = await ResolveItemProjectAsync(parseResult, projectDirectory, cancellationToken);
        if (project is null)
        {
            return 1;
        }

        string outputPath = output.Info.FullName;
        using Templater templater = CreateItemTemplater(output, projectDirectory, project);
        bool canPrompt = !parseResult.GetValue(NonInteractiveOption) && _interaction.IsInteractive;
        FuncTemplateInfo? template = await SelectTemplateAsync(
            templater, reference, project.Language, project.Label, canPrompt, cancellationToken);
        if (template is null)
        {
            return 1;
        }

        IReadOnlyList<TemplateConstraintResult> results = await templater.EvaluateConstraintsAsync(template, cancellationToken);
        string[] failures = [.. results
            .Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed)
            .Select(result => DescribeConstraintFailure(template, result))];
        if (failures.Length > 0)
        {
            foreach (string failure in failures)
            {
                _interaction.WriteError(failure);
            }

            return 1;
        }

        IReadOnlyDictionary<string, string> parameters;
        try
        {
            parameters = TemplateArgumentBinder.Bind(
                template,
                templateTokens,
                GetReservedOptions([]),
                out IReadOnlyList<string> unrecognizedTokens);
            if (unrecognizedTokens.Count > 0)
            {
                return RejectUnrecognizedTokens(unrecognizedTokens, template);
            }
        }
        catch (InvalidOperationException ex)
        {
            WriteError(ex.Message);
            return 1;
        }

        string? name = await ResolveNameAsync(template, parseResult.GetValue(NameOption), canPrompt, cancellationToken);
        if (name is null)
        {
            return 1;
        }

        ITemplateCreationResult preflight = await template.InstantiateAsync(
            name, outputPath, parameters, force: false, dryRun: true, cancellationToken);

        if (TemplateOutputGuard.DescribeDisallowedOutput(preflight, projectDirectory.Info.FullName, outputPath) is { } disallowedOutput)
        {
            WriteError($"Cannot create function '{name}': template '{template.Identity}' would write {disallowedOutput}.");
            return 1;
        }

        if (preflight.Status != CreationResultStatus.Success || HasExistingFileChanges(preflight))
        {
            WriteError(DescribeCreationFailure(template, name, parameters, preflight));
            return 1;
        }

        ITemplateCreationResult result = await template.InstantiateAsync(
            name, outputPath, parameters, force: false, dryRun: false, cancellationToken);
        if (result.Status != CreationResultStatus.Success)
        {
            WriteError(DescribeCreationFailure(template, name, parameters, result));
            return 1;
        }

        string[] files = [.. result.CreationEffects?.FileChanges.Select(change => change.TargetRelativePath) ?? []];
        PostActionExecutionStatus status = PostActionExecutionStatus.Success;
        if (result.CreationResult?.PostActions.Count > 0)
        {
            AllowRunScripts allowRunScripts = parseResult.GetValue(AllowScriptsOption) ?? AllowRunScripts.Prompt;
            if (allowRunScripts == AllowRunScripts.Prompt && !canPrompt)
            {
                allowRunScripts = AllowRunScripts.No;
            }

            status = await templater.ProcessPostActionsAsync(template, result, isDryRun: false, allowRunScripts, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if ((status & PostActionExecutionStatus.Failure) != 0)
        {
            WriteError($"Function '{name}' was created, but its post-creation actions did not complete.");
            return 1;
        }

        _interaction.WriteSuccess($"Created function '{name}' from template '{template.Identity}'.");
        foreach (string file in files)
        {
            _interaction.WriteLine($"  {file}");
        }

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

    private async Task<ItemProject?> ResolveItemProjectAsync(
        ParseResult parseResult, WorkingDirectory projectDirectory, CancellationToken cancellationToken)
    {
        if (parseResult.GetResult(StackOption) is { Implicit: false })
        {
            WriteError("--stack can only be used when creating a project. Use --output <empty-directory> to create a new project.");
            return null;
        }

        ProjectResolutionResult resolution = await _projectResolver.ResolveProjectAsync(
            new ProjectResolutionContext(projectDirectory), cancellationToken);
        if (resolution is ProjectResolutionResult.NotResolved notResolved)
        {
            WriteError(notResolved.Message);
            return null;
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
            WriteError(ex.Message);
            return null;
        }

        language ??= stack.SupportedLanguages is [LanguageDescriptor only] ? only : null;
        if (language is null)
        {
            WriteError($"Cannot determine the language of this {stack.Descriptor.DisplayName} project, so no function item template can be selected.");
            return null;
        }

        if (parseResult.GetValue(LanguageOption) is { } requestedLanguage && !language.IsMatch(requestedLanguage))
        {
            WriteError($"--language '{requestedLanguage}' does not match the project's language '{language.LanguageIdentifier}'.");
            return null;
        }

        IReadOnlyDictionary<string, string> attributes;
        try
        {
            attributes = await ReadValidatedProjectAttributesAsync(stack, project.WorkingDirectory, cancellationToken);
        }
        catch (ProjectAttributeResolutionException ex)
        {
            WriteError(ex.Message);
            return null;
        }

        string label = stack.SupportedLanguages.Count > 1
            ? $"{stack.Descriptor.DisplayName} ({language.DisplayName})"
            : stack.Descriptor.DisplayName;
        return new ItemProject(stack.Descriptor.Identifier, TemplateLanguage.ToTemplateTag(language), attributes, label);
    }

    private Templater CreateItemTemplater(WorkingDirectory output, WorkingDirectory projectDirectory, ItemProject project)
        => _templaterFactory.Create(new TemplateEngineContext(
            output, new TemplateEngineProjectContext(projectDirectory, project.Stack, project.Language, project.Attributes)));

    private async Task<IReadOnlyList<FuncTemplateInfo>?> FindProjectTemplatesAsync(
        WorkingDirectory output, string reference, CancellationToken cancellationToken)
    {
        try
        {
            using Templater discovery = _templaterFactory.Create(new TemplateEngineContext(output));
            return (await discovery.ListProjectTemplatesByNameAsync(reference, cancellationToken)).Templates;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            WriteError(ex.Message);
            return null;
        }
    }

    private InitRequest CreateProjectRequest(ParseResult parseResult, WorkingDirectory output, string reference,
        IReadOnlyList<FuncTemplateInfo> templates, IReadOnlyList<string> templateTokens)
        => new(output, reference, parseResult.GetValue(NameOption), parseResult.GetValue(StackOption),
            parseResult.GetValue(LanguageOption), parseResult.GetValue(AllowScriptsOption), GetReservedOptions([]),
            templateTokens, parseResult.GetValue(NonInteractiveOption), templates);

    private int RenderTemplateHelp(HelpCommand help, FuncTemplateInfo template, string reference)
    {
        IReadOnlyList<Option> generalOptions = GetReservedOptions([]);
        IEnumerable<Option> templateOptions;
        try
        {
            templateOptions = TemplateArgumentBinder.CreateOptions(template, generalOptions).Keys;
        }
        catch (InvalidOperationException ex)
        {
            WriteError(ex.Message);
            return 1;
        }

        help.RenderTemplateHelp(this, template, reference, generalOptions, templateOptions);
        return 0;
    }

    private sealed record ItemProject(string Stack, string Language, IReadOnlyDictionary<string, string> Attributes, string Label);

    private static bool IsMissingTemplateToken(ArgumentResult result)
        => result.Tokens.Count == 0 || result.Tokens[0].Value.StartsWith('-');

    private static void ValidateTemplate(ArgumentResult result)
    {
        result.OnlyTake(IsMissingTemplateToken(result) ? 0 : 1);
        if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
        {
            result.AddError("The template name cannot be empty.");
        }
    }

    private void WriteError(string message) => _interaction.WriteError(message);

    private async Task<FuncTemplateInfo?> SelectTemplateAsync(
        Templater templater,
        string? reference,
        string language,
        string projectLabel,
        bool canPrompt,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<FuncTemplateInfo> candidates;
        IReadOnlyList<FuncTemplateInfo>? matches = null;
        reference = reference?.Trim();
        try
        {
            // Validate every eligible item's host configuration even when the template argument names a single item.
            TemplateResolutionResult discovered = await templater.ListItemTemplatesAsync(language, cancellationToken);
            candidates = discovered.Templates;
            if (!string.IsNullOrEmpty(reference))
            {
                if (candidates.Count != 0)
                {
                    matches = (await templater.MatchItemTemplatesAsync(language, reference, cancellationToken)).Templates;
                }

                if (matches is null or { Count: 0 }
                    && await templater.FindInstalledTemplateAsync("project", reference, cancellationToken) is { } projectTemplate)
                {
                    string? shortName = projectTemplate.ShortNameList.Contains(reference, StringComparer.OrdinalIgnoreCase)
                        ? reference : projectTemplate.ShortNameList.FirstOrDefault();
                    string invocation = shortName is null ? "func new app" : $"func new create {shortName}";
                    WriteError($"'{reference}' is a project template. Run '{invocation} --output <empty-directory>' to create a Functions project.");
                    return null;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException
            or UnauthorizedAccessException)
        {
            WriteError(ex.Message);
            return null;
        }

        if (matches is [var match])
        {
            return match;
        }

        if (matches is { Count: > 1 })
        {
            string ambiguous = string.Join(", ", matches.Select(template => template.Identity).Order(StringComparer.Ordinal));
            WriteError($"Multiple function item templates match '{reference}': {ambiguous}. " + "Specify a template identity instead.");
            return null;
        }

        // Like `func new list`, suggestions and the picker omit hidden templates; naming one still selects it.
        candidates = [.. candidates.Where(template => !template.HostData.IsHidden)];
        if (candidates.Count == 0)
        {
            WriteError($"No function item templates are available for this {projectLabel} project.");
            return null;
        }

        if (matches is not null)
        {
            string identities = string.Join(", ", candidates.Select(template => template.Identity).Order(StringComparer.Ordinal));
            WriteError($"No function item template '{reference}' is available for this {projectLabel} project. "
                + $"Available templates: {identities}.");
            return null;
        }

        if (!canPrompt)
        {
            // Short names are what users type; an identity stands in for a template without one.
            string[] names = [.. candidates
                .Select(template =>
                    string.IsNullOrWhiteSpace(template.ShortName) ? template.Identity : template.ShortName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)];
            WriteError(
                $"Specify a function template, for example 'func new {names[0]}'. "
                    + $"Available templates: {string.Join(", ", names)}.");
            return null;
        }

        // Template names are display labels, not identities: duplicate names are qualified by identity, and a label
        // that still collides with another template's name gets a numeric suffix. Sorting first keeps labels stable.
        var nameCounts = candidates.CountBy(template => template.Name, StringComparer.Ordinal).ToDictionary();
        List<(string Label, FuncTemplateInfo Template)> choices = [];
        HashSet<string> labels = [with(StringComparer.Ordinal)];
        foreach (FuncTemplateInfo candidate in candidates
            .OrderBy(template => template.Name, StringComparer.Ordinal)
            .ThenBy(template => template.Identity, StringComparer.Ordinal))
        {
            string label = nameCounts[candidate.Name] > 1 ? $"{candidate.Name} ({candidate.Identity})" : candidate.Name;
            string unique = label;
            for (int suffix = 2; !labels.Add(unique); suffix++)
            {
                unique = $"{label} #{suffix}";
            }

            choices.Add((unique, candidate));
        }

        // The display converter keeps template-controlled labels as plain text instead of console markup.
        (string Label, FuncTemplateInfo Template) selected = await _interaction.PromptForSelectionAsync("Select a template", choices, choice => choice.Label, cancellationToken);
        return selected.Template;
    }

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
            if (name.Length > 0)
            {
                return name;
            }

            _interaction.WriteWarning("The function name cannot be blank.");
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

    private static string DescribeCreationFailure(
        FuncTemplateInfo template,
        string name,
        IReadOnlyDictionary<string, string> parameters,
        ITemplateCreationResult result)
    {
        if (HasExistingFileChanges(result) || result.Status == CreationResultStatus.DestructiveChangesDetected)
        {
            IEnumerable<string> existingFiles = result.CreationEffects?.FileChanges
                .Where(change => change.ChangeKind != ChangeKind.Create)
                .Select(change => change.TargetRelativePath) ?? [];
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
