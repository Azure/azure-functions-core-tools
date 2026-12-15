// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Bundles;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Hosting.FirstRun;
using Azure.Functions.Cli.Profiles;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;

namespace Azure.Functions.Cli.Commands.Setup;

/// <summary>
/// Orchestrates <c>func setup</c>: resolve features, resolve profile scopes, then
/// plan and install dependencies for each scope through focused setup services.
/// </summary>
internal sealed class SetupRunner(
    IInteractionService interaction,
    ISetupFeatureResolver featureResolver,
    ISetupProfileScopeResolver profileScopeResolver,
    ISetupDependencyPlanBuilder dependencyPlanBuilder,
    ISetupDependencyInstaller dependencyInstaller,
    IFirstRunStateStore? firstRunStateStore = null) : ISetupRunner
{
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
    private readonly ISetupFeatureResolver _featureResolver = featureResolver ?? throw new ArgumentNullException(nameof(featureResolver));
    private readonly ISetupProfileScopeResolver _profileScopeResolver = profileScopeResolver ?? throw new ArgumentNullException(nameof(profileScopeResolver));
    private readonly ISetupDependencyPlanBuilder _dependencyPlanBuilder = dependencyPlanBuilder ?? throw new ArgumentNullException(nameof(dependencyPlanBuilder));
    private readonly ISetupDependencyInstaller _dependencyInstaller = dependencyInstaller ?? throw new ArgumentNullException(nameof(dependencyInstaller));
    private readonly IFirstRunStateStore? _firstRunStateStore = firstRunStateStore;

    public async Task<SetupRunResult> RunAsync(SetupCommandOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        SetupRenderer renderer = new(_interaction, options.OutputMode);
        if (options.IncludePrerelease && options.OutputMode != SetupOutputMode.Json)
        {
            _interaction.WriteHint(WorkloadInstallCommand.PrereleasePreviewHint);
        }

        try
        {
            SetupFeaturePlan? featurePlan = await _featureResolver.ResolveFeaturesAsync(options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (featurePlan is null)
            {
                // No stacks were offered to install (every supported stack is
                // already installed). Treat that as a clean no-op, not a failure.
                renderer.SetupSkippedNoSelection();
                cancellationToken.ThrowIfCancellationRequested();
                if (!options.Check)
                {
                    await TryMarkFirstRunCompleteAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return new SetupRunResult(0);
            }

            IReadOnlyList<SetupProfileScope> profileScopes = await _profileScopeResolver.ResolveProfileScopesAsync(options, renderer, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            Dictionary<SetupProfileScope, SetupDependencyPlan>? plans = null;
            if (CanAsk(options))
            {
                plans = [];
                foreach (SetupProfileScope profileScope in profileScopes)
                {
                    plans[profileScope] = await _dependencyPlanBuilder.BuildDependencyPlanAsync(options.WorkingDirectory, featurePlan, profileScope, cancellationToken);
                }

                if (!await ConfirmOlderVersionsAsync(options, plans.Values, cancellationToken))
                {
                    renderer.SetupFailed(WorkloadCompatibilityMessages.Declined);
                    return new SetupRunResult(1);
                }
            }

            renderer.SetupStarted(options, featurePlan, profileScopes);

            int failureCount = 0;
            foreach (SetupProfileScope profileScope in profileScopes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                renderer.ProfileStarted(profileScope);
                cancellationToken.ThrowIfCancellationRequested();

                ProfileSetupOutcome outcome = await RunProfileAsync(options, featurePlan, profileScope, plans?.GetValueOrDefault(profileScope), renderer, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                failureCount += outcome.FailureCount;
                renderer.ProfileCompleted(profileScope, outcome);
                cancellationToken.ThrowIfCancellationRequested();

                if (outcome.FailureCount > 0 && !options.Check)
                {
                    renderer.SetupFailed(failureCount);
                    cancellationToken.ThrowIfCancellationRequested();
                    return new SetupRunResult(1);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (failureCount > 0)
            {
                renderer.SetupFailed(failureCount);
                cancellationToken.ThrowIfCancellationRequested();
                return new SetupRunResult(1);
            }

            renderer.SetupCompleted();
            cancellationToken.ThrowIfCancellationRequested();
            if (!options.Check)
            {
                await TryMarkFirstRunCompleteAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return new SetupRunResult(0);
        }
        catch (WorkloadCatalogException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            renderer.SetupFailed($"Stack discovery is unavailable: {ex.Message}");
            cancellationToken.ThrowIfCancellationRequested();
            return new SetupRunResult(1);
        }
        catch (Exception ex) when (ex is SetupConfigurationException or ProfileConfigurationException or ExtensionBundleConfigurationException or ProjectStackConfigurationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            renderer.SetupFailed(ex.Message);
            cancellationToken.ThrowIfCancellationRequested();
            return new SetupRunResult(1);
        }
    }

    // Ask only when a person is at the console: not with --non-interactive, --yes or --format json, and not for --check,
    // which installs nothing.
    private bool CanAsk(SetupCommandOptions options)
        => !options.NonInteractive && !options.AssumeYes && !options.Check && options.OutputMode != SetupOutputMode.Json && _interaction.IsInteractive;

    // Asks once, before setup installs anything, when it would install older versions because the newest ones need a newer CLI.
    // Nothing is installed while checking; failures are left to the install, which reports them per dependency.
    private async Task<bool> ConfirmOlderVersionsAsync(SetupCommandOptions options, IEnumerable<SetupDependencyPlan> plans, CancellationToken cancellationToken)
    {
        IReadOnlyList<WorkloadFallback> fallbacks = await _interaction.RunWithProgressAsync(
            "Checking workload versions",
            async (_, ct) =>
            {
                List<WorkloadFallback> found = [];
                foreach (SetupDependency dependency in plans.SelectMany(plan => plan.Dependencies))
                {
                    try
                    {
                        if (await _dependencyInstaller.FindFallbackAsync(options, dependency, ct) is { } fallback
                            && !found.Any(f => string.Equals(f.PackageId, fallback.PackageId, StringComparison.OrdinalIgnoreCase) && f.Version == fallback.Version))
                        {
                            found.Add(fallback);
                        }
                    }
                    catch (Exception ex) when (ex is WorkloadCatalogException or WorkloadPackageNotFoundException or InvalidWorkloadException or IOException or HttpRequestException or InvalidOperationException)
                    {
                        // The install reports this dependency's failure.
                    }
                }

                return (IReadOnlyList<WorkloadFallback>)found;
            },
            cancellationToken,
            writeCompletion: false);

        return await WorkloadFallbackPrompt.ConfirmAsync(_interaction, fallbacks, cancellationToken);
    }

    private async Task TryMarkFirstRunCompleteAsync(CancellationToken cancellationToken)
    {
        if (_firstRunStateStore is null)
        {
            return;
        }

        try
        {
            await _firstRunStateStore.MarkCompleteAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Failing to mark the first-run marker after a successful setup
            // is a minor nuisance (the user might see the first-run prompt
            // one more time), not a setup failure. Stay silent.
        }
    }

    private async Task<ProfileSetupOutcome> RunProfileAsync(SetupCommandOptions options, SetupFeaturePlan featurePlan, SetupProfileScope profileScope, SetupDependencyPlan? builtPlan, SetupRenderer renderer, CancellationToken cancellationToken)
    {
        SetupDependencyPlan plan = builtPlan ?? await _dependencyPlanBuilder.BuildDependencyPlanAsync(options.WorkingDirectory, featurePlan, profileScope, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        int failures = 0;

        foreach (SetupDependency dependency in plan.Dependencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            renderer.DependencyDetected(profileScope, dependency);
            cancellationToken.ThrowIfCancellationRequested();
            SetupDependencyResult result = await _dependencyInstaller.EnsureDependencyAsync(options, dependency, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            renderer.DependencyResult(profileScope, dependency, result);
            cancellationToken.ThrowIfCancellationRequested();

            if (result.Status == SetupDependencyStatus.Failed)
            {
                failures++;
                if (!options.Check)
                {
                    return new ProfileSetupOutcome(failures);
                }
            }
        }

        foreach (SetupDependencyResult failure in plan.Failures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            renderer.DependencyResult(profileScope, failure.Dependency, failure);
            cancellationToken.ThrowIfCancellationRequested();
            failures++;
            if (!options.Check)
            {
                return new ProfileSetupOutcome(failures);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new ProfileSetupOutcome(failures);
    }
}
