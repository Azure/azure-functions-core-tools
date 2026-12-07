// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.IO;
using static Azure.Functions.Cli.Projects.ProjectCreationResults;

namespace Azure.Functions.Cli.Workloads.DotNet;

/// <summary>
/// Creates .NET Functions projects from .NET-specific fingerprints.
/// Recognizes both source directories (containing a project file) and
/// pre-built output directories (containing host.json, worker.config.json, and .azurefunctions).
/// </summary>
internal sealed class DotNetProjectFactory(
    IDotnetCliRunner dotnetCli,
    DotNetProjectStack stack,
    IFileSystem fileSystem) : IFunctionsProjectFactory
{
    private readonly DotNetProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));
    private readonly IDotnetCliRunner _dotnetCli = dotnetCli ?? throw new ArgumentNullException(nameof(dotnetCli));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public Task<ProjectCreationResult> TryCreateProjectAsync(ProjectCreationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        IDirectory workingDirectory = context.WorkingDirectory;
        if (!workingDirectory.Exists)
        {
            return Task.FromResult(NotCreated("directory does not exist"));
        }

        var projectFiles = workingDirectory
            .EnumerateFiles("*.*proj", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetExtension(f.Name) is ".csproj" or ".fsproj")
            .ToList();

        if (projectFiles.Count > 1)
        {
            return Task.FromResult(NotCreated("multiple .NET project files found; cannot determine which to use"));
        }

        if (projectFiles.Count == 1)
        {
            IFile projectFile = projectFiles[0];
            FunctionsProject project = new DotNetSourceProject(
                context.WorkingDirectory, projectFile.FullName, _dotnetCli, _stack, _fileSystem);
            return Task.FromResult(Created(project, $"found {projectFile.Name}"));
        }

        // No project file — check for pre-built output directory.
        if (IsOutputDirectory(workingDirectory))
        {
            FunctionsProject project = new DotNetOutputProject(context.WorkingDirectory, _stack);
            return Task.FromResult(Created(project, "found .NET build output (host.json, worker.config.json, .azurefunctions)"));
        }

        return Task.FromResult(NotCreated("no .NET project file or build output found"));
    }

    /// <summary>
    /// Detects a pre-built .NET output directory by the presence of host.json, worker.config.json, and a .azurefunctions directory.
    /// </summary>
    private static bool IsOutputDirectory(IDirectory directory)
    {
        bool hasHostJson = directory.GetFile("host.json").Exists;
        bool hasWorkerConfig = directory.GetFile("worker.config.json").Exists;
        bool hasAzureFunctions = directory.GetDirectory(".azurefunctions").Exists;

        return hasHostJson && hasWorkerConfig && hasAzureFunctions;
    }
}
