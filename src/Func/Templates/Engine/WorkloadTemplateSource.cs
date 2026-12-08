// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Supplies template roots declared by the runtime workloads loaded at startup.
/// </summary>
internal sealed class WorkloadTemplateSource(IWorkloadProvider workloadProvider, IFileSystem fileSystem)
    : IWorkloadTemplateSource
{
    private readonly IWorkloadProvider _workloadProvider = workloadProvider
        ?? throw new ArgumentNullException(nameof(workloadProvider));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    /// <inheritdoc />
    public Task<IReadOnlyList<WorkloadTemplateRoot>> GetRootsAsync(CancellationToken cancellation = default)
    {
        List<WorkloadTemplateRoot> roots = [];
        foreach (RuntimeWorkloadInfo workload in _workloadProvider.GetRuntimeWorkloads())
        {
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(workload.TemplateRoot))
            {
                continue;
            }

            IDirectory templateRoot = _fileSystem.GetDirectory(workload.TemplateRoot);
            if (!templateRoot.Exists)
            {
                // TODO: Report a diagnostic for the missing template root when --verbose is set.
                continue;
            }

            roots.Add(new WorkloadTemplateRoot(
                workload.TemplateRoot,
                workload.PackageId,
                workload.PackageVersion,
                GetLastChangeTime(workload, templateRoot)));
        }

        return Task.FromResult<IReadOnlyList<WorkloadTemplateRoot>>(roots);
    }

    // Local builds can reuse a version, so include workload.json to trigger a template rescan on reinstall.
    private DateTime GetLastChangeTime(RuntimeWorkloadInfo workload, IDirectory templateRoot)
    {
        DateTime lastChange = templateRoot.LastWriteTimeUtc;
        IFile metadata = _fileSystem.GetDirectory(workload.InstallDirectory)
            .GetFile(WorkloadMetadataReader.MetadataFileName);
        if (metadata.Exists && metadata.LastWriteTimeUtc > lastChange)
        {
            lastChange = metadata.LastWriteTimeUtc;
        }

        return lastChange;
    }
}
