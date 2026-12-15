// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// How messages name an installed workload: its display name, its installed version, and the id or alias that
/// <c>func workload</c> commands accept.
/// </summary>
/// <param name="Name">Display name from <c>workload.json</c>, or the package id when it has none.</param>
/// <param name="Version">Installed package version.</param>
/// <param name="UpdateId">Short alias users know (for example <c>python</c>), or the package id when it has no alias.</param>
internal sealed record WorkloadReference(string Name, string Version, string UpdateId)
{
    /// <summary>
    /// Describes <paramref name="entry"/> from its registry record; reads nothing from disk.
    /// </summary>
    public static WorkloadReference From(WorkloadEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string name = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.PackageId : entry.DisplayName;
        string updateId = entry.LogicalPackage?.Aliases.FirstOrDefault() ?? entry.Aliases.FirstOrDefault() ?? entry.LogicalPackage?.PackageId ?? entry.PackageId;
        return new WorkloadReference(name, entry.PackageVersion, updateId);
    }
}
