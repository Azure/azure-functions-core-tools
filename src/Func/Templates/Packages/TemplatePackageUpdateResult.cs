// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reports an available or applied update, a no-op, or a failure (an error message).
/// </summary>
/// <param name="Repaired">Whether a missing archive was successfully restored before the update check.</param>
/// <param name="MissingArchive">Whether the package archive was missing when the operation started.</param>
internal sealed record TemplatePackageUpdateResult(
    string PackageId, string PreviousVersion, string? UpdatedVersion, string? ErrorMessage, bool Repaired = false, bool MissingArchive = false);
