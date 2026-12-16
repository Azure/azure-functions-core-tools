// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Lists installed templates independently of a Functions project.
/// </summary>
internal sealed class TemplatesListCommand : FuncCliCommand
{
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;

    private Option<bool> IgnoreConstraintsOption { get; } = new("--ignore-constraints")
    {
        Description = "Show templates without evaluating their constraints.",
    };

    private Argument<string?> FilterArgument { get; } = new("filter")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Optional text to match in template names or short names.",
    };

    private Option<ListFormat> FormatOption { get; } = new("--format")
    {
        Description = "Output format: default (table) or json.",
    };

    public TemplatesListCommand(ITemplaterFactory templaterFactory, IInteractionService interaction)
        : base("list", "List installed templates.")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        Arguments.Add(FilterArgument);
        Options.Add(FormatOption);
        Options.Add(IgnoreConstraintsOption);
    }

    internal override bool WritesJsonOutput(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        OptionResult? format = parseResult.GetResult(FormatOption);
        // Avoid changing parser errors or preempting help/version actions for malformed options.
        return format is not null && !format.Errors.Any() && format.Tokens.Count == 1
            && string.Equals(format.Tokens[0].Value, nameof(ListFormat.Json), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ShouldSuppressAdvisories(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        return parseResult.CommandResult.Command is TemplatesListCommand command && command.WritesJsonOutput(parseResult);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string? filter = parseResult.GetValue(FilterArgument)?.Trim();
        bool json = parseResult.GetValue(FormatOption) == ListFormat.Json;
        bool ignoreConstraints = parseResult.GetValue(IgnoreConstraintsOption);

        using Templater templater = _templaterFactory.Create(TemplateEngineContext.ForListCommand());
        TemplateListingResult listing;
        try
        {
            listing = await templater.ListVisibleTemplatesAsync(filter, ignoreConstraints, cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new GracefulException(
                $"Template metadata is invalid. Update or reinstall the workload or template package that provides it, or contact its publisher. {ex.Message}",
                ex, isUserError: true);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Cannot access local template data. Check filesystem access and retry. {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Access to local template data was denied. Check permissions and retry. {ex.Message}", ex, isUserError: true);
        }

        IReadOnlyList<FuncTemplateInfo> templates = listing.Templates;
        if (json)
        {
            _interaction.WriteJson(templates.Select(template => new
            {
                template.Name,
                template.Identity,
                ShortNames = template.ShortNameList,
                Language = template.TagsCollection.GetValueOrDefault("language"),
                Stack = template.TagsCollection.GetValueOrDefault("stack"),
                Type = template.TagsCollection.GetValueOrDefault("type"),
            }).ToArray());
        }
        else if (templates.Count == 0 && listing.ConstrainedCount > 0)
        {
            _interaction.WriteHint($"{listing.ConstrainedCount} template(s) are hidden because their constraints are not satisfied. " +
                "To show them, use the '--ignore-constraints' option.");
        }
        else if (templates.Count == 0)
        {
            _interaction.WriteHint(string.IsNullOrEmpty(filter)
                ? "No templates found. Run 'func workload install <id>' or 'func templates install <package-id>'."
                : $"No templates match '{filter}'. Run 'func templates list' to see all installed templates.");
        }
        else
        {
            WriteTables(templates);
        }

        return 0;
    }

    private void WriteTables(IReadOnlyList<FuncTemplateInfo> templates)
    {
        IEnumerable<IGrouping<string?, FuncTemplateInfo>> groups = templates
            .GroupBy(template => template.TagsCollection.GetValueOrDefault("type")?.ToLowerInvariant())
            .OrderBy(group => group.Key switch { "project" => 0, "item" => 1, null or "" => 3, _ => 2 })
            .ThenBy(group => group.Key, StringComparer.Ordinal);

        bool first = true;
        foreach (IGrouping<string?, FuncTemplateInfo> group in groups)
        {
            if (!first)
            {
                _interaction.WriteBlankLine();
            }

            first = false;
            (string heading, string? hint) = group.Key switch
            {
                "project" => ("Project templates", "Create a Functions project with 'func init <short-name>'."),
                "item" => ("Item templates", "Add a function with 'func new <short-name>' in an initialized Functions project."),
                null or "" => ("Templates without a type", null),
                _ => ($"Templates of type '{group.Key}'", null),
            };
            _interaction.WriteSectionHeader(heading);
            _interaction.WriteTable(["Template", "Short names", "Language"], GroupRows(group));
            if (hint is not null)
            {
                _interaction.WriteHint(hint);
            }
        }
    }

    /// <summary>
    /// Collapses variants that share an explicit group identity into one row listing every short name and language.
    /// </summary>
    /// <remarks>
    /// A group is named after its highest-precedence template, with ties resolved by listing order, and rows sort by
    /// that name. Templates without a group identity are never merged.
    /// </remarks>
    private static IEnumerable<string[]> GroupRows(IEnumerable<FuncTemplateInfo> templates)
    {
        List<List<FuncTemplateInfo>> groups = [];
        Dictionary<string, List<FuncTemplateInfo>> byGroupIdentity = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (FuncTemplateInfo template in templates)
        {
            if (string.IsNullOrWhiteSpace(template.GroupIdentity))
            {
                groups.Add([template]);
            }
            else if (byGroupIdentity.TryGetValue(template.GroupIdentity, out List<FuncTemplateInfo>? group))
            {
                group.Add(template);
            }
            else
            {
                group = [template];
                byGroupIdentity.Add(template.GroupIdentity, group);
                groups.Add(group);
            }
        }

        return groups
            .Select(group => new[]
            {
                group.MaxBy(template => template.Precedence)!.Name,
                JoinDistinct(group.SelectMany(template => template.ShortNameList)),
                JoinDistinct(group.Select(template => template.TagsCollection.GetValueOrDefault("language"))),
            })
            .OrderBy(row => row[0], StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row[0], StringComparer.Ordinal);
    }

    private static string JoinDistinct(IEnumerable<string?> values)
        => string.Join(", ", values.Where(value => !string.IsNullOrEmpty(value)).Distinct(StringComparer.OrdinalIgnoreCase));

    private enum ListFormat
    {
        Table,
        Default = Table,
        Json,
    }
}
