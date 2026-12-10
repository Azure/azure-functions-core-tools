// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Contains eligible listing candidates and the number hidden by constraints.
/// </summary>
internal sealed record TemplateListingResult(IReadOnlyList<FuncTemplateInfo> Templates, int ConstrainedCount);
