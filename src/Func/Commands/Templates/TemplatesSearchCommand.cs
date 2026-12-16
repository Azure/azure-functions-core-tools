// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Searches individual templates in the template index and shows the package that provides each one.
/// </summary>
internal sealed class TemplatesSearchCommand : FuncCliCommand
{
    private readonly TemplateSearch _search;
    private readonly IInteractionService _interaction;

    private Argument<string> NameArgument { get; } = new("name")
    {
        Arity = ArgumentArity.ExactlyOne,
        Description = "Case-insensitive text to match in template names or short names.",
    };

    private Option<TemplatesSearchFormat> FormatOption { get; } = new("--format") { Description = "Output format: default (table) or json." };

    private Option<bool> ForceRefreshOption { get; } = new("--force-refresh")
    {
        Description = "Download a fresh search index, bypassing cached content and validators.",
    };

    public TemplatesSearchCommand(TemplateSearch search, IInteractionService interaction)
        : base("search", "Search templates in the template index.")
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        NameArgument.RequireNotEmpty("A template name or short name is required.");
        FormatOption.AcceptStringsOnly();
        Arguments.Add(NameArgument);
        Options.Add(FormatOption);
        Options.Add(ForceRefreshOption);
    }

    internal override bool WritesJsonOutput(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        // --version can clear validation errors, so check the name before reading the enum.
        return parseResult.GetResult(FormatOption) is { } format && CanReadValue(format) && format.Tokens.Count == 1
            && Enum.GetNames<TemplatesSearchFormat>().Contains(format.Tokens[0].Value, StringComparer.OrdinalIgnoreCase)
            && format.GetValueOrDefault<TemplatesSearchFormat>() == TemplatesSearchFormat.Json;
    }

    internal static bool ShouldSuppressAdvisories(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        return parseResult.CommandResult.Command is TemplatesSearchCommand command && command.WritesJsonOutput(parseResult);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        bool json = parseResult.GetValue(FormatOption) == TemplatesSearchFormat.Json;
        string name = parseResult.GetValue(NameArgument)!;
        IReadOnlyList<TemplateSearchResult> results;
        try
        {
            results = parseResult.GetValue(ForceRefreshOption)
                ? await _search.SearchAsync(name, forceRefresh: true, cancellationToken)
                : await _search.SearchAsync(name, cancellationToken);
        }
        catch (TemplateSearchException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }

        if (json)
        {
            _interaction.WriteJson(results.Select(r => new
            {
                name = r.Name,
                identity = r.Identity,
                groupIdentity = r.GroupIdentity,
                precedence = r.Precedence,
                shortNames = r.ShortNames,
                author = r.Author,
                description = r.Description,
                classifications = r.Classifications,
                tags = r.Tags,
                stacks = r.Stacks,
                parameters = r.Parameters.Select(p => new
                {
                    name = p.Name,
                    dataType = p.DataType,
                    description = p.Description,
                    choices = p.Choices.Select(c => new { value = c.Value, displayName = c.DisplayName, description = c.Description }),
                }),
                packageId = r.PackageId,
                packageVersion = r.PackageVersion,
                packageDescription = r.PackageDescription,
            }));
            return 0;
        }

        if (results.Count == 0)
        {
            _interaction.WriteWarning($"No templates match '{name.Trim()}'.");
            return 0;
        }

        _interaction.WriteTable(
            ["Template", "Short names", "Language", "Stacks", "Package ID", "Version"],
            results.Select(r => new[]
            {
                r.Name, string.Join(", ", r.ShortNames), r.Language ?? string.Empty, string.Join(", ", r.Stacks), r.PackageId, r.PackageVersion ?? string.Empty,
            }));
        _interaction.WriteBlankLine();
        _interaction.WriteHint($"Showing {results.Count} {(results.Count == 1 ? "template" : "templates")}.");
        _interaction.WriteHint("Run 'func templates install <package-id>' to install a package; add --version to pin the listed version.");
        return 0;
    }

    internal enum TemplatesSearchFormat
    {
        Table,
        Default = Table,
        Json,
    }
}
