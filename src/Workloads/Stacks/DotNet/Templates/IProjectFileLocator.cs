// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.DotNet.Templates;

/// <summary>
/// Locates MSBuild project files on disk.
/// </summary>
internal interface IProjectFileLocator
{
    /// <summary>
    /// Finds <c>*.*proj</c> files in the nearest directory containing them, starting at
    /// <paramref name="startDirectory"/> and walking up.
    /// </summary>
    /// <param name="startDirectory">The directory to start searching from.</param>
    /// <param name="extensions">Allowed extensions including the leading dot, or empty to allow any.</param>
    /// <returns>Project files from a single directory, sorted ordinally by full path; empty when none are found.</returns>
    public IReadOnlyList<IFile> FindProjectFilesAtOrAbove(IDirectory startDirectory, IReadOnlySet<string> extensions);
}
