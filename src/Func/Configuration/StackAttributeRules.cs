// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Text.Json;

namespace Azure.Functions.Cli.Configuration;

/// <summary>
/// Validates the shared attribute contract without interpreting attribute meanings.
/// </summary>
internal static class StackAttributeRules
{
    internal const string NameRule = "ASCII letters and digits, starting with a letter";
    internal const string ValueRule = "a non-empty string containing only ASCII letters, digits, '.', '_' and '-'";

    public static IReadOnlyDictionary<string, string> Read(JsonElement element, string source)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Attribute collection in '{source}' must be an object. Correct the attribute declarations.");
        }

        string location = $"in '{source}'";
        Dictionary<string, string> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string? value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            Add(values, property.Name, value, location, "Attribute", guidance: null);
        }

        return new ReadOnlyDictionary<string, string>(values);
    }

    public static IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> attributes, string source)
        => Validate(attributes, $"in '{source}'", "Attribute", guidance: null);

    public static IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> attributes,
        string location, string noun, string? guidance)
    {
        if (attributes is null && guidance is not null)
        {
            throw new ArgumentNullException(nameof(attributes), $"{noun} collection {location} must not be null. {guidance}");
        }

        ArgumentNullException.ThrowIfNull(attributes);
        Dictionary<string, string> values = [with(StringComparer.OrdinalIgnoreCase)];
        foreach ((string name, string value) in attributes)
        {
            Add(values, name, value, location, noun, guidance);
        }

        return new ReadOnlyDictionary<string, string>(values);
    }

    private static void Add(Dictionary<string, string> values, string name, string? value, string location, string noun, string? guidance)
    {
        if (name.Length == 0 || !char.IsAsciiLetter(name[0]) || !name.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException(
                $"{noun} '{name}' {location} has an invalid name. Names must use {NameRule}. " +
                (guidance ?? "Rename the attribute; whitespace is not trimmed."));
        }

        if (string.IsNullOrEmpty(value)
            || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            throw new ArgumentException(
                $"{noun} '{name}' {location} has an invalid value. Values must be {ValueRule}. " +
                (guidance ?? "Correct the attribute value."));
        }

        if (!values.TryAdd(name, value))
        {
            throw new ArgumentException(
                $"{noun} '{name}' {location} is declared more than once. " +
                (guidance is null ? "Names are case-insensitive; remove the duplicate declaration."
                    : $"Names are case-insensitive. {guidance}"));
        }
    }
}
