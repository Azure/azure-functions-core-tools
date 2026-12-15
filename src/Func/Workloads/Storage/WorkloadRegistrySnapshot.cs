// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// The installed workloads read from the registry, with the fingerprint of the registry bytes they came from.
/// </summary>
/// <param name="Workloads">The registry entries.</param>
/// <param name="Fingerprint">
/// SHA-256 of the registry file as read, or <see cref="WorkloadStore.NoRegistryFingerprint"/> when there is no registry.
/// </param>
internal sealed record WorkloadRegistrySnapshot(IReadOnlyList<WorkloadEntry> Workloads, string Fingerprint);