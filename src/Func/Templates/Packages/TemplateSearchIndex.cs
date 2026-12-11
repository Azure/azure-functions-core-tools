// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reads package and template metadata from the Functions template search index.
/// </summary>
internal sealed class TemplateSearchIndex
{
    private int _skippedEntryCount;

    public List<JsonElement>? TemplatePackages { get; set; }

    public IReadOnlyList<TemplateSearchResult> Templates { get; private set; } = [];

    public int SkippedEntryCount => _skippedEntryCount;

    /// <summary>
    /// Parses an index from a JSON stream.
    /// </summary>
    /// <exception cref="InvalidDataException">The stream is not a supported template search index.</exception>
    public static async Task<TemplateSearchIndex> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The index is not valid JSON.", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                throw new InvalidDataException("The index must be a JSON object.");
            }

            EnsureUniquePropertyNames(root);
            if (!root.EnumerateObject().Any(property =>
                string.Equals(property.Name, "TemplatePackages", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind is JsonValueKind.Array))
            {
                throw new InvalidDataException("The index has no 'TemplatePackages' array.");
            }

            try
            {
                TemplateSearchIndex index = root.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchIndex)
                    ?? throw new InvalidDataException("The index must be a JSON object.");
                index.ReadTemplates();
                return index;
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(
                    "The index is not valid JSON, contains a duplicate property, or has a string that cannot be decoded.",
                    ex);
            }
        }
    }

    /// <summary>
    /// Parses an index and returns only templates matching the supplied name or short name.
    /// </summary>
    public static async Task<TemplateSearchIndex> ReadMatchingAsync(Stream stream, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        TemplateSearchIndex index = await ReadAsync(stream, cancellationToken);
        string searchText = name.Trim();
        index.Templates = [.. index.Templates.Where(template => Matches(template, searchText))];
        return index;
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
        return [.. Templates
            .Where(template => Matches(template, text))
            .OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.PackageId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Identity, StringComparer.OrdinalIgnoreCase)];
    }

    private void ReadTemplates()
    {
        List<TemplateSearchResult> templates = [];
        foreach (JsonElement packageElement in TemplatePackages!)
        {
            if (packageElement.ValueKind is not JsonValueKind.Object)
            {
                _skippedEntryCount++;
                continue;
            }

            TemplateSearchPackage package = packageElement.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchPackage)!;
            if (string.IsNullOrWhiteSpace(package.Name) || package.Templates.ValueKind is not JsonValueKind.Array)
            {
                _skippedEntryCount++;
                continue;
            }

            foreach (JsonElement templateElement in package.Templates.EnumerateArray())
            {
                if (templateElement.ValueKind is not JsonValueKind.Object)
                {
                    _skippedEntryCount++;
                    continue;
                }

                TemplateSearchTemplate template = templateElement.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchTemplate)!;
                if (string.IsNullOrWhiteSpace(template.Identity)
                    || string.IsNullOrWhiteSpace(template.Name)
                    || template.ShortNameList is not { Count: > 0 } shortNames)
                {
                    _skippedEntryCount++;
                    continue;
                }

                templates.Add(new TemplateSearchResult(
                    package.Name,
                    package.Version,
                    template.Identity,
                    template.Name,
                    shortNames,
                    template.Author,
                    template.Description,
                    template.Classifications ?? [])
                {
                    PackageDescription = package.Description,
                    GroupIdentity = template.GroupIdentity,
                    Precedence = template.Precedence,
                    Tags = ReadTags(template.TagsCollection),
                    Parameters = ReadParameters(template.Parameters),
                    Stacks = template.Stacks ?? [],
                });
            }
        }

        Templates = templates;
        TemplatePackages = null;
    }

    // The serializer option does not inspect unknown properties or raw JsonElement fields.
    private static void EnsureUniquePropertyNames(JsonElement root)
    {
        Stack<JsonElement> pending = new();
        pending.Push(root);
        while (pending.TryPop(out JsonElement element))
        {
            if (element.ValueKind is JsonValueKind.Object)
            {
                HashSet<string> propertyNames = [with(StringComparer.OrdinalIgnoreCase)];
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (!propertyNames.Add(property.Name))
                    {
                        throw new InvalidDataException("The index contains a duplicate property name.");
                    }

                    pending.Push(property.Value);
                }
            }
            else if (element.ValueKind is JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray())
                {
                    pending.Push(item);
                }
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ReadTags(JsonElement tagsElement)
    {
        if (tagsElement.ValueKind is not JsonValueKind.Object)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        TemplateSearchJsonValues tags = tagsElement.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchJsonValues)!;
        Dictionary<string, string> stringTags = [with(StringComparer.OrdinalIgnoreCase)];
        foreach ((string key, JsonElement value) in tags)
        {
            if (value.ValueKind is JsonValueKind.String && ReadString(value) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                stringTags[key] = text;
            }
        }

        return stringTags;
    }

    private static IReadOnlyList<TemplateSearchParameter> ReadParameters(JsonElement parametersElement)
    {
        if (parametersElement.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        List<TemplateSearchParameter> parameters = [];
        foreach (JsonElement parameterElement in parametersElement.EnumerateArray())
        {
            if (parameterElement.ValueKind is not JsonValueKind.Object)
            {
                continue;
            }

            TemplateSearchParameterMetadata parameter =
                parameterElement.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchParameterMetadata)!;
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            List<TemplateSearchParameterChoice> choices = [];
            if (parameter.Choices.ValueKind is JsonValueKind.Object)
            {
                TemplateSearchJsonValues choiceElements =
                    parameter.Choices.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchJsonValues)!;
                foreach ((string value, JsonElement choiceElement) in choiceElements)
                {
                    TemplateSearchChoiceMetadata? choice = choiceElement.ValueKind is JsonValueKind.Object
                        ? choiceElement.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchChoiceMetadata)
                        : null;
                    choices.Add(new TemplateSearchParameterChoice(
                        value,
                        choice?.DisplayName,
                        choice?.Description));
                }
            }

            parameters.Add(new TemplateSearchParameter(parameter.Name, parameter.DataType, parameter.Description, choices));
        }

        return parameters;
    }

    private static string? ReadString(JsonElement value)
    {
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("The index contains a string that cannot be decoded.", ex);
        }
    }

    private static bool Matches(TemplateSearchResult template, string text)
        => template.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
            || template.ShortNames.Any(shortName => shortName.Contains(text, StringComparison.OrdinalIgnoreCase));
}
