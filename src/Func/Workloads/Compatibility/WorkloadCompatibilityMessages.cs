// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// User-facing wording shared by install, update, startup, and error reporting so every path says the same thing.
/// </summary>
internal static class WorkloadCompatibilityMessages
{
    public const string Remedy = "Update the CLI, or install a workload version compatible with this CLI.";

    /// <summary>
    /// Reason for a package whose contract version or manifest schema is newer than this CLI supports.
    /// </summary>
    public const string NeedsNewerCliReason = "needs a newer Azure Functions CLI";

    /// <summary>
    /// Reason for a package the CLI would load code from that declares no contract version.
    /// </summary>
    public const string PreviewReason = "was built for a preview CLI";

    /// <summary>
    /// Reason for a package whose contract version is older than every version this CLI supports.
    /// </summary>
    public const string OlderContractReason = "was built for an older Azure Functions CLI";

    /// <summary>
    /// Hint for a missing-member or type-load failure that cannot be traced to a specific workload.
    /// </summary>
    public const string UnattributedBinaryMismatchHint =
        "This usually means an installed workload was built for a different CLI version. "
        + "Run 'func workload list --all-versions' to check, then update the CLI or the workload.";

    /// <summary>
    /// Short failure text for a step that hit a missing-member or type-load failure; the command error that follows names the workload.
    /// </summary>
    public const string BinaryMismatchStepFailure = "an installed workload is not compatible with this CLI (details below)";

    /// <summary>
    /// Formats the reason for required capabilities this CLI doesn't provide. It doesn't promise that a newer CLI provides them.
    /// </summary>
    public static string MissingCapabilityReason(IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        string noun = missing.Count == 1 ? "capability" : "capabilities";
        return $"needs the CLI {noun} {string.Join(", ", missing.Select(c => $"'{c}'"))}, which this Azure Functions CLI doesn't provide";
    }

    /// <summary>
    /// Formats the error for an explicitly requested version (a pinned install, a local file, or a reused copy) this CLI can't use.
    /// </summary>
    /// <param name="name">Workload display name or package id.</param>
    /// <param name="version">Refused version.</param>
    /// <param name="incompatibility">Why it was refused.</param>
    /// <param name="newestCompatibleVersion">Newest version this CLI supports, when it was looked up.</param>
    public static string Refused(string name, string version, WorkloadIncompatibility incompatibility, string? newestCompatibleVersion)
    {
        ArgumentNullException.ThrowIfNull(incompatibility);
        string install = newestCompatibleVersion is null
            ? "install a version this CLI supports."
            : $"install {newestCompatibleVersion}, the newest version this CLI supports.";
        return incompatibility.Kind == WorkloadIncompatibilityKind.NeedsNewerCli
            ? $"{name} {version} {incompatibility.Reason}. Update the CLI, or {install}"
            : $"{name} {version} {incompatibility.Reason}. {char.ToUpperInvariant(install[0])}{install[1..]}";
    }

    /// <summary>
    /// Formats the error when the newest version was refused and no other version on the package source works with this CLI.
    /// </summary>
    public static string NoCompatibleVersion(string name, string version, WorkloadIncompatibility incompatibility)
    {
        ArgumentNullException.ThrowIfNull(incompatibility);
        string message = $"{name} {version} {incompatibility.Reason}, and no version of {name} on the package source works with this CLI.";
        return incompatibility.Kind == WorkloadIncompatibilityKind.NeedsNewerCli ? $"{message} Update the CLI." : message;
    }

    /// <summary>
    /// Formats the warning when a newer version was skipped and an older compatible one was used instead.
    /// </summary>
    /// <param name="skipped">Refusal of the newer version.</param>
    /// <param name="usedVersion">Version that was installed, kept or updated to.</param>
    /// <param name="action">What happened to <paramref name="usedVersion"/>, such as "Installed", "Kept" or "Updated to".</param>
    public static string SkippedNewer(IncompatibleWorkloadException skipped, string usedVersion, string action)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        string message = $"{skipped.DisplayName} {skipped.PackageVersion} {skipped.Reason}. {action} {usedVersion}, the newest version this CLI supports.";
        return skipped.Incompatibility.Kind == WorkloadIncompatibilityKind.NeedsNewerCli
            ? $"{message} Update the CLI to get {skipped.PackageVersion}."
            : message;
    }

    /// <summary>
    /// Formats the startup warning for an installed workload this CLI didn't load.
    /// </summary>
    /// <param name="name">Workload display name or package id.</param>
    /// <param name="version">Installed version.</param>
    /// <param name="incompatibility">Why it wasn't loaded.</param>
    /// <param name="updateId">Id or alias for <c>func workload update</c>.</param>
    public static string SkippedInstalled(string name, string version, WorkloadIncompatibility incompatibility, string updateId)
    {
        ArgumentNullException.ThrowIfNull(incompatibility);
        string remedy = incompatibility.Kind switch
        {
            WorkloadIncompatibilityKind.NeedsNewerWorkload => $"Run func workload update {updateId}.",
            WorkloadIncompatibilityKind.NeedsNewerCli => "Update the CLI, or install a version this CLI supports.",
            _ => "Install a version this CLI supports.",
        };
        return $"{name} {version} {incompatibility.Reason}. {remedy}";
    }

    /// <summary>
    /// Formats the startup warning for a workload that was not activated because its code failed to load.
    /// </summary>
    public static string Skipped(string packageId, string packageVersion, string reason)
        => $"Skipped workload '{packageId}@{packageVersion}': {reason}. {Remedy}";

    /// <summary>
    /// Formats the startup warning for an installed workload whose <c>workload.json</c> or <c>.nuspec</c> is damaged; updating
    /// the CLI wouldn't help.
    /// </summary>
    public static string SkippedDamaged(string packageId, string packageVersion, string detail)
        => $"Skipped workload '{packageId}@{packageVersion}': {detail}. Reinstall it with 'func workload install {packageId} --version {packageVersion} --exact --force'.";

    /// <summary>
    /// Formats the startup warning for an installed workload that declares its requirements incorrectly; the package itself is
    /// wrong, so reinstalling the same version or updating the CLI wouldn't help.
    /// </summary>
    public static string SkippedInvalidRequirement(string packageId, string packageVersion, string detail)
        => $"Skipped workload '{packageId}@{packageVersion}': {detail}. Install a different version of '{packageId}'; reinstalling this version won't fix it.";

    /// <summary>
    /// Formats the reason recorded for a missing-member or type-load failure raised from workload code.
    /// </summary>
    public static string BinaryMismatchReason(string cliVersion, string detail)
        => $"it was built for a different version of Azure Functions CLI than {cliVersion} ({detail.TrimEnd('.')})";

    /// <summary>
    /// Formats the command error for a missing-member or type-load failure raised from workload code.
    /// </summary>
    public static string BinaryMismatch(string workload, string cliVersion, string detail)
        => $"Workload '{workload}' is not compatible with this CLI: {BinaryMismatchReason(cliVersion, detail)}. {Remedy}";
}
