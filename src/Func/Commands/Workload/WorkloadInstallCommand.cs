// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.Options;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Commands.Workload;

/// <summary>
/// <c>azfunc workload install &lt;package&gt;</c>. Resolves a workload package
/// id (or alias) through the configured catalog and installs it. Use
/// <c>--source</c> to point at a local folder or alternate feed.
/// </summary>
internal sealed class WorkloadInstallCommand : FuncCliCommand
{
    internal const string PrereleasePreviewHint = "Including prerelease workload versions.";

    private readonly IInteractionService _interaction;
    private readonly IWorkloadInstaller _installer;
    private readonly IWorkloadPackageSource _packageSource;
    private readonly IWorkloadStore _store;
    private readonly WorkloadUpdateCommand _updateCommand;
    private readonly WorkloadCatalogOptions _catalogOptions;
    private readonly IWorkloadRuntimeIdentifierProvider _runtimeIdentifierProvider;

    public Argument<string> WorkloadArgument { get; } = new("id")
    {
        Description = "Workload package id, alias, or path to a local package file.",
    };

    public Option<NuGetVersion?> VersionOption { get; } = new("--version", "-v")
    {
        Description = "Specific semver version to install. Default: the latest stable version in the catalog.",
        Arity = ArgumentArity.ExactlyOne,
        CustomParser = result =>
        {
            string value = result.Tokens[0].Value;
            if (NuGetVersion.TryParse(value, out NuGetVersion? version))
            {
                return version;
            }

            result.AddError($"'{value}' is not a valid semver version.");
            return null;
        },
    };

    public Option<string?> SourceOption { get; } = new("--source")
    {
        Description = "Catalog source URL or local directory to resolve from. Default: the configured catalog.",
    };

    public Option<bool?> IncludePrereleaseOption { get; } = new("--prerelease")
    {
        Description = "Allow prerelease versions when resolving from the catalog. Default: stable when running a stable CLI build, prerelease when running a prerelease CLI build.",
    };

    public Option<bool> ForceOption { get; } = new("--force", "-f")
    {
        Description = "Install side-by-side with other versions, or overwrite an install of the same version.",
    };

    public Option<bool> AllowUntrustedOption { get; } = new("--allow-untrusted")
    {
        Description = "Bypass publisher trust verification for explicitly trusted development packages.",
    };

    public Option<bool> ExactOption { get; } = new("--exact", "-e")
    {
        Description = "Disable alias matching. <id> must be the literal package id.",
    };

