// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Source-generated JSON metadata for the template search index.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(TemplateSearchIndex))]
[JsonSerializable(typeof(TemplateSearchPackage))]
[JsonSerializable(typeof(TemplateSearchTemplate))]
[JsonSerializable(typeof(TemplateSearchParameterMetadata))]
[JsonSerializable(typeof(TemplateSearchChoiceMetadata))]
[JsonSerializable(typeof(TemplateSearchJsonValues))]
internal sealed partial class TemplateSearchJsonContext : JsonSerializerContext;

internal sealed class TemplateSearchJsonValues : Dictionary<string, JsonElement>;

internal sealed class TemplateSearchPackage
{
    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Name { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Version { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Description { get; init; }

    public JsonElement Templates { get; init; }
}

internal sealed class TemplateSearchTemplate
{
    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Identity { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Name { get; init; }

    [JsonConverter(typeof(TemplateSearchShortNameListConverter))]
    public List<string>? ShortNameList { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Author { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Description { get; init; }

    [JsonConverter(typeof(TemplateSearchStringListConverter))]
    public List<string>? Classifications { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? GroupIdentity { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalInt32Converter))]
    public int Precedence { get; init; }

    public JsonElement TagsCollection { get; init; }

    public JsonElement Parameters { get; init; }

    [JsonConverter(typeof(TemplateSearchStringListConverter))]
    public List<string>? Stacks { get; init; }
}

internal sealed class TemplateSearchParameterMetadata
{
    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Name { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? DataType { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Description { get; init; }

    public JsonElement Choices { get; init; }
}

internal sealed class TemplateSearchChoiceMetadata
{
    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? DisplayName { get; init; }

    [JsonConverter(typeof(TemplateSearchOptionalStringConverter))]
    public string? Description { get; init; }
}

internal sealed class TemplateSearchOptionalStringConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.String)
        {
            return ReadString(ref reader);
        }

        SkipValue(ref reader);
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);

    internal static string? ReadString(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString();
        }
        catch (InvalidOperationException ex)
        {
            throw new JsonException("The index contains a string that cannot be decoded.", ex);
        }
    }

    internal static void SkipValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
        {
            reader.Skip();
        }
    }
}

internal class TemplateSearchStringListConverter : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.StartArray)
        {
            TemplateSearchOptionalStringConverter.SkipValue(ref reader);
            return [];
        }

        List<string> values = [];
        while (reader.Read() && reader.TokenType is not JsonTokenType.EndArray)
        {
            if (reader.TokenType is JsonTokenType.String)
            {
                if (TemplateSearchOptionalStringConverter.ReadString(ref reader) is { } value && !string.IsNullOrWhiteSpace(value))
                {
                    values.Add(value);
                }
            }
            else
            {
                TemplateSearchOptionalStringConverter.SkipValue(ref reader);
            }
        }

        return values;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (string item in value)
        {
            writer.WriteStringValue(item);
        }

        writer.WriteEndArray();
    }
}

internal sealed class TemplateSearchShortNameListConverter : TemplateSearchStringListConverter
{
    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.String)
        {
            return TemplateSearchOptionalStringConverter.ReadString(ref reader) is { } shortName
                && !string.IsNullOrWhiteSpace(shortName)
                    ? [shortName]
                    : [];
        }

        return base.Read(ref reader, typeToConvert, options);
    }
}

internal sealed class TemplateSearchOptionalInt32Converter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.Number && reader.TryGetInt32(out int value))
        {
            return value;
        }

        TemplateSearchOptionalStringConverter.SkipValue(ref reader);
        return 0;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}
