// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// What <see cref="WorkloadDirectoryReplacer.RecoverInterruptedAsync"/> did and found.
/// </summary>
/// <param name="PayloadChanged">Recovery moved a payload into or out of an install path, so a check of the installed workloads
/// made before it no longer holds, even though <c>workloads.json</c> didn't change.</param>
/// <param name="ReplacementPending">A replacement is still in progress or couldn't be finished: another process held the registry
/// lock past the wait, or a replacement marker remains.</param>
internal readonly record struct WorkloadRecoveryResult(bool PayloadChanged, bool ReplacementPending);