    public WorkloadInstallCommand(
        IInteractionService interaction,
        IWorkloadInstaller installer,
        IWorkloadPackageSource packageSource,
        IWorkloadStore store,
        WorkloadUpdateCommand updateCommand,
        IOptions<WorkloadCatalogOptions> catalogOptions,
        IWorkloadRuntimeIdentifierProvider runtimeIdentifierProvider)
        : base("install", "Install a workload.")
    {
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _packageSource = packageSource ?? throw new ArgumentNullException(nameof(packageSource));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _updateCommand = updateCommand ?? throw new ArgumentNullException(nameof(updateCommand));
        _catalogOptions = catalogOptions?.Value ?? throw new ArgumentNullException(nameof(catalogOptions));
        _runtimeIdentifierProvider = runtimeIdentifierProvider ?? throw new ArgumentNullException(nameof(runtimeIdentifierProvider));

        WorkloadArgument.AddRequiredIdValidator();

        Arguments.Add(WorkloadArgument);
        Options.Add(VersionOption);
        Options.Add(SourceOption);
        Options.Add(IncludePrereleaseOption);
        Options.Add(ExactOption);
        Options.Add(ForceOption);
        Options.Add(AllowUntrustedOption);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string workload = parseResult.GetValue(WorkloadArgument)!;
        NuGetVersion? version = parseResult.GetValue(VersionOption);
        string? source = parseResult.GetValue(SourceOption);
        bool? includePrerelease = parseResult.GetValue(IncludePrereleaseOption);
        bool exact = parseResult.GetValue(ExactOption);
        bool force = parseResult.GetValue(ForceOption);
        bool allowUntrusted = parseResult.GetValue(AllowUntrustedOption);

        if (EffectivePrerelease(includePrerelease))
        {
            _interaction.WriteHint(PrereleasePreviewHint);
        }

        if (!force && !LooksLikeLocalPackagePath(workload))
        {
            int? earlyExit = await HandleAlreadyInstalledAsync(workload, version, exact, source, includePrerelease, allowUntrusted, cancellationToken);
            if (earlyExit is { } code)
            {
                return code;
            }
        }

        try
        {
            WorkloadInstallResult result = await _interaction.RunWithProgressAsync(
                LooksLikeLocalPackagePath(workload)
                    ? $"Installing '{Path.GetFileName(workload)}'"
                    : $"Installing workload '{workload}'",
                async (ctx, ct) =>
                {
                    var progress = new WorkloadInstallProgressAdapter(ctx);

                    return LooksLikeLocalPackagePath(workload)
                        ? await _installer.InstallFromPackageAsync(workload, force, progress, allowUntrusted, ct)
                        : await _installer.InstallFromCatalogAsync(
                            workload,
                            version,
                            source,
                            includePrerelease,
                            exact,
                            force,
                            progress,
                            allowUntrusted,
                            cancellationToken: ct);
                },
                cancellationToken,
                writeCompletion: false);

            string message = BuildSuccessMessage(result);
            if (result.AlreadyInstalled)
            {
                _interaction.WriteWarning(message);
            }
            else
            {
                _interaction.WriteSuccess(message);
                WriteNextStepsHintIfApplicable(result.Entry);
            }

            if (version is null || LooksLikeLocalPackagePath(workload))
            {
                return 0;
            }

            string? sideBySideWarning = force ? await GetSideBySideWarningAsync(result.Entry, cancellationToken) : null;
            if (sideBySideWarning is not null)
            {
                _interaction.WriteWarning(sideBySideWarning);
                return 0;
            }

            string packageId = result.Entry.LogicalPackage?.PackageId ?? result.Entry.PackageId;
            if (await _installer.FindNewerVersionAsync(packageId, version, source, includePrerelease, cancellationToken) is { } newerVersion)
            {
                _interaction.WriteHint($"A newer version of '{packageId}' is available: {newerVersion}.");
            }

            return 0;
        }
        catch (WorkloadCatalogException ex)
        {
            throw new GracefulException($"Workload discovery is unavailable: {ex.Message}", ex, isUserError: true);
        }
        catch (WorkloadPackageNotFoundException ex)
        {
            throw new GracefulException(ex.Message, isUserError: true);
        }
        catch (AmbiguousPackageMatchException ex)
        {
            throw new GracefulException(ex.Message, isUserError: true);
        }
        catch (InvalidWorkloadException ex)
        {
            throw new GracefulException(ex.Message, isUserError: true);
        }
        catch (FileNotFoundException ex)
        {
            throw new GracefulException(ex.Message, isUserError: true);
        }
        catch (InvalidOperationException ex)
        {
            throw new GracefulException(ex.Message, isUserError: true);
        }
    }

