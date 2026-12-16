// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Commands.Start.Initialization;

/// <summary>
/// Installs the resolved host workload. When the version is the newest available rather than a user pin and it requires a
/// newer CLI, the newest older version this CLI can use (within the profile range) is installed instead.
/// </summary>
internal sealed class InstallHostWorkloadInitializationStep(
    IWorkloadInstaller installer,
    string? packageId,
    string hostVersion,
    bool allowOlderCompatible = false,
    VersionRange? allowedRange = null) : FuncStartInitializationStep
{
    public const string StepId = "install_host_workload";

    private readonly IWorkloadInstaller _installer = installer ?? throw new ArgumentNullException(nameof(installer));
    private readonly string _packageId = string.IsNullOrWhiteSpace(packageId) ? HostWorkloadPackage.PackageId : packageId;

    private readonly NuGetVersion _hostVersion = NuGetVersion.TryParse(hostVersion, out NuGetVersion? parsedHostVersion)
        ? parsedHostVersion
        : throw new ArgumentException("Host version must be a valid NuGet version.", nameof(hostVersion));

    public override string Id => StepId;

    public override string Title => "Install host workload";

    public override string Detail => $"Azure Functions host {_hostVersion.ToNormalizedString()}";

    public override StartInitializationDisplayKind DisplayKind => StartInitializationDisplayKind.Progress;

    public override async Task<StartInitializationStepResult> ExecuteAsync(
        StartInitializationStepContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        await context.ReportProgressAsync(0, "Installing host workload", cancellationToken);

        WorkloadInstallResult result;
        try
        {
            result = await _installer.InstallFromCatalogAsync(
                _packageId,
                _hostVersion,
                source: null,
                includePrerelease: null,
                exact: true,
                force: false,
                progress: null,
                cancellationToken: cancellationToken);
        }
        catch (IncompatibleWorkloadException ex) when (allowOlderCompatible)
        {
            result = await InstallOlderCompatibleAsync(ex, cancellationToken);
        }
        catch (WorkloadPackageNotFoundException ex)
        {
            throw CreateUserError(ex);
        }
        catch (AmbiguousPackageMatchException ex)
        {
            throw CreateUserError(ex);
        }
        catch (InvalidWorkloadException ex)
        {
            throw CreateUserError(ex);
        }
        catch (FileNotFoundException ex)
        {
            throw CreateUserError(ex);
        }
        catch (InvalidOperationException ex)
        {
            string message = $"{ex.Message} Run 'func workload install {HostWorkloadPackage.PackageId} --exact --force' to repair the install.";
            throw new GracefulException(message, isUserError: true, verboseMessage: ex.ToString());
        }

        context.State.HostVersion = result.Entry.PackageVersion;
        context.State.HostWorkload = CreateContentWorkloadInfo(result.Entry);
        string completionMessage = result.AlreadyInstalled
            ? $"Host {result.Entry.PackageVersion} already installed"
            : $"Installed host {result.Entry.PackageVersion}";
        if (result.SkippedIncompatibleVersion is { } skipped)
        {
            completionMessage = skipped;
        }

        // TODO: progress reporting here should show the download progress.
        // update this once the installer supports download progress reporting.
        await context.ReportProgressAsync(100, completionMessage, cancellationToken);

        return StartInitializationStepResult.Completed(completionMessage);
    }

    private async Task<WorkloadInstallResult> InstallOlderCompatibleAsync(IncompatibleWorkloadException newestFailure, CancellationToken cancellationToken)
    {
        try
        {
            // The candidates already leave out prereleases unless they're enabled, so the range check matches the first resolution.
            return await _installer.InstallOlderCompatibleAsync(
                _packageId, _hostVersion, v => allowedRange is null || WorkloadVersionRanges.SatisfiesRange(allowedRange, v, includePrerelease: true), newestFailure, source: null, includePrerelease: null, force: false, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidWorkloadException or WorkloadPackageNotFoundException or AmbiguousPackageMatchException or FileNotFoundException)
        {
            throw CreateUserError(ex);
        }
    }
    private static GracefulException CreateUserError(Exception exception)
        => new(exception.Message, isUserError: true, verboseMessage: exception.ToString());

    private static ContentWorkloadInfo CreateContentWorkloadInfo(WorkloadEntry entry)
    {
        string installDirectory = entry.PackageRoot;
        return new ContentWorkloadInfo(
            entry.PackageId,
            entry.PackageVersion,
            entry.Aliases,
            installDirectory,
            WorkloadPackageLayout.GetContentRoot(installDirectory, entry.RuntimeIdentifier),
            string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.PackageId : entry.DisplayName,
            entry.Description ?? string.Empty);
    }
}
