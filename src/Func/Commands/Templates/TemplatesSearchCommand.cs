// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Searches individual templates in the template search index and shows the package that provides each one.
/// </summary>
internal sealed class TemplatesSearchCommand : FuncCliCommand
{
    private readonly TemplateSearch _search;
    private readonly IInteractionService _interaction;

    private Argument<string?> QueryArgument { get; } = new("query")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Optional case-insensitive text to match in template names, short names, tags, or package IDs.",
    };

    private Option<string?> FormatOption { get; } = new("--format") { Description = "Output mode: plain or json. Default: plain." };

    public TemplatesSearchCommand(TemplateSearch search, IInteractionService interaction)
        : base("search", "Search templates in the template search index.")
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        Arguments.Add(QueryArgument);
        Options.Add(FormatOption);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        bool json = IsJsonFormat(parseResult.GetValue(FormatOption));
        string? query = parseResult.GetValue(QueryArgument);
        IReadOnlyList<TemplateSearchResult> results;
        try
        {
            results = await _search.SearchAsync(query, cancellationToken);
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
                shortNames = r.ShortNames,
                author = r.Author,
                description = r.Description,
                classifications = r.Classifications,
                packageId = r.PackageId,
                packageVersion = r.PackageVersion,
            }));
            return 0;
        }

        if (results.Count == 0)
        {
            _interaction.WriteWarning(string.IsNullOrWhiteSpace(query)
                ? "The template search index contains no templates."
                : $"No templates match '{query.Trim()}'.");
            return 0;
        }

        _interaction.WriteTable(
            ["Template", "Short names", "Package ID", "Version"],
            results.Select(r => new[] { r.Name, string.Join(", ", r.ShortNames), r.PackageId, r.PackageVersion ?? string.Empty }));
        _interaction.WriteBlankLine();
        _interaction.WriteHint($"Showing {results.Count} {(results.Count == 1 ? "template" : "templates")}.");
        _interaction.WriteHint("Run 'func templates install <package-id>' to install a package; add --version to pin the listed version.");
        return 0;
    }

    private static bool IsJsonFormat(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "plain" => false,
            "json" => true,
            _ => throw new GracefulException($"--format must be one of: plain, json. Got '{raw}'.", isUserError: true),
        };
    }
}
