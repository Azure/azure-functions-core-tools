// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// What a user can do about a package this CLI can't use.
/// </summary>
internal enum WorkloadIncompatibilityKind
{
    /// <summary>
    /// The package needs a newer CLI: a contract version above the range this CLI accepts, or an unsupported manifest schema.
    /// </summary>
    NeedsNewerCli,

    /// <summary>
    /// The package was built for a contract older than this CLI accepts; a newer version of the workload fixes it.
    /// </summary>
    NeedsNewerWorkload,
}

/// <summary>
/// Why this CLI can't use a package. <see cref="Reason"/> is a lowercase phrase that follows the package name and version,
/// such as "requires a newer version of the Azure Functions CLI".
/// </summary>
internal sealed record WorkloadIncompatibility(WorkloadIncompatibilityKind Kind, string Reason);
