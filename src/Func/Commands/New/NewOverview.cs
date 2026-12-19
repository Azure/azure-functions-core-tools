// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Renders the guidance appended to <c>azfunc new</c> help when the command runs without a template.
/// </summary>
internal sealed class NewOverview(IInteractionService interaction, ITemplaterFactory templaterFactory, InstalledProjectStackCatalog catalog)
{
    private const int TemplateLimit = 6;

    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
    private readonly ITemplaterFactory _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
    private readonly InstalledProjectStackCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

    /// <summary>
    /// Writes installed template examples, labeled usage examples, and next steps below the command help.
    /// </summary>
    /// <param name="subcommandNames">Names that route to subcommands, so they can't be shown as template examples.</param>
    /// <param name="cancellationToken">Cancels template discovery.</param>
    public async Task RenderAdditionalFeaturesAsync(IReadOnlyCollection<string> subcommandNames, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subcommandNames);
        cancellationToken.ThrowIfCancellationRequested();
        (FuncTemplateInfo[] templates, string? projectExample, string? itemExample) = await GetExamplesAsync(subcommandNames, cancellationToken);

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
        string projectTemplate = projectExample ?? "<project-template> --language <language>";
        string itemTemplate = itemExample ?? "<item-template> --language <language>";
        _interaction.WriteBlankLine();
        _interaction.WriteSectionHeader("Examples");
        _interaction.WriteBlankLine();
        WriteExample("Create a project from the default template.", $"{command} app");
        WriteExample("Create from a specific template outside any existing Functions project.",
            $"{command} {projectTemplate} --output <new-or-empty-directory>");
        WriteExample("Add a function inside an initialized project using that language.", $"{command} {itemTemplate}");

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

    private void WriteExample(string description, string command)
    {
        _interaction.WriteHint(description);
        _interaction.WriteLine(line => line.Plain("  ").Command(command));
        _interaction.WriteBlankLine();
    }

    private async Task<(FuncTemplateInfo[] Templates, string? Project, string? Item)> GetExamplesAsync(
        IReadOnlyCollection<string> subcommandNames, CancellationToken cancellationToken)
    {
        try
        {
            using Templater templater = _templaterFactory.CreateForCheckOnly(TemplateEngineContext.ForListCommand());
            TemplateListingResult listing = await templater.ListVisibleTemplatesAsync(filter: null, ignoreConstraints: false, cancellationToken);
            FuncTemplateInfo[] templates = [.. listing.Templates.Where(template => template.ShortNameList.Count > 0)];
            string? project = await FindExampleAsync(templater, templates, TemplateType.Project, subcommandNames, cancellationToken);
            string? item = await FindExampleAsync(templater, templates, TemplateType.Item, subcommandNames, cancellationToken);
            return (templates, project, item);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _interaction.WriteWarning($"Could not list installed templates. Run '{Constants.CliName} new list' to troubleshoot. {ex.Message}");
            return ([], null, null);
        }
    }

    private async Task<string?> FindExampleAsync(Templater templater, IEnumerable<FuncTemplateInfo> templates, TemplateType type,
        IReadOnlyCollection<string> subcommandNames, CancellationToken cancellationToken)
    {
        foreach (FuncTemplateInfo template in templates.Where(template => template.Type == type))
        {
            string? tag = template.TagsCollection.GetValueOrDefault("language");
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            string language = _catalog.Stacks.SelectMany(stack => stack.SupportedLanguages)
                .FirstOrDefault(candidate => string.Equals(TemplateLanguage.ToTemplateTag(candidate), tag, StringComparison.OrdinalIgnoreCase))
                ?.LanguageIdentifier ?? tag;
            if (!IsExampleToken(language))
            {
                continue;
            }

            string languageFilter = TemplateLanguage.ResolveTemplateTag(language, _catalog);
            foreach (string name in template.ShortNameList)
            {
                if (!IsExampleToken(name) || subcommandNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (await templater.ListAsync(name, languageFilter, cancellationToken) is [var match]
                    && string.Equals(match.Info.Identity, template.Identity, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{name} --language {language}";
                }
            }
        }

        return null;
    }

    private static bool IsExampleToken(string value)
        => value.Length > 0 && char.IsAsciiLetterOrDigit(value[0])
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '#' or '+');
}
