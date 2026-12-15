// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;

namespace Azure.Functions.Cli.Commands.Templating;

/// <summary>
/// Binds command-line tokens to the native parameters of a selected template through the option names the template
/// authors in <c>func.host.json</c> <c>symbolInfo</c>.
/// </summary>
/// <remarks>
/// Binding only maps tokens to parameter names. Conversion, defaults, choices, and semantic validation remain owned
/// by the Template Engine.
/// </remarks>
internal static class TemplateArgumentBinder
{
    /// <summary>
    /// Binds <paramref name="tokens"/> to native parameter values of <paramref name="template"/>.
    /// </summary>
    /// <param name="template">The selected template.</param>
    /// <param name="tokens">Tokens left for the template, in command-line order.</param>
    /// <param name="reservedOptions">Options owned by the command that the template may not redefine.</param>
    /// <param name="unrecognizedTokens">
    /// The tokens no template option consumed, in command-line order. When any remain, nothing is bound and the
    /// caller reports them.
    /// </param>
    /// <returns>Native parameter values keyed by parameter name.</returns>
    /// <exception cref="InvalidOperationException">
    /// The template authors conflicting option names, or <paramref name="tokens"/> cannot be bound.
    /// </exception>
    public static IReadOnlyDictionary<string, string> Bind(FuncTemplateInfo template, IReadOnlyList<string> tokens,
        IReadOnlyList<Option> reservedOptions, out IReadOnlyList<string> unrecognizedTokens)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(reservedOptions);

        Command command = new("template");
        IReadOnlyDictionary<Option, ITemplateParameter> parametersByOption = CreateOptions(template, reservedOptions);
        foreach (Option option in parametersByOption.Keys)
        {
            command.Options.Add(option);
        }

        ParseResult parseResult = command.Parse(["template", .. tokens], TemplateCommand.TokenParserConfiguration);
        if (TemplateCommand.GetInvalidBooleanValueError(parseResult) is { } invalidBooleanValue)
        {
            throw new InvalidOperationException(invalidBooleanValue);
        }

        unrecognizedTokens = [.. parseResult.UnmatchedTokens];
        if (unrecognizedTokens.Count > 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        foreach (Option option in parametersByOption.Keys)
        {
            if (parseResult.GetResult(option) is { Implicit: false, IdentifierTokenCount: > 1 } repeated)
            {
                throw new InvalidOperationException(
                    $"Option '{repeated.IdentifierToken?.Value ?? option.Name}' was specified more than once.");
            }
        }

        if (parseResult.Errors.Count > 0)
        {
            throw new InvalidOperationException(parseResult.Errors[0].Message);
        }

        Dictionary<string, string> values = [with(StringComparer.Ordinal)];
        foreach ((Option option, ITemplateParameter parameter) in parametersByOption)
        {
            AddValue(values, parameter, parseResult.GetResult(option));
        }

        return values;
    }

    /// <summary>
    /// Creates the template options for binding and help using the same alias validation.
    /// </summary>
    /// <exception cref="InvalidOperationException">The template declares invalid or conflicting options.</exception>
    internal static IReadOnlyDictionary<Option, ITemplateParameter> CreateOptions(
        FuncTemplateInfo template, IReadOnlyList<Option> reservedOptions)
    {
        Dictionary<string, ITemplateParameter> parametersByAlias = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<Option, ITemplateParameter> parametersByOption = [];

        foreach ((string parameterName, FuncTemplateSymbol symbol) in template.HostData.SymbolInfo)
        {
            if (!template.ParameterDefinitions.TryGetValue(parameterName, out ITemplateParameter? parameter))
            {
                continue;
            }

            string? longName = ReadOptionName(template, parameterName, "longName", symbol.LongName);
            if (longName is null)
            {
                continue;
            }

            string? shortName = ReadOptionName(template, parameterName, "shortName", symbol.ShortName);
            string[] aliases = shortName is null ? [$"--{longName}"] : [$"--{longName}", $"-{shortName}"];
            foreach (string alias in aliases)
            {
                if (!parametersByAlias.TryAdd(alias, parameter))
                {
                    throw new InvalidOperationException(
                        $"Template '{template.Identity}' has conflicting func.host.json option '{alias}'.");
                }

                if (reservedOptions.Any(option => HasAlias(option, alias)))
                {
                    throw new InvalidOperationException(
                        $"Template '{template.Identity}' has func.host.json option '{alias}' "
                        + "that conflicts with a built-in option.");
                }
            }

            Option option = IsBoolean(parameter)
                ? new Option<bool>(aliases[0], aliases[1..])
                : new Option<string>(aliases[0], aliases[1..])
                {
                    Arity = string.IsNullOrEmpty(parameter.DefaultIfOptionWithoutValue)
                        ? ArgumentArity.ExactlyOne
                        : ArgumentArity.ZeroOrOne
                };
            option.Hidden = symbol.IsHidden;
            List<string> descriptions = [];
            if (!string.IsNullOrWhiteSpace(parameter.Description))
            {
                descriptions.Add(parameter.Description);
            }

            if (IsChoice(parameter) && parameter.Choices is { Count: > 0 } choices)
            {
                descriptions.Add($"Choices: {string.Join(", ", choices.Keys)}.");
            }

            if (!string.IsNullOrEmpty(parameter.DefaultValue))
            {
                descriptions.Add($"Default: {parameter.DefaultValue}.");
            }

            option.Description = string.Join(' ', descriptions);
            parametersByOption.Add(option, parameter);
        }

        return parametersByOption;
    }

