// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Describes a user-installed NuGet template package without exposing engine package objects.
/// </summary>
internal sealed record TemplatePackageInfo(string PackageId, string Version, string Source);
