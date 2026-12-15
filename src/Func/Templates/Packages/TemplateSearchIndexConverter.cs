// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Validates the whole manifest and builds a searchable index from typed metadata.
/// </summary>
internal sealed class TemplateSearchIndexConverter : JsonConverter<TemplateSearchIndex>
{
    public override TemplateSearchIndex Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        EnsureUniquePropertyNames(document.RootElement);
        TemplateSearchIndexMetadata metadata = document.RootElement.Deserialize(TemplateSearchJsonContext.Default.TemplateSearchIndexMetadata)
            ?? throw new JsonException("The index must be a JSON object.");
        List<TemplateSearchResult> templates = [];
        foreach (TemplateSearchPackage? package in metadata.TemplatePackages)
        {
            RequireValue(package, "TemplatePackages");
            RequireText(package.Name, "package Name");
            foreach (TemplateSearchTemplate? template in package.Templates)
            {
                RequireValue(template, "Templates");
                RequireText(template.Identity, "Identity");
                RequireText(template.Name, "template Name");
                if (template.ShortNameList.Count == 0)
                {
                    throw new JsonException("ShortNameList must contain at least one short name.");
                }

                ValidateStrings(template.ShortNameList, "ShortNameList");
                ValidateStrings(template.Classifications, "Classifications");
                ValidateStrings(template.Stacks, "Stacks");
                ValidateStrings(template.TagsCollection.Values, "TagsCollection");
                List<TemplateSearchParameter> parameters = [];
                foreach (TemplateSearchParameterMetadata? parameter in template.Parameters)
                {
                    RequireValue(parameter, "Parameters");
                    RequireText(parameter.Name, "parameter Name");
                    List<TemplateSearchParameterChoice> choices = [];
                    foreach ((string value, TemplateSearchChoiceMetadata? choice) in parameter.Choices)
                    {
                        RequireValue(choice, "Choices");
                        choices.Add(new(value, choice.DisplayName, choice.Description));
                    }

                    parameters.Add(new(parameter.Name, parameter.DataType, parameter.Description, choices));
                }

                templates.Add(new(package.Name, package.Version, template.Identity, template.Name, template.ShortNameList,
                    template.Author, template.Description, template.Classifications)
                {
                    PackageDescription = package.Description,
                    GroupIdentity = template.GroupIdentity,
                    Precedence = template.Precedence,
                    Tags = new Dictionary<string, string>(template.TagsCollection, StringComparer.OrdinalIgnoreCase),
                    Parameters = parameters,
                    Stacks = template.Stacks,
                });
            }
        }

        return new(templates);
    }

    public override void Write(Utf8JsonWriter writer, TemplateSearchIndex value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Search indexes are read-only.");

    private static void RequireValue([System.Diagnostics.CodeAnalysis.NotNull] object? value, string field)
    {
        if (value is null)
        {
            throw new JsonException($"{field} must not contain null entries.");
        }
    }

    private static void RequireText(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new JsonException($"{field} must not be empty or whitespace.");
        }
    }

    private static void ValidateStrings(IEnumerable<string> values, string field)
    {
        foreach (string? value in values)
        {
            RequireText(value, field);
        }
    }

    // Serializer duplicate checks do not cover ignored properties or case-insensitive dictionary keys.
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
                        throw new JsonException("The index contains a duplicate property name.");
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
}
