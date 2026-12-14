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
    /// Formats the startup warning for a workload that was not activated.
    /// </summary>
    public static string Skipped(string packageId, string packageVersion, string reason)
        => $"Skipped workload '{packageId}@{packageVersion}': {reason}. {RemedyFor(packageId, reason)}";

    /// <summary>
    /// Formats the startup warning for an installed workload whose <c>workload.json</c> is damaged; updating the CLI wouldn't help.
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
    /// Reason recorded for a workload that loads into the CLI but doesn't declare <c>minCliVersion</c>, in any manifest format.
    /// </summary>
    public const string MissingMinimumReason = "doesn't declare the lowest Azure Functions CLI version it supports (minCliVersion)";

    /// <summary>
    /// Formats the reason recorded for a package whose manifest schema this CLI doesn't know.
    /// </summary>
    public static string UnsupportedSchemaReason(string schema)
        => $"uses workload manifest schema '{schema}', which this CLI does not support";

    /// <summary>
    /// Formats the install or update error for a package this CLI cannot use.
    /// </summary>
    public static string Incompatible(string packageId, string packageVersion, string reason)
        => $"Workload '{packageId}@{packageVersion}' is not compatible with this CLI: {reason}. {RemedyFor(packageId, reason)}";

    // Updating the CLI can't fix a package that doesn't declare its minimum; a newer version of the package can.
    private static string RemedyFor(string packageId, string reason)
        => string.Equals(reason, MissingMinimumReason, StringComparison.Ordinal) ? $"Install a newer version of '{packageId}', or run 'func setup'." : Remedy;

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
