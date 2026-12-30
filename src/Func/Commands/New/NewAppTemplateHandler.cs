// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Edge.Template;
using Constants = Azure.Functions.Cli.Common.Constants;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Executes selected templates for project creation and adoption.
/// </summary>
/// <remarks>
/// Project content and template-specific options are owned by the template.
/// The stack and language are validated by <see cref="NewAppWorkflow.ResolveAsync"/> before this handler runs.
/// </remarks>
internal sealed class NewAppTemplateHandler(NewAppWorkflow workflow, ITemplaterFactory templaterFactory, IFileSystem fileSystem)
{
    private const string PythonProjectTemplateIdentity = "Azure.Functions.Cli.Python.Project.Python";

    private readonly NewAppWorkflow _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    private readonly ITemplaterFactory _templaterFactory = templaterFactory
        ?? throw new ArgumentNullException(nameof(templaterFactory));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    internal FuncTemplateInfo? GetNamedTemplateForHelp(NewAppRequest request, string name)
    {
        try
        {
            return _workflow.GetNamedTemplateForHelp(request, name);
        }
        catch (ProjectStackResolutionException ex)
        {
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return null;
        }
    }

    /// <summary>
    /// Finds the template that creating a project with <paramref name="stackId"/> and <paramref name="language"/> would use.
    /// </summary>
    /// <returns>
    /// <c>Selected</c> is <see langword="false"/> when the options don't identify a single language;
    /// otherwise <c>Template</c> is <see langword="null"/> after an error is written.
    /// </returns>
    internal async Task<(bool Selected, FuncTemplateInfo? Template)> GetDefaultTemplateForHelpAsync(
        Common.WorkingDirectory output, string? stackId, string? language, string? projectName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);

        (IProjectStack Stack, LanguageDescriptor Language)? selection;
        try
        {
            selection = _workflow.SelectForHelp(stackId, language);
        }
        catch (ProjectStackResolutionException ex)
        {
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return (true, null);
        }

        if (selection is not { } selected)
        {
            return (false, null);
        }

        string stack = selected.Stack.Descriptor.Identifier;
        IDirectory directory = _fileSystem.GetDirectory(output.Info.FullName);
        string? identity = await selected.Stack.GetInitTemplateAsync(
            new ProjectInitContext(ProjectInitOperation.Create, selected.Language, directory, projectName), cancellationToken);
        if (string.IsNullOrWhiteSpace(identity))
        {
            _workflow.Interaction.WriteError($"Stack '{stack}' does not provide a project creation template.");
            return (true, null);
        }

