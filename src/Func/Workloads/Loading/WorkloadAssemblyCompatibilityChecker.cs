// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Workloads.Loading;

/// <summary>
/// Verifies a workload assembly's <c>Azure.Functions.Cli.Abstractions</c> reference can be satisfied by the
/// copy bundled with the CLI.
/// </summary>
internal sealed class WorkloadAssemblyCompatibilityChecker(Version bundledAbstractionsVersion)
{
    private const string AbstractionsAssemblyName = "Azure.Functions.Cli.Abstractions";

    private readonly Version _bundledAbstractionsVersion = bundledAbstractionsVersion
        ?? throw new ArgumentNullException(nameof(bundledAbstractionsVersion));

    public WorkloadAssemblyCompatibilityChecker()
        : this(typeof(Workload).Assembly.GetName().Version!)
    {
    }

    /// <summary>
    /// Throws when the assembly references a newer major or minor version of Abstractions than the CLI provides.
    /// </summary>
    /// <exception cref="InvalidWorkloadException">
    /// The referenced Abstractions version is newer than the bundled version.
    /// </exception>
    public void Validate(string packageId, IReadOnlyList<AssemblyName> referencedAssemblies)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(referencedAssemblies);

        foreach (AssemblyName reference in referencedAssemblies)
        {
            if (!string.Equals(reference.Name, AbstractionsAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Version referencedVersion = reference.Version
                ?? throw new InvalidWorkloadException(
                    $"[{packageId}] Could not load workload: the {AbstractionsAssemblyName} assembly reference has no version.");
            if (IsCompatible(referencedVersion, _bundledAbstractionsVersion))
            {
                return;
            }

            throw new InvalidWorkloadException(
                $"[{packageId}] Could not load workload: it requires {AbstractionsAssemblyName} " +
                $"{referencedVersion.Major}.{referencedVersion.Minor}, but this CLI provides " +
                $"{_bundledAbstractionsVersion.Major}.{_bundledAbstractionsVersion.Minor}. " +
                "Update the CLI or install a workload version compatible with this CLI.");
        }
    }

    internal static bool IsCompatible(Version referenced, Version bundled)
        => referenced.Major < bundled.Major || (referenced.Major == bundled.Major && referenced.Minor <= bundled.Minor);
}
