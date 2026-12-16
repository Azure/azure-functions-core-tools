// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Records which CLI last checked the installed workloads and found nothing to skip, for which runtime identifier, and which
/// registry it checked, so startup rechecks them only after the CLI, the runtime identifier or the installed workloads change.
/// Install, update, <c>func setup</c> and auto-install check every package before copying it; the marker covers workloads
/// installed by a different CLI that shares the workload store, including CLIs that don't know about the marker.
/// </summary>
internal interface IWorkloadCheckMarker
{
    /// <summary>
    /// Returns <see langword="true"/> when the marker holds <paramref name="cliVersion"/>, <paramref name="runtimeIdentifier"/>
    /// and <paramref name="storeFingerprint"/>. A missing, unreadable or older one- or two-line marker doesn't match.
    /// </summary>
    /// <param name="cliVersion">Full version of the running CLI, build metadata included.</param>
    /// <param name="runtimeIdentifier">Runtime identifier of the running CLI. The check reads only the packages for it, so a marker
    /// written under another runtime identifier vouches for none of this one's packages.</param>
    /// <param name="storeFingerprint">Fingerprint of the registry as read by this command (see <c>WorkloadStore.ReadSnapshotAsync</c>).</param>
    public bool Matches(string cliVersion, string runtimeIdentifier, string storeFingerprint);

    /// <summary>
    /// Records <paramref name="cliVersion"/>, <paramref name="runtimeIdentifier"/> and the fingerprint of the registry that a
    /// check read, after that check skipped nothing. Best effort: when the workload home doesn't exist or can't be written,
    /// nothing is recorded and the next command checks again.
    /// </summary>
    /// <param name="cliVersion">Full version of the running CLI, build metadata included.</param>
    /// <param name="runtimeIdentifier">Runtime identifier whose packages the check read.</param>
    /// <param name="storeFingerprint">Fingerprint of the registry the check read.</param>
    public void Write(string cliVersion, string runtimeIdentifier, string storeFingerprint);

    /// <summary>
    /// Removes the marker after a check that skipped a workload, so no CLI trusts the store until a check is clean again.
    /// Best effort, like <see cref="Write"/>.
    /// </summary>
    public void Clear();
}
