// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class CliFunctionSelectionOptions
{
    public const string SectionName = "AzureFunctionsCli";

    public string[] Functions { get; set; } = [];
}
