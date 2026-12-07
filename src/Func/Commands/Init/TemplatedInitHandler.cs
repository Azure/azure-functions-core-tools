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
/// Executes selected templates for project creation and adoption.
/// </summary>
/// <remarks>
/// Project content and template-specific options are owned by the template.
/// The stack and language are validated by <see cref="InitWorkflow.ResolveAsync"/> before this handler runs.
/// </remarks>
internal sealed class TemplatedInitHandler(InitWorkflow workflow, ITemplaterFactory templaterFactory)
{
    private readonly InitWorkflow _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    private readonly ITemplaterFactory _templaterFactory = templaterFactory
        ?? throw new ArgumentNullException(nameof(templaterFactory));

    /// <summary>
    /// Selects and preflights a template before persisting CLI configuration and running template creation.
    /// </summary>
    public async Task<int> ExecuteAsync(InitRequest request,
        InitResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolution);

        bool creating = resolution.Mode == InitMode.Create;
        string? identity = resolution.TemplateIdentity ?? await resolution.Stack.GetInitTemplateAsync(
            new ProjectInitContext(creating ? ProjectInitOperation.Create : ProjectInitOperation.Adopt,
                resolution.Language, request.WorkingDirectory.Directory, request.ProjectName), cancellationToken);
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

            return await ReportSuccessAsync(request, resolution, cancellationToken);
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
        IEnumerable<KeyValuePair<string, string>> attributes;
        try
        {
            attributes = await resolution.Stack.ReadProjectAttributesAsync(
                request.WorkingDirectory.Directory, cancellationToken);
        }
        catch (ProjectAttributeResolutionException ex)
        {
            _workflow.Interaction.WriteError(
                $"Could not detect project attributes in '{request.WorkingDirectory.Directory.FullName}': "
                    + ex.Message);
            return 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<string, string> validatedAttributes;
        try
        {
            validatedAttributes = StackAttributeRules.Validate(attributes, $"stack '{stackId}'");
        }
        catch (ArgumentException ex)
        {
            _workflow.Interaction.WriteError(ex.Message);
            return 1;
        }

        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(
            request.WorkingDirectory,
            new TemplateEngineProjectContext(
                request.WorkingDirectory.Directory, stackId, language, validatedAttributes)));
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

        FuncTemplateInfo[] matches = [.. candidates
            .Where(template => string.Equals(template.Identity, identity, StringComparison.Ordinal))];
        if (matches.Length != 1)
        {
            string identities = string.Join(", ", candidates.Select(template => template.Identity));
            _workflow.Interaction.WriteError(
                $"Expected one installed project template with identity '{identity}' for stack '{stackId}' " +
                $"and language '{language}', but found {matches.Length}. " +
                $"Install a compatible template package with 'func templates install <package-id>'. Available templates: {identities}.");
            return 1;
        }

        FuncTemplateInfo template = matches[0];
        if (request.TemplateName is { } templateName
            && (!template.ShortNameList.Contains(templateName, StringComparer.OrdinalIgnoreCase)
                || (template.TagsCollection.TryGetValue("stack", out string? templateStack)
                    && !string.Equals(templateStack?.Trim(), stackId, StringComparison.OrdinalIgnoreCase))))
        {
            _workflow.Interaction.WriteError(
                $"Project template '{templateName}' changed or is no longer compatible with stack '{stackId}'. Re-run 'func init'.");
            return 1;
        }

        IReadOnlyList<TemplateConstraintResult> results = await templater.EvaluateConstraintsAsync(template, cancellationToken);
        TemplateConstraintResult[] failures = [.. results
            .Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed)];
        if (failures.Length > 0)
        {
            foreach (TemplateConstraintResult failure in failures)
            {
                string? guidance = failure.CallToAction;
                if (string.IsNullOrWhiteSpace(guidance)
                    && failure.EvaluationStatus == TemplateConstraintResult.Status.NotEvaluated)
                {
                    guidance = "Report this to the template author.";
                }

                _workflow.Interaction.WriteError(
                    $"Template '{template.Identity}': {failure.ConstraintType} ({failure.EvaluationStatus}): " +
                    failure.LocalizedErrorMessage + (string.IsNullOrWhiteSpace(guidance) ? string.Empty : $" {guidance}"));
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

        IProjectStack stack = resolution.Stack;
        bool force = creating && request.Force;
        string outputPath = request.WorkingDirectory.Directory.FullName;
        ITemplateCreationResult preflight = await template.InstantiateAsync(
            request.ProjectName, outputPath, parameters, force, dryRun: true, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // The CLI owns .func/ and template output must stay in the project folder, even with --force. The engine passes
        // "." and ".." segments through unresolved, so each planned path is resolved against the folder first.
        if (DescribeDisallowedOutput(preflight, outputPath) is { } disallowedOutput)
        {
            _workflow.Interaction.WriteError(
                $"Template '{template.Identity}' would write {disallowedOutput}. Report this to the template author.");
            return 1;
        }

        if ((preflight.Status != CreationResultStatus.Success
                && !(force && preflight.Status == CreationResultStatus.DestructiveChangesDetected))
            || (!force && HasExistingFileChanges(preflight)))
        {
            _workflow.Interaction.WriteError(DescribeCreationFailure(resolution, template, preflight, parameters));
            return 1;
        }

        if (creating && !await _workflow.PrepareDestinationAsync(request, cancellationToken))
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
                request.ProjectName, outputPath, parameters, force, dryRun: false, cancellationToken);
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
                _workflow.Interaction.WriteError(DescribeCreationFailure(resolution, template, result, parameters));
                return 1;
            }

            return _workflow.ReportCreationFailed(request, resolution, DescribeCreationFailure(resolution, template, result, parameters));
        }

        PostActionExecutionStatus postActionStatus = await templater.ProcessPostActionsAsync(
            template, result, isDryRun: false, request.AllowScripts, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if ((postActionStatus & PostActionExecutionStatus.Failure) != 0)
        {
            _workflow.Interaction.WriteError(
                "The template ran, but post-creation actions did not complete successfully. " +
                "Review the diagnostics and any manual instructions above.");
            return 1;
        }

        return await ReportSuccessAsync(request, resolution, cancellationToken);
    }

    private async Task<int> ReportSuccessAsync(InitRequest request, InitResolution resolution, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (resolution.Mode == InitMode.Create)
        {
            return await _workflow.ReportInitializedAsync(
                request.WorkingDirectory.Directory, resolution.Stack, cancellationToken);
        }

        _workflow.WriteSuccess(resolution.Mode == InitMode.Complete
            ? "Existing project completed for " : "Existing project adopted for ", resolution.Stack);
        return 0;
    }

    private static string DescribeCreationFailure(InitResolution resolution, FuncTemplateInfo template,
        ITemplateCreationResult result, IReadOnlyDictionary<string, string> parameters)
    {
        IProjectStack stack = resolution.Stack;
        if (IsConflict(result))
        {
            string files = string.Join(", ", result.CreationEffects?.FileChanges
                .Where(change => change.ChangeKind != ChangeKind.Create)
                .Select(change => change.TargetRelativePath) ?? []);
            return $"Cannot initialize the project because these files already exist: {files}. "
                + (resolution.Mode == InitMode.Create
                    ? "Use --force to replace the directory contents."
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
