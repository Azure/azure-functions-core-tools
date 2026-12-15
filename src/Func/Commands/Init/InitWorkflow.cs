// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Workloads;

namespace Azure.Functions.Cli.Commands.Init;

/// <summary>
/// How project initialization handles the target directory.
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
/// Steps shared by the project creation routes: stack and language validation against the installed stack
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
    InstalledBundleScanner bundleScanner)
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

    public IInteractionService Interaction => _interaction;

    /// <summary>
    /// The only reader and writer of <c>.func/config.json</c> for project initialization.
    /// </summary>
    public IProjectStackConfiguration Configuration { get; } = configuration
        ?? throw new ArgumentNullException(nameof(configuration));

    /// <summary>
    /// Validates the stack and language for <paramref name="request"/> and picks the mode, before any route writes.
    /// </summary>
    /// <returns>The resolution, or <see langword="null"/> after an error or hint has been written.</returns>
    /// <remarks>
    /// Explicit options narrow the candidates but cannot override persisted or detected project facts.
    /// </remarks>
    /// <exception cref="ProjectStackResolutionException">The stack or language can't be resolved.</exception>
    /// <exception cref="ProjectStackConfigurationException">The project configuration can't be read.</exception>
    public async Task<InitResolution?> ResolveAsync(InitRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        WorkingDirectory directory = request.WorkingDirectory;
        ProjectStackSettings settings = Configuration.Read(directory.Info);

        if (request.TemplateName is { } templateName)
        {
            if (settings.IsAdoptable || settings.HasProjectConfig)
            {
                _interaction.WriteError(
                    "A named template cannot be applied to an existing project. Use --output <empty-directory> to create a fresh project, " +
                    "or run 'func new app' to adopt or repair an eligible project.");
                return null;
            }

            return await ResolveNamedTemplateAsync(request, templateName, settings, cancellationToken);
        }

        IReadOnlyList<IProjectStack> installed = _catalog.Stacks;
        IProjectStack? requestedStack = request.RequestedStack is { } stackId ? _catalog.FindStack(stackId) : null;
        if (request.RequestedStack is not null && requestedStack is null)
        {
            RenderHint(WorkloadHintKind.NoMatchingStack, request.RequestedStack);
            return null;
        }

        if (installed.Count == 0 && !settings.HasProjectConfig && settings.WorkerRuntime is null)
        {
            RenderHint(WorkloadHintKind.NoWorkloadsInstalled);
            return null;
        }

        IReadOnlyList<IProjectStack> eligible = installed;
        IProjectStack? stack;
        if (requestedStack is null && !settings.HasProjectConfig && settings.WorkerRuntime is { } runtime
            && (eligible = [.. installed.Where(s => string.Equals(s.Descriptor.WorkerRuntime, runtime.Trim(),
                StringComparison.OrdinalIgnoreCase))]).Count > 1)
        {
            stack = null;
        }
        else
        {
            stack = _catalog.ResolveProjectStack(settings, requestedStack);
        }

        LanguageDescriptor? language = null;
        if (stack is null)
        {
            if (settings.IsAdoptable && request.Language is null && !CanPrompt(request) && settings.WorkerRuntime is null)
            {
                _interaction.WriteError(
                    "Couldn't detect the project's stack from local.settings.json. Re-run with --language <id> or --stack <id>.");
                return null;
            }

            (stack, language) = await SelectStackLanguageAsync(
                request, eligible, null, !settings.IsAdoptable || settings.WorkerRuntime is not null, cancellationToken);
            if (!settings.IsAdoptable && request.Language is null && eligible is [var sole])
            {
                RenderHint(WorkloadHintKind.AutoSelectedSoleWorkload, sole.Descriptor.Identifier, eligible);
            }
        }

        string? explicitLanguage = request.Language;
        if (explicitLanguage is not null)
        {
            language ??= InstalledProjectStackCatalog.ResolveLanguage(stack, explicitLanguage, "--language");
        }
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
                "Use --output <empty-directory> to create a fresh project.");
            return null;
        }

        if (language is null)
        {
            (_, language) = await SelectStackLanguageAsync(request, [stack], null, true, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();

        InitMode mode = complete ? InitMode.Complete : settings.IsAdoptable ? InitMode.Adopt : InitMode.Create;
        return new InitResolution(stack, language, mode);
    }

    private async Task<InitResolution?> ResolveNamedTemplateAsync(
        InitRequest request, string name, ProjectStackSettings settings, CancellationToken cancellationToken)
    {
        IReadOnlyList<NamedTemplateCandidate>? candidates = FindNamedTemplateCandidates(request, name);
        if (candidates is null)
        {
            return null;
        }

        NamedTemplateCandidate selected;
        if (candidates is [var only])
        {
            selected = only;
        }
        else if (!CanPrompt(request))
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

        IProjectStack? requestedStack = selected.TaggedStack
            ?? (request.RequestedStack is { } requestedId ? _catalog.FindStack(requestedId) : null);
        IProjectStack? resolvedStack = _catalog.ResolveProjectStack(settings, requestedStack);
        IReadOnlyList<IProjectStack> eligible = resolvedStack is null
            ? [.. _catalog.Stacks.Where(stack => SupportsTemplateLanguage(stack, selected.LanguageTag, request.Language))]
            : [resolvedStack];
        (IProjectStack stack, LanguageDescriptor language) = await SelectStackLanguageAsync(
            request, eligible, selected.LanguageTag, true, cancellationToken);
        if (resolvedStack is null && request.Language is null && eligible is [var sole])
        {
            RenderHint(WorkloadHintKind.AutoSelectedSoleWorkload, sole.Descriptor.Identifier, eligible);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new InitResolution(stack, language, InitMode.Create, selected.Template.Identity);
    }

    private IReadOnlyList<NamedTemplateCandidate>? FindNamedTemplateCandidates(InitRequest request, string name)
    {
        IReadOnlyList<FuncTemplateInfo> templates = request.NamedCandidates
            ?? throw new InvalidOperationException("Named project creation requires discovery candidates.");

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
                candidates.Add(new(template, taggedStack, stackTag, languageTag));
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

    internal FuncTemplateInfo? GetNamedTemplateForHelp(InitRequest request, string name)
    {
        IReadOnlyList<NamedTemplateCandidate>? candidates = FindNamedTemplateCandidates(request, name);
        if (candidates is [var only])
        {
            return only.Template;
        }

        if (candidates is not null)
        {
            _interaction.WriteError(
                $"Multiple project templates named '{name}' match: {string.Join("; ", candidates.Select(DescribeCandidate))}. " +
                "Specify --stack and/or --language.");
        }

        return null;
    }

    private static bool SupportsTemplateLanguage(IProjectStack stack, string languageTag, string? requestedLanguage)
        => stack.SupportedLanguages.Any(language =>
            string.Equals(TemplateLanguage.ToTemplateTag(language), languageTag, StringComparison.OrdinalIgnoreCase)
            && (requestedLanguage is null || language.IsMatch(requestedLanguage)));

    private static string DescribeCandidate(NamedTemplateCandidate candidate)
        => $"{candidate.Template.Name} ({candidate.Template.Identity}, stack: {candidate.StackTag ?? "unspecified"}, language: {candidate.LanguageTag})";

    private sealed record NamedTemplateCandidate(
        FuncTemplateInfo Template, IProjectStack? TaggedStack, string? StackTag, string LanguageTag);

    /// <summary>
    /// Creates the project folder if it doesn't already exist.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the folder is ready; otherwise <see langword="false"/> after reporting the error.
    /// </returns>
    public bool PrepareDestination(InitRequest request)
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
        _interaction.WriteHint("To start over, run the same command with --output <empty-directory>.");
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

    public async Task<int> ReportInitializedAsync(IDirectory projectDirectory,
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
            "Remove it, or use --output <empty-directory> to create a fresh project.");
        return 1;
    }

    private bool CanPrompt(InitRequest request) => !request.NonInteractive && _interaction.IsInteractive;

    private async Task<(IProjectStack Stack, LanguageDescriptor Language)> SelectStackLanguageAsync(
        InitRequest request, IReadOnlyList<IProjectStack> eligible, string? languageTag, bool allowSoleDefault,
        CancellationToken cancellationToken)
    {
        var matches = eligible
            .SelectMany(stack => stack.SupportedLanguages.Select(language => (Stack: stack, Language: language)))
            .Where(pair => (languageTag is null
                    || string.Equals(TemplateLanguage.ToTemplateTag(pair.Language), languageTag, StringComparison.OrdinalIgnoreCase))
                && (request.Language is null || pair.Language.IsMatch(request.Language)))
            .GroupBy(pair => pair.Language.LanguageIdentifier, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (matches.Count == 0)
        {
            throw new ProjectStackResolutionException(
                $"No eligible installed stack supports language '{request.Language ?? languageTag}'. " +
                "Check --language and --stack, or run 'func workload search --stack'.");
        }

        if (request.Language is not null && matches.Count > 1)
        {
            throw new ProjectStackResolutionException(
                $"Language '{request.Language}' matches multiple language IDs: {string.Join(", ", matches.Select(group => group.Key))}. " +
                "Specify the exact language ID with --language and use --stack if needed.");
        }

        IGrouping<string, (IProjectStack Stack, LanguageDescriptor Language)> selected;
        if (matches is [var only] && (allowSoleDefault || request.Language is not null))
        {
            selected = only;
        }
        else if (!CanPrompt(request))
        {
            throw new ProjectStackResolutionException(
                $"Re-run with --language <{string.Join("|", matches.Select(group => group.Key))}>.");
        }
        else
        {
            List<LanguageDescriptor> choices = [.. matches.Select(group => group.First().Language)];
            LanguageDescriptor language = await _interaction.PromptForSelectionAsync(
                "Select a language:", choices,
                choice => choices.Count(other => choice.DisplayName.Equals(other.DisplayName, StringComparison.OrdinalIgnoreCase)) > 1
                    ? $"{choice.DisplayName} ({choice.LanguageIdentifier})"
                    : choice.DisplayName,
                cancellationToken);
            selected = matches.Single(group => string.Equals(group.Key, language.LanguageIdentifier, StringComparison.OrdinalIgnoreCase));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return selected.ToList() switch
        {
            [var pair] => pair,
            _ => throw new ProjectStackResolutionException(
                $"Language '{selected.Key}' matches multiple installed stacks: " +
                $"{string.Join(", ", selected.Select(pair => pair.Stack.Descriptor.Identifier))}. Re-run with --stack <id>."),
        };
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

    private void RenderHint(WorkloadHintKind kind, string? requested = null, IReadOnlyList<IProjectStack>? stacks = null)
        => _hintRenderer.Render(new WorkloadHint(
            kind,
            "initialize a project",
            requested,
            [.. (stacks ?? _catalog.Stacks).Select(stack => stack.Descriptor.Identifier)]));

    // A fresh scaffold may pin a preview/experimental bundle channel (via `-c`).
    // Warn when no bundle workload for that channel is installed, pointing at
    // workload search so `func start` doesn't later fail to resolve the bundle.
    private async Task WarnIfBundleChannelNotInstalledAsync(IDirectory projectDirectory,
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
}