    /// <summary>
    /// Describes the bound values the Template Engine rejected, listing the valid values of choice parameters.
    /// </summary>
    /// <param name="template">The selected template.</param>
    /// <param name="values">The values returned by <see cref="Bind"/>.</param>
    /// <param name="invalidParameterNames">
    /// The engine's <c>InvalidParamValues</c> error message: the comma-separated names of the rejected parameters.
    /// </param>
    /// <returns>The description, or <see langword="null"/> when a rejected parameter was not bound.</returns>
    public static string? DescribeInvalidValues(
        FuncTemplateInfo template, IReadOnlyDictionary<string, string> values, string? invalidParameterNames)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);

        string[] names = invalidParameterNames?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        List<string> descriptions = [];
        foreach (string name in names)
        {
            if (!values.TryGetValue(name, out string? value)
                || !template.ParameterDefinitions.TryGetValue(name, out ITemplateParameter? parameter)
                || !template.HostData.SymbolInfo.TryGetValue(name, out FuncTemplateSymbol? symbol)
                || string.IsNullOrEmpty(symbol.LongName))
            {
                return null;
            }

            descriptions.Add(DescribeInvalidValue($"--{symbol.LongName}", value, parameter));
        }

        return descriptions.Count == 0 ? null : string.Join(" ", descriptions);
    }

    private static void AddValue(Dictionary<string, string> values, ITemplateParameter parameter, OptionResult? optionResult)
    {
        if (optionResult is null || optionResult.Implicit)
        {
            return;
        }

        string alias = optionResult.IdentifierToken?.Value ?? optionResult.Option.Name;
        if (optionResult.Tokens.Count > 0)
        {
            values[parameter.Name] = optionResult.Tokens[0].Value;
        }
        else if (!string.IsNullOrEmpty(parameter.DefaultIfOptionWithoutValue))
        {
            values[parameter.Name] = parameter.DefaultIfOptionWithoutValue;
        }
        else if (IsBoolean(parameter))
        {
            values[parameter.Name] = "true";
        }
        else
        {
            throw new InvalidOperationException($"Option '{alias}' requires a value.");
        }
    }

    private static string DescribeInvalidValue(string alias, string value, ITemplateParameter parameter)
        => IsChoice(parameter) && parameter.Choices is { Count: > 0 } choices
            ? $"Invalid value '{value}' for option '{alias}'. Valid values: {string.Join(", ", choices.Keys)}."
            : $"Invalid value '{value}' for option '{alias}'.";

    private static string? ReadOptionName(FuncTemplateInfo template,
        string parameterName, string propertyName, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (!char.IsLetterOrDigit(name[0])
            || !name.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.'))
        {
            throw new InvalidOperationException(
                $"Template '{template.Identity}' has invalid func.host.json {propertyName} "
                + $"for symbol '{parameterName}'.");
        }

        return name;
    }

    private static bool IsBoolean(ITemplateParameter parameter)
        => string.Equals(parameter.DataType, "bool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(parameter.DataType, "boolean", StringComparison.OrdinalIgnoreCase);

    private static bool IsChoice(ITemplateParameter parameter)
        => string.Equals(parameter.DataType, "choice", StringComparison.OrdinalIgnoreCase);

    private static bool HasAlias(Option option, string alias)
        => string.Equals(option.Name, alias, StringComparison.OrdinalIgnoreCase)
            || option.Aliases.Contains(alias, StringComparer.OrdinalIgnoreCase);
}
