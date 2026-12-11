// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Describes the package that provides a template.
/// </summary>
/// <param name="Kind">The kind of source that provides the template.</param>
/// <param name="Location">The mount point the template was discovered in.</param>
/// <param name="PackageId">The owning package ID, when known.</param>
/// <param name="Version">The owning package version, when known.</param>
/// <param name="Feed">The feed a template package was installed from.</param>
internal sealed record TemplateOrigin(
    TemplateOriginKind Kind, string Location, string? PackageId = null, string? Version = null, string? Feed = null);

/// <summary>
/// Pairs a template with the package that provides it.
/// </summary>
/// <param name="Template">The template metadata.</param>
/// <param name="Origin">The package that provides the template.</param>
internal sealed record TemplateDetails(FuncTemplateInfo Template, TemplateOrigin Origin);

/// <summary>
/// Identifies the kind of source that provides a template.
/// </summary>
internal enum TemplateOriginKind
{
    /// <summary>
    /// The template source could not be matched to a known package.
    /// </summary>
    Unknown,

    /// <summary>
    /// A NuGet template package installed with <c>func templates install</c>.
    /// </summary>
    TemplatePackage,

    /// <summary>
    /// A template root declared by an installed workload.
    /// </summary>
    Workload,
}
