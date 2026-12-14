// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Source-generated JSON metadata for the template search index.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, AllowDuplicateProperties = false, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(TemplateSearchIndex))]
[JsonSerializable(typeof(TemplateSearchIndexMetadata))]
internal sealed partial class TemplateSearchJsonContext : JsonSerializerContext;

internal sealed class TemplateSearchIndexMetadata
{
    public required List<TemplateSearchPackage> TemplatePackages { get; init; }
}

internal sealed class TemplateSearchPackage
{
    public required string Name { get; init; }

    public string? Version { get; init; }

    public string? Description { get; init; }

    public required List<TemplateSearchTemplate> Templates { get; init; }
}

internal sealed class TemplateSearchTemplate
{
    public required string Identity { get; init; }

    public required string Name { get; init; }

    public required List<string> ShortNameList { get; init; }

    public string? Author { get; init; }

    public string? Description { get; init; }

    public List<string> Classifications { get; init; } = [];

    public string? GroupIdentity { get; init; }

    public int Precedence { get; init; }

    public Dictionary<string, string> TagsCollection { get; init; } = [];

    public List<TemplateSearchParameterMetadata> Parameters { get; init; } = [];

    public List<string> Stacks { get; init; } = [];
}

internal sealed class TemplateSearchParameterMetadata
{
    public required string Name { get; init; }

    public string? DataType { get; init; }

    public string? Description { get; init; }

    public Dictionary<string, TemplateSearchChoiceMetadata> Choices { get; init; } = [];
}

internal sealed class TemplateSearchChoiceMetadata
{
    public string? DisplayName { get; init; }

    public string? Description { get; init; }
}
