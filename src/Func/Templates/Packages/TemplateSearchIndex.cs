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
        => await ReadCoreAsync(stream, searchText: null, cancellationToken);

    /// <summary>
    /// Parses an index and materializes only templates matching the supplied name or short name.
    /// </summary>
    public static async Task<TemplateSearchIndex> ReadMatchingAsync(Stream stream, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string searchText = name.Trim();
        return await ReadCoreAsync(stream, searchText, cancellationToken);
    }

    private static async Task<TemplateSearchIndex> ReadCoreAsync(Stream stream, string? searchText, CancellationToken cancellationToken)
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
            EnsureUniquePropertyNames(root);
            return Parse(root, searchText);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("The index contains a duplicate property name.", ex);
        }
    }

    /// <summary>
    /// Returns templates whose name or short name contains the supplied name, ignoring case.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    public IReadOnlyList<TemplateSearchResult> Search(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string text = name.Trim();
        IEnumerable<TemplateSearchResult> matches = Templates.Where(t => Matches(t, text));
        return [.. matches
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.PackageId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Identity, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Materializes every object, including ones the parser ignores, so duplicate property names are always rejected.
    /// </summary>
    /// <remarks>
    /// JsonObject reads its properties lazily and throws <see cref="ArgumentException"/> for duplicates only when first accessed.
    /// </remarks>
    private static void EnsureUniquePropertyNames(JsonNode? root)
    {
        Stack<JsonNode> pending = [];
        if (root is not null)
        {
            pending.Push(root);
        }

        while (pending.TryPop(out JsonNode? node))
        {
            IEnumerable<JsonNode?> children = node switch
            {
                JsonObject obj => obj.Select(p => p.Value),
                JsonArray array => array,
                _ => [],
            };

            foreach (JsonNode? child in children)
            {
                if (child is not null)
                {
                    pending.Push(child);
                }
            }
        }
    }

    private static TemplateSearchIndex Parse(JsonNode? root, string? searchText)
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
                (TemplateSearchResult? template, bool isValid) = TryReadTemplate(templateNode, packageId, packageVersion, packageDescription, searchText);
                if (template is not null)
                {
                    templates.Add(template);
                }
                else if (!isValid)
                {
                    skipped++;
                }
            }
        }

        return new TemplateSearchIndex(templates, skipped);
    }

    private static (TemplateSearchResult? Template, bool IsValid) TryReadTemplate(
        JsonNode? node, string packageId, string? packageVersion, string? packageDescription, string? searchText)
    {
        if (node is not JsonObject template
            || GetString(template, "Identity") is not { } identity
            || string.IsNullOrWhiteSpace(identity)
            || GetString(template, "Name") is not { } name
            || string.IsNullOrWhiteSpace(name)
            || GetShortNames(template) is not { Count: > 0 } shortNames)
        {
            return (null, false);
        }

        if (searchText is not null && !Matches(name, shortNames, searchText))
        {
            return (null, true);
        }

        return (new TemplateSearchResult(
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
        }, true);
    }

    private static bool Matches(TemplateSearchResult template, string text)
        => Matches(template.Name, template.ShortNames, text);

    private static bool Matches(string name, IReadOnlyList<string> shortNames, string text)
        => name.Contains(text, StringComparison.OrdinalIgnoreCase)
            || shortNames.Any(s => s.Contains(text, StringComparison.OrdinalIgnoreCase));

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
