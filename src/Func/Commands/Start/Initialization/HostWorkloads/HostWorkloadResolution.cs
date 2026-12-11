// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Commands.Start.Initialization;

/// <summary>
/// Result of resolving the host workload for a start run.
/// </summary>
internal closed record HostWorkloadResolution(string HostVersion)
{
    public sealed record Installed(ContentWorkloadInfo Workload, NuGetVersion Version, bool ExplicitlyRequested)
        : HostWorkloadResolution(Version.ToNormalizedString());

    /// <param name="Version">Version to install.</param>
    /// <param name="Message">Why an install is needed.</param>
    /// <param name="PackageId">Package to install; null when the host can't be installed (offline).</param>
    /// <param name="AllowOlderCompatible">
    /// True when <paramref name="Version"/> is the newest available rather than a user pin, so an older version this CLI can use
    /// may be installed instead.
    /// </param>
    /// <param name="AllowedRange">Profile range an older version must stay in; null for any version.</param>
    public sealed record InstallRequired(string Version, string Message, string? PackageId = null, bool AllowOlderCompatible = false, VersionRange? AllowedRange = null)
        : HostWorkloadResolution(Version);
}
