// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Renders the guidance appended to <c>azfunc new</c> help when the command runs without a template.
/// </summary>
internal sealed class NewOverview(IInteractionService interaction, ITemplaterFactory templaterFactory)
{
    private const int TemplateLimit = 6;

    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
    private readonly ITemplaterFactory _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));

    /// <summary>
    /// Writes installed template examples, labeled usage examples, and next steps below the command help.
    /// </summary>
    /// <param name="subcommandNames">Names that route to subcommands, so they can't be shown as template examples.</param>
    /// <param name="cancellationToken">Cancels template discovery.</param>
    public async Task RenderAdditionalFeaturesAsync(IReadOnlyCollection<string> subcommandNames, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subcommandNames);
        cancellationToken.ThrowIfCancellationRequested();
        FuncTemplateInfo[] templates = await GetTemplatesAsync(cancellationToken);

        _interaction.WriteBlankLine();
        _interaction.WriteSectionHeader("Installed template examples");
        _interaction.WriteBlankLine();
        if (templates.Length == 0)
        {
            _interaction.WriteHint("No installed template examples to show.");
            _interaction.WriteHint(
                $"Install templates with '{Constants.CliName} workload install <id>' or '{Constants.CliName} new install <package-id>'.");
        }
        else
        {
            _interaction.WriteTable(["Template", "Short names", "Language", "Type"], NewListCommand.GroupRows(templates).Take(TemplateLimit));
        }

        string command = $"{Constants.CliName} new";
        string projectTemplate = FindShortName(templates, "project", subcommandNames) ?? "<project-template>";
        string itemTemplate = FindShortName(templates, "item", subcommandNames) ?? "<item-template>";
        _interaction.WriteBlankLine();
        _interaction.WriteSectionHeader("Examples");
        _interaction.WriteBlankLine();
        _interaction.WriteDefinitionList(
        [
            new($"{command} app", "Create a project from the default template."),
            new($"{command} {projectTemplate}", "Create a project from a specific template."),
            new($"{command} {itemTemplate}", "Add a function to an existing project."),
        ]);
        _interaction.WriteBlankLine();

        _interaction.WriteSectionHeader("Next steps");
        _interaction.WriteBlankLine();
        _interaction.WriteDefinitionList(
        [
            new($"{command} <template> --help", "Show options for a template."),
            new($"{command} list", "List installed templates."),
            new($"{command} search <term>", "Find templates to install."),
            new($"{command} --help", "Show command help."),
        ]);
        _interaction.WriteBlankLine();
    }

    private static string? FindShortName(IEnumerable<FuncTemplateInfo> templates, string type, IReadOnlyCollection<string> subcommandNames)
        => templates
            .Where(template => string.Equals(template.TagsCollection.GetValueOrDefault("type"), type, StringComparison.OrdinalIgnoreCase))
            .SelectMany(template => template.ShortNameList)
            .FirstOrDefault(name => !subcommandNames.Contains(name, StringComparer.OrdinalIgnoreCase));

    private async Task<FuncTemplateInfo[]> GetTemplatesAsync(CancellationToken cancellationToken)
    {
        try
        {
            using Templater templater = _templaterFactory.CreateForCheckOnly(TemplateEngineContext.ForListCommand());
            TemplateListingResult listing = await templater.ListVisibleTemplatesAsync(filter: null, ignoreConstraints: false, cancellationToken);
            return [.. listing.Templates.Where(template => template.ShortNameList.Count > 0)];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _interaction.WriteWarning($"Could not list installed templates. Run '{Constants.CliName} new list' to troubleshoot. {ex.Message}");
            return [];
        }
    }
}
