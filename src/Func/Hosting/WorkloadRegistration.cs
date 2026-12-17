// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Telemetry;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Invocation;
using Azure.Functions.Cli.Workloads.Loading;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli.Hosting;

/// <summary>
/// Bridges installed workloads into the host. Reads the global manifest at
/// <c>~/.azure-functions/workloads.json</c>, loads each live runtime workload's
/// entry-point assembly into its own
/// <see cref="System.Runtime.Loader.AssemblyLoadContext"/>, and invokes
/// <see cref="Workload.Configure"/> so each workload can contribute
/// services and commands.
/// </summary>
/// <remarks>
/// Runs before <see cref="Microsoft.Extensions.Hosting.IHostBuilder.Build"/>
/// so workloads can mutate the <see cref="IServiceCollection"/>. Per-workload
/// failures (load or <see cref="Workload.Configure"/>) are isolated: a single
/// throw becomes a stderr warning and the remaining workloads still load.
/// Only the highest installed semver per <c>packageId</c> goes live; older
/// versions stay in the on-disk registry for rollback but aren't loaded into
/// the process. Versions this CLI can't use (a contract version outside the range
/// it accepts) are skipped first, so an older compatible version
/// goes live instead. The installed packages are rechecked only when
/// <see cref="IWorkloadCheckMarker"/> shows that a different CLI, another runtime identifier, no clean check, or a change to the
/// installed workloads came last.
/// Content-only entries are added to the provider inventory; meta entries are skipped.
/// <para>
/// Boot duration is captured by the <c>cli.workload.boot</c> activity opened
/// here; the <see cref="WorkloadBootMetricListener"/> translates that
/// activity's stop into the boot-duration histogram so the metric and the
/// trace stay in sync (workload count, error.type on failure).
/// </para>
/// </remarks>
internal static class WorkloadRegistration
{
    /// <summary>
    /// How long startup waits for another CLI process that is replacing a workload directory.
    /// </summary>
    internal static readonly TimeSpan StartupRecoveryWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Loads every live workload, publishes them via
    /// <see cref="IWorkloadProvider"/>, and invokes
    /// <see cref="Workload.Configure"/> on each.
    /// </summary>
    /// <param name="services">The host's service collection. Workload-contributed services are added here.</param>
    /// <param name="paths">Pre-resolved workload paths, including the workload home. Construct with the default ctor to use the env-var-aware resolver, or with an explicit home in tests.</param>
    /// <param name="interaction">Used to surface per-workload load and Configure failures as warnings.</param>
    /// <param name="cancellationToken">Cancellation propagated to manifest reads.</param>
    public static async Task RegisterWorkloadsAsync(
        IServiceCollection services,
        WorkloadPathsOptions paths,
        IInteractionService interaction,
        CancellationToken cancellationToken = default)
        => await RegisterWorkloadsAsync(services, paths, interaction, new WorkloadCompatibilityChecker(AssemblyCliVersionProvider.Instance), new WorkloadCheckMarker(paths), new WorkloadMetadataReader(), new WorkloadRuntimeIdentifierProvider(), cancellationToken);

    /// <summary>
    /// Same as <see cref="RegisterWorkloadsAsync(IServiceCollection, WorkloadPathsOptions, IInteractionService, CancellationToken)"/>,
    /// with the checker that decides which installed workloads this CLI can activate, the marker that records which CLI
    /// last checked them, the reader the recheck uses for each package's <c>.nuspec</c> and <c>workload.json</c>, and the runtime
    /// identifier that selects which packages this CLI activates and checks.
    /// </summary>
    public static async Task RegisterWorkloadsAsync(
        IServiceCollection services,
        WorkloadPathsOptions paths,
        IInteractionService interaction,
        WorkloadCompatibilityChecker compatibility,
        IWorkloadCheckMarker checkMarker,
        WorkloadMetadataReader metadataReader,
        IWorkloadRuntimeIdentifierProvider runtimeIdentifierProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(compatibility);
        ArgumentNullException.ThrowIfNull(checkMarker);
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(runtimeIdentifierProvider);

        // The activity name doubles as the metric scope: WorkloadBootMetricListener
        // translates the stop event into cli.workload.boot_duration with the
        // same count tag and, on failure, the same error.type tag.
        using Activity? activity = CliTelemetry.Trace.StartWorkloadBootActivity();
        try
        {
            int loadedCount = await RegisterCoreAsync(services, paths, interaction, compatibility, checkMarker, metadataReader, runtimeIdentifierProvider, cancellationToken);
            activity?.SetTag(TelemetryConventions.CliWorkloadCount, loadedCount);
        }
        catch (Exception ex)
        {
            activity?.Fail(ex);
            throw;
        }
    }

