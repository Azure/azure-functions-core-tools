// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// User-facing wording shared by install, update, setup, startup, and error reporting so every path says the same thing.
/// Each message names the workload and version and says what to do.
/// </summary>
internal static class WorkloadCompatibilityMessages
{
    /// <summary>
    /// Reason for a package whose contract version or manifest schema is newer than this CLI supports.
    /// </summary>
    public const string NeedsNewerCliReason = "requires a newer version of the Azure Functions CLI";

    /// <summary>
    /// Reason for a package whose contract version is older than this CLI accepts.
    /// </summary>
    public const string OlderContractReason = "was built for an older version of the Azure Functions CLI";

    /// <summary>
    /// Reason for an installed version that another command was replacing when startup checked it.
    /// </summary>
    public const string BeingUpdatedReason = "is being updated by another command";

    /// <summary>
    /// Error after the person declines the older version offered by <see cref="OlderVersionPrompt"/>.
    /// </summary>
    public const string Declined = "Nothing was installed. Update the Azure Functions CLI, then run the command again.";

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
    /// Formats the error for an explicitly requested version (a pinned install, a local file, or a reused copy) this CLI can't use.
    /// </summary>
    /// <param name="name">Workload display name or package id.</param>
    /// <param name="version">Refused version.</param>
    /// <param name="incompatibility">Why it was refused.</param>
    public static string Refused(string name, string version, WorkloadIncompatibility incompatibility)
    {
        ArgumentNullException.ThrowIfNull(incompatibility);
        string remedy = incompatibility.Kind == WorkloadIncompatibilityKind.NeedsNewerCli
            ? "Update the CLI and try again."
            : "Install a newer version of the workload and try again.";
        return $"Version {version} of the {name} workload {incompatibility.Reason}. {remedy}";
    }

    /// <summary>
    /// Formats the error when the newest version was refused and no other version on the package source works with this CLI.
    /// </summary>
    public static string NoCompatibleVersion(string name, string version, WorkloadIncompatibility incompatibility)
    {
        ArgumentNullException.ThrowIfNull(incompatibility);
        string message = $"No version of the {name} workload works with this CLI. The latest version ({version}) {incompatibility.Reason}.";
        return incompatibility.Kind == WorkloadIncompatibilityKind.NeedsNewerCli ? $"{message} Update the CLI and try again." : message;
    }

    /// <summary>
    /// Formats the note after a newer version was skipped and an older compatible one was installed instead.
    /// </summary>
    /// <param name="newest">Refusal of the newest version.</param>
    /// <param name="version">Version that was installed.</param>
    public static string InstalledOlder(IncompatibleWorkloadException newest, string version)
    {
        ArgumentNullException.ThrowIfNull(newest);
        return $"Installed {newest.DisplayName} {version}. {Latest(newest)}";
    }

    /// <summary>
    /// Formats the note when a newer version was skipped and the newest compatible version is already installed.
    /// </summary>
    /// <param name="newest">Refusal of the newest version.</param>
    /// <param name="version">Installed version that was kept.</param>
    public static string AlreadyLatestCompatible(IncompatibleWorkloadException newest, string version)
    {
        ArgumentNullException.ThrowIfNull(newest);
        return $"{newest.DisplayName} {version} is the latest version that works with this CLI. {Latest(newest)}";
    }

    /// <summary>
    /// Formats the question asked before installing older versions because the newest ones need a newer CLI. The
    /// interaction service adds the answer choices.
    /// </summary>
    public static string OlderVersionPrompt(IReadOnlyList<WorkloadFallback> fallbacks)
    {
        ArgumentNullException.ThrowIfNull(fallbacks);
        ArgumentOutOfRangeException.ThrowIfZero(fallbacks.Count);
        if (fallbacks.Count == 1)
        {
            WorkloadFallback only = fallbacks[0];
            return $"The latest version of the {only.Name} workload ({only.NewestVersion}) {NeedsNewerCliReason}. "
                + $"Would you like to install {only.Name} {only.Version} instead?";
        }

        return $"The latest versions of the {Join(fallbacks.Select(f => $"{f.Name} ({f.NewestVersion})"))} workloads require a newer version of the Azure Functions CLI. "
            + $"Would you like to install {Join(fallbacks.Select(f => $"{f.Name} {f.Version}"))} instead?";
    }

    /// <summary>
    /// Formats the startup warning for an installed workload this CLI didn't load.
    /// </summary>
    /// <param name="name">Workload display name or package id.</param>
    /// <param name="version">Installed version.</param>
    /// <param name="incompatibility">Why it wasn't loaded.</param>
    /// <param name="updateId">Id or alias for <c>func workload</c> commands.</param>
    public static string SkippedInstalled(string name, string version, WorkloadIncompatibility incompatibility, string updateId)
    {
        ArgumentNullException.ThrowIfNull(incompatibility);
        string remedy = incompatibility.Kind == WorkloadIncompatibilityKind.NeedsNewerWorkload
            ? $"Run func workload update {updateId}."
            : $"Update the CLI, or run func workload uninstall {updateId}, then func workload install {updateId}.";
        return $"Version {version} of the {name} workload {incompatibility.Reason}, so it wasn't loaded. {remedy}";
    }

