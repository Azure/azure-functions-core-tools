// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reads the Functions template search index: the version 2.0 <c>dotnet new search</c> cache format plus a template <c>Stacks</c> list.
/// </summary>
/// <remarks>
/// Property names are case-insensitive, so names differing only by case are duplicates and reject the index.
/// Malformed package or template entries are skipped, as the .NET SDK reader does;
/// a malformed root, missing package list, or any other cache version is rejected.
/// </remarks>
internal sealed class TemplateSearchIndex
{
    internal const string SupportedVersion = "2.0";

    private static readonly JsonNodeOptions _nodeOptions = new() { PropertyNameCaseInsensitive = true };

    private TemplateSearchIndex(IReadOnlyList<TemplateSearchResult> templates, int skippedEntryCount)
    {
        Templates = templates;
        SkippedEntryCount = skippedEntryCount;
    }

    public IReadOnlyList<TemplateSearchResult> Templates { get; }

    public int SkippedEntryCount { get; }

    /// <summary>
    /// Parses an index from a JSON stream.
    /// </summary>
    /// <exception cref="InvalidDataException">The stream is not a supported template search index.</exception>
    public static async Task<TemplateSearchIndex> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        JsonNode? root;
        try
        {
            root = await JsonNode.ParseAsync(stream, _nodeOptions, default, cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The index is not valid JSON.", ex);
        }

        try
        {
            return Parse(root);
        }
        catch (ArgumentException ex)
        {
            // JsonObject materializes its properties lazily on first access and rejects duplicate (case-insensitive) names then.
            throw new InvalidDataException("The index contains a duplicate property name.", ex);
        }
    }

    /// <summary>
    /// Returns templates whose name, short name, classification, language, stack, or package ID contains the query, ignoring case.
    /// </summary>
    public IReadOnlyList<TemplateSearchResult> Search(string? query)
    {
        string? text = query?.Trim();
        IEnumerable<TemplateSearchResult> matches = string.IsNullOrEmpty(text) ? Templates : Templates.Where(t => Matches(t, text));
        return [.. matches
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.PackageId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Identity, StringComparer.OrdinalIgnoreCase)];
    }

    private static TemplateSearchIndex Parse(JsonNode? root)
    {
        if (root is not JsonObject index)
        {
            throw new InvalidDataException("The index must be a JSON object.");
        }

        string? version = GetString(index, "Version");
        if (version is null)
        {
            throw new InvalidDataException($"The index has no 'Version'. Expected version '{SupportedVersion}'.");
        }

        if (!string.Equals(version, SupportedVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Index version '{version}' is not supported. Expected version '{SupportedVersion}'.");
        }

        if (index["TemplatePackages"] is not JsonArray packages)
        {
            throw new InvalidDataException("The index has no 'TemplatePackages' array.");
        }

        List<TemplateSearchResult> templates = [];
        int skipped = 0;
        foreach (JsonNode? packageNode in packages)
        {
            if (packageNode is not JsonObject package
                || GetString(package, "Name") is not { } packageId
                || string.IsNullOrWhiteSpace(packageId)
                || package["Templates"] is not JsonArray packageTemplates)
            {
                skipped++;
                continue;
            }

            string? packageVersion = GetString(package, "Version");
            string? packageDescription = GetString(package, "Description");
            foreach (JsonNode? templateNode in packageTemplates)
            {
                if (TryReadTemplate(templateNode, packageId, packageVersion, packageDescription) is { } template)
                {
                    templates.Add(template);
                }
                else
                {
                    skipped++;
                }
            }
        }

        return new TemplateSearchIndex(templates, skipped);
    }

    private static TemplateSearchResult? TryReadTemplate(JsonNode? node, string packageId, string? packageVersion, string? packageDescription)
    {
        if (node is not JsonObject template
            || GetString(template, "Identity") is not { } identity
            || string.IsNullOrWhiteSpace(identity)
            || GetString(template, "Name") is not { } name
            || string.IsNullOrWhiteSpace(name)
            || GetShortNames(template) is not { Count: > 0 } shortNames)
        {
            return null;
        }

        return new TemplateSearchResult(
            packageId,
            packageVersion,
            identity,
            name,
            shortNames,
            GetString(template, "Author"),
            GetString(template, "Description"),
            GetStrings(template, "Classifications"))
        {
            PackageDescription = packageDescription,
            GroupIdentity = GetString(template, "GroupIdentity"),
            Precedence = template["Precedence"] is JsonValue precedence && precedence.TryGetValue(out int value) ? value : 0,
            Tags = ReadTags(template["TagsCollection"]),
            Parameters = ReadParameters(template["Parameters"]),
            Stacks = GetStrings(template, "Stacks"),
        };
    }

    private static bool Matches(TemplateSearchResult template, string text)
        => template.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
            || template.PackageId.Contains(text, StringComparison.OrdinalIgnoreCase)
            || template.ShortNames.Any(s => s.Contains(text, StringComparison.OrdinalIgnoreCase))
            || template.Classifications.Any(c => c.Contains(text, StringComparison.OrdinalIgnoreCase))
            || template.Stacks.Any(s => s.Contains(text, StringComparison.OrdinalIgnoreCase))
            || (template.Language?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);

    private static string? GetString(JsonObject node, string propertyName)
        => node[propertyName] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static IReadOnlyList<string> GetStrings(JsonObject node, string propertyName)
        => node[propertyName] is JsonArray array ? ReadStrings(array) : [];

    // Tag values that are not strings are ignored, as the SDK reader does.
    private static Dictionary<string, string> ReadTags(JsonNode? node)
    {
        Dictionary<string, string> tags = [with(StringComparer.OrdinalIgnoreCase)];
        if (node is JsonObject tagsObject)
        {
            foreach ((string key, JsonNode? tagValue) in tagsObject)
            {
                if (tagValue is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
                {
                    tags[key] = text;
                }
            }
        }

        return tags;
    }

    private static IReadOnlyList<TemplateSearchParameter> ReadParameters(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        List<TemplateSearchParameter> parameters = [];
        foreach (JsonObject parameter in array.OfType<JsonObject>())
        {
            if (GetString(parameter, "Name") is not { } name || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            List<TemplateSearchParameterChoice> choices = [];
            if (parameter["Choices"] is JsonObject choicesObject)
            {
                foreach ((string value, JsonNode? choiceNode) in choicesObject)
                {
                    var choice = choiceNode as JsonObject;
                    choices.Add(new TemplateSearchParameterChoice(
                        value,
                        choice is null ? null : GetString(choice, "DisplayName"),
                        choice is null ? null : GetString(choice, "Description")));
                }
            }

            parameters.Add(new TemplateSearchParameter(name, GetString(parameter, "DataType"), GetString(parameter, "Description"), choices));
        }

        return parameters;
    }

    // The SDK writes ShortNameList as an array but its reader also accepts a bare string.
    private static IReadOnlyList<string>? GetShortNames(JsonObject template)
        => template["ShortNameList"] switch
        {
            JsonValue value when value.TryGetValue(out string? text) => string.IsNullOrWhiteSpace(text) ? [] : [text],
            JsonArray array => ReadStrings(array),
            _ => null,
        };

    private static IReadOnlyList<string> ReadStrings(JsonArray array)
        => [.. array.OfType<JsonValue>()
            .Select(v => v.TryGetValue(out string? item) ? item : null)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)];
}
