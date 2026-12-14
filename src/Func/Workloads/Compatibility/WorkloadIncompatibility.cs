// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// What a user can do about a package this CLI can't use.
/// </summary>
internal enum WorkloadIncompatibilityKind
{
    /// <summary>
    /// The package needs a newer CLI: an unlisted, newer contract version or an unsupported manifest schema.
    /// </summary>
    NeedsNewerCli,

    /// <summary>
    /// The package was built for a preview or older CLI; a newer version of the workload fixes it.
    /// </summary>
    NeedsNewerWorkload,

    /// <summary>
    /// The package needs a CLI capability this CLI doesn't provide; no CLI is known to fix it until one ships the capability.
    /// </summary>
    MissingCapability,
}

/// <summary>
/// Why this CLI can't use a package. <see cref="Reason"/> is a lowercase phrase that follows the package name and version,
/// such as "needs a newer Azure Functions CLI".
/// </summary>
internal sealed record WorkloadIncompatibility(WorkloadIncompatibilityKind Kind, string Reason);
