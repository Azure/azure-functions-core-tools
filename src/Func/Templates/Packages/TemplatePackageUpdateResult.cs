// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Reports an available or applied update, a no-op (no updated version), or a failure (an error message).
/// </summary>
internal sealed record TemplatePackageUpdateResult(
    string PackageId, string PreviousVersion, string? UpdatedVersion, string? ErrorMessage, bool Repaired = false, bool MissingArchive = false);
