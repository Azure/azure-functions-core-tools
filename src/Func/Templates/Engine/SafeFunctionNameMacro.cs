// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Functions.Cli.Console;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Orchestrator.RunnableProjects.Abstractions;
using Microsoft.TemplateEngine.Utils;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Derives a Functions-compatible name without changing the source symbol.
/// </summary>
internal sealed class SafeFunctionNameMacro(IInteractionService interaction) : IGeneratedSymbolMacro, IGeneratedSymbolMacro<SafeFunctionNameMacro.Config>
{
    private const string Guidance = "Use 2-128 ASCII letters, digits, or underscores. Start with a letter and end with a letter or digit.";
    private static readonly Regex _pattern = new(@"\A[A-Za-z][A-Za-z0-9_]{0,126}[A-Za-z0-9]\z", RegexOptions.NonBacktracking);
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));

    public Guid Id { get; } = new("40d153cc-3a7f-4e63-98c3-159b6169d751");

    public string Type => "safeFunctionName";

    public Config CreateConfig(IEngineEnvironmentSettings environmentSettings, IGeneratedSymbolConfig generatedSymbolConfig)
    {
        if (!generatedSymbolConfig.Parameters.TryGetValue("source", out string? rawSource)
            || JsonSerializer.Deserialize<JsonElement>(rawSource) is not { ValueKind: JsonValueKind.String } element
            || element.GetString() is not { Length: > 0 } source
            || string.IsNullOrWhiteSpace(source))
        {
            throw new TemplateAuthoringException("The safeFunctionName generator requires a nonblank source symbol.");
        }

        return new(generatedSymbolConfig.VariableName, Type, source);
    }

    IMacroConfig IGeneratedSymbolMacro.CreateConfig(IEngineEnvironmentSettings environmentSettings, IGeneratedSymbolConfig generatedSymbolConfig)
        => CreateConfig(environmentSettings, generatedSymbolConfig);

    void IMacro.EvaluateConfig(IEngineEnvironmentSettings environmentSettings, IVariableCollection vars, IMacroConfig config)
        => Evaluate(environmentSettings, vars, config is Config typed
            ? typed
            : throw new ArgumentException("Expected a safe function name configuration.", nameof(config)));

    public void Evaluate(IEngineEnvironmentSettings environmentSettings, IVariableCollection variables, Config config)
    {
        if (!variables.TryGetValue(config.Source, out object? value) || value is not string source)
        {
            throw new TemplateAuthoringException($"The safeFunctionName source '{config.Source}' must resolve to a string.");
        }

        string normalized = _pattern.IsMatch(source) ? source : Normalize(source);
        FuncTemplateEngineHost? host = config.Source == "name" ? environmentSettings.Host as FuncTemplateEngineHost : null;
        bool reserved = string.Equals(normalized, "host", StringComparison.OrdinalIgnoreCase);
        if (reserved || !_pattern.IsMatch(normalized))
        {
            string error = $"'{source}' cannot be used as a function name. {(reserved ? "The name 'host' is reserved. Choose a different name." : Guidance)}";
            host?.ReportFunctionName(new(null, error));
            throw new ArgumentException(error);
        }

        variables[config.VariableName] = normalized;
        host?.ReportFunctionName(new(normalized, null), source == normalized
            ? null
            : () => _interaction.WriteHint($"Normalized function name '{source}' to '{normalized}'."));
    }

    private static string Normalize(string source)
    {
        StringBuilder result = new();
        foreach (Rune rune in source.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            string? transliterated = rune.Value switch
            {
                '\u00DF' => "ss",
                '\u1E9E' => "SS",
                '\u00E6' => "ae",
                '\u00C6' => "AE",
                '\u00F8' => "o",
                '\u00D8' => "O",
                '\u0153' => "oe",
                '\u0152' => "OE",
                '\u0142' => "l",
                '\u0141' => "L",
                '\u00FE' => "th",
                '\u00DE' => "Th",
                _ => null,
            };
            if (transliterated is not null)
            {
                result.Append(transliterated);
            }
            else if (rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || rune.Value == '_'))
            {
                result.Append((char)rune.Value);
            }
            else
            {
                result.Append('_');
            }
        }

        string candidate = result.ToString();
        int start = 0;
        while (start < candidate.Length && !char.IsAsciiLetter(candidate[start]))
        {
            start++;
        }

        result.Clear();
        for (int index = start; index < candidate.Length && result.Length < 128; index++)
        {
            char character = candidate[index];
            if (character != '_' || result[^1] != '_')
            {
                result.Append(character);
            }
        }

        return result.ToString().TrimEnd('_');
    }

    internal sealed record Config(string VariableName, string Type, string Source) : IMacroConfig;
}

internal sealed record FunctionNameEvaluation(string? Name, string? Error);
