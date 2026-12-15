// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Thrown when this CLI can't use a workload package: its contract version is outside the range this CLI accepts.
/// </summary>
/// <remarks>
/// Derives from <see cref="InvalidWorkloadException"/> so commands that already present invalid packages as user errors
/// report it the same way; the installer catches it specifically to try an older version.
/// </remarks>
internal sealed class IncompatibleWorkloadException : InvalidWorkloadException
{
    public IncompatibleWorkloadException(string packageId, string packageVersion, string? displayName, WorkloadIncompatibility incompatibility)
        : this(packageId, packageVersion, displayName, incompatibility, noneCompatible: false, innerException: null)
    {
    }

    public IncompatibleWorkloadException(string packageId, string packageVersion, string? displayName, WorkloadIncompatibility incompatibility,
        Exception innerException)
        : this(packageId, packageVersion, displayName, incompatibility, noneCompatible: false, innerException)
    {
    }

    private IncompatibleWorkloadException(string packageId, string packageVersion, string? displayName, WorkloadIncompatibility incompatibility,
        bool noneCompatible, Exception? innerException)
        : base(CreateMessage(GetName(displayName, packageId), packageVersion, incompatibility, noneCompatible), innerException)
    {
        PackageId = packageId;
        PackageVersion = packageVersion;
        DisplayName = GetName(displayName, packageId);
        Incompatibility = incompatibility;
    }

    public string PackageId { get; }

    public string PackageVersion { get; }

    /// <summary>
    /// Name used in messages: the workload's display name, or its package id.
    /// </summary>
    public string DisplayName { get; }

    public WorkloadIncompatibility Incompatibility { get; }

    /// <summary>
    /// Lowercase phrase that explains the incompatibility, such as "requires a newer version of the Azure Functions CLI".
    /// </summary>
    public string Reason => Incompatibility.Reason;

    /// <summary>
    /// Returns the same refusal, saying that no version on the package source works with this CLI.
    /// </summary>
    public IncompatibleWorkloadException WithNoCompatibleVersion()
        => new(PackageId, PackageVersion, DisplayName, Incompatibility, noneCompatible: true, InnerException);

    private static string GetName(string? displayName, string packageId) => string.IsNullOrWhiteSpace(displayName) ? packageId : displayName;

    private static string CreateMessage(string name, string version, WorkloadIncompatibility incompatibility, bool noneCompatible)
        => noneCompatible
            ? WorkloadCompatibilityMessages.NoCompatibleVersion(name, version, incompatibility)
            : WorkloadCompatibilityMessages.Refused(name, version, incompatibility);
}