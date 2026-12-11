// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Describes an indexed template parameter.
/// </summary>
internal sealed record TemplateSearchParameter(string Name, string? DataType, string? Description, IReadOnlyList<TemplateSearchParameterChoice> Choices);