    private static bool IsRegistryUnchanged(WorkloadStore store, WorkloadRegistrySnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            return string.Equals(store.ReadFingerprint(cancellationToken), snapshot.Fingerprint, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another CLI is replacing the registry right now; the next command checks again.
            return false;
        }
    }

    private static async Task<int> RegisterCoreAsync(
        IServiceCollection services,
        WorkloadPathsOptions paths,
        IInteractionService interaction,
        WorkloadCompatibilityChecker compatibility,
        IWorkloadCheckMarker checkMarker,
        WorkloadMetadataReader metadataReader,
        IWorkloadRuntimeIdentifierProvider runtimeIdentifierProvider,
        CancellationToken cancellationToken)
    {
        var store = new WorkloadStore(paths);
        var loader = new WorkloadLoader(runtimeIdentifierProvider, compatibility);
        List<IncompatibleWorkload> skipped = [];
        var replacer = new WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths, StartupRecoveryWait, TimeSpan.FromMilliseconds(100)));

        WorkloadRecoveryResult recovery = await replacer.RecoverInterruptedAsync(cancellationToken);

        WorkloadRegistrySnapshot snapshot = await store.ReadSnapshotAsync(cancellationToken);
        IReadOnlyList<WorkloadEntry> allEntries = snapshot.Workloads;
        IReadOnlyList<WorkloadEntry> runtimeCompatibleEntries = SelectRuntimeCompatibleEntries(
            allEntries,
            runtimeIdentifierProvider.Current,
            interaction);

        // Install, update, setup and auto-install check every package before copying it, so the installed workloads need a
        // recheck only after the CLI changes or another CLI (including one that predates the marker) changes the registry.
        // The check reads only this runtime identifier's packages, so a marker written under another one doesn't cover them.
        // Filter before picking the live version so an older compatible version takes over from a skipped newer one. Until a
        // recheck is clean, every command rechecks and repeats its warnings. A recovery that just moved a payload back changed
        // what the marker vouched for without changing workloads.json, and a replacement still pending can do the same later,
        // so neither trusts it.
        IReadOnlyList<WorkloadEntry> compatibleEntries = runtimeCompatibleEntries;
        string cliVersion = compatibility.CliInformationalVersion;
        if (recovery.PayloadChanged || recovery.ReplacementPending || !checkMarker.Matches(cliVersion, runtimeIdentifierProvider.Current, snapshot.Fingerprint))
        {
            InstalledPackageCheck check = await CheckInstalledPackagesAsync(runtimeCompatibleEntries, compatibility, metadataReader, replacer, cancellationToken);
            if (check.Damaged && await TryReadChangedSnapshotAsync(store, snapshot, cancellationToken) is { } changed)
            {
                // Another CLI installed, updated or removed a workload during the check, so the damage may be its copy in
                // progress: check the new registry once more and warn only about what's still damaged.
                snapshot = changed;
                check = await CheckInstalledPackagesAsync(SelectRuntimeCompatibleEntries(snapshot.Workloads, runtimeIdentifierProvider.Current, interaction: null), compatibility, metadataReader, replacer, cancellationToken);
            }

            compatibleEntries = check.Compatible;
            skipped.AddRange(check.Skipped);
            foreach (StartupWarning warning in check.Warnings)
            {
                interaction.WriteWarning(warning.Message);
                if (warning.Command is not null)
                {
                    // On its own line, unwrapped and without a trailing period, so it can be pasted as printed.
                    interaction.WriteRawErrorLine(warning.Command);
                }
            }

            if (!check.Clean)
            {
                // Record nothing after a check that skipped a workload, so the warning repeats until the store fits.
                checkMarker.Clear();
            }
            else if (recovery.ReplacementPending || replacer.HasAnyPendingReplacement() || HasFolderChanged(check))
            {
                // Another CLI is still replacing a package, couldn't finish, or moved a folder after this check read it; its
                // rollback can restore a copy this check never read without changing workloads.json. Record nothing.
                checkMarker.Clear();
            }
            else if (IsRegistryUnchanged(store, snapshot, cancellationToken))
            {
                // Records the registry this check read, even for an empty store; the marker never creates a missing workload home.
                checkMarker.Write(cliVersion, runtimeIdentifierProvider.Current, snapshot.Fingerprint);
            }

            // Otherwise another CLI changed the store during the check: record nothing, so the next command checks it again.
        }

        IReadOnlyList<WorkloadEntry> liveEntries = WorkloadActivation.SelectLiveRuntimeEntries(compatibleEntries);
        IReadOnlyList<ContentWorkloadInfo> contentWorkloads = CreateContentWorkloads(compatibleEntries);

        var runtimeWorkloads = new List<RuntimeWorkloadInfo>(liveEntries.Count);
        foreach (WorkloadEntry entry in liveEntries)
        {
            // Load per-entry so one failure becomes a warning instead of aborting discovery for the rest.
            if (await LoadAsync(loader, replacer, entry, interaction, compatibility, checkMarker, skipped, cancellationToken) is { } loaded)
            {
                runtimeWorkloads.Add(loaded);
            }
        }

        foreach (RuntimeWorkloadInfo workload in runtimeWorkloads)
        {
            services.AddSingleton<WorkloadInfo>(workload);
        }

        foreach (ContentWorkloadInfo workload in contentWorkloads)
        {
            services.AddSingleton<WorkloadInfo>(workload);
        }

        services.AddSingleton<IWorkloadProvider, WorkloadProvider>();

        services.AddSingleton<IWorkloadInvoker, WorkloadInvoker>();

        Dictionary<ServiceDescriptor, RuntimeWorkloadInfo> stackOwners = [];
        foreach (RuntimeWorkloadInfo workload in runtimeWorkloads)
        {
            // Per-workload builder so RegisterCommand can tag the resulting
            // ExternalCommand with its owning workload.
            var builder = new DefaultFunctionsCliBuilder(services, workload);
            HashSet<ServiceDescriptor> existingStacks = [.. services.Where(IsProjectStack)];
            try
            {
                workload.Instance.Configure(builder);
            }
            catch (Exception ex)
            {
                // A misbehaving workload must not brick the CLI: the user
                // still needs `func workload uninstall` to remove it.
                // Not transactional: services registered before the throw
                // remain in the collection. Tracked in #4948.
                WorkloadEntry entry = liveEntries.First(e => string.Equals(e.PackageId, workload.PackageId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.PackageVersion, workload.PackageVersion, StringComparison.Ordinal));
                interaction.WriteWarning(
                    DescribeFailure(workload.PackageId, WorkloadReference.From(entry), ex, "failed to initialize", compatibility, skipped));
            }

            foreach (ServiceDescriptor registration in services.Where(IsProjectStack).Except(existingStacks))
            {
                stackOwners[registration] = workload;
            }
        }

        services.AddSingleton(new IncompatibleWorkloads(skipped));

        // DI resolves IEnumerable<IProjectStack> in registration order. Read the final order without
        // activating factories early or replacing registrations and changing their lifetimes.
        services.AddSingleton(_ => new ProjectStackRegistrationOwners(
            [.. services.Where(IsProjectStack).Select(stackOwners.GetValueOrDefault)]));
        return runtimeWorkloads.Count;
    }

    /// <summary>
    /// Loads one workload, retrying once after another process finishes replacing its directory.
    /// </summary>
    /// <returns>The loaded workload, or <c>null</c> after writing a warning when it can't be loaded.</returns>
    /// <remarks>
    /// A load that fails on a binary mismatch with this CLI warns with the compatibility message and adds the version to
    /// <paramref name="skipped"/>. So does an entry assembly whose contract this CLI refuses (none, or a newer one), read right
    /// before the load; that refusal also deletes the <paramref name="checkMarker"/>, because the assembly changed after the
    /// check the marker records, so the next command rechecks every package.
    /// </remarks>
    internal static async Task<RuntimeWorkloadInfo?> LoadAsync(IWorkloadLoader loader, WorkloadDirectoryReplacer replacer, WorkloadEntry entry,
        IInteractionService interaction, WorkloadCompatibilityChecker compatibility, IWorkloadCheckMarker checkMarker, List<IncompatibleWorkload> skipped, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            (DateTime, DateTime)? before = GetDirectoryStamp(entry.PackageRoot);
            try
            {
                return loader.Load([entry])[0];
            }
            catch (Exception ex)
            {
                // A replacement that started after the startup recovery check moves the directory aside while it runs. If it
                // already finished, its marker is gone but the directory at the install path is a different one.
                bool replaced = replacer.HasPendingReplacement(entry.PackageRoot) || GetDirectoryStamp(entry.PackageRoot) != before;
                if (attempt == 0 && replaced)
                {
                    await replacer.RecoverInterruptedAsync(cancellationToken);
                    continue;
                }

                if (ex is IncompatibleWorkloadException refused)
                {
                    var reference = WorkloadReference.From(entry);
                    interaction.WriteWarning(WorkloadCompatibilityMessages.SkippedInstalled(reference.Name, reference.Version, refused.Incompatibility, reference.UpdateId));
                    skipped.Add(new IncompatibleWorkload(entry.PackageId, entry.PackageVersion, refused.Reason));
                    checkMarker.Clear();
                    return null;
                }

                interaction.WriteWarning(
                    DescribeFailure(entry.PackageId, WorkloadReference.From(entry), ex, "could not be loaded", compatibility, skipped));
                return null;
            }
        }
    }

    // Creation time alone isn't enough: NTFS can carry it over to a directory renamed into a recently vacated name.
    private static (DateTime, DateTime)? GetDirectoryStamp(string path)
    {
        try
        {
            return Directory.Exists(path) ? (Directory.GetCreationTimeUtc(path), Directory.GetLastWriteTimeUtc(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsProjectStack(ServiceDescriptor registration) => !registration.IsKeyedService && registration.ServiceType == typeof(IProjectStack);

    /// <summary>
    /// Finds the entries this CLI can use: not a contract version outside the range it accepts, and not a missing, damaged or
    /// unreadable package. For every registered package, a meta package and a RID package a pointer selected included, reads
    /// the installed <c>.nuspec</c> first, even when <c>workload.json</c> is missing, then <c>workload.json</c> only when the
    /// contract version fits; no workload code runs, no network is used and nothing is written. Every skipped version is
    /// recorded for <c>func workload list</c>, but a warning is returned only when no other installed version of that package
    /// remains usable, so a skipped newer version that an older one replaces does not warn on every command. A <c>.nuspec</c>
    /// that can't be read right now (locked, no read access) is skipped, because its contract decides whether this CLI may run
    /// the package; a <c>workload.json</c> that can't be read after its contract fits keeps the entry, as before this check
    /// existed. For a workload that loads code, the contract in its entry assembly is read next, without loading it: none or one
    /// outside the range is skipped like a <c>.nuspec</c> contract, and one that differs from the <c>.nuspec</c>, a missing
    /// assembly or one that isn't a .NET assembly is damage. The contract is read once more after <c>workload.json</c>: if it
    /// can't be read then, or now says something
    /// else, the entry is decided on that read and the check isn't clean. A missing package folder, a missing or damaged
    /// <c>.nuspec</c>, or a missing or damaged <c>workload.json</c> is skipped with reinstall guidance rather than advice to
    /// update the CLI. A package found missing or damaged while another CLI is replacing it (its replacement is pending, or its
    /// folder changed during the read) is read once more after that replacement finishes or is recovered; one still being
    /// replaced after that is skipped for this command as being updated, without reinstall guidance. Only rows not bound to
    /// a store, which have no package folder, aren't read.
    /// </summary>
    private static async Task<InstalledPackageCheck> CheckInstalledPackagesAsync(IReadOnlyList<WorkloadEntry> entries, WorkloadCompatibilityChecker compatibility,
        WorkloadMetadataReader reader, WorkloadDirectoryReplacer replacer, CancellationToken cancellationToken)
    {
        List<WorkloadEntry> compatible = [];
        List<(IncompatibleWorkload Workload, StartupWarning Warning)> skippedHere = [];
        List<(string PackageDirectory, (DateTime, DateTime)? Stamp)> folders = [];
        bool unread = false;
        bool damaged = false;
        foreach (WorkloadEntry entry in entries)
        {
            // A row not bound to a store has no package folder; every other row, a meta package's included, is a package.
            if (string.IsNullOrWhiteSpace(entry.PackageRoot))
            {
                compatible.Add(entry);
                continue;
            }

            (DateTime, DateTime)? before = GetDirectoryStamp(entry.PackageRoot);
            string packageDirectory = Path.GetDirectoryName(Path.GetFullPath(entry.PackageRoot))!;
            (DateTime, DateTime)? versions = GetDirectoryStamp(packageDirectory);
            PackageCheck result = CheckPackage(entry, compatibility, reader);
            if (result.Damage is not null && (replacer.HasPendingReplacement(entry.PackageRoot) || GetDirectoryStamp(entry.PackageRoot) != before))
            {
                // A replacement moves the folder aside while it runs: wait for it, or recover one a crash left, then read the
                // package once more, as LoadAsync does. A contract that can't be read isn't retried; it still fails closed.
                await replacer.RecoverInterruptedAsync(cancellationToken);
                versions = GetDirectoryStamp(packageDirectory);
                result = CheckPackage(entry, compatibility, reader);
            }

            folders.Add((packageDirectory, versions));
            unread |= result.Unread;
            if (result.Incompatibility is null && result.Damage is null && result.Unreadable is null)
            {
                compatible.Add(entry);
                continue;
            }

            damaged |= result.Damage is not null || result.Unreadable is not null;
            var reference = WorkloadReference.From(entry);
            if (result.Damage is not null && replacer.HasPendingReplacement(entry.PackageRoot))
            {
                // Still being replaced after the wait, so it isn't damaged: no reinstall command, and the next command checks again.
                var updating = new IncompatibleWorkload(entry.PackageId, entry.PackageVersion, WorkloadCompatibilityMessages.BeingUpdatedReason);
                skippedHere.Add((updating, new(WorkloadCompatibilityMessages.SkippedBeingUpdated(reference.Name, reference.Version), null)));
                continue;
            }

            var workload = new IncompatibleWorkload(entry.PackageId, entry.PackageVersion, result.Incompatibility?.Reason ?? result.Damage ?? result.Unreadable!);
            skippedHere.Add((workload, result.Incompatibility is not null
                ? new(WorkloadCompatibilityMessages.SkippedInstalled(reference.Name, reference.Version, result.Incompatibility, reference.UpdateId), null)
                : result.Damage is not null
                    ? new(WorkloadCompatibilityMessages.SkippedDamaged(entry, result.Damage), WorkloadCompatibilityMessages.ReinstallCommand(entry))
                    : new(WorkloadCompatibilityMessages.SkippedUnreadable(reference.Name, reference.Version, result.Unreadable!), null)));
        }

        StartupWarning[] warnings = [.. skippedHere
            .Where(s => !compatible.Any(e => string.Equals(e.PackageId, s.Workload.PackageId, StringComparison.OrdinalIgnoreCase)))
            .Select(s => s.Warning)];
        return new InstalledPackageCheck(compatible, [.. skippedHere.Select(s => s.Workload)], warnings, !unread && skippedHere.Count == 0, damaged, folders);
    }

    // Whether a replacement, or its rollback, ran in a package's folder after the check began reading that package. Each one
    // renames a version folder there, which changes the package folder's write time even when the old copy is back.
    private static bool HasFolderChanged(InstalledPackageCheck check) => check.Folders.Any(folder => GetDirectoryStamp(folder.PackageDirectory) != folder.Stamp);

    // Reads one package for CheckInstalledPackagesAsync: the contract, then workload.json when the contract fits, then the contract
    // in the entry assembly of a workload that loads code, then the contract once more.
    private static PackageCheck CheckPackage(WorkloadEntry entry, WorkloadCompatibilityChecker compatibility, WorkloadMetadataReader reader)
    {
        WorkloadIncompatibility? incompatibility = null;
        string? damage = null;
        string? unreadable = null;
        Version? contract = null;
        bool unread = false;
        try
        {
            // The contract version comes first, even without a workload.json: a package built for a newer CLI may have a
            // manifest this CLI can't read, or none.
            contract = reader.ReadContractVersion(entry.PackageRoot);
            incompatibility = compatibility.GetIncompatibility(contract);
        }
        catch (DirectoryNotFoundException)
        {
            damage = $"No package folder found at '{entry.PackageRoot}'";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the contract version the CLI can't tell whether it may run the package, so it doesn't, this time.
            unreadable = ex.Message.TrimEnd('.');
        }
        catch (InvalidWorkloadException ex)
        {
            damage = ex.Message.TrimEnd('.');
        }

        if (incompatibility is null && damage is null && unreadable is null)
        {
            try
            {
                _ = reader.ReadManifest(entry.PackageRoot, contract!);
            }
            catch (DirectoryNotFoundException)
            {
                damage = $"No package folder found at '{entry.PackageRoot}'";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The contract fits, so a manifest that can't be read right now loads as before this check existed; the check isn't clean.
                unread = true;
            }
            catch (UnsupportedWorkloadSchemaException)
            {
                // A manifest schema written by a newer CLI: updating the CLI is the remedy.
                incompatibility = new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason);
            }
            catch (InvalidWorkloadException ex)
            {
                damage = ex.Message.TrimEnd('.');
            }
        }

        if (incompatibility is null && damage is null && unreadable is null && entry.Kind == WorkloadKind.Workload && entry.EntryPoint is { } entryPoint)
        {
            // The runtime check: the entry assembly the loader will load must carry the contract its .nuspec declares. Reading it
            // here lets the marker vouch for it, so a warm start's load reads only the assembly.
            try
            {
                string assemblyPath = WorkloadLoader.ResolveAssemblyPath(entry.PackageRoot, entryPoint.AssemblyPath, entry.PackageId);
                Version? assemblyContract = WorkloadAssemblyContract.Read(assemblyPath, WorkloadAssemblyContract.GetName(entry.RuntimeIdentifier is not null));
                incompatibility = compatibility.GetAssemblyIncompatibility(assemblyContract);
                damage = incompatibility is null ? WorkloadAssemblyContract.DescribeMismatch(assemblyContract!, contract) : null;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                damage = $"No entry assembly '{entryPoint.AssemblyPath}' found in '{entry.PackageRoot}'";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Like the contract in the .nuspec, the contract in the assembly decides whether this CLI may run it.
                unreadable = ex.Message.TrimEnd('.');
            }
            catch (InvalidWorkloadException ex)
            {
                damage = ex.Message.TrimEnd('.');
            }
        }

        if (incompatibility is null && damage is null && unreadable is null)
        {
            // The package can change while workload.json is read: decide on the contract it has now, and don't call a
            // check clean that saw two different contracts.
            try
            {
                Version current = reader.ReadContractVersion(entry.PackageRoot);
                if (current != contract)
                {
                    unread = true;
                    incompatibility = compatibility.GetIncompatibility(current);
                }
            }
            catch (DirectoryNotFoundException)
            {
                damage = $"No package folder found at '{entry.PackageRoot}'";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable = ex.Message.TrimEnd('.');
            }
            catch (InvalidWorkloadException ex)
            {
                damage = ex.Message.TrimEnd('.');
            }
        }

        return new PackageCheck(incompatibility, damage, unreadable, unread);
    }

    // Reads the registry again after a check that found damage; null when it hasn't changed or can't be read right now.
    private static async Task<WorkloadRegistrySnapshot?> TryReadChangedSnapshotAsync(WorkloadStore store, WorkloadRegistrySnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            WorkloadRegistrySnapshot current = await store.ReadSnapshotAsync(cancellationToken);
            return string.Equals(current.Fingerprint, snapshot.Fingerprint, StringComparison.Ordinal) ? null : current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The result of <see cref="CheckInstalledPackagesAsync"/>.
    /// </summary>
    /// <param name="Compatible">Entries this CLI may activate.</param>
    /// <param name="Skipped">Every skipped version, for <c>func workload list</c>.</param>
    /// <param name="Warnings">Startup warnings, one per skipped version that no other installed version of its package replaces.</param>
    /// <param name="Clean">Every entry was read, its contract read the same both times, and none was skipped.</param>
    /// <param name="Damaged">A package was missing, damaged, unreadable or being replaced, as an install running in another CLI can leave one for a moment.</param>
    /// <param name="Folders">The folder holding each checked package's versions, with its stamp just before the read that decided that package.</param>
    private sealed record InstalledPackageCheck(IReadOnlyList<WorkloadEntry> Compatible, IReadOnlyList<IncompatibleWorkload> Skipped, IReadOnlyList<StartupWarning> Warnings, bool Clean, bool Damaged, IReadOnlyList<(string PackageDirectory, (DateTime, DateTime)? Stamp)> Folders);

    /// <summary>
    /// What <see cref="CheckPackage"/> read for one package: at most one of a contract outside the range, damage or an unreadable
    /// contract, and whether the read can't vouch for a clean check (a manifest it couldn't read, or a contract that changed).
    /// </summary>
    private sealed record PackageCheck(WorkloadIncompatibility? Incompatibility, string? Damage, string? Unreadable, bool Unread);

    /// <summary>A startup warning, and the command that fixes it when there is one, printed on the next line by itself.</summary>
    private sealed record StartupWarning(string Message, string? Command);

    private static string DescribeFailure(
        string packageId,
        WorkloadReference workload,
        Exception exception,
        string verb,
        WorkloadCompatibilityChecker compatibility,
        List<IncompatibleWorkload> skipped)
    {
        if (WorkloadBinaryMismatch.Find(exception) is not { } mismatch)
        {
            return $"Workload '{packageId}@{workload.Version}' {verb}: {exception.Message}";
        }

        string detail = WorkloadBinaryMismatch.Describe(mismatch);
        skipped.Add(new IncompatibleWorkload(packageId, workload.Version, WorkloadCompatibilityMessages.BinaryMismatchReason(compatibility.CliVersion, detail)));
        return WorkloadCompatibilityMessages.BinaryMismatch(workload, compatibility.CliVersion, detail);
    }

    private static IReadOnlyList<WorkloadEntry> SelectRuntimeCompatibleEntries(
        IReadOnlyList<WorkloadEntry> entries,
        string currentRuntimeIdentifier,
        IInteractionService? interaction)
    {
        List<WorkloadEntry> compatible = [];
        foreach (WorkloadEntry entry in entries)
        {
            if (WorkloadActivation.IsCompatible(entry.RuntimeIdentifier, currentRuntimeIdentifier))
            {
                compatible.Add(entry);
                continue;
            }

            string logicalPackageId = entry.LogicalPackage?.PackageId ?? entry.PackageId;
            interaction?.WriteWarning(
                $"Workload '{logicalPackageId}@{entry.LogicalPackage?.PackageVersion ?? entry.PackageVersion}' targets runtime identifier " +
                $"'{entry.RuntimeIdentifier}', but this machine uses '{currentRuntimeIdentifier}'. " +
                $"Run 'func workload update {logicalPackageId}' to install the matching implementation.");
        }

        return compatible;
    }

    private static IReadOnlyList<ContentWorkloadInfo> CreateContentWorkloads(IReadOnlyList<WorkloadEntry> entries)
    {
        return [.. entries
            .Where(e => e.Kind == WorkloadKind.Content)
            .Select(e =>
            {
                return new ContentWorkloadInfo(
                    e.PackageId,
                    e.PackageVersion,
                    e.Aliases,
                    e.PackageRoot,
                    WorkloadPackageLayout.GetContentRoot(e.PackageRoot, e.RuntimeIdentifier),
                    GetDisplayName(e),
                    e.Description ?? string.Empty);
            })];
    }

    private static string GetDisplayName(WorkloadEntry entry)
        => string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.PackageId : entry.DisplayName;
}
