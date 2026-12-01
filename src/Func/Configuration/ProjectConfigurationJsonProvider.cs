// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration.Json;

namespace Azure.Functions.Cli.Configuration;

/// <summary>
/// Reads the project config with BOM detection and drops <c>stack.attributes</c> before the JSON provider loads it.
/// </summary>
/// <remarks>
/// Only the commands that use attributes read and validate them, so a bad attributes section can't stop unrelated commands.
/// </remarks>
internal sealed class ProjectConfigurationJsonProvider(JsonConfigurationSource source) : JsonConfigurationProvider(source)
{
    private static readonly JsonDocumentOptions _documentOptions =
        new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public override void Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using MemoryStream withoutAttributes = new();
        try
        {
            using var document = JsonDocument.Parse(reader.ReadToEnd(), _documentOptions);
            using Utf8JsonWriter writer = new(withoutAttributes);
            WriteWithoutStackAttributes(writer, document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Could not parse the JSON file.", ex);
        }

        withoutAttributes.Position = 0;
        base.Load(withoutAttributes);
    }

    private static void WriteWithoutStackAttributes(Utf8JsonWriter writer, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            root.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!property.Name.Equals(CliConfigurationNames.StackSectionName, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Object)
            {
                property.WriteTo(writer);
                continue;
            }

            writer.WriteStartObject(property.Name);
            foreach (JsonProperty child in property.Value.EnumerateObject())
            {
                if (!child.Name.Equals(CliConfigurationNames.StackAttributesKey, StringComparison.OrdinalIgnoreCase))
                {
                    child.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }
}
