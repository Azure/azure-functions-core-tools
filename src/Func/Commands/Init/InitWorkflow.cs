// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Workloads;

namespace Azure.Functions.Cli.Commands.Init;

/// <summary>
/// How <c>func init</c> handles the target directory.
/// </summary>
internal enum InitMode
{
    /// <summary>
    /// Writes <c>.func/config.json</c>, then creates project content.
    /// </summary>
    Create,

    /// <summary>
    /// Writes <c>.func/config.json</c> for a project with <c>host.json</c> but no CLI config.
    /// </summary>
    Adopt,

    /// <summary>
    /// Adds the missing language to <c>.func/config.json</c> for a multi-language stack.
    /// </summary>
    Complete,
}

/// <summary>
/// The stack, language, mode, and optional explicit template identity resolved before writes.
/// </summary>
internal sealed record InitResolution(IProjectStack Stack, LanguageDescriptor Language, InitMode Mode, string? TemplateIdentity = null);

/// <summary>
/// Steps shared by the <c>func init</c> routes: stack and language validation against the installed stack
/// descriptors, destination preparation, <c>.func/config.json</c> persistence through
/// <see cref="IProjectStackConfiguration"/>, and success reporting.
/// </summary>
internal sealed class InitWorkflow(
    IInteractionService interaction,
    IWorkloadHintRenderer hintRenderer,
    IProjectStackConfiguration configuration,
    InstalledProjectStackCatalog catalog,
    IFunctionsProjectResolver projectResolver,
    IHostJsonBundleSectionReader bundleSectionReader,
    InstalledBundleScanner bundleScanner,
    ITemplaterFactory templaterFactory)
{
    private readonly IInteractionService _interaction = interaction
        ?? throw new ArgumentNullException(nameof(interaction));
    private readonly IWorkloadHintRenderer _hintRenderer = hintRenderer
        ?? throw new ArgumentNullException(nameof(hintRenderer));
    private readonly InstalledProjectStackCatalog _catalog = catalog
        ?? throw new ArgumentNullException(nameof(catalog));
    private readonly IFunctionsProjectResolver _projectResolver = projectResolver
        ?? throw new ArgumentNullException(nameof(projectResolver));
    private readonly IHostJsonBundleSectionReader _bundleSectionReader = bundleSectionReader
        ?? throw new ArgumentNullException(nameof(bundleSectionReader));
    private readonly InstalledBundleScanner _bundleScanner = bundleScanner
        ?? throw new ArgumentNullException(nameof(bundleScanner));
    private readonly ITemplaterFactory _templaterFactory = templaterFactory
        ?? throw new ArgumentNullException(nameof(templaterFactory));

    public IInteractionService Interaction => _interaction;

    /// <summary>
    /// The only reader and writer of <c>.func/config.json</c> for <c>func init</c>.
    /// </summary>
    public IProjectStackConfiguration Configuration { get; } = configuration
        ?? throw new ArgumentNullException(nameof(configuration));

    /// <summary>
    /// Validates the stack and language for <paramref name="request"/> and picks the mode, before any route writes.
    /// </summary>
    /// <returns>The resolution, or <see langword="null"/> after an error or hint has been written.</returns>
    /// <remarks>
    /// <para>
    /// Named templates contribute stack and language metadata. Otherwise the stack comes from <c>--stack</c>,
    /// then from the project: <c>stack.runtime</c> in <c>.func/config.json</c>,
    /// otherwise <c>FUNCTIONS_WORKER_RUNTIME</c> in <c>local.settings.json</c>, matched against each installed stack's
    /// worker runtime. A value that doesn't identify an installed stack, or that conflicts with <c>--stack</c>, is
    /// refused. With no signal, a sole installed stack is selected for a new project; otherwise the user is prompted
    /// interactively, or the command refuses non-interactively. An existing project is never auto-selected.
    /// </para>
    /// <para>
    /// The language comes from <c>--language</c>, the persisted language, or the project detected for the stack, and
    /// must agree with each of them. A multi-language stack without one prompts interactively or is refused.
    /// </para>
    /// </remarks>
    /// <exception cref="ProjectStackResolutionException">The stack or language can't be resolved.</exception>
    /// <exception cref="ProjectStackConfigurationException">The project configuration can't be read.</exception>
    public async Task<InitResolution?> ResolveAsync(InitRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        WorkingDirectory directory = request.WorkingDirectory;
        ProjectStackSettings settings = request.Force ? new() : Configuration.Read(directory.Info);

        if (request.TemplateName is { } templateName)
        {
            if (settings.IsAdoptable || settings.HasProjectConfig)
            {
                _interaction.WriteError(
                    "A named template cannot be applied to an existing project. Pass --force to re-initialize, " +
                    "or omit the template name to adopt or repair an eligible project.");
                return null;
            }

            return await ResolveNamedTemplateAsync(request, templateName, settings, cancellationToken);
        }

        IProjectStack? stack = await SelectStackAsync(
            request.RequestedStack, settings, cancellationToken);
        if (stack is null)
        {
            return null;
        }

        string? explicitLanguage = request.Language;
        LanguageDescriptor? language = explicitLanguage is null
            ? null
            : InstalledProjectStackCatalog.ResolveLanguage(stack, explicitLanguage, "--language");
        if (settings.Language is { } persistedLanguage)
        {
            LanguageDescriptor persisted = InstalledProjectStackCatalog.ResolveLanguage(
                stack, persistedLanguage, ProjectStackSettings.LanguageSource);
            if (language is not null && persisted != language)
            {
                throw new ProjectStackResolutionException(
                    $"--language '{explicitLanguage}' conflicts with {ProjectStackSettings.LanguageSource} " +
                    $"'{persistedLanguage}'.");
            }

            language ??= persisted;
        }

        bool complete = settings.HasProjectConfig && settings.Language is null && stack.SupportedLanguages.Count > 1;
        if (settings.IsAdoptable || complete)
        {
            LanguageDescriptor? detected = await DetectLanguageAsync(directory, stack, cancellationToken);
            if (language is not null && detected is not null && detected != language)
            {
                string source = explicitLanguage is null ? ProjectStackSettings.LanguageSource : "--language";
                throw new ProjectStackResolutionException(
                    $"{source} '{explicitLanguage ?? settings.Language}' conflicts with detected project language " +
                    $"'{detected.LanguageIdentifier}' for stack '{stack.Descriptor.Identifier}'.");
            }

            language ??= detected;
        }

        if (settings.HasProjectConfig && !complete)
        {
            _interaction.WriteError(
                "This directory already contains a Functions project " +
                $"('{CliConfigurationPathsOptions.ProjectConfigDisplayPath}' is present). " +
                "Pass --force to re-initialize.");
            return null;
        }

        language ??= await SelectLanguageAsync(stack, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        InitMode mode = complete ? InitMode.Complete : settings.IsAdoptable ? InitMode.Adopt : InitMode.Create;
        return new InitResolution(stack, language, mode);
    }

    private async Task<InitResolution?> ResolveNamedTemplateAsync(
        InitRequest request, string name, ProjectStackSettings settings, CancellationToken cancellationToken)
    {
        IReadOnlyList<NamedTemplateCandidate>? candidates = await FindNamedTemplateCandidatesAsync(request, name, cancellationToken);
        if (candidates is null)
        {
            return null;
        }

        NamedTemplateCandidate selected;
        if (candidates is [var only])
        {
            selected = only;
        }
        else if (!_interaction.IsInteractive)
        {
            string choices = string.Join("; ", candidates.Select(DescribeCandidate));
            _interaction.WriteError(
                $"Multiple project templates named '{name}' match: {choices}. Specify --stack and/or --language, " +
                "choose interactively, or uninstall the unwanted template.");
            return null;
        }
        else
        {
            selected = await _interaction.PromptForSelectionAsync(
                $"Select a project template named '{name}':", candidates, DescribeCandidate, cancellationToken);
        }

        IProjectStack? stack = selected.TaggedStack is { } selectedStack
            ? _catalog.ResolveProjectStack(settings, selectedStack)
            : await SelectStackAsync(request.RequestedStack, settings, cancellationToken,
                [.. _catalog.Stacks.Where(candidate => SupportsTemplateLanguage(candidate, selected.LanguageTag, request.Language))]);
        if (stack is null)
        {
            return null;
        }

        List<LanguageDescriptor> compatibleLanguages = [.. stack.SupportedLanguages.Where(language =>
            string.Equals(TemplateLanguage.ToTemplateTag(language), selected.LanguageTag, StringComparison.OrdinalIgnoreCase))];
        LanguageDescriptor language;
        if (request.Language is { } requestedLanguage)
        {
            language = InstalledProjectStackCatalog.ResolveLanguage(stack, requestedLanguage, "--language");
            if (!compatibleLanguages.Contains(language))
            {
                throw new ProjectStackResolutionException(
                    $"--language '{requestedLanguage}' conflicts with template '{name}' language '{selected.LanguageTag}'.");
            }
        }
        else if (compatibleLanguages.Count == 0)
        {
            throw new ProjectStackResolutionException(
                $"Template '{name}' language '{selected.LanguageTag}' is not supported by stack '{stack.Descriptor.Identifier}'.");
        }
        else
        {
            language = await SelectLanguageAsync(stack, cancellationToken, compatibleLanguages);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new InitResolution(stack, language, InitMode.Create, selected.Identity);
    }

    /// <summary>
    /// Resolves named-template help without inspecting or changing the destination project, or prompting.
    /// </summary>
    internal async Task<FuncTemplateInfo?> GetHelpTemplateAsync(InitRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TemplateName);
        IReadOnlyList<NamedTemplateCandidate>? candidates = await FindNamedTemplateCandidatesAsync(
            request, request.TemplateName, cancellationToken);
        if (candidates is null)
        {
            return null;
        }

        if (candidates is [var only])
        {
            return only.Template;
        }

        _interaction.WriteError(
            $"Multiple project templates named '{request.TemplateName}' match: " +
            $"{string.Join("; ", candidates.Select(DescribeCandidate))}. Specify --stack and/or --language.");
        return null;
    }

    private async Task<IReadOnlyList<NamedTemplateCandidate>?> FindNamedTemplateCandidatesAsync(
        InitRequest request, string name, CancellationToken cancellationToken)
    {
        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(request.WorkingDirectory));
        IReadOnlyList<FuncTemplateInfo> templates;
        try
        {
            templates = (await templater.ListProjectTemplatesByNameAsync(name, cancellationToken)).Templates;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            _interaction.WriteError(ex.Message);
            return null;
        }

        if (templates.Count == 0)
        {
            _interaction.WriteError(
                $"No installed project template has the short name '{name}'. Check the name or install a template package " +
                "with 'func templates install <package-id>'.");
            return null;
        }

        IReadOnlyList<IProjectStack> installed = _catalog.Stacks;
        if (installed.Count == 0)
        {
            RenderHint(WorkloadHintKind.NoWorkloadsInstalled);
            return null;
        }

        IProjectStack? requestedStack = request.RequestedStack is null ? null : _catalog.FindStack(request.RequestedStack);
        if (request.RequestedStack is not null && requestedStack is null)
        {
            RenderHint(WorkloadHintKind.NoMatchingStack, request.RequestedStack);
            return null;
        }

        List<NamedTemplateCandidate> candidates = [];
        foreach (FuncTemplateInfo template in templates)
        {
            template.TagsCollection.TryGetValue("stack", out string? stackTag);
            template.TagsCollection.TryGetValue("language", out string? languageTag);
            if (string.IsNullOrWhiteSpace(languageTag) || (stackTag is not null && string.IsNullOrWhiteSpace(stackTag)))
            {
                continue;
            }

            IProjectStack? taggedStack = stackTag is null ? null : _catalog.FindStack(stackTag);
            if ((stackTag is not null && taggedStack is null)
                || (taggedStack is not null && requestedStack is not null && taggedStack.Descriptor != requestedStack.Descriptor))
            {
                continue;
            }

            IProjectStack? matchingStack = taggedStack ?? requestedStack;
            IEnumerable<IProjectStack> matchingStacks = matchingStack is null ? installed : [matchingStack];
            if (matchingStacks.Any(stack => SupportsTemplateLanguage(stack, languageTag, request.Language)))
            {
                candidates.Add(new(template.Identity, template.Name, taggedStack, stackTag, languageTag, template));
            }
        }

        if (candidates.Count == 0)
        {
            string available = string.Join("; ", templates.Select(template =>
            {
                template.TagsCollection.TryGetValue("stack", out string? stackTag);
                template.TagsCollection.TryGetValue("language", out string? languageTag);
                return $"{template.Identity} (stack: {stackTag ?? "unspecified"}, language: {languageTag ?? "missing"})";
            }));
            _interaction.WriteError(
                $"No project template named '{name}' is compatible with the installed stacks and the specified options. " +
                $"Check the template's language and stack tags and --stack/--language, or run 'func workload search --stack'. " +
                $"Matching templates: {available}.");
            return null;
        }

        return candidates;
    }

    private static bool SupportsTemplateLanguage(IProjectStack stack, string languageTag, string? requestedLanguage)
        => stack.SupportedLanguages.Any(language =>
            string.Equals(TemplateLanguage.ToTemplateTag(language), languageTag, StringComparison.OrdinalIgnoreCase)
            && (requestedLanguage is null || language.IsMatch(requestedLanguage)));

    private static string DescribeCandidate(NamedTemplateCandidate candidate)
        => $"{candidate.Name} ({candidate.Identity}, stack: {candidate.StackTag ?? "unspecified"}, language: {candidate.LanguageTag})";

    private sealed record NamedTemplateCandidate(
        string Identity, string Name, IProjectStack? TaggedStack, string? StackTag, string LanguageTag, FuncTemplateInfo Template);

    /// <summary>
    /// Creates the project folder and, with <c>--force</c>, clears it after confirmation.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the folder is ready; otherwise <see langword="false"/> after an error or hint.
    /// </returns>
    public async Task<bool> PrepareDestinationAsync(InitRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DirectoryInfo directory = request.WorkingDirectory.Info;
        try
        {
            request.WorkingDirectory.CreateIfNotExists();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _interaction.WriteError($"Couldn't create the project folder '{directory.FullName}': {ex.Message}");
            _interaction.WriteHint("Nothing was changed. Fix the problem, then run the same command again.");
            return false;
        }

        if (!request.Force)
        {
            return true;
        }

        if (!await ConfirmClearDirectoryAsync(directory, cancellationToken))
        {
            _interaction.WriteHint("Init cancelled. The directory was not modified.");
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            ClearDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _interaction.WriteError($"Couldn't clear the project folder '{directory.FullName}': {ex.Message}");
            _interaction.WriteHint(
                "Some files may already be deleted. Fix the problem (for example, close programs that use files in "
                + "the folder), then run the same command again.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Creates or completes <c>.func/config.json</c> before template content is generated.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the config was written; otherwise <see langword="false"/> after an error that says
    /// no project files were created.
    /// </returns>
    public async Task<bool> SaveProjectConfigAsync(InitRequest request,
        InitResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolution);
        DirectoryInfo directory = request.WorkingDirectory.Info;
        try
        {
            if (resolution.Mode == InitMode.Complete)
            {
                await Configuration.AddMissingLanguageAsync(directory, resolution.Stack, resolution.Language, cancellationToken);
            }
            else
            {
                await Configuration.CreateAsync(directory, resolution.Stack, resolution.Language, cancellationToken);
            }
        }
        catch (Exception ex)
            when (ex is ProjectStackConfigurationException or IOException or UnauthorizedAccessException)
        {
            // The wrapper repeats the config path, which the message already names; keep only the cause.
            string reason = ex is ProjectStackConfigurationException { InnerException: { } inner }
                ? inner.Message
                : ex.Message;
            _interaction.WriteError(
                $"Couldn't save '{CliConfigurationPathsOptions.ProjectConfigDisplayPath}': {reason.TrimEnd('.')}.");
            _interaction.WriteHint(resolution.Mode != InitMode.Create
                ? "No template files were created. Fix the problem, then run the same command again."
                : request.Force
                ? "The folder was cleared, but no project files were created. Fix the problem, then run the same "
                    + "command again."
                : "No project files were created. Fix the problem, then run the same command again.");
            return false;
        }

        WriteConfigWritten();
        return true;
    }

    /// <summary>
    /// Reports a template failure after configuration was saved, with recovery guidance for the init operation.
    /// </summary>
    /// <param name="request">The request that failed.</param>
    /// <param name="resolution">The resolved init operation.</param>
    /// <param name="failure">What failed, including the underlying reason.</param>
    /// <returns>The exit code, 1.</returns>
    public int ReportCreationFailed(InitRequest request, InitResolution resolution, string failure)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentException.ThrowIfNullOrEmpty(failure);

        _interaction.WriteError(failure);

        if (resolution.Mode != InitMode.Create)
        {
            _interaction.WriteRawLine(
                $"The existing project may contain added files and updated CLI configuration: {request.WorkingDirectory.Info.FullName}");
            _interaction.WriteHint("Review the diagnostics and added files, then complete adoption manually. Existing project files were not overwritten.");
            return 1;
        }

        // Raw output keeps the path intact; the original command is not echoed because no quoting protects user
        // input in both cmd and PowerShell.
        _interaction.WriteRawLine(
            $"The project folder may now hold a partly created project: {request.WorkingDirectory.Info.FullName}");
        string rerun = request.Force
            ? "run your original func init command again"
            : "run your original func init command again with --force added";
        _interaction.WriteHint($"To start over, {rerun}. --force deletes everything in the folder except .git.");
        return 1;
    }

    /// <summary>
    /// Reports the CLI configuration write.
    /// </summary>
    public void WriteConfigWritten()
        => _interaction.WriteLine(l => l
            .Muted("· Wrote ")
            .Code(CliConfigurationPathsOptions.ProjectConfigDisplayPath)
            .Muted("."));

    public void WriteSuccess(string action, IProjectStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        _interaction.WriteBlankLine();
        _interaction.WriteLine(l => l.Success("✓ ").Muted(action).Code(stack.Descriptor.DisplayName).Muted("."));
    }

    public async Task<int> ReportInitializedAsync(DirectoryInfo projectDirectory,
        IProjectStack stack, CancellationToken cancellationToken)
    {
        WriteSuccess("Project initialized for ", stack);
        await WarnIfBundleChannelNotInstalledAsync(projectDirectory, cancellationToken);
        return 0;
    }

    public int RejectUnmatchedTokens(IReadOnlyList<string> unmatchedTokens)
    {
        string token = unmatchedTokens[0];
        _interaction.WriteError(token.StartsWith('-')
            ? $"Unrecognized option '{token}'."
            : $"Unrecognized argument '{token}'. Specify the template name before template options.");
        return 1;
    }

    public int RejectExistingProjectTokens(InitRequest request)
    {
        string first = request.UnmatchedTokens[0];
        if (!first.StartsWith('-'))
        {
            return RejectUnmatchedTokens(request.UnmatchedTokens);
        }

        _interaction.WriteError(
            $"Option '{first.Split('=')[0]}' is not supported for an existing project because no project template was selected. " +
            "Remove it, or pass --force to re-initialize.");
        return 1;
    }

    private async Task<IProjectStack?> SelectStackAsync(string? requested,
        ProjectStackSettings settings, CancellationToken cancellationToken, IReadOnlyList<IProjectStack>? eligible = null)
    {
        IReadOnlyList<IProjectStack> installed = eligible ?? _catalog.Stacks;

        IProjectStack? selected = null;
        if (requested is not null)
        {
            selected = _catalog.FindStack(requested);
            if (selected is null)
            {
                RenderHint(WorkloadHintKind.NoMatchingStack, requested);
                return null;
            }
        }

        selected = _catalog.ResolveProjectStack(settings, selected);
        if (selected is not null)
        {
            return selected;
        }

        if (installed.Count == 0)
        {
            RenderHint(WorkloadHintKind.NoWorkloadsInstalled);
            return null;
        }

        // Writing the wrong stack into an existing project is worse than asking, so adoption never auto-selects.
        if (!settings.IsAdoptable && installed is [var sole])
        {
            RenderHint(WorkloadHintKind.AutoSelectedSoleWorkload, sole.Descriptor.Identifier, installed);
            return sole;
        }

        if (!_interaction.IsInteractive)
        {
            if (settings.IsAdoptable)
            {
                _interaction.WriteError(
                    "Couldn't detect the project's stack from local.settings.json. " +
                    "Re-run with --stack <id> to select the stack to adopt.");
            }
            else
            {
                RenderHint(WorkloadHintKind.AmbiguousStackChoice, stacks: installed);
            }

            return null;
        }

        List<StackDescriptor> choices = [.. installed.Select(stack => stack.Descriptor)];
        StackDescriptor picked = await _interaction.PromptForSelectionAsync(
            settings.IsAdoptable ? "Adopting an existing project. Which stack is it?" : "Select a stack:",
            choices,
            d => choices.Count(c => c.DisplayName.Equals(d.DisplayName, StringComparison.OrdinalIgnoreCase)) > 1
                ? $"{d.DisplayName} ({d.Identifier})"
                : d.DisplayName,
            cancellationToken);
        return installed.Single(stack => stack.Descriptor.Identifier == picked.Identifier);
    }

    private async Task<LanguageDescriptor?> DetectLanguageAsync(
        WorkingDirectory directory, IProjectStack stack, CancellationToken cancellationToken)
    {
        ProjectResolutionResult result = await _projectResolver.ResolveProjectAsync(
            new ProjectResolutionContext(directory, stack), cancellationToken);
        if (result is ProjectResolutionResult.NotResolved notResolved)
        {
            return notResolved.IsUnrecognized ? null : throw new ProjectStackResolutionException(notResolved.Message);
        }

        FunctionsProject project = ((ProjectResolutionResult.Resolved)result).Project;
        if (project.Stack.Descriptor != stack.Descriptor)
        {
            throw new ProjectStackResolutionException(
                $"Selected stack '{stack.Descriptor.Identifier}' conflicts with detected project stack " +
                $"'{project.Stack.Descriptor.Identifier}'.");
        }

        LanguageDescriptor? detected = project.Language is not { } language
            ? null
            : stack.SupportedLanguages.SingleOrDefault(l => l == language)
                ?? throw new ProjectStackResolutionException(
                    $"Detected project language '{language.LanguageIdentifier}' is not supported by stack " +
                    $"'{stack.Descriptor.Identifier}'.");
        return detected;
    }

    private async Task<LanguageDescriptor> SelectLanguageAsync(IProjectStack stack, CancellationToken cancellationToken,
        IReadOnlyList<LanguageDescriptor>? supportedLanguages = null)
    {
        IReadOnlyList<LanguageDescriptor> choices = supportedLanguages ?? stack.SupportedLanguages;
        if (choices is [var only])
        {
            return only;
        }

        if (!_interaction.IsInteractive)
        {
            throw new ProjectStackResolutionException(
                $"The '{stack.Descriptor.Identifier}' stack supports multiple languages. " +
                $"Re-run with --language <{string.Join("|", choices.Select(l => l.LanguageIdentifier))}>.");
        }

        return await _interaction.PromptForSelectionAsync(
            "Select a language:",
            choices,
            l => choices.Count(c => c.DisplayName.Equals(l.DisplayName, StringComparison.OrdinalIgnoreCase)) > 1
                ? $"{l.DisplayName} ({l.LanguageIdentifier})"
                : l.DisplayName,
            cancellationToken);
    }

    private void RenderHint(WorkloadHintKind kind, string? requested = null, IReadOnlyList<IProjectStack>? stacks = null)
        => _hintRenderer.Render(new WorkloadHint(
            kind,
            "initialize a project",
            requested,
            [.. (stacks ?? _catalog.Stacks).Select(stack => stack.Descriptor.Identifier)]));

    // A fresh scaffold may pin a preview/experimental bundle channel (via `-c`).
    // Warn when no bundle workload for that channel is installed, pointing at
    // workload search so `func start` doesn't later fail to resolve the bundle.
    private async Task WarnIfBundleChannelNotInstalledAsync(DirectoryInfo projectDirectory,
        CancellationToken cancellationToken)
    {
        HostJsonBundleSection? bundle = await _bundleSectionReader.ReadAsync(projectDirectory, cancellationToken);
        if (bundle is null
            || !BundleHelpers.TryGetBundleChannel(bundle.Id, out BundleChannel channel)
            || channel == BundleChannel.Stable)
        {
            return;
        }

        ScanResult scan = await _bundleScanner.ScanAsync(channel, cancellationToken);
        if (scan.FilteredVersions.Count > 0)
        {
            return;
        }

        _interaction.WriteWarning(
            $"This project targets the '{channel.ToDisplayString()}' extension bundle channel, "
            + "but no matching bundle workload is installed. "
            + "Find one with: func workload search bundles --prerelease");
    }

    // --force authorizes deletion when input is unavailable, but a prompt
    // still defaults to No whenever confirmation can read an answer.
    private async Task<bool> ConfirmClearDirectoryAsync(DirectoryInfo workingDirectory,
        CancellationToken cancellationToken)
    {
        if (!DirectoryGuard.HasNonGitContent(workingDirectory))
        {
            return true;
        }

        _interaction.WriteWarning(
            $"--force will delete all files in '{workingDirectory.FullName}' (except a .git file or directory) "
            + "before initializing.");

        return await _interaction.ConfirmAsync(
            "Continue?", defaultValue: false, whenInputUnavailable: true, cancellationToken);
    }

    // Wipes everything in the working directory before a --force re-init so
    // leftover files from the prior stack (node_modules, requirements.txt,
    // etc.) don't pollute the new project. Preserve the .git entry by name so
    // Git metadata and worktree or submodule pointers survive.
    private static void ClearDirectory(DirectoryInfo workingDirectory)
    {
        DirectoryGuard.ClearExceptGit(workingDirectory);
    }
}
