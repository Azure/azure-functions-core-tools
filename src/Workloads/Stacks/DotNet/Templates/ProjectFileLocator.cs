// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.DotNet.Templates;

/// <summary>
/// Locates MSBuild project files using the start directory's filesystem.
/// </summary>
internal sealed class ProjectFileLocator : IProjectFileLocator
{
    /// <inheritdoc />
    public IReadOnlyList<IFile> FindProjectFilesAtOrAbove(IDirectory startDirectory, IReadOnlySet<string> extensions)
    {
        ArgumentNullException.ThrowIfNull(startDirectory);
        ArgumentNullException.ThrowIfNull(extensions);

        for (IDirectory? directory = startDirectory;
            directory is not null;
            directory = directory.Parent)
        {
            if (!directory.Exists)
            {
                continue;
            }

            IFile[] projects = [.. directory.EnumerateFiles("*.*proj")
                .Where(file => extensions.Count == 0 || extensions.Contains(Path.GetExtension(file.Name)))
                .OrderBy(file => file.FullName, StringComparer.Ordinal)];
            if (projects.Length > 0)
            {
                return projects;
            }
        }

        return [];
    }
}
