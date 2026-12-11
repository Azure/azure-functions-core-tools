// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Functions.Cli.Commands.Templating;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Creates a function in an existing project from an installed item template for the project's language.
/// </summary>
/// <remarks>
/// Options this command does not own belong to the selected template and are bound once it is selected.
/// </remarks>
internal sealed class NewCommand : TemplateCommand, IBuiltInCommand
{
    private const string ListUnavailableMessage =
        "Template listing is temporarily unavailable while the Azure Functions CLI migrates to the new "
            + "templating engine.";

    // As with func init's template name, a '-'-prefixed token, which may be a template option, is never the template.
    // The argument accepts the whole run of argument tokens and passes the rest on in their original order.
    public new Argument<string?> TemplateArgument { get; } = new("template")
    {
        Description = "Template identity or short name, such as httptrigger.",
        Arity = ArgumentArity.ZeroOrMore,
        CustomParser = result => IsMissingTemplateToken(result) ? null : result.Tokens[0].Value,
        Validators = { result => result.OnlyTake(IsMissingTemplateToken(result) ? 0 : 1) },
    };

    public Option<string?> NameOption { get; } = new("--name", "-n")
    {
        Description = "Function name.",
    };

    public Option<bool> ForceOption { get; } = new("--force")
    {
        Description = "Overwrite files the template creates.",
    };

    public Option<bool> NonInteractiveOption { get; } = new("--non-interactive")
    {
        Description = "Refuse to prompt.",
    };

    public Option<AllowRunScripts?> AllowScriptsOption { get; } = CreateAllowScriptsOption();

    public Option<bool> ListOption { get; } = new("--list", "-l")
    {
        Description = "List available templates (temporarily unavailable).",
    };

    public Option<string?> FormatOption { get; } = new("--format")
    {
        Description = "Output mode (plain | json). Defaults to plain.",
    };

    private readonly IInteractionService _interaction;
    private readonly IFunctionsProjectResolver _projectResolver;
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IProjectStackConfiguration _configuration;

    internal bool JsonResultWritten { get; private set; }

    internal string? FailureMessage { get; private set; }

    internal override bool WritesJsonOutput(ParseResult parseResult) => UsesJsonFormat(parseResult, FormatOption);

    public NewCommand(
        IInteractionService interaction,
        IFunctionsProjectResolver projectResolver,
        ITemplaterFactory templaterFactory,
        IProjectStackConfiguration configuration)
        : base("new", "Create a new function from a template.", addTemplateNameArgument: false)
    {
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _projectResolver = projectResolver ?? throw new ArgumentNullException(nameof(projectResolver));
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

        Arguments.Add(TemplateArgument);
        Options.Add(NameOption);
        Options.Add(ForceOption);
        Options.Add(NonInteractiveOption);
        Options.Add(AllowScriptsOption);
        Options.Add(ListOption);
        Options.Add(FormatOption);
    }

