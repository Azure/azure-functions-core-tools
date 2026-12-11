// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads;
using Microsoft.Extensions.DependencyInjection;

[assembly: CliWorkload<Azure.Functions.Cli.Workloads.Node.NodeWorkload>()]

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Entry-point for the Node workload. Registers Node-specific project,
/// template selection and template restore services.
/// </summary>
public sealed class NodeWorkload(StackDescriptor descriptor) : Workload
{
    private readonly StackDescriptor _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton(new NodeProjectStack(_descriptor));
        builder.Services.AddSingleton<IProjectStack>(services => services.GetRequiredService<NodeProjectStack>());
        builder.Services.AddSingleton<INpmCliRunner, NpmCliRunner>();
        builder.AddProjectFactory<NodeProjectFactory>();
        builder.AddTemplateComponent<NodeRestorePostActionProcessor>();
    }
}
