// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Commands.Templating;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Commands.Init;

/// <summary>
/// The template-based <c>func init</c> flow: creates projects from the installed <c>func-{stack}</c> project template,
/// and adopts or completes existing projects.
/// </summary>
/// <remarks>
/// Project content is owned by the template, which also owns the meaning of every option after the project path. The
/// selected stack can supply template values through <see cref="IProjectInitializer.GetTemplateValuesAsync"/> and contribute
/// non-scaffolding setup through <see cref="IProjectInitializer.ConfigureProjectAsync"/>. This flow does not parse stack init options.
/// The stack and language are validated by <see cref="InitWorkflow.ResolveAsync"/> before this handler runs.
/// </remarks>
internal sealed class TemplatedInitHandler(InitWorkflow workflow, ITemplaterFactory templaterFactory)
{
    private readonly InitWorkflow _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    private readonly ITemplaterFactory _templaterFactory = templaterFactory
        ?? throw new ArgumentNullException(nameof(templaterFactory));

    /// <summary>
    /// Adopts a project that predates <c>.func/config.json</c>, or completes a config missing its language, without
    /// creating project content.
    /// </summary>
    /// <remarks>
    /// The stack and language are resolved by <see cref="InitWorkflow.ResolveAsync"/>, which never auto-selects the
    /// stack of an existing project. Completion adds only the missing language and preserves every other key in the
    /// config.
    /// </remarks>
    public async Task<int> ReconcileExistingAsync(InitRequest request,
        InitResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolution);
        DirectoryInfo directory = request.WorkingDirectory.Info;
        switch (resolution.Mode)
        {
            case InitMode.Complete:
                await _workflow.Configuration.AddMissingLanguageAsync(directory, resolution.Stack, resolution.Language, cancellationToken);
                _workflow.WriteSuccess("Existing project completed for ", resolution.Stack);
                _workflow.WriteMissingAttributesHint(resolution.MissingAttributes);
                return 0;

            case InitMode.Adopt:
                await _workflow.CreateConfigurationAsync(directory, resolution, cancellationToken);
                _workflow.WriteConfigWritten();
                _workflow.WriteSuccess("Existing project adopted for ", resolution.Stack);
                return 0;

            default:
                throw new ArgumentOutOfRangeException(nameof(resolution), resolution.Mode, null);
        }
    }

    /// <summary>
    /// Writes <c>.func/config.json</c>, then creates the project from the installed <c>func-{stack}</c> project
    /// template for the resolved language.
    /// </summary>
    /// <returns>
    /// The exit code, or <see langword="null"/> when no project template is installed for the resolved language.
    /// </returns>
    public async Task<int?> TryCreateAsync(InitRequest request,
        InitResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolution);

        IProjectInitializer initializer = resolution.Initializer;
        string stackId = resolution.Stack.Descriptor.Identifier;
        string language = TemplateLanguage.ToTemplateTag(resolution.Language);
        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(
            request.WorkingDirectory,
            new TemplateEngineProjectContext(request.WorkingDirectory, stackId, language, resolution.Attributes)));
        IReadOnlyList<FuncTemplateInfo> candidates;
        try
        {
            candidates = (await templater.ListProjectTemplatesAsync(language, cancellationToken)).Templates;
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            _workflow.Interaction.WriteError(ex.Message);
            return 1;
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        // Once project templates exist for the language, failures never fall back to stack scaffolding.
        string defaultShortName = $"func-{stackId}";
        FuncTemplateInfo[] defaults = [.. candidates
            .Where(template => template.ShortNameList.Contains(defaultShortName, StringComparer.OrdinalIgnoreCase))];
        if (defaults.Length != 1)
        {
            string identities = string.Join(", ", candidates.Select(template => template.Identity));
            _workflow.Interaction.WriteError(
                $"Expected one default project template named '{defaultShortName}' for language '{language}', " +
                $"but found {defaults.Length}. Matching templates: {identities}.");
            return 1;
        }

        FuncTemplateInfo template = defaults[0];
        IReadOnlyList<TemplateConstraintResult> results = await templater.EvaluateConstraintsAsync(template, cancellationToken);
        TemplateConstraintResult[] failures = [.. results
            .Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed)];
        if (failures.Length > 0)
        {
            foreach (TemplateConstraintResult failure in failures)
            {
                // Init evaluates with the chosen stack and its defaults, so a result without guidance is an authoring problem.
                string guidance = string.IsNullOrWhiteSpace(failure.CallToAction)
                    ? "Report this to the template author."
                    : failure.CallToAction;
                _workflow.Interaction.WriteError(
                    $"Template '{template.Identity}': {failure.ConstraintType} ({failure.EvaluationStatus}): " +
                    $"{failure.LocalizedErrorMessage} {guidance}");
            }

            return 1;
        }

        IReadOnlyDictionary<string, string> parameters;
        try
        {
            parameters = TemplateArgumentBinder.Bind(
                template,
                request.UnmatchedTokens,
                request.ReservedOptions,
                out IReadOnlyList<string> unrecognizedTokens);
            if (unrecognizedTokens.Count > 0)
            {
                return _workflow.RejectUnmatchedTokens(unrecognizedTokens);
            }
        }
        catch (InvalidOperationException ex)
        {
            _workflow.Interaction.WriteError(ex.Message);
            return 1;
        }

        InitContext context = new(request.WorkingDirectory, request.ProjectName, resolution.Language, request.Force);
        IReadOnlyDictionary<string, string> values;
        try
        {
            values = await initializer.GetTemplateValuesAsync(context, cancellationToken);
        }
        catch (Exception ex) when (ex is ArgumentException || InitWorkflow.IsExpectedStackFailure(ex))
        {
            _workflow.Interaction.WriteError($"Couldn't get template values for stack '{stackId}': {ex.Message}");
            return 1;
        }

        try
        {
            values = StackAttributeRules.Validate(values, $"from stack '{stackId}'",
                "Template value", "Report this to the workload author.");
        }
        catch (ArgumentException ex)
        {
            _workflow.Interaction.WriteError(ex.Message);
            return 1;
        }

        // Discovery precedes the hook. Create a second host only if the stack returned values.
        using Templater? creation = values.Count == 0 ? null : _templaterFactory.Create(new TemplateEngineContext(
            request.WorkingDirectory,
            new TemplateEngineProjectContext(request.WorkingDirectory, stackId, language, resolution.Attributes, values)));
        if (creation is not null)
        {
            template = new FuncTemplateInfo(template.Template, template.HostData, creation.Settings);
        }

        IProjectStack stack = resolution.Stack;
        string outputPath = request.WorkingDirectory.Info.FullName;
        ITemplateCreationResult preflight = await template.InstantiateAsync(
            context.ProjectName, outputPath, parameters, context.Force, dryRun: true, cancellationToken);

        // The CLI owns .func/ and template output must stay in the project folder, even with --force. The engine passes
        // "." and ".." segments through unresolved, so each planned path is resolved against the folder first.
        if (DescribeDisallowedOutput(preflight, outputPath) is { } disallowedOutput)
        {
            _workflow.Interaction.WriteError(
                $"Template '{template.Identity}' would write {disallowedOutput}. Report this to the template author.");
            return 1;
        }

        if ((preflight.Status != CreationResultStatus.Success
                && !(context.Force && preflight.Status == CreationResultStatus.DestructiveChangesDetected))
            || (!context.Force && HasExistingFileChanges(preflight)))
        {
            _workflow.Interaction.WriteError(DescribeCreationFailure(stack, template, preflight, parameters));
            return 1;
        }

        if (!await _workflow.PrepareDestinationAsync(context, cancellationToken))
        {
            return 1;
        }

        if (!await _workflow.SaveProjectConfigAsync(request, resolution, cancellationToken))
        {
            return 1;
        }

        ITemplateCreationResult result;
        try
        {
            result = await template.InstantiateAsync(
                context.ProjectName, outputPath, parameters, context.Force, dryRun: false, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The engine reports generation failures in the result; outside it, only loading the template's files
            // from its package is expected to fail.
            return _workflow.ReportCreationFailed(request, DescribeTemplateFailure(stack, template, ex.Message));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (result.Status != CreationResultStatus.Success)
        {
            // Files that appeared after the dry run block creation before any project file is written.
            if (IsConflict(result))
            {
                _workflow.Interaction.WriteError(DescribeCreationFailure(stack, template, result, parameters));
                return 1;
            }

            return _workflow.ReportCreationFailed(request, DescribeCreationFailure(stack, template, result, parameters));
        }

        PostActionExecutionStatus postActionStatus = await (creation ?? templater).ProcessPostActionsAsync(
            template, result, isDryRun: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (postActionStatus != PostActionExecutionStatus.Success)
        {
            _workflow.Interaction.WriteError(
                "The project was created, but post-creation actions did not complete successfully. " +
                "Review the diagnostics and any manual instructions above.");
        }

        // Stack setup is independent of post-actions, so it still runs after an action fails; init then reports
        // failure instead of success.
        try
        {
            await initializer.ConfigureProjectAsync(context, cancellationToken);
        }
        catch (Exception ex) when (InitWorkflow.IsExpectedStackFailure(ex))
        {
            return _workflow.ReportCreationFailed(
                request, $"Couldn't set up the {stack.Descriptor.DisplayName} project: {ex.Message}");
        }

        // Stack setup may observe cancellation and return normally; a cancelled init never reports success.
        cancellationToken.ThrowIfCancellationRequested();

        if (postActionStatus != PostActionExecutionStatus.Success)
        {
            return 1;
        }

        return await _workflow.ReportInitializedAsync(request.WorkingDirectory.Info, stack, cancellationToken);
    }

    private static string DescribeCreationFailure(IProjectStack stack, FuncTemplateInfo template,
        ITemplateCreationResult result, IReadOnlyDictionary<string, string> parameters)
    {
        if (IsConflict(result))
        {
            string files = string.Join(", ", result.CreationEffects?.FileChanges
                .Where(change => change.ChangeKind != ChangeKind.Create)
                .Select(change => change.TargetRelativePath) ?? []);
            return $"Cannot initialize the project because these files already exist: {files}. "
                + "Use --force to replace the directory contents.";
        }

        if (result.Status == CreationResultStatus.InvalidParamValues && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            List<string> errors = [];
            foreach (string name in result.ErrorMessage.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!template.ParameterDefinitions.TryGetValue(name, out ITemplateParameter? definition))
                {
                    return DescribeTemplateFailure(stack, template, result.ErrorMessage);
                }

                string option = template.HostData.SymbolInfo.TryGetValue(name, out FuncTemplateSymbol? symbol)
                    && !string.IsNullOrEmpty(symbol.LongName) ? $"--{symbol.LongName}" : name;
                string error = parameters.TryGetValue(name, out string? value)
                    ? $"Invalid value '{value}' for '{option}'."
                    : $"Invalid value for '{option}'.";
                if (definition.Choices is { Count: > 0 } choices)
                {
                    error += $" Valid values: {string.Join(", ", choices.Keys)}.";
                }

                errors.Add(error);
            }

            if (errors.Count > 0)
            {
                return DescribeTemplateFailure(stack, template, string.Join(" ", errors));
            }
        }

        return DescribeTemplateFailure(stack, template, result.ErrorMessage ?? result.Status.ToString());
    }

    private static string DescribeTemplateFailure(IProjectStack stack, FuncTemplateInfo template, string reason)
        => $"Couldn't create the {stack.Descriptor.DisplayName} project from template '{template.Identity}': {reason}";

    private static bool IsConflict(ITemplateCreationResult result)
        => HasExistingFileChanges(result) || result.Status == CreationResultStatus.DestructiveChangesDetected;

    private static bool HasExistingFileChanges(ITemplateCreationResult result)
        => result.CreationEffects?.FileChanges.Any(change => change.ChangeKind != ChangeKind.Create) == true;

    private static string? DescribeDisallowedOutput(ITemplateCreationResult result, string projectPath)
    {
        foreach (string path in result.CreationEffects?.FileChanges.Select(change => change.TargetRelativePath) ?? [])
        {
            string relativePath = Path.GetRelativePath(projectPath, Path.GetFullPath(path.Replace('\\', '/'), projectPath));
            if (Path.IsPathRooted(relativePath)
                || relativePath == ".."
                || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                return $"'{path}' outside the project folder";
            }

            string folder = relativePath.Split(Path.DirectorySeparatorChar)[0];
            if (string.Equals(folder, CliConfigurationNames.ProjectConfigFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return $"'{path}' under .func/, which the CLI owns";
            }
        }

        return null;
    }
}
