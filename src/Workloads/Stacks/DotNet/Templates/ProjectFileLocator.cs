// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.DotNet.Templates;

/// <summary>
/// Locates MSBuild project files using the configured filesystem.
/// </summary>
internal sealed class ProjectFileLocator(IFileSystem fileSystem) : IProjectFileLocator
{
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    /// <inheritdoc />
    public IReadOnlyList<string> FindProjectFilesAtOrAbove(string startDirectory, IReadOnlySet<string> extensions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startDirectory);
        ArgumentNullException.ThrowIfNull(extensions);

        for (IDirectory? directory = _fileSystem.GetDirectory(Path.GetFullPath(startDirectory));
            directory is not null;
            directory = directory.Parent)
        {
            if (!directory.Exists)
            {
                continue;
            }

            string[] projects = [.. directory.EnumerateFiles("*.*proj")
                .Where(file => extensions.Count == 0 || extensions.Contains(Path.GetExtension(file.Name)))
                .Select(file => file.FullName)
                .Order(StringComparer.Ordinal)];
            if (projects.Length > 0)
            {
                return projects;
            }
        }

        return [];
    }
}
