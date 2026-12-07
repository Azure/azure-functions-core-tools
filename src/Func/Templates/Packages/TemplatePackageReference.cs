// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// A template package resolved to an exact version on a validated feed.
/// </summary>
internal sealed record TemplatePackageReference(string Id, NuGetVersion Version, string Source);
