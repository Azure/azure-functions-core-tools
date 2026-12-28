// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Defines a template's opt-in rule for validating an entire function name.
/// </summary>
internal sealed class FuncTemplateNameValidation : IJsonOnDeserialized
{
    private Regex _regex = null!;

    public required string Pattern { get; init; }

    public required string Guidance { get; init; }

    public bool IsValid(string name) => _regex.IsMatch(name);

    void IJsonOnDeserialized.OnDeserialized()
    {
        if (string.IsNullOrWhiteSpace(Pattern) || string.IsNullOrWhiteSpace(Guidance))
        {
            throw new JsonException("functionNameValidation requires a nonblank pattern and guidance.");
        }

        try
        {
            _regex = new Regex($@"\A(?:{Pattern})\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        }
        catch (ArgumentException ex)
        {
            throw new JsonException("functionNameValidation.pattern is not a valid .NET regular expression.", ex);
        }
        catch (NotSupportedException ex)
        {
            throw new JsonException("functionNameValidation.pattern must support non-backtracking matching.", ex);
        }
    }
}
