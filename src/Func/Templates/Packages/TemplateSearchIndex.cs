// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Searches package and template metadata from the Functions template search index.
/// </summary>
[JsonConverter(typeof(TemplateSearchIndexConverter))]
internal sealed class TemplateSearchIndex(IReadOnlyList<TemplateSearchResult> templates)
{
    public IReadOnlyList<TemplateSearchResult> Templates { get; } = templates ?? throw new ArgumentNullException(nameof(templates));

    /// <summary>
    /// Deserializes a complete index from a JSON stream.
    /// </summary>
    /// <exception cref="InvalidDataException">The stream is not a supported template search index.</exception>
    public static async Task<TemplateSearchIndex> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            return await JsonSerializer.DeserializeAsync(stream, TemplateSearchJsonContext.Default.TemplateSearchIndex, cancellationToken)
                ?? throw new InvalidDataException("The index must be a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The index is not valid JSON or has invalid template metadata: {ex.Message}", ex);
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
        return [.. Templates
            .Where(template => template.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || template.ShortNames.Any(shortName => shortName.Contains(text, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.PackageId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Identity, StringComparer.OrdinalIgnoreCase)];
    }
}
