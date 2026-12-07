// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Common;

/// <summary>
/// Pure filesystem helpers for directory state checks and cleanup.
/// Shared by commands that scaffold into a user-supplied directory
/// (init).
/// </summary>
internal static class DirectoryGuard
{
    /// <summary>
    /// Returns <see langword="true"/> if the directory contains any file or
    /// any subdirectory other than <c>.git</c>.
    /// </summary>
    internal static bool HasNonGitContent(IDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        return directory.EnumerateFiles().Any()
            || directory.EnumerateDirectories()
                .Any(d => !string.Equals(d.Name, ".git", StringComparison.Ordinal));
    }

    /// <summary>
    /// Deletes all files and subdirectories in <paramref name="directory"/>
    /// except a <c>.git</c> file or directory. Clears read-only attributes before deletion.
    /// </summary>
    internal static void ClearExceptGit(IDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        foreach (IFile file in directory.EnumerateFiles())
        {
            if (string.Equals(file.Name, ".git", StringComparison.Ordinal))
            {
                continue;
            }

            file.Attributes = FileAttributes.Normal;
            file.Delete();
        }

        foreach (IDirectory dir in directory.EnumerateDirectories())
        {
            if (string.Equals(dir.Name, ".git", StringComparison.Ordinal))
            {
                continue;
            }

            ClearReadOnlyRecursive(dir);
            dir.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Clears read-only attributes from all files in a directory tree so
    /// the directory can be deleted. Useful for git clone artifacts.
    /// </summary>
    internal static void ClearReadOnlyRecursive(IDirectory directory)
    {
        foreach (IFile file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                file.Attributes = FileAttributes.Normal;
            }
        }
    }

    /// <summary>
    /// Attempts to delete a directory and all contents. Clears read-only
    /// attributes first. Swallows exceptions for best-effort cleanup.
    /// </summary>
    internal static void TryDelete(IDirectory directory)
    {
        try
        {
            if (directory.Exists)
            {
                ClearReadOnlyRecursive(directory);
                directory.Delete(recursive: true);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup — caller decided this failure is acceptable.
        }
    }
}
