// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Describes one allowed value of an indexed choice parameter.
/// </summary>
internal sealed record TemplateSearchParameterChoice(string Value, string? DisplayName, string? Description);
