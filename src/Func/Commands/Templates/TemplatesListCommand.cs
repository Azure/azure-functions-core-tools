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

    private Argument<string?> FilterArgument { get; } = new("filter")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Optional text to match in template names or short names.",
    };

    private Option<ListFormat> FormatOption { get; } = new("--format")
    {
        Description = "Output format: table or json. Defaults to table.",
        DefaultValueFactory = _ => ListFormat.Table,
    };

    public TemplatesListCommand(ITemplaterFactory templaterFactory, IInteractionService interaction)
        : base("list", "List installed templates.")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        FormatOption.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1
                && !string.Equals(result.Tokens[0].Value, nameof(ListFormat.Table), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(result.Tokens[0].Value, nameof(ListFormat.Json), StringComparison.OrdinalIgnoreCase))
            {
                result.AddError($"--format must be one of: table, json. Got '{result.Tokens[0].Value}'.");
            }
        });
        Arguments.Add(FilterArgument);
        Options.Add(FormatOption);
    }

    internal static bool ShouldSuppressAdvisories(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        if (parseResult.CommandResult.Command is not TemplatesListCommand list)
        {
            return false;
        }

        OptionResult? format = parseResult.GetResult(list.FormatOption);
        // Avoid changing parser errors or preempting help/version actions for malformed options.
        return format is not null && !format.Errors.Any() && format.Tokens.Count == 1
            && string.Equals(format.Tokens[0].Value, nameof(ListFormat.Json), StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string? filter = parseResult.GetValue(FilterArgument)?.Trim();
        bool json = parseResult.GetValue(FormatOption) == ListFormat.Json;
        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(WorkingDirectory.FromCwd()));
        IReadOnlyList<FuncTemplateInfo> templates;
        try
        {
            templates = await templater.ListVisibleTemplatesAsync(filter, cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new GracefulException($"Cannot read template metadata. Fix the template's host configuration and retry. {ex.Message}", ex, isUserError: true);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Cannot access local template data. Check filesystem access and retry. {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Access to local template data was denied. Check permissions and retry. {ex.Message}", ex, isUserError: true);
        }

        var items = templates.Select(template => new
        {
            template.Name,
            template.Identity,
            ShortNames = template.ShortNameList,
            Language = template.TagsCollection.GetValueOrDefault("language"),
            Stack = template.TagsCollection.GetValueOrDefault("stack"),
            Type = template.TagsCollection.GetValueOrDefault("type"),
        }).ToArray();

        if (json)
        {
            _interaction.WriteJson(items);
        }
        else if (items.Length == 0)
        {
            _interaction.WriteHint(string.IsNullOrEmpty(filter)
                ? "No templates found. Install a workload or run 'func templates install <package-id>'."
                : $"No templates match '{filter}'. Run 'func templates list' to see all installed templates.");
        }
        else
        {
            _interaction.WriteTable(["Template", "Short names", "Language", "Stack", "Type"],
                items.Select(item => new[]
                {
                    item.Name,
                    string.Join(", ", item.ShortNames),
                    item.Language ?? string.Empty,
                    item.Stack ?? string.Empty,
                    item.Type ?? string.Empty,
                }));
        }

        return 0;
    }

    private enum ListFormat
    {
        Table,
        Json,
    }
}
