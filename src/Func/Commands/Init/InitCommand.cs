// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Init;
using Azure.Functions.Cli.Commands.Templating;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Azure.Functions.Cli.Workloads;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Initializes or adopts an Azure Functions project using installed templates.
/// </summary>
/// <remarks>
/// <para>
/// The command parses built-in options and an optional template name, then binds remaining tokens against the
/// selected template. The template name precedes template options.
/// </para>
/// <para>
/// <c>init</c> adopts a project with <c>host.json</c> but no CLI config, or fills in a missing language for a
/// multi-language stack. <c>--force</c> skips adoption and repair and reinitializes the directory instead.
/// </para>
/// </remarks>
internal class InitCommand : TemplateCommand, IBuiltInCommand
{
    public Option<string?> StackOption { get; } = new("--stack", "-s");

    public Option<string?> NameOption { get; } = new("--name", "-n")
    {
        Description = "The name of the Function App project"
    };

    public Option<string?> LanguageOption { get; } = new("--language", "-l");

    public Option<bool> ForceOption { get; } = new("--force")
    {
        Description = "Re-initialize the directory: deletes its contents (except a .git file or directory) " +
            "before scaffolding the new project."
    };

    public Option<AllowRunScripts?> AllowScriptsOption { get; } = CreateAllowScriptsOption();

    private readonly InitWorkflow _workflow;
    private readonly TemplatedInitHandler _templatedInit;

    public InitCommand(
        IInteractionService interaction,
        IWorkloadHintRenderer hintRenderer,
        IProjectStackConfiguration configuration,
        IFunctionsProjectResolver projectResolver,
        IHostJsonBundleSectionReader bundleSectionReader,
        InstalledBundleScanner bundleScanner,
        InstalledProjectStackCatalog catalog,
        ITemplaterFactory templaterFactory,
        IEnumerable<IProjectStack> stacks)
        : base("init", "Initialize a new Azure Functions project.")
    {
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(hintRenderer);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(projectResolver);
        ArgumentNullException.ThrowIfNull(bundleSectionReader);
        ArgumentNullException.ThrowIfNull(bundleScanner);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(templaterFactory);
        ArgumentNullException.ThrowIfNull(stacks);
        _workflow = new InitWorkflow(
            interaction,
            hintRenderer,
            configuration,
            catalog,
            projectResolver,
            bundleSectionReader,
            bundleScanner,
            templaterFactory);
        _templatedInit = new TemplatedInitHandler(_workflow, templaterFactory);

        IReadOnlyList<IProjectStack> installed = stacks.ToList();
        StackOption.Description = BuildOptionDescription(
            "The stack to use", installed.Select(stack => stack.Descriptor.Identifier));
        LanguageOption.Description = BuildOptionDescription(
            "The programming language",
            installed.SelectMany(stack => stack.SupportedLanguages).Select(l => l.LanguageIdentifier));

        Options.Add(StackOption);
        Options.Add(NameOption);
        Options.Add(LanguageOption);
        Options.Add(ForceOption);
        Options.Add(AllowScriptsOption);
    }

    protected override string HelpFooterHint =>
        "Specify the template name before template options: `func init [template-name] [template options]`. " +
        "Looking for more stacks? Run `func workload search --stack` to list installable stack workloads.";

    internal override async Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        if (parseResult.GetValue(TemplateArgument) is not { } reference)
        {
            help.RenderCommandHelp(this);
            return 0;
        }

        FuncTemplateInfo? template = await _workflow.GetHelpTemplateAsync(CreateRequest(parseResult), cancellationToken);
        return template is null ? 1 : RenderTemplateHelp(help, template, reference, _workflow.Interaction);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        InitRequest request = CreateRequest(parseResult);
        try
        {
            // Every route receives a validated stack and language, so a bad value never leaves files behind.
            InitResolution? resolution = await _workflow.ResolveAsync(request, cancellationToken);
            if (resolution is null)
            {
                return 1;
            }

            return await _templatedInit.ExecuteAsync(request, resolution, cancellationToken);
        }
        catch (Exception ex) when (ex is ProjectStackResolutionException or ProjectStackConfigurationException)
        {
            _workflow.Interaction.WriteError(ex.Message);
            return 1;
        }
    }

    private InitRequest CreateRequest(ParseResult parseResult)
        => new(
            parseResult.GetValue(OutputOption)!,
            parseResult.GetValue(TemplateArgument),
            parseResult.GetValue(NameOption),
            parseResult.GetValue(StackOption),
            parseResult.GetValue(LanguageOption),
            parseResult.GetValue(ForceOption),
            parseResult.GetValue(AllowScriptsOption),
            GetReservedOptions([]),
            GetTemplateTokens(parseResult, []));

    private static string BuildOptionDescription(string description, IEnumerable<string> values)
    {
        string supported = string.Join(", ",
            values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
        return supported.Length == 0
            ? $"{description}. Set up a stack (`func setup --features <id>`) to see supported values."
            : $"{description}. Supported values: {supported}.";
    }
}
