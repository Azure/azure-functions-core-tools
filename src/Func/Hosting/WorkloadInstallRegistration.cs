// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli.Hosting;

/// <summary>
/// Wires the install pipeline (<see cref="IWorkloadInstaller"/>) into DI.
/// Requires <see cref="WorkloadStorageRegistration.AddWorkloadStorage"/> to
/// be registered first.
/// </summary>
internal static class WorkloadInstallRegistration
{
    public static IServiceCollection AddWorkloadInstaller(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<WorkloadRidPackageSelector>();
        services.AddSingleton<IWorkloadPackageInspector, WorkloadPackageInspector>();
        services.AddSingleton<IWorkloadPackageSource, WorkloadPackageSource>();
        services.AddSingleton<IWorkloadPackageTrust, WorkloadPackageTrust>();
        services.AddSingleton<IWorkloadDeploymentService, WorkloadDeploymentService>();
        services.AddSingleton<WorkloadInstaller>();
        services.AddSingleton<IWorkloadInstaller>(sp => new LeasingWorkloadInstaller(
            sp.GetRequiredService<WorkloadInstaller>(), sp.GetRequiredService<IWorkloadUsageLeases>(), sp.GetRequiredService<IWorkloadStore>()));

        return services;
    }
}