    /// <summary>
    /// Formats the startup warning for an installed workload whose package folder, <c>workload.json</c>, <c>.nuspec</c> or entry
    /// assembly is missing or damaged, or whose assembly contract differs from its <c>.nuspec</c>; updating the CLI wouldn't help. The warning points to <see cref="ReinstallCommand"/>, which the
    /// caller prints on its own line so it can be pasted as is. A source URL with credentials or a query, or a source that
    /// wasn't recorded, isn't printed; the warning asks for the same <c>--source</c> in a separate sentence instead.
    /// </summary>
    public static string SkippedDamaged(WorkloadEntry entry, string detail)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var reference = WorkloadReference.From(entry);
        (_, _, string? source, string? localPath) = ReinstallTarget(entry);
        string sourceGuidance = localPath is not null || string.Equals(source, Constants.DefaultNuGetSource.Url, StringComparison.OrdinalIgnoreCase) || IsPrintableSource(source)
            ? string.Empty
            : string.IsNullOrWhiteSpace(source) ? " Add --source if you installed it from another source." : " Add the same --source you installed it from.";
        return $"Version {reference.Version} of the {reference.Name} workload can't be read ({detail}), so it wasn't loaded. Reinstall it with the command below.{sourceGuidance}";
    }

    /// <summary>
    /// Formats the command that reinstalls what the user installed for a damaged entry (the pointer for a RID package), from
    /// the registry record only: a local package from the same file, and a package source other than the default with
    /// <c>--source</c> unless its URL has credentials or a query. It has no trailing punctuation, so it can be pasted as is.
    /// </summary>
    public static string ReinstallCommand(WorkloadEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        (string packageId, string version, string? source, string? localPath) = ReinstallTarget(entry);
        if (localPath is not null)
        {
            // A local pointer package finds its RID package in the same folder, as it did when it was installed.
            return $"func workload install \"{localPath}\" --force";
        }

        string command = $"func workload install {packageId} --version {version} --exact --force";
        return IsPrintableSource(source) ? $"{command} --source {source}" : command;
    }

    /// <summary>
    /// Formats the startup warning for an installed workload whose <c>.nuspec</c> can't be read right now (locked, or no read
    /// access). Its contract version decides whether this CLI may run it, so it isn't loaded; reinstalling wouldn't help.
    /// </summary>
    public static string SkippedUnreadable(string name, string version, string detail)
        => $"Version {version} of the {name} workload's package details couldn't be read ({detail}), so it wasn't loaded. Close any program that's using the file or restore read access, then run the command again.";

    /// <summary>
    /// Formats the startup warning for an installed workload that another command is still replacing after startup waited for
    /// it. Its folder isn't damaged, so there's no reinstall command; the next command checks it again.
    /// </summary>
    public static string SkippedBeingUpdated(string name, string version)
        => $"Version {version} of the {name} workload {BeingUpdatedReason}, so it wasn't loaded. Wait for that command to finish, then run this command again.";

    /// <summary>
    /// Formats how a workload's assembly contract differs from its package's, as the detail for <see cref="SkippedDamaged"/>
    /// and <see cref="CannotInstall"/>. The package changed after the Workload SDK built it.
    /// </summary>
    public static string AssemblyContractMismatch(Version assemblyContract, Version packageContract)
        => $"its assembly declares workload contract {assemblyContract}, but its package declares {packageContract}";

    /// <summary>
    /// Formats the error for a package whose own files contradict each other or are missing, so installing it again wouldn't help.
    /// </summary>
    public static string CannotInstall(string name, string version, string detail)
        => $"Version {version} of the {name} workload can't be installed: {detail.TrimEnd('.')}. Pack it again with the Workload SDK, or install another version of the workload.";

    private static (string PackageId, string Version, string? Source, string? LocalPath) ReinstallTarget(WorkloadEntry entry)
    {
        string packageId = entry.LogicalPackage?.PackageId ?? entry.PackageId;
        string version = entry.LogicalPackage?.PackageVersion ?? entry.PackageVersion;
        string? source = entry.LogicalPackage is null ? entry.Source : entry.LogicalPackage.Source;
        string? localPath = string.IsNullOrWhiteSpace(source) ? null : Path.IsPathFullyQualified(source) ? source : Uri.TryCreate(source, UriKind.Absolute, out Uri? file) && file.IsFile ? file.LocalPath : null;
        return (packageId, version, source, localPath);
    }

    // A package source other than the default that the command can name: a URL without credentials or a query.
    private static bool IsPrintableSource(string? source)
        => !string.IsNullOrWhiteSpace(source)
            && !string.Equals(source, Constants.DefaultNuGetSource.Url, StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(source, UriKind.Absolute, out Uri? url) && !url.IsFile && url.UserInfo.Length == 0 && url.Query.Length == 0;

    /// <summary>
    /// Formats the reason recorded for a missing-member or type-load failure raised from workload code.
    /// </summary>
    public static string BinaryMismatchReason(string cliVersion, string detail)
        => $"was built for a different version of the Azure Functions CLI than {cliVersion} and can't run ({detail.TrimEnd('.')})";

    /// <summary>
    /// Formats the error or warning for a missing-member or type-load failure raised from workload code.
    /// </summary>
    public static string BinaryMismatch(WorkloadReference workload, string cliVersion, string detail)
    {
        ArgumentNullException.ThrowIfNull(workload);
        return $"{workload.Name} {workload.Version} {BinaryMismatchReason(cliVersion, detail)}. Update the CLI, or run func workload update {workload.UpdateId}.";
    }

    private static string Latest(IncompatibleWorkloadException newest)
        => $"The latest version of the {newest.DisplayName} workload ({newest.PackageVersion}) {newest.Reason}.";

    private static string Join(IEnumerable<string> items)
    {
        string[] list = [.. items];
        return list.Length switch
        {
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            _ => $"{string.Join(", ", list[..^1])}, and {list[^1]}",
        };
    }
}