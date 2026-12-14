// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Thrown when this CLI can't use a workload package: it needs a newer CLI or a capability this CLI lacks, or it was built
/// for a preview CLI.
/// </summary>
/// <remarks>
/// Derives from <see cref="InvalidWorkloadException"/> so commands that already present invalid packages as user errors
/// report it the same way; the installer catches it specifically to try an older version.
/// </remarks>
internal sealed class IncompatibleWorkloadException : InvalidWorkloadException
{
    public IncompatibleWorkloadException(string packageId, string packageVersion, string? displayName, WorkloadIncompatibility incompatibility,
        string? newestCompatibleVersion = null)
        : this(packageId, packageVersion, displayName, incompatibility, newestCompatibleVersion, noneCompatible: false, innerException: null)
    {
    }

    public IncompatibleWorkloadException(string packageId, string packageVersion, string? displayName, WorkloadIncompatibility incompatibility,
        Exception innerException)
        : this(packageId, packageVersion, displayName, incompatibility, newestCompatibleVersion: null, noneCompatible: false, innerException)
    {
    }

    private IncompatibleWorkloadException(string packageId, string packageVersion, string? displayName, WorkloadIncompatibility incompatibility,
        string? newestCompatibleVersion, bool noneCompatible, Exception? innerException)
        : base(CreateMessage(GetName(displayName, packageId), packageVersion, incompatibility, newestCompatibleVersion, noneCompatible), innerException)
    {
        PackageId = packageId;
        PackageVersion = packageVersion;
        DisplayName = GetName(displayName, packageId);
        Incompatibility = incompatibility;
        NewestCompatibleVersion = newestCompatibleVersion;
    }

    public string PackageId { get; }

    public string PackageVersion { get; }

    /// <summary>
    /// Name used in messages: the workload's display name, or its package id.
    /// </summary>
    public string DisplayName { get; }

    public WorkloadIncompatibility Incompatibility { get; }

    /// <summary>
    /// Lowercase phrase that explains the incompatibility, such as "needs a newer Azure Functions CLI".
    /// </summary>
    public string Reason => Incompatibility.Reason;

    /// <summary>
    /// Newest version on the package source this CLI can use, when the caller looked it up.
    /// </summary>
    public string? NewestCompatibleVersion { get; }

    /// <summary>
    /// Returns the same refusal, naming <paramref name="version"/> as the newest version this CLI supports.
    /// </summary>
    public IncompatibleWorkloadException WithNewestCompatibleVersion(string? version)
        => new(PackageId, PackageVersion, DisplayName, Incompatibility, version, noneCompatible: false, InnerException);

    /// <summary>
    /// Returns the same refusal, saying that no version on the package source works with this CLI.
    /// </summary>
    public IncompatibleWorkloadException WithNoCompatibleVersion()
        => new(PackageId, PackageVersion, DisplayName, Incompatibility, newestCompatibleVersion: null, noneCompatible: true, InnerException);

    private static string GetName(string? displayName, string packageId) => string.IsNullOrWhiteSpace(displayName) ? packageId : displayName;

    private static string CreateMessage(string name, string version, WorkloadIncompatibility incompatibility, string? newest, bool noneCompatible)
        => noneCompatible
            ? WorkloadCompatibilityMessages.NoCompatibleVersion(name, version, incompatibility)
            : WorkloadCompatibilityMessages.Refused(name, version, incompatibility, newest);
}