    /// <summary>
    /// Returns <c>true</c> when the positional argument ends in <c>.nupkg</c>,
    /// routing it to the local installer instead of the catalog. The suffix is
    /// the only signal, so the value is not checked for existence or path shape.
    /// </summary>
    /// <remarks>
    /// A missing file then fails with a clear "does not exist" error from the
    /// installer instead of an obscure catalog-resolution error. The tradeoff
    /// is that the suffix always wins. A package id ending in <c>.nupkg</c> is
    /// legal per NuGet but can no longer be resolved from the catalog, and no
    /// published workload is named that way.
    /// </remarks>
    private static bool LooksLikeLocalPackagePath(string value)
        => value.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);

    private async Task<int?> HandleAlreadyInstalledAsync(
        string identifier,
        NuGetVersion? requestedVersion,
        bool exact,
        string? source,
        bool? includePrerelease,
        bool allowUntrusted,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        if (installed.Count == 0)
        {
            return null;
        }

        IReadOnlyList<WorkloadEntry> logicalMatches = [.. installed.Where(e =>
            e.LogicalPackage is not null
            && (string.Equals(e.LogicalPackage.PackageId, identifier, StringComparison.OrdinalIgnoreCase)
                || (!exact && e.LogicalPackage.Aliases.Any(a =>
                    string.Equals(a, identifier, StringComparison.OrdinalIgnoreCase)))))];
        string[] logicalIds = [.. logicalMatches
            .Select(e => e.LogicalPackage!.PackageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (logicalIds.Length > 1)
        {
            throw CreateAmbiguousInstalledAlias(identifier, logicalIds);
        }

        WorkloadEntry? match = logicalMatches.FirstOrDefault();
        LogicalPackage? logical = match?.LogicalPackage;
        if (match is null)
        {
            IReadOnlyList<WorkloadEntry> explicitMatches = [.. installed.Where(e =>
                !e.IsImplicitlyInstalled
                && (string.Equals(e.PackageId, identifier, StringComparison.OrdinalIgnoreCase)
                    || (!exact && e.Aliases.Any(a =>
                        string.Equals(a, identifier, StringComparison.OrdinalIgnoreCase)))))];
            string[] explicitIds = [.. explicitMatches
                .Select(e => e.PackageId)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            if (explicitIds.Length > 1)
            {
                throw CreateAmbiguousInstalledAlias(identifier, explicitIds);
            }

            match = explicitMatches.FirstOrDefault();
        }

        // Even without an ownership match, a logically owned physical package can block activation.
        string packageId = logical?.PackageId ?? match?.PackageId ?? identifier;
        string display = match?.Stack?.DisplayName ?? identifier;

        if (requestedVersion is not null)
        {
            bool useLogicalVersion = logical is not null;
            WorkloadEntry[] newer = FindNewerInstalledEntries(installed, packageId, requestedVersion, useLogicalVersion);
            bool needsAliasResolution = !exact && match is null && installed.Any(entry =>
                WorkloadActivation.ParseVersionOrZero(entry.PackageVersion) > requestedVersion
                || (entry.LogicalPackage is { } owner
                    && WorkloadActivation.ParseVersionOrZero(owner.PackageVersion) > requestedVersion));
            if (newer.Length > 0 || needsAliasResolution)
            {
                ResolvedPackage target = await ResolveRequestedVersionAsync(identifier, requestedVersion, source, includePrerelease, exact, cancellationToken);
                if (!string.Equals(target.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                {
                    // An alias can refer to a different package at the requested version.
                    useLogicalVersion = installed.Any(entry =>
                        string.Equals(entry.LogicalPackage?.PackageId, target.PackageId, StringComparison.OrdinalIgnoreCase));
                    newer = FindNewerInstalledEntries(installed, target.PackageId, requestedVersion, useLogicalVersion);
                    if (newer.Length == 0)
                    {
                        return null;
                    }

                    display = target.PackageId;
                }

                if (newer.Length > 0)
                {
                    await EnsureTargetAvailableAsync(target, allowUntrusted, cancellationToken);
                    throw CreateNewerInstalledException(display, newer, requestedVersion, useLogicalVersion);
                }
            }
        }

        if (match is null)
        {
            return null;
        }

        string installedVersion = logical?.PackageVersion ?? match.PackageVersion;
        string prompt = $"'{display}' is already installed at {installedVersion}. Update instead?";

        if (!_interaction.IsInteractive)
        {
            _interaction.WriteHint(
                $"'{display}' is already installed at {installedVersion}. " +
                $"Run '{Constants.CliName} workload update {packageId}' to upgrade, or pass --force to install side-by-side.");
            return 1;
        }

        bool runUpdate = await _interaction.ConfirmAsync(prompt, defaultValue: true, cancellationToken);
        if (!runUpdate)
        {
            // User declined: fall through to a normal install, which will
            // go side-by-side or no-op for the same version.
            return null;
        }

        return await DispatchToUpdateAsync(packageId, source, includePrerelease, allowUntrusted, cancellationToken);
    }

    private async Task<ResolvedPackage> ResolveRequestedVersionAsync(string identifier, NuGetVersion version, string? source,
        bool? includePrerelease, bool exact, CancellationToken cancellationToken)
    {
        try
        {
            return await _packageSource.ResolveAsync(identifier, version, source, includePrerelease, exact, cancellationToken);
        }
        catch (WorkloadCatalogException ex)
        {
            throw new GracefulException($"Workload discovery is unavailable: {ex.Message}", ex, isUserError: true);
        }
        catch (WorkloadPackageNotFoundException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (AmbiguousPackageMatchException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
    }

    private async Task EnsureTargetAvailableAsync(ResolvedPackage target, bool allowUntrusted, CancellationToken cancellationToken)
    {
        try
        {
            await _installer.EnsureCatalogTargetAvailableAsync(target, allowUntrusted, cancellationToken);
        }
        catch (WorkloadCatalogException ex)
        {
            throw new GracefulException($"Workload discovery is unavailable: {ex.Message}", ex, isUserError: true);
        }
        catch (WorkloadPackageNotFoundException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (InvalidWorkloadException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (InvalidOperationException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
    }

    private async Task<string?> GetSideBySideWarningAsync(WorkloadEntry entry, CancellationToken cancellationToken)
    {
        LogicalPackage? logical = entry.LogicalPackage;
        string packageId = logical?.PackageId ?? entry.PackageId;
        string version = logical?.PackageVersion ?? entry.PackageVersion;
        IReadOnlyList<WorkloadEntry> installed = await _store.GetWorkloadsAsync(cancellationToken);
        string currentRid = _runtimeIdentifierProvider.Current;
        IEnumerable<WorkloadEntry> compatible = installed.Where(candidate =>
            candidate.Kind == entry.Kind
            && string.Equals(candidate.PackageId, entry.PackageId, StringComparison.OrdinalIgnoreCase)
            && WorkloadActivation.IsCompatible(candidate.RuntimeIdentifier, currentRid));
        WorkloadEntry[] newer = FindNewerEntries(compatible, NuGetVersion.Parse(entry.PackageVersion), useLogicalVersion: false);
        if (newer.Length == 0)
        {
            return null;
        }

        string activation = entry.Kind == WorkloadKind.Workload
            ? $"The CLI won't load {version} while a newer compatible version is installed. "
            : string.Empty;
        string[] newerVersions = [.. newer.Select(candidate => candidate.PackageVersion).Distinct(StringComparer.Ordinal)];
        return $"{FormatNewerInstalledVersions(packageId, newerVersions)} " +
            $"{activation}To remove the newer {(newerVersions.Length == 1 ? "version" : "versions")}, run {FormatUninstallCommands(newer)}.";
    }

    private static WorkloadEntry[] FindNewerInstalledEntries(
        IReadOnlyList<WorkloadEntry> installed, string packageId, NuGetVersion requestedVersion, bool useLogicalVersion)
        => FindNewerEntries(installed.Where(entry =>
            string.Equals(useLogicalVersion ? entry.LogicalPackage?.PackageId : entry.PackageId, packageId, StringComparison.OrdinalIgnoreCase)),
            requestedVersion, useLogicalVersion);

    private static WorkloadEntry[] FindNewerEntries(IEnumerable<WorkloadEntry> entries, NuGetVersion requestedVersion, bool useLogicalVersion)
        => [.. entries.Select(entry => (Entry: entry, Version: WorkloadActivation.ParseVersionOrZero(
                useLogicalVersion ? entry.LogicalPackage!.PackageVersion : entry.PackageVersion)))
            .Where(candidate => candidate.Version > requestedVersion)
            .OrderByDescending(candidate => candidate.Version)
            .Select(candidate => candidate.Entry)];

    private static string FormatUninstallCommands(IEnumerable<WorkloadEntry> entries)
    {
        List<string> commands = [];
        foreach (WorkloadEntry entry in entries)
        {
            if (entry.LogicalPackage is { } logical)
            {
                commands.Add($"'{Constants.CliName} workload uninstall {logical.PackageId} --version {logical.PackageVersion} --exact'");
            }

            if (!entry.IsImplicitlyInstalled)
            {
                commands.Add($"'{Constants.CliName} workload uninstall {entry.PackageId} --version {entry.PackageVersion} --exact'");
            }
        }

        return string.Join(" and ", commands.Distinct(StringComparer.Ordinal));
    }

    private static GracefulException CreateNewerInstalledException(
        string display,
        WorkloadEntry[] newer,
        NuGetVersion requestedVersion,
        bool useLogicalVersion)
    {
        string[] newerVersions = [.. newer.Select(entry => useLogicalVersion ? entry.LogicalPackage!.PackageVersion : entry.PackageVersion)
            .Distinct(StringComparer.Ordinal)];
        return new GracefulException(
            $"{FormatNewerInstalledVersions(display, newerVersions)} " +
            $"Uninstall with {FormatUninstallCommands(newer)}, then install {requestedVersion}. " +
            "If other versions remain installed, retry with --force.",
            isUserError: true);
    }

    private static string FormatNewerInstalledVersions(string display, string[] versions)
        => versions.Length == 1
            ? $"A newer version of '{display}' is already installed: {versions[0]}."
            : $"Newer versions of '{display}' are already installed: {string.Join(", ", versions)}.";

    private static GracefulException CreateAmbiguousInstalledAlias(string identifier, IReadOnlyList<string> packageIds)
        => new(
            $"Alias '{identifier}' matches multiple installed workloads ({string.Join(", ", packageIds)}). " +
            "Pass the workload ID instead.",
            isUserError: true);

    // Delegate to the `azfunc workload update` command (Parse + InvokeAsync) so
    // confirm-yes goes through exactly the same flow the user would hit if they
    // had run `azfunc workload update <id>` themselves: same options, same
    // validators, same output. Avoids forking the rendering or the underlying
    // installer call between install and update.
    private async Task<int> DispatchToUpdateAsync(
        string packageId,
        string? source,
        bool? includePrerelease,
        bool allowUntrusted,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { packageId };
        if (allowUntrusted)
        {
            args.Add("--allow-untrusted");
        }
        if (!string.IsNullOrEmpty(source))
        {
            args.Add("--source");
            args.Add(source);
        }
        if (includePrerelease is { } pre)
        {
            args.Add("--prerelease");
            args.Add(pre ? "true" : "false");
        }

        return await _updateCommand.Parse(args.ToArray()).InvokeAsync(configuration: null, cancellationToken);
    }

    private static string BuildSuccessMessage(WorkloadInstallResult result)
    {
        WorkloadEntry entry = result.Entry;
        LogicalPackage? logical = entry.LogicalPackage;
        string packageId = logical?.PackageId ?? entry.PackageId;
        string packageVersion = logical?.PackageVersion ?? entry.PackageVersion;
        IReadOnlyList<string> aliases = logical?.Aliases ?? entry.Aliases;
        string verb = result.AlreadyInstalled
            ? $"Workload '{packageId}' version '{packageVersion}' is already installed"
            : $"Installed workload '{packageId}' version '{packageVersion}'";

        return entry.Kind switch
        {
            WorkloadKind.Workload when aliases.Count > 0
                => $"{verb} (aliases: {string.Join(", ", aliases)}).",
            WorkloadKind.Content
                => $"{verb} (content at '{entry.Source}').",
            _ => $"{verb}.",
        };
    }

    // Surfaces the higher-level `azfunc setup --features <name>` command after a
    // single-component install so users who reached for `azfunc workload install`
    // by mistake (e.g. issue #5214) discover the planner. Suppressed in
    // non-interactive contexts to keep CI / JSON output clean and only fires
    // when the installed package id maps to a known feature group.
    private void WriteNextStepsHintIfApplicable(WorkloadEntry entry)
    {
        if (!_interaction.IsInteractive)
        {
            return;
        }

        if (SetupFeatureCatalog.GetFeatureForInstalledPackage(entry) is not { } feature)
        {
            return;
        }

        string scope = feature switch
        {
            SetupFeatureCatalog.RuntimeFeature => "the Functions host and the extension bundle",
            SetupFeatureCatalog.HostFeature => "the Functions host",
            _ => $"the {entry.Stack!.DisplayName} development dependencies",
        };

        _interaction.WriteHint(
            "Next steps:" + Environment.NewLine
            + $"  This installs a single workload. To install {scope}, run:" + Environment.NewLine
            + $"    {Constants.CliName} setup --features {feature}");
    }

    private bool EffectivePrerelease(bool? userOverride) => userOverride ?? _catalogOptions.IncludePrerelease;

}
