// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Describes whether an invocation needs installed workloads loaded before it runs.
/// </summary>
internal enum WorkloadRequirement
{
    Required,

    /// <summary>
    /// The invocation only lists workload contributions, so it activates them only when any are registered.
    /// </summary>
    IfInstalled,

    None,
}
