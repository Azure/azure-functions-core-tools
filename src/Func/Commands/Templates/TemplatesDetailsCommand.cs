// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Shows a template's metadata, options, and the package that provides it.
/// </summary>
internal sealed class TemplatesDetailsCommand : FuncCliCommand
{
    private const string TemplatePackageKind = "templatePackage";
    private const string WorkloadKind = "workload";

    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;

    private Argument<string> TemplateArgument { get; } = new("template")
    {
        Description = "Template identity, name, or short name.",
    };

    private Option<string?> FormatOption { get; } = new("--format")
    {
        Description = "Output format: default (table) or json.",
    };

    public TemplatesDetailsCommand(ITemplaterFactory templaterFactory, IInteractionService interaction)
        : base("details", "Show template details, including the package that provides it.")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        FormatOption.Validators.Add(ValidateFormat);
        Arguments.Add(TemplateArgument);
        Options.Add(FormatOption);
    }

    internal static bool ShouldSuppressAdvisories(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        return parseResult.CommandResult.Command is TemplatesDetailsCommand details
            && UsesJsonFormat(parseResult, details.FormatOption);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string reference = parseResult.GetValue(TemplateArgument)!.Trim();
        bool json = UsesJsonFormat(parseResult, FormatOption);
        if (reference.Length == 0)
        {
            throw new GracefulException("Specify a template identity, name, or short name. Run 'func templates list' to see installed templates.",
                isUserError: true);
        }

        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(WorkingDirectory.FromCwd()));
        IReadOnlyList<TemplateDetails> matches;
        try
        {
            matches = await templater.FindTemplateDetailsAsync(reference, cancellationToken);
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

        if (matches.Count == 0)
        {
            throw new GracefulException(
                $"No template matches '{reference}'. Run 'func templates list' to see installed templates.", isUserError: true);
        }

        TemplateDetailsItem[] items = [.. matches.Select(CreateItem)];
        if (json)
        {
            _interaction.WriteJson(items);
            return 0;
        }

        if (items.Length > 1)
        {
            _interaction.WriteHint($"{items.Length} templates match '{reference}'. Pass a template identity to show only one.");
        }

        foreach (TemplateDetailsItem item in items)
        {
            WriteItem(item, items.Length > 1);
        }

        return 0;
    }

    private void WriteItem(TemplateDetailsItem item, bool multiple)
    {
        if (multiple)
        {
            _interaction.WriteBlankLine();
            _interaction.WriteSectionHeader(item.Identity);
        }

        List<DefinitionItem> definitions =
        [
            new("Name", item.Name),
            new("Identity", item.Identity),
            new("Short names", Join(item.ShortNames)),
        ];
        AddIfPresent(definitions, "Description", item.Description);
        AddIfPresent(definitions, "Author", item.Author);
        AddIfPresent(definitions, "Language", item.Language);
        AddIfPresent(definitions, "Stack", item.Stack);
        AddIfPresent(definitions, "Type", item.Type);
        AddIfPresent(definitions, "Group identity", item.GroupIdentity);
        definitions.Add(new("Precedence", item.Precedence.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (item.Hidden)
        {
            definitions.Add(new("Hidden", "yes"));
        }

        TemplatePackageItem package = item.Package;
        definitions.Add(new("Provided by", package.Kind switch
        {
            TemplatePackageKind => "Template package",
            WorkloadKind => "Workload",
            _ => "Unknown",
        }));
        AddIfPresent(definitions, "Package", package.Id);
        AddIfPresent(definitions, "Version", package.Version);
        AddIfPresent(definitions, "Feed", package.Feed);
        definitions.Add(new("Location", package.Location));
        _interaction.WriteDefinitionList(definitions);

        _interaction.WriteBlankLine();
        if (item.Options.Count == 0)
        {
            _interaction.WriteHint("This template has no options.");
            return;
        }

        _interaction.WriteTable(["Option", "Type", "Default", "Requirements", "Description"],
            item.Options.Select(option => new[]
            {
                option.ShortOption is null ? option.Option : $"{option.Option}, {option.ShortOption}",
                option.Choices is { Count: > 0 } choices ? $"{option.Type}: {Join(choices)}" : option.Type ?? string.Empty,
                FormatDefaults(option),
                FormatRequirements(option),
                option.Description ?? string.Empty,
            }));
    }

    private static void ValidateFormat(OptionResult result)
    {
        if (CanReadValue(result) && result.GetValueOrDefault<string?>()?.Trim().ToLowerInvariant() is not ("table" or "default" or "json"))
        {
            result.AddError("--format must be one of: table, default, json.");
        }
    }

    private static string FormatDefaults(TemplateOptionItem option)
    {
        string value = FormatLiteralDefault(option.DefaultValue);
        if (option.DefaultIfOptionWithoutValue is not { } withoutValue)
        {
            return value;
        }

        string fallback = $"Without a value: {FormatLiteralDefault(withoutValue)}";
        return value.Length == 0 ? fallback : $"{value}\n{fallback}";
    }

    private static string FormatLiteralDefault(string? value)
        => value is null ? string.Empty : string.IsNullOrWhiteSpace(value) ? JsonSerializer.Serialize(value) : value;

    private static string FormatRequirements(TemplateOptionItem option)
    {
        if (option.Disabled is true)
        {
            return "Disabled";
        }

        string required = option.RequiredCondition is { } condition
            ? $"Required if {condition}"
            : option.Required ? "Required" : string.Empty;
        if (option.EnabledCondition is not { } enabledCondition)
        {
            return required;
        }

        string enabled = $"Enabled if {enabledCondition}";
        return required.Length == 0 ? enabled : $"{required}\n{enabled}";
    }

    private static TemplateDetailsItem CreateItem(TemplateDetails details)
    {
        FuncTemplateInfo template = details.Template;
        TemplateOrigin origin = details.Origin;
        return new(
            template.Name,
            template.Identity,
            template.ShortNameList,
            NullIfEmpty(template.Description),
            NullIfEmpty(template.Author),
            template.TagsCollection.GetValueOrDefault("language"),
            template.TagsCollection.GetValueOrDefault("stack"),
            template.TagsCollection.GetValueOrDefault("type"),
            NullIfEmpty(template.GroupIdentity),
            template.Precedence,
            template.HostData.IsHidden,
            new(GetKind(origin.Kind), origin.PackageId, origin.Version, origin.Feed, origin.Location),
            [.. GetOptions(template)]);
    }

    private static IEnumerable<TemplateOptionItem> GetOptions(FuncTemplateInfo template)
    {
        foreach ((string name, FuncTemplateSymbol symbol) in template.HostData.SymbolInfo)
        {
            if (symbol.IsHidden || string.IsNullOrEmpty(symbol.LongName)
                || !template.ParameterDefinitions.TryGetValue(name, out ITemplateParameter? parameter))
            {
                continue;
            }

            TemplateParameterPrecedence precedence = parameter.Precedence;
            bool disabled = precedence.PrecedenceDefinition == PrecedenceDefinition.Disabled;
            yield return new(
                $"--{symbol.LongName}",
                string.IsNullOrEmpty(symbol.ShortName) ? null : $"-{symbol.ShortName}",
                parameter.Name,
                NullIfEmpty(parameter.DataType),
                parameter.DefaultValue,
                string.IsNullOrEmpty(parameter.DefaultIfOptionWithoutValue) ? null : parameter.DefaultIfOptionWithoutValue,
                !disabled && precedence.IsRequired,
                precedence.IsRequiredCondition,
                precedence.IsEnabledCondition,
                disabled ? true : null,
                NullIfEmpty(parameter.Description),
                parameter.Choices is { Count: > 0 } choices ? [.. choices.Keys] : null);
        }
    }

    private static string GetKind(TemplateOriginKind kind) => kind switch
    {
        TemplateOriginKind.TemplatePackage => TemplatePackageKind,
        TemplateOriginKind.Workload => WorkloadKind,
        _ => "unknown",
    };

    private static void AddIfPresent(List<DefinitionItem> items, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            items.Add(new(label, value));
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Join(IEnumerable<string> values) => string.Join(", ", values);

    private sealed record TemplateDetailsItem(
        string Name,
        string Identity,
        IReadOnlyList<string> ShortNames,
        string? Description,
        string? Author,
        string? Language,
        string? Stack,
        string? Type,
        string? GroupIdentity,
        int Precedence,
        bool Hidden,
        TemplatePackageItem Package,
        IReadOnlyList<TemplateOptionItem> Options);

    private sealed record TemplatePackageItem(
        string Kind, string? Id, string? Version, string? Feed, string Location);

    private sealed record TemplateOptionItem(
        string Option,
        string? ShortOption,
        string Parameter,
        string? Type,
        string? DefaultValue,
        string? DefaultIfOptionWithoutValue,
        bool Required,
        string? RequiredCondition,
        string? EnabledCondition,
        bool? Disabled,
        string? Description,
        IReadOnlyList<string>? Choices);
}