        string tag = TemplateLanguage.ToTemplateTag(selected.Language);
        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(
            output, new TemplateEngineProjectContext(output, stack, tag, new Dictionary<string, string>())));
        IReadOnlyList<FuncTemplateInfo> candidates;
        try
        {
            candidates = (await templater.ListProjectTemplatesAsync(tag, cancellationToken)).Templates;
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return (true, null);
        }

        if (candidates.Where(template => string.Equals(template.Identity, identity, StringComparison.Ordinal)).ToList() is not [var match])
        {
            _workflow.Interaction.WriteError(
                $"Expected one installed project template with identity '{identity}' for stack '{stack}' and language '{tag}'. "
                + $"Install a compatible template package with '{Constants.CliName} new install <package-id>'.");
            return (true, null);
        }

        return (true, match);
    }

    /// <summary>
    /// Selects and preflights a template before persisting CLI configuration and running template creation.
    /// </summary>
    public async Task<int> RunAsync(NewAppRequest request, CancellationToken cancellationToken)
    {
        NewAppResolution? resolution;
        try
        {
            resolution = await _workflow.ResolveAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is ProjectStackResolutionException or ProjectStackConfigurationException)
        {
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return 1;
        }

        return resolution is null ? 1 : await ExecuteAsync(request, resolution, cancellationToken);
    }

    private async Task<int> ExecuteAsync(NewAppRequest request, NewAppResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolution);

        bool creating = resolution.Mode == NewAppMode.Create;
        IDirectory projectDirectory = _fileSystem.GetDirectory(request.WorkingDirectory.Info.FullName);
        if (request.TemplateName is not null && projectDirectory.Exists && !projectDirectory.IsEmpty())
        {
            _workflow.Interaction.WriteError(
                $"The destination '{projectDirectory.FullName}' is not empty. Use --output <empty-directory> to create a project from a named template.");
            return 1;
        }

        string? identity = resolution.TemplateIdentity ?? await resolution.Stack.GetInitTemplateAsync(
            new ProjectInitContext(creating ? ProjectInitOperation.Create : ProjectInitOperation.Adopt,
                resolution.Language, projectDirectory, request.ProjectName), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (identity is null && !creating)
        {
            if (request.UnmatchedTokens.Count > 0)
            {
                return _workflow.RejectExistingProjectTokens(request);
            }

            if (!await _workflow.SaveProjectConfigAsync(request, resolution, cancellationToken))
            {
                return 1;
            }

            return await ReportSuccessAsync(projectDirectory, resolution, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(identity))
        {
            _workflow.Interaction.WriteError(
                $"Stack '{resolution.Stack.Descriptor.Identifier}' did not select a valid template identity for {resolution.Mode}. " +
                "Install a compatible stack workload.");
            return 1;
        }

        string stackId = resolution.Stack.Descriptor.Identifier;
        string language = TemplateLanguage.ToTemplateTag(resolution.Language);
        IReadOnlyDictionary<string, string> validatedAttributes;
        try
        {
            validatedAttributes = await TemplateCommand.ReadValidatedProjectAttributesAsync(
                resolution.Stack, projectDirectory, cancellationToken);
        }
        catch (ProjectAttributeResolutionException ex)
        {
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return 1;
        }

        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(
            request.WorkingDirectory,
            new TemplateEngineProjectContext(request.WorkingDirectory, stackId, language, validatedAttributes)));
        IReadOnlyList<FuncTemplateInfo> candidates;
        try
        {
            candidates = (await templater.ListProjectTemplatesAsync(language, cancellationToken)).Templates;
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return 1;
        }

        FuncTemplateInfo[] matches = [.. candidates
            .Where(template => string.Equals(template.Identity, identity, StringComparison.Ordinal))];
        if (matches.Length != 1)
        {
            string identities = string.Join(", ", candidates.Select(template => template.Identity));
            _workflow.Interaction.WriteError(
                $"Expected one installed project template with identity '{identity}' for stack '{stackId}' " +
                $"and language '{language}', but found {matches.Length}. " +
                $"Install a compatible template package with '{Constants.CliName} new install <package-id>'. Available templates: {identities}.");
            return 1;
        }

        FuncTemplateInfo template = matches[0];
        if (request.TemplateName is { } templateName
            && (!Templater.MatchesReference(template, templateName)
                || (template.TagsCollection.TryGetValue("stack", out string? templateStack)
                    && !string.Equals(templateStack?.Trim(), stackId, StringComparison.OrdinalIgnoreCase))))
        {
            _workflow.Interaction.WriteError(
                $"Project template '{templateName}' changed or is no longer compatible with stack '{stackId}'. Re-run the same command.");
            return 1;
        }

        IReadOnlyList<TemplateConstraintResult> results = await templater.EvaluateConstraintsAsync(template, cancellationToken);
        TemplateConstraintResult[] failures = [.. results
            .Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed)];
        if (failures.Length > 0)
        {
            foreach (TemplateConstraintResult failure in failures)
            {
                _workflow.Interaction.WriteError(TemplateCommand.DescribeConstraintFailure(template, failure));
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
            _workflow.Interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.Message));
            return 1;
        }

        IProjectStack stack = resolution.Stack;
        string outputPath = request.WorkingDirectory.Info.FullName;
        ITemplateCreationResult preflight = await template.InstantiateAsync(
            request.ProjectName, outputPath, parameters, force: false, dryRun: true, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (TemplateOutputGuard.DescribeDisallowedOutput(preflight, outputPath) is { } disallowedOutput)
        {
            _workflow.Interaction.WriteError(
                $"Template '{template.Identity}' would write {disallowedOutput}. Report this to the template author.");
            return 1;
        }

        if (preflight.Status != CreationResultStatus.Success || HasExistingFileChanges(preflight))
        {
            _workflow.Interaction.WriteError(DescribeCreationFailure(resolution, template, preflight, parameters, outputPath));
            return 1;
        }

        if (PythonVersionPinWasIgnored(template, parameters, preflight, outputPath))
        {
            _workflow.Interaction.WriteError(
                "'--python-version' is only supported with '--package-manager uv'. "
                + "Use uv to pin the Python version, or omit '--python-version' and use the desired Python environment with pip.");
            return 1;
        }

        if (creating && !_workflow.PrepareDestination(request))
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
                request.ProjectName, outputPath, parameters, force: false, dryRun: false, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The engine reports generation failures in the result; outside it, only loading the template's files
            // from its package is expected to fail.
            return _workflow.ReportCreationFailed(request, resolution, DescribeTemplateFailure(stack, template, ex.Message));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (result.Status != CreationResultStatus.Success)
        {
            // Files that appeared after the dry run block creation before any project file is written.
            if (IsConflict(result))
            {
                _workflow.Interaction.WriteError(DescribeCreationFailure(resolution, template, result, parameters, outputPath));
                return 1;
            }

            return _workflow.ReportCreationFailed(request, resolution, DescribeCreationFailure(resolution, template, result, parameters, outputPath));
        }

        AllowRunScripts? allowScripts = request.NonInteractive && request.AllowScripts != AllowRunScripts.Yes
            ? AllowRunScripts.No
            : request.AllowScripts;
        PostActionExecutionStatus postActionStatus = await templater.ProcessPostActionsAsync(
            template, result, isDryRun: false, allowScripts, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if ((postActionStatus & PostActionExecutionStatus.Failure) != 0)
        {
            _workflow.Interaction.WriteError(
                "The template ran, but post-creation actions did not complete successfully. " +
                "Review the diagnostics and any manual instructions above.");
            return 1;
        }

        return await ReportSuccessAsync(projectDirectory, resolution, cancellationToken);
    }

    private async Task<int> ReportSuccessAsync(IDirectory projectDirectory, NewAppResolution resolution, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (resolution.Mode == NewAppMode.Create)
        {
            return await _workflow.ReportInitializedAsync(projectDirectory, resolution.Stack, cancellationToken);
        }

        _workflow.WriteSuccess(resolution.Mode == NewAppMode.Complete
            ? "Existing project completed for " : "Existing project adopted for ", resolution.Stack);
        return 0;
    }

    private string DescribeCreationFailure(
        NewAppResolution resolution,
        FuncTemplateInfo template,
        ITemplateCreationResult result,
        IReadOnlyDictionary<string, string> parameters,
        string outputPath)
    {
        IProjectStack stack = resolution.Stack;
        if (IsConflict(result))
        {
            string currentDirectory = _fileSystem.CurrentDirectory.FullName;
            string files = string.Join(", ", result.CreationEffects?.FileChanges
                .Where(change => change.ChangeKind != ChangeKind.Create)
                .Select(change => TemplateOutputPaths.ToDisplayPath(change.TargetRelativePath, outputPath, currentDirectory)) ?? []);
            return $"Cannot initialize the project because these files already exist: {files}. "
                + (resolution.Mode == NewAppMode.Create
                    ? "Use --output <empty-directory> to create a fresh project."
                    : "Choose an adoption template that only adds new files; existing project files must be preserved.");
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

    private static bool PythonVersionPinWasIgnored(
        FuncTemplateInfo template,
        IReadOnlyDictionary<string, string> parameters,
        ITemplateCreationResult preflight,
        string outputPath)
    {
        if (!string.Equals(template.Identity, PythonProjectTemplateIdentity, StringComparison.Ordinal)
            || !parameters.ContainsKey("PythonVersion")
            || !template.HostData.SymbolInfo.TryGetValue("PythonVersion", out FuncTemplateSymbol? symbol)
            || !string.Equals(symbol.LongName, "python-version", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string pinPath = Path.GetFullPath(Path.Combine(outputPath, ".python-version"));
        bool createsPin = preflight.CreationEffects?.FileChanges.Any(change =>
            string.Equals(TemplateOutputPaths.GetFullPath(change.TargetRelativePath, outputPath), pinPath, pathComparison)) == true;
        return !createsPin;
    }
}
