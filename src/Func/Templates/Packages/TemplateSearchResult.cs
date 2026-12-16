// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Describes one indexed template and the NuGet package that provides it.
/// </summary>
internal sealed record TemplateSearchResult(
    string PackageId,
    string? PackageVersion,
    string Identity,
    string Name,
    IReadOnlyList<string> ShortNames,
    string? Author,
    string? Description,
    IReadOnlyList<string> Classifications)
{
    public string? PackageDescription { get; init; }

    public string? GroupIdentity { get; init; }

    public int Precedence { get; init; }

    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();

    public IReadOnlyList<TemplateSearchParameter> Parameters { get; init; } = [];

    /// <summary>
    /// Gets the Functions stacks the template supports, such as <c>dotnet</c> or <c>python</c>.
    /// </summary>
    public IReadOnlyList<string> Stacks { get; init; } = [];

    /// <summary>
    /// Gets the template's <c>language</c> tag, if any.
    /// </summary>
    public string? Language => Tags.TryGetValue("language", out string? language) ? language : null;
}