    // Built-in Boolean values are validated when the command runs, after --format, so JSON output reports them.
    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
    }

    internal override async Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parseResult.GetValue(TemplateArgument)))
        {
            help.RenderCommandHelp(this);
            return 0;
        }

        JsonResultWritten = false;
        FailureMessage = null;
        string? reference = parseResult.GetValue(TemplateArgument)?.Trim();
        WorkingDirectory workingDirectory = parseResult.GetValue(OutputOption)!;
        if (!ValidateWorkingDirectory(workingDirectory))
        {
            return 1;
        }

        ProjectContext? project = await ResolveProjectContextAsync(workingDirectory, cancellationToken);
        if (project is null)
        {
            return 1;
        }

        using Templater templater = CreateTemplater(workingDirectory, project);
        FuncTemplateInfo? template = await SelectTemplateAsync(
            templater, reference, project.LanguageTag, project.ProjectLabel, canPrompt: false, cancellationToken);
        if (template is null)
        {
            return 1;
        }

        ArgumentNullException.ThrowIfNull(reference);
        return RenderTemplateHelp(help, template, reference, _interaction);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        JsonResultWritten = false;
        FailureMessage = null;
        string? format = parseResult.GetValue(FormatOption);
        string outputMode = string.IsNullOrWhiteSpace(format) ? "plain" : format.Trim().ToLowerInvariant();
        if (outputMode is not ("plain" or "json"))
        {
            WriteError($"--format must be one of: plain, json. Got '{format}'.");
            return 1;
        }

        bool json = outputMode == "json";
        string? reference = parseResult.GetValue(TemplateArgument)?.Trim();
        WorkingDirectory workingDirectory = parseResult.GetValue(OutputOption)!;
        if (!ValidateWorkingDirectory(workingDirectory))
        {
            return 1;
        }

        if (GetInvalidBooleanValueError(parseResult) is { } booleanError)
        {
            WriteError(booleanError);
            return 1;
        }

        IReadOnlyList<string> templateTokens = GetTemplateTokens(parseResult, []);
        if (parseResult.GetValue(ListOption))
        {
            if (templateTokens.Count > 0)
            {
                return RejectUnrecognizedTokens(templateTokens);
            }

            WriteError(ListUnavailableMessage);
            return 1;
        }

        ProjectContext? projectContext = await ResolveProjectContextAsync(workingDirectory, cancellationToken);
        if (projectContext is null)
        {
            return 1;
        }

        using Templater templater = CreateTemplater(workingDirectory, projectContext);
        bool canPrompt = !json && !parseResult.GetValue(NonInteractiveOption) && _interaction.IsInteractive;
        FuncTemplateInfo? template = await SelectTemplateAsync(
            templater, reference, projectContext.LanguageTag, projectContext.ProjectLabel, canPrompt, cancellationToken);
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
            FailureMessage = string.Join(Environment.NewLine, failures);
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

        // Item templates add files to an existing project, so --force only lets the template overwrite the files it
        // creates; the rest of the project is never cleared.
        bool force = parseResult.GetValue(ForceOption);
        string outputPath = projectContext.Project.WorkingDirectory.Info.FullName;
        ITemplateCreationResult preflight = await template.InstantiateAsync(
            name, outputPath, parameters, force, dryRun: true, cancellationToken);

        // Output must stay in the project folder and out of .func/ for any template and name, even with --force.
        if (TemplateOutputGuard.DescribeDisallowedOutput(preflight, outputPath) is { } disallowedOutput)
        {
            WriteError($"Cannot create function '{name}': template '{template.Identity}' would write {disallowedOutput}.");
            return 1;
        }

        if ((preflight.Status != CreationResultStatus.Success
                && !(force && preflight.Status == CreationResultStatus.DestructiveChangesDetected))
            || (!force && HasExistingFileChanges(preflight)))
        {
            WriteError(DescribeCreationFailure(template, name, parameters, preflight));
            return 1;
        }

        ITemplateCreationResult result = await template.InstantiateAsync(
            name, outputPath, parameters, force, dryRun: false, cancellationToken);
        if (result.Status != CreationResultStatus.Success)
        {
            WriteError(DescribeCreationFailure(template, name, parameters, result));
            return 1;
        }

        string[] files = [.. result.CreationEffects?.FileChanges.Select(change => change.TargetRelativePath) ?? []];
        PostActionExecutionStatus status = PostActionExecutionStatus.Success;
        if (result.CreationResult?.PostActions.Count > 0)
        {
            // TODO: include per-action results, and name the action that failed or threw, once PostActionDispatcher
            // returns them; it returns only one PostActionExecutionStatus today.
            // A prompt policy declines instead of asking when this run may not prompt.
            AllowRunScripts allowRunScripts = parseResult.GetValue(AllowScriptsOption) ?? AllowRunScripts.Prompt;
            if (allowRunScripts == AllowRunScripts.Prompt && !canPrompt)
            {
                allowRunScripts = AllowRunScripts.No;
            }

            string? postActionError = null;
            Exception? postActionException = null;
            try
            {
                status = await templater.ProcessPostActionsAsync(template, result, isDryRun: false, allowRunScripts, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                || !cancellationToken.IsCancellationRequested)
            {
                // The function's files already exist, so report the failed step instead of an unexpected error.
                status = PostActionExecutionStatus.Failure;
                postActionError = $"Function '{name}' was created, but its post-creation actions failed: {ex.Message}";
                postActionException = ex;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (status != PostActionExecutionStatus.Success)
            {
                WriteError(postActionError ?? $"Function '{name}' was created, but its post-creation actions did not complete.");
                if (postActionException is not null && IsVerbose(parseResult))
                {
                    _interaction.WriteError(postActionException.ToString());
                }
            }
        }

        int exitCode = status == PostActionExecutionStatus.Success ? 0 : 1;
        if (json)
        {
            _interaction.WriteJson(new NewResult(
                Success: exitCode == 0,
                ExitCode: exitCode,
                Error: exitCode == 0 ? null : FailureMessage,
                Template: template.Identity,
                Name: name,
                Language: projectContext.Language.LanguageIdentifier,
                OutputPath: outputPath,
                Files: files,
                PostActionStatus: ToPostActionStatusText(status)));
            JsonResultWritten = true;
        }
        else if (exitCode == 0)
        {
            _interaction.WriteSuccess($"Created function '{name}' from template '{template.Identity}'.");
            foreach (string file in files)
            {
                _interaction.WriteLine($"  {file}");
            }
        }

        return exitCode;
    }

    private bool ValidateWorkingDirectory(WorkingDirectory workingDirectory)
    {
        if (workingDirectory.Exists)
        {
            return true;
        }

        string path = workingDirectory.OriginalPath ?? workingDirectory.Info.FullName;
        WriteError($"The specified path does not exist: '{path}'");
        return false;
    }

    private async Task<ProjectContext?> ResolveProjectContextAsync(
        WorkingDirectory workingDirectory, CancellationToken cancellationToken)
    {
        if (!File.Exists(CliConfigurationPathsOptions.GetProjectConfigPath(workingDirectory.Info)))
        {
            WriteError(
                $"Missing '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}'. "
                    + "Run 'func init' in the project directory first.");
            return null;
        }

        ProjectResolutionResult resolution = await _projectResolver.ResolveProjectAsync(
            new ProjectResolutionContext(workingDirectory), cancellationToken);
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
            language ??= _configuration.Read(workingDirectory.Info).Language is { } configured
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
            WriteError(
                $"Cannot determine the language of this {stack.Descriptor.DisplayName} project, "
                    + "so no function item template can be selected.");
            return null;
        }

        IReadOnlyDictionary<string, string> attributes;
        try
        {
            attributes = await ReadValidatedProjectAttributesAsync(stack, project.WorkingDirectory.Info, cancellationToken);
        }
        catch (ProjectAttributeResolutionException ex)
        {
            WriteError(ex.Message);
            return null;
        }

        string projectLabel = stack.SupportedLanguages.Count > 1
            ? $"{stack.Descriptor.DisplayName} ({language.DisplayName})"
            : stack.Descriptor.DisplayName;
        return new ProjectContext(
            project,
            stack,
            language,
            projectLabel,
            TemplateLanguage.ToTemplateTag(language),
            attributes);
    }

    private Templater CreateTemplater(WorkingDirectory workingDirectory, ProjectContext project)
        => _templaterFactory.Create(new TemplateEngineContext(
            workingDirectory,
            new TemplateEngineProjectContext(
                project.Project.WorkingDirectory, project.Stack.Descriptor.Identifier, project.LanguageTag, project.Attributes)));

    // One outcome per run: any failure, including one alongside declined actions, reports "failure".
    internal static string ToPostActionStatusText(PostActionExecutionStatus status) => status switch
    {
        PostActionExecutionStatus.Success => "success",
        PostActionExecutionStatus.Cancelled => "cancelled",
        _ => "failure",
    };

    private static bool IsMissingTemplateToken(ArgumentResult result)
        => result.Tokens.Count == 0 || result.Tokens[0].Value.StartsWith('-');

    private void WriteError(string message)
    {
        FailureMessage = message;
        _interaction.WriteError(message);
    }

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
            if (candidates.Count != 0 && !string.IsNullOrEmpty(reference))
            {
                TemplateResolutionResult resolved = await templater.MatchItemTemplatesAsync(language, reference, cancellationToken);
                matches = resolved.Templates;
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

        // Like `func templates list`, suggestions and the picker omit hidden templates; naming one still selects it.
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
        List<(string Label, FuncTemplateInfo Template)> choices = [];
        HashSet<string> labels = [with(StringComparer.Ordinal)];
        foreach (FuncTemplateInfo candidate in candidates
            .OrderBy(template => template.Name, StringComparer.Ordinal)
            .ThenBy(template => template.Identity, StringComparer.Ordinal))
        {
            string label = candidates.Count(other =>
                    string.Equals(other.Name, candidate.Name, StringComparison.Ordinal)) > 1
                ? $"{candidate.Name} ({candidate.Identity})"
                : candidate.Name;
            string unique = label;
            for (int suffix = 2; !labels.Add(unique); suffix++)
            {
                unique = $"{label} #{suffix}";
            }

            choices.Add((unique, candidate));
        }

        string selected = await _interaction.PromptForSelectionAsync(
            "Select a template", choices.Select(choice => choice.Label), cancellationToken);
        return choices.Single(choice => string.Equals(choice.Label, selected, StringComparison.Ordinal)).Template;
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
            string files = string.Join(", ", result.CreationEffects?.FileChanges
                .Where(change => change.ChangeKind != ChangeKind.Create)
                .Select(change => change.TargetRelativePath) ?? []);
            return $"Cannot create function '{name}' because these files already exist: {files}. "
                + "Use --force to overwrite them.";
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

    private sealed record ProjectContext(
        FunctionsProject Project,
        IProjectStack Stack,
        LanguageDescriptor Language,
        string ProjectLabel,
        string LanguageTag,
        IReadOnlyDictionary<string, string> Attributes);

    private sealed record NewResult(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("exit_code")] int ExitCode,
        [property: JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? Error,
        [property: JsonPropertyName("template")] string Template,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("language")] string Language,
        [property: JsonPropertyName("output_path")] string OutputPath,
        [property: JsonPropertyName("files")] IReadOnlyList<string> Files,
        [property: JsonPropertyName("post_action_status")] string PostActionStatus);
}
