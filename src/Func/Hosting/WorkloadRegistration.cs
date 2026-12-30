// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Telemetry;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Invocation;
using Azure.Functions.Cli.Workloads.Loading;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.DependencyInjection;
using NuGet.Packaging;
using NuGet.Versioning;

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
        var registryLock = new FileWorkloadRegistryLock(paths, StartupRecoveryWait, TimeSpan.FromMilliseconds(100));
        var replacer = new WorkloadDirectoryReplacer(paths, registryLock);

        await replacer.RecoverInterruptedAsync(cancellationToken);

        IReadOnlyList<WorkloadEntry> allEntries = await store.GetWorkloadsAsync(cancellationToken);
        if (allEntries.Any(entry => HasLivePurgeRecord(replacer, entry)))
        {
            HashSet<string> unrecovered = [with(StringComparer.Ordinal)];
            try
            {
                allEntries = await registryLock.RunAsync(async () =>
                {
                    IReadOnlyList<WorkloadEntry> registered = await store.GetWorkloadsAsync(cancellationToken);
                    foreach (WorkloadEntry entry in registered)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!HasLivePurgeRecord(replacer, entry))
                        {
                            continue;
                        }

                        try
                        {
                            if (replacer.GetLivePurgeRetirement(entry.PackageRoot) is { } retired)
                            {
                                replacer.RestoreLivePurgeRetirement(entry.PackageRoot, retired);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // The retry markers stay, so a later run or purge can finish what this one couldn't.
                            unrecovered.Add(entry.PackageRoot);
                            WarnUnrecovered(interaction, entry, ex.Message);
                        }
                    }

                    return registered;
                }, cancellationToken);
            }
            catch (WorkloadBusyException)
            {
                foreach (WorkloadEntry entry in allEntries.Where(entry => HasLivePurgeRecord(replacer, entry)))
                {
                    unrecovered.Add(entry.PackageRoot);
                    WarnUnrecovered(interaction, entry, "Another Azure Functions CLI process is changing workloads.");
                }
            }

            allEntries = [.. allEntries.Where(entry => !unrecovered.Contains(entry.PackageRoot))];
        }

        IReadOnlyList<WorkloadEntry> compatibleEntries = SelectRuntimeCompatibleEntries(
            allEntries,
            runtimeIdentifierProvider.Current,
            interaction);
        IReadOnlyList<WorkloadEntry> liveEntries = WorkloadActivation.SelectLiveRuntimeEntries(compatibleEntries);
        IReadOnlyList<ContentWorkloadInfo> contentWorkloads = CreateContentWorkloads(compatibleEntries);

        var runtimeWorkloads = new List<RuntimeWorkloadInfo>(liveEntries.Count);
        foreach (WorkloadEntry entry in liveEntries)
        {
            // Load per-entry so one failure becomes a warning instead of aborting discovery for the rest.
            if (await LoadAsync(loader, replacer, entry, interaction, cancellationToken) is { } loaded)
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
                // still needs `azfunc workload uninstall` to remove it.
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

    private static bool HasLivePurgeRecord(WorkloadDirectoryReplacer replacer, WorkloadEntry entry)
        => !string.IsNullOrEmpty(entry.PackageId)
            && PackageIdValidator.IsValidPackageId(entry.PackageId)
            && NuGetVersion.TryParse(entry.PackageVersion, out _)
            && replacer.HasLivePurgeRecord(entry.PackageRoot);

    private static void WarnUnrecovered(IInteractionService interaction, WorkloadEntry entry, string reason)
        => interaction.WriteWarning(
            $"Workload '{entry.PackageId}@{entry.PackageVersion}' was not loaded because an interrupted uninstall could not be undone: "
            + $"{reason} Close any process that may be using its files, then retry.");

    /// <summary>
    /// Loads one workload, retrying once after another process finishes replacing its directory.
    /// </summary>
    /// <returns>The loaded workload, or <c>null</c> after writing a warning when it can't be loaded.</returns>
    internal static async Task<RuntimeWorkloadInfo?> LoadAsync(IWorkloadLoader loader, WorkloadDirectoryReplacer replacer,
        WorkloadEntry entry, IInteractionService interaction, CancellationToken cancellationToken)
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

                interaction.WriteWarning(
                    $"Workload '{entry.PackageId}@{entry.PackageVersion}' could not be loaded: {ex.Message}");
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
                $"Run '{Constants.CliName} workload update {logicalPackageId}' to install the matching implementation.");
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
