// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Records which CLI last checked the installed workloads and found nothing to skip, so startup rechecks them only after the CLI
/// changes. Install, update, <c>func setup</c> and auto-install check every package before copying it; the marker covers
/// workloads installed by a different CLI that shares the workload store.
/// </summary>
internal interface IWorkloadCheckMarker
{
    /// <summary>
    /// Returns <see langword="true"/> when the marker holds <paramref name="cliVersion"/>. A missing or unreadable marker
    /// doesn't match.
    /// </summary>
    /// <param name="cliVersion">Full version of the running CLI, build metadata included.</param>
    public bool Matches(string cliVersion);

    /// <summary>
    /// Records <paramref name="cliVersion"/> after a check that skipped nothing. Best effort: when the workload home doesn't
    /// exist or can't be written, nothing is recorded and the next command checks again.
    /// </summary>
    /// <param name="cliVersion">Full version of the running CLI, build metadata included.</param>
    public void Write(string cliVersion);

    /// <summary>
    /// Removes the marker after a check that skipped a workload, so no CLI trusts the store until a check is clean again.
    /// Best effort, like <see cref="Write"/>.
    /// </summary>
    public void Clear();
}
