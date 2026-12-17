// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Commands.Workload;

/// <summary>
/// <c>func workload uninstall &lt;packageId&gt; [--version &lt;v&gt;] [--all-versions] [--exact]</c>.
/// Removes one or all installed versions of a workload.
/// </summary>
internal sealed class WorkloadUninstallCommand : FuncCliCommand
{
    private readonly IInteractionService _interaction;
    private readonly IWorkloadInstaller _installer;
    private readonly IWorkloadStore _store;
    private readonly IWorkloadPurgeService _purge;

    public Argument<string?> WorkloadArgument { get; } = new("id")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Workload package id or alias to uninstall, omitted with --all.",
    };

    public Option<bool> AllOption { get; } = CreateAllOption();

    public Option<bool> YesOption { get; } = new("--yes")
    {
        Description = "Confirm --all without prompting.",
    };

    public Option<string?> VersionOption { get; } = CreateVersionOption();

    public Option<bool> AllVersionsOption { get; } = new("--all-versions", "-a")
    {
        Description = "Uninstall every installed version of the workload.",
    };

    public Option<bool> ExactOption { get; } = new("--exact", "-e")
    {
        Description = "Disable alias matching. <id> must be the literal package id.",
    };

    internal static (Command Command, Option<bool> AllOption) CreateStartupSyntax()
    {
        Command command = new("uninstall");
        Option<bool> all = CreateAllOption();
        command.Options.Add(all);
        command.Options.Add(CreateVersionOption());
        return (command, all);
    }

    private static Option<bool> CreateAllOption() => new("--all")
    {
        Description = "Permanently remove every installed workload and version.",
    };

    private static Option<string?> CreateVersionOption() => new("--version", "-v")
    {
        Description = "Specific version to uninstall. Default: the only installed version.",
    };

    public WorkloadUninstallCommand(IInteractionService interaction, IWorkloadInstaller installer, IWorkloadStore store, IWorkloadPurgeService purge)
        : base("uninstall", "Uninstall a workload.")
    {
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _purge = purge ?? throw new ArgumentNullException(nameof(purge));

        WorkloadArgument.AddOptionalIdValidator();

        Arguments.Add(WorkloadArgument);
        Options.Add(AllOption);
        Options.Add(YesOption);
        Options.Add(VersionOption);
        Options.Add(AllVersionsOption);
        Options.Add(ExactOption);

        Validators.Add(result =>
        {
            // --version names a single version; --all-versions wipes them
            // all. They contradict each other, so reject the combination
            // at parse time rather than picking a precedence at runtime.
            bool versionSpecified = result.GetResult(VersionOption) is not null;
            bool allSpecified = result.GetResult(AllVersionsOption) is not null;
            bool idSpecified = result.GetResult(WorkloadArgument)?.Tokens.Count > 0;

            if (result.GetResult(AllOption) is { } allResult)
            {
                if (idSpecified || versionSpecified || allSpecified || result.GetResult(ExactOption) is not null)
                {
                    result.AddError("--all cannot be combined with a workload id, --version, --all-versions, or --exact.");
                }

                if (CanReadValue(allResult) && !allResult.GetValueOrDefault<bool>())
                {
                    result.AddError("--all must be enabled to uninstall all workloads.");
                }
            }
            else
            {
                if (!idSpecified)
                {
                    result.AddError("A workload id is required unless --all is specified.");
                }

                if (result.GetResult(YesOption) is not null)
                {
                    result.AddError("--yes requires --all.");
                }
            }

            if (versionSpecified && allSpecified)
            {
                result.AddError("--all-versions and --version cannot be combined.");
            }
        });
    }

    internal override bool SuppressAdvisories(ParseResult parseResult)
        => parseResult.GetResult(AllOption) is not null;

    protected override Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
        => parseResult.GetValue(AllOption)
            ? PurgeAsync(parseResult.GetValue(YesOption), cancellationToken)
            : UninstallSingleAsync(parseResult, cancellationToken);

    private async Task<int> PurgeAsync(bool yes, CancellationToken cancellationToken)
    {
        WorkloadPurgeStatus status;
        try
        {
            status = await _purge.PurgeAsync(
                token =>
                {
                    if (yes)
                    {
                        return Task.FromResult(true);
                    }

                    if (!_interaction.CanConfirm)
                    {
                        throw new GracefulException("Confirmation is unavailable. Pass --yes to uninstall all workloads.", isUserError: true);
                    }

                    return _interaction.ConfirmAsync("Permanently uninstall all workloads and versions?", defaultValue: false, token);
                },
                (package, version, failure) =>
                {
                    if (failure is null)
                    {
                        _interaction.WriteSuccess($"Uninstalled workload '{package}' version '{version}'.");
                    }
                    else
                    {
                        string target = version.Length == 0 ? $"'{package}'" : $"'{package}' version '{version}'";
                        _interaction.WriteError($"Could not fully uninstall workload {target}: {failure.Message}");
                    }
                },
                cancellationToken);
        }
        catch (WorkloadBusyException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Could not purge workloads: {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Could not purge workloads: {ex.Message}", ex, isUserError: true);
        }

        if (status == WorkloadPurgeStatus.Empty)
        {
            _interaction.WriteLine("Nothing to uninstall.");
        }
        else if (status == WorkloadPurgeStatus.Declined)
        {
            _interaction.WriteLine("Uninstall cancelled. No workloads were removed.");
        }
        else if (status == WorkloadPurgeStatus.Incomplete)
        {
            _interaction.WriteError("Close processes using workloads or resolve the errors above, then retry 'func workload uninstall --all'.");
            return 1;
        }

        return 0;
    }

    private async Task<int> UninstallSingleAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string identifier = parseResult.GetValue(WorkloadArgument)!;
        string? version = parseResult.GetValue(VersionOption);
        bool all = parseResult.GetValue(AllVersionsOption);
        bool exact = parseResult.GetValue(ExactOption);

        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        IReadOnlyList<UninstallCandidate> matches = ResolveCandidates(identifier, installed, exact);

        if (matches.Count == 0)
        {
            _interaction.WriteWarning($"Workload '{identifier}' is not installed; nothing to do.");
            return 0;
        }

        string[] distinctPackageIds = [.. matches
            .Select(m => m.OwnerPackageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

        if (distinctPackageIds.Length > 1)
        {
            throw new GracefulException(
                $"Alias '{identifier}' matches multiple installed workloads ({string.Join(", ", distinctPackageIds)}). " +
                "Pass the workload ID instead.",
                isUserError: true);
        }

        string packageId = distinctPackageIds[0];
        IReadOnlyList<UninstallCandidate> toRemove = ResolveVersionsToRemove(packageId, version, all, matches);

        foreach (UninstallCandidate candidate in toRemove)
        {
            bool removed;
            try
            {
                removed = candidate.Ownership == WorkloadOwnershipKind.Logical
                    ? await _installer.UninstallAsync(
                        candidate.OwnerPackageId,
                        candidate.OwnerPackageVersion,
                        WorkloadOwnershipKind.Logical,
                        cancellationToken: cancellationToken)
                    : await _installer.UninstallAsync(
                        candidate.OwnerPackageId,
                        candidate.OwnerPackageVersion,
                        cancellationToken: cancellationToken);
            }
            catch (WorkloadBusyException ex)
            {
                throw new GracefulException(ex.Message, ex, isUserError: true);
            }

            if (removed)
            {
                _interaction.WriteSuccess(
                    $"Uninstalled workload '{candidate.OwnerPackageId}' version '{candidate.OwnerPackageVersion}'.");
            }
        }

        return 0;
    }

    private static IReadOnlyList<UninstallCandidate> ResolveCandidates(
        string identifier,
        IReadOnlyList<WorkloadEntry> installed,
        bool exact)
    {
        List<UninstallCandidate> logicalMatches = [.. installed
            .Where(w => w.LogicalPackage is not null
                && (string.Equals(w.LogicalPackage.PackageId, identifier, StringComparison.OrdinalIgnoreCase)
                    || (!exact && w.LogicalPackage.Aliases.Any(a =>
                        string.Equals(a, identifier, StringComparison.OrdinalIgnoreCase)))))
            .Select(w => new UninstallCandidate(
                w.LogicalPackage!.PackageId,
                w.LogicalPackage.PackageVersion,
                WorkloadOwnershipKind.Logical))];
        if (logicalMatches.Count > 0)
        {
            return logicalMatches;
        }

        return [.. installed
            .Where(w => !w.IsImplicitlyInstalled
                && (string.Equals(w.PackageId, identifier, StringComparison.OrdinalIgnoreCase)
                    || (!exact && w.Aliases.Any(a =>
                        string.Equals(a, identifier, StringComparison.OrdinalIgnoreCase)))))
            .Select(w => new UninstallCandidate(
                w.PackageId,
                w.PackageVersion,
                WorkloadOwnershipKind.Explicit))];
    }

    private static IReadOnlyList<UninstallCandidate> ResolveVersionsToRemove(
        string packageId,
        string? version,
        bool all,
        IReadOnlyList<UninstallCandidate> matches)
    {
        if (all)
        {
            return matches;
        }

        if (!string.IsNullOrEmpty(version))
        {
            UninstallCandidate? match = matches.FirstOrDefault(
                m => string.Equals(m.OwnerPackageVersion, version, StringComparison.Ordinal));

            if (match is null)
            {
                string available = string.Join(", ", matches.Select(m => m.OwnerPackageVersion));
                throw new GracefulException(
                    $"Workload '{packageId}' version '{version}' is not installed. " +
                    $"Installed versions: {available}.",
                    isUserError: true);
            }

            return [match];
        }

        if (matches.Count > 1)
        {
            string available = string.Join(", ", matches.Select(m => m.OwnerPackageVersion));
            throw new GracefulException(
                $"Multiple versions of '{packageId}' are installed ({available}). " +
                "Pass --version <v> or --all-versions.",
                isUserError: true);
        }

        return matches;
    }

    private sealed record UninstallCandidate(
        string OwnerPackageId,
        string OwnerPackageVersion,
        WorkloadOwnershipKind Ownership);
}
