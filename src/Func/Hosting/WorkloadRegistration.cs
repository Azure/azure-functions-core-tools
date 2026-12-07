// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Telemetry;
using Azure.Functions.Cli.Workloads;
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
/// the process. Content-only entries are added to the provider inventory;
/// meta entries are skipped.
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
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(interaction);

        // The activity name doubles as the metric scope: WorkloadBootMetricListener
        // translates the stop event into cli.workload.boot_duration with the
        // same count tag and, on failure, the same error.type tag.
        using Activity? activity = CliTelemetry.Trace.StartWorkloadBootActivity();
        try
        {
            int loadedCount = await RegisterCoreAsync(services, paths, interaction, cancellationToken);
            activity?.SetTag(TelemetryConventions.CliWorkloadCount, loadedCount);
        }
        catch (Exception ex)
        {
            activity?.Fail(ex);
            throw;
        }
    }

    private static async Task<int> RegisterCoreAsync(
        IServiceCollection services,
        WorkloadPathsOptions paths,
        IInteractionService interaction,
        CancellationToken cancellationToken)
    {
        var store = new WorkloadStore(paths);
        var runtimeIdentifierProvider = new WorkloadRuntimeIdentifierProvider();
        var loader = new WorkloadLoader(runtimeIdentifierProvider);
        IWorkloadUsageLeases usageLeases = GetOrAddUsageLeases(services);

        IReadOnlyList<WorkloadEntry> allEntries = await ReadAndLeaseAsync(store, usageLeases, interaction, cancellationToken);
        IReadOnlyList<WorkloadEntry> compatibleEntries = SelectRuntimeCompatibleEntries(
            allEntries,
            runtimeIdentifierProvider.Current,
            interaction);
        IReadOnlyList<WorkloadEntry> liveEntries = WorkloadActivation.SelectLiveRuntimeEntries(compatibleEntries);
        IReadOnlyList<ContentWorkloadInfo> contentWorkloads = CreateContentWorkloads(compatibleEntries);

        var runtimeWorkloads = new List<RuntimeWorkloadInfo>(liveEntries.Count);
        foreach (WorkloadEntry entry in liveEntries)
        {
            try
            {
                // Load per-entry so one failure becomes a warning instead of
                // aborting discovery for the rest.
                IReadOnlyList<RuntimeWorkloadInfo> loaded = loader.Load([entry]);
                runtimeWorkloads.Add(loaded[0]);
            }
            catch (Exception ex)
            {
                interaction.WriteWarning(
                    $"Workload '{entry.PackageId}@{entry.PackageVersion}' could not be loaded: {ex.Message}");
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
                interaction.WriteWarning(
                    $"Workload '{workload.PackageId}@{workload.PackageVersion}' failed to initialize: {ex.Message}");
            }

            foreach (ServiceDescriptor registration in services.Where(IsProjectStack).Except(existingStacks))
            {
                stackOwners[registration] = workload;
            }
        }

        // DI resolves IEnumerable<IProjectStack> in registration order. Read the final order without
        // activating factories early or replacing registrations and changing their lifetimes.
        services.AddSingleton(_ => new ProjectStackRegistrationOwners(
            [.. services.Where(IsProjectStack).Select(stackOwners.GetValueOrDefault)]));
        return runtimeWorkloads.Count;
    }

    private enum LeaseOutcome
    {
        Leased,
        Missing,
        Busy,
    }

    private static bool IsProjectStack(ServiceDescriptor registration) => !registration.IsKeyedService && registration.ServiceType == typeof(IProjectStack);

    // Reuses the lease holder registered by AddWorkloadStorage so leases taken here and by later installs live as long as the host.
    private static IWorkloadUsageLeases GetOrAddUsageLeases(IServiceCollection services)
    {
        var registered = services
            .LastOrDefault(descriptor => descriptor.ServiceType == typeof(IWorkloadUsageLeases) && !descriptor.IsKeyedService)
            ?.ImplementationInstance as IWorkloadUsageLeases;
        if (registered is not null)
        {
            return registered;
        }

        var created = new FileWorkloadUsageLeases();
        services.AddSingleton<IWorkloadUsageLeases>(created);
        return created;
    }

    // Leases every installed payload this process may use, then reads the registry again: another process can replace a
    // payload and reuse its directory before the lease is taken, so only the second read describes what was leased.
    private static async Task<IReadOnlyList<WorkloadEntry>> ReadAndLeaseAsync(
        WorkloadStore store, IWorkloadUsageLeases usageLeases, IInteractionService interaction, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; ; attempt++)
        {
            HashSet<string> leased = [with(StringComparer.OrdinalIgnoreCase)];
            bool busy = false;
            foreach (WorkloadEntry entry in (await store.GetWorkloadsAsync(cancellationToken)).Where(HasPayload))
            {
                LeaseOutcome outcome = await TryLeaseAsync(usageLeases, entry.PackageRoot, cancellationToken);
                busy |= outcome == LeaseOutcome.Busy;
                if (outcome == LeaseOutcome.Leased)
                {
                    leased.Add(Path.GetFullPath(entry.PackageRoot));
                }
            }

            IReadOnlyList<WorkloadEntry> confirmed = await store.GetWorkloadsAsync(cancellationToken);

            // A payload that is missing is a broken install, which loading reports; any other unleased payload is being
            // changed by another process, and loading it would let that process move it.
            WorkloadEntry[] unprotected = [.. confirmed.Where(entry => HasPayload(entry)
                && !leased.Contains(Path.GetFullPath(entry.PackageRoot))
                && Directory.Exists(entry.PackageRoot))];
            if (!busy && unprotected.Length == 0)
            {
                return confirmed;
            }

            if (attempt == maxAttempts)
            {
                foreach (WorkloadEntry entry in unprotected)
                {
                    interaction.WriteWarning(
                        $"Workload '{entry.PackageId}@{entry.PackageVersion}' was not loaded because another Azure Functions CLI process is changing it. Run the command again.");
                }

                return [.. confirmed.Except(unprotected)];
            }
        }
    }

    private static bool HasPayload(WorkloadEntry entry)
        => entry.Kind is WorkloadKind.Workload or WorkloadKind.Content && !string.IsNullOrWhiteSpace(entry.PackageRoot);

    private static async Task<LeaseOutcome> TryLeaseAsync(IWorkloadUsageLeases usageLeases, string installDirectory, CancellationToken cancellationToken)
    {
        try
        {
            return await usageLeases.AcquireAsync(installDirectory, cancellationToken) ? LeaseOutcome.Leased : LeaseOutcome.Missing;
        }
        catch (WorkloadBusyException)
        {
            return LeaseOutcome.Busy;
        }
    }

    private static IReadOnlyList<WorkloadEntry> SelectRuntimeCompatibleEntries(
        IReadOnlyList<WorkloadEntry> entries,
        string currentRuntimeIdentifier,
        IInteractionService interaction)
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
            interaction.WriteWarning(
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
