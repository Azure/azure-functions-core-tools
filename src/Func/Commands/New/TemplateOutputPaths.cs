// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Resolves the planned file paths a template reports, which are relative to the template's output directory.
/// </summary>
internal static class TemplateOutputPaths
{
    /// <summary>
    /// Resolves <paramref name="targetRelativePath"/> against <paramref name="outputPath"/>.
    /// </summary>
    /// <remarks>
    /// The engine passes "." and ".." segments and either separator through unresolved, so they are normalized here.
    /// </remarks>
    public static string GetFullPath(string targetRelativePath, string outputPath)
        => Path.GetFullPath(targetRelativePath.Replace('\\', '/'), outputPath);

    /// <summary>
    /// Formats <paramref name="targetRelativePath"/> for display relative to <paramref name="baseDirectory"/>, the user's
    /// current directory.
    /// </summary>
    public static string ToDisplayPath(string targetRelativePath, string outputPath, string baseDirectory)
    {
        string fullPath = GetFullPath(targetRelativePath, outputPath);
        return Path.GetRelativePath(baseDirectory, fullPath);
    }
}
