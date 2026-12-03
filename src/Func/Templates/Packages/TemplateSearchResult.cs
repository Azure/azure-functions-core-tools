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
    IReadOnlyList<string> Classifications);
