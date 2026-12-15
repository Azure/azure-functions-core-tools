// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// An older version an unpinned install, update or setup would take because the newest version needs a newer CLI.
/// </summary>
/// <param name="Name">Display name of the workload, or its package id.</param>
/// <param name="PackageId">Package id that would be installed.</param>
/// <param name="NewestVersion">Newest version, which this CLI can't use.</param>
/// <param name="Version">Newest version this CLI can use.</param>
internal sealed record WorkloadFallback(string Name, string PackageId, string NewestVersion, string Version);
