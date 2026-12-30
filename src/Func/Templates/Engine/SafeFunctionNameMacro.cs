// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Orchestrator.RunnableProjects.Abstractions;
using Microsoft.TemplateEngine.Utils;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Derives a Functions-compatible name without changing the source symbol.
/// </summary>
internal sealed class SafeFunctionNameMacro : IGeneratedSymbolMacro, IGeneratedSymbolMacro<SafeFunctionNameMacro.Config>
{
    private const string Guidance = "Use 2-128 ASCII letters, digits, or underscores. Start with a letter and end with a letter or digit.";
    private static readonly Regex _pattern = new(@"\A[A-Za-z][A-Za-z0-9_]{0,126}[A-Za-z0-9]\z", RegexOptions.NonBacktracking);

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

        string normalized = source.Replace('-', '_').Replace(' ', '_');
        FuncTemplateEngineHost? host = config.Source == "name" ? environmentSettings.Host as FuncTemplateEngineHost : null;
        if (!_pattern.IsMatch(normalized))
        {
            string error = $"'{source}' cannot be used as a function name. {Guidance}";
            host?.ReportFunctionName(new(null, error));
            throw new ArgumentException(error);
        }

        variables[config.VariableName] = normalized;
        host?.ReportFunctionName(new(normalized, null));
    }

    internal sealed record Config(string VariableName, string Type, string Source) : IMacroConfig;
}

internal sealed record FunctionNameEvaluation(string? Name, string? Error);
