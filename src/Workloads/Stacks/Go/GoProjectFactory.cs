// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;
using static Azure.Functions.Cli.Projects.ProjectCreationResults;

namespace Azure.Functions.Cli.Workloads.Go;

/// <summary>
/// Creates Go Functions projects from Go-specific fingerprints.
/// </summary>
internal sealed class GoProjectFactory(GoProjectStack stack) : IFunctionsProjectFactory
{
    private readonly GoProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));

    public Task<ProjectCreationResult> TryCreateProjectAsync(ProjectCreationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        DirectoryInfo workingDirectory = new(context.WorkingDirectory.FullName);
        if (!workingDirectory.Exists)
        {
            return Task.FromResult(NotCreated("directory does not exist"));
        }

        string? reason = TryGetReason(workingDirectory);
        if (reason is null)
        {
            return Task.FromResult(NotCreated("no Go project fingerprint found"));
        }

        FunctionsProject project = new GoFunctionsProject(context.WorkingDirectory, _stack);
        return Task.FromResult(Created(project, reason));
    }

    private static string? TryGetReason(DirectoryInfo workingDirectory)
    {
        if (File.Exists(Path.Combine(workingDirectory.FullName, "go.mod")))
        {
            return "found go.mod";
        }

        if (Directory.EnumerateFiles(workingDirectory.FullName, "*.go", SearchOption.TopDirectoryOnly).Any())
        {
            return "found *.go file";
        }

        return null;
    }
}
