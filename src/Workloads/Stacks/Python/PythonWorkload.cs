// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Python.Templates.AddReference;
using Microsoft.Extensions.DependencyInjection;

[assembly: CliWorkload<Azure.Functions.Cli.Workloads.Python.PythonWorkload>()]

namespace Azure.Functions.Cli.Workloads.Python;

/// <summary>
/// Entry-point for the Python workload. Registers Python-specific
/// stack metadata and project factory.
/// </summary>
public sealed class PythonWorkload(StackDescriptor descriptor) : Workload
{
    private readonly PythonPackageManagerDetector _detector = new();

    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PythonProjectStack stack = new(descriptor, _detector);
        builder.Services.AddSingleton(stack);
        builder.Services.AddSingleton<IProjectStack>(stack);
        builder.Services.AddSingleton(_detector);
        builder.Services.AddSingleton<PythonDependencyManifestTargets>();
        builder.Services.AddSingleton<IPythonUnixManifestPermissions, PythonUnixManifestPermissions>();
        builder.Services.AddSingleton<PythonDependencyManifestReplacement>();
        builder.Services.AddSingleton<IPythonDependencyManifestEditor, PythonDependencyManifestEditor>();
        builder.Services.AddSingleton<UvLocator>();
        builder.Services.AddSingleton<PythonProcessRunner>();
        builder.Services.AddSingleton<PythonSupportedVersions>();
        builder.Services.AddSingleton<IUvSyncRunner, UvSyncRunner>();
        builder.AddProjectFactory<PythonProjectFactory>();
        builder.AddTemplateComponent<PythonRestorePostActionProcessor>();
        builder.AddTemplateComponent<PythonAddReferencePostActionProcessor>();
    }
}
