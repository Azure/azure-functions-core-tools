// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using static Azure.Functions.Cli.Projects.ProjectCreationResults;

namespace Azure.Functions.Cli.Workloads.Java;

/// <summary>
/// Creates Java Functions projects from Java-specific fingerprints
/// (Maven <c>pom.xml</c>, Gradle build scripts, or a <c>src/main/java</c> tree).
/// </summary>
internal sealed class JavaProjectFactory(JavaProjectStack stack, IFileSystem fileSystem) : IFunctionsProjectFactory
{
    private readonly JavaProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));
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

        string? reason = TryGetReason(workingDirectory);
        if (reason is null)
        {
            return Task.FromResult(NotCreated("no Java project fingerprint found"));
        }

        FunctionsProject project = new JavaFunctionsProject(context.WorkingDirectory, _stack, _fileSystem);
        return Task.FromResult(Created(project, reason));
    }

    private static string? TryGetReason(IDirectory workingDirectory)
    {
        // Maven manifest: strongest and most common signal for Java Functions.
        if (workingDirectory.GetFile("pom.xml").Exists)
        {
            return "found pom.xml";
        }

        // Gradle build scripts (Groovy or Kotlin DSL).
        string? gradle = FirstExisting(workingDirectory, "build.gradle", "build.gradle.kts");
        if (gradle is not null)
        {
            return $"found {gradle}";
        }

        // Fallback: a conventional Java source tree.
        if (workingDirectory.GetDirectory(Path.Combine("src", "main", "java")).Exists)
        {
            return "found src/main/java";
        }

        return null;
    }

    private static string? FirstExisting(IDirectory directory, params string[] fileNames)
    {
        foreach (string name in fileNames)
        {
            if (directory.GetFile(name).Exists)
            {
                return name;
            }
        }

        return null;
    }
}
