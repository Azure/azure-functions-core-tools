// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Commands.Templating;

/// <summary>
/// Keeps template output inside the project folder and out of the CLI-owned <c>.func/</c> folder, for every command
/// that creates files from a template.
/// </summary>
internal static class TemplateOutputGuard
{
    /// <summary>
    /// Describes the first planned file in a template dry-run result that would land outside
    /// <paramref name="projectPath"/> or under its <c>.func/</c> folder. The output directory defaults to the project folder.
    /// </summary>
    /// <remarks>
    /// Reads only the result's planned file changes and touches no files. The engine passes "." and ".." segments
    /// through unresolved, so each planned path is resolved against the output directory first.
    /// </remarks>
    /// <returns>The offending path and why it's refused, or <see langword="null"/> when every planned file is allowed.</returns>
    public static string? DescribeDisallowedOutput(ITemplateCreationResult result, string projectPath, string? outputPath = null)
    {
        foreach (string path in result.CreationEffects?.FileChanges.Select(change => change.TargetRelativePath) ?? [])
        {
            string relativePath = Path.GetRelativePath(projectPath, Path.GetFullPath(path.Replace('\\', '/'), outputPath ?? projectPath));
            if (Path.IsPathRooted(relativePath)
                || relativePath == ".."
                || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                return $"'{path}' outside the project folder";
            }

            string folder = relativePath.Split(Path.DirectorySeparatorChar)[0];
            if (string.Equals(folder, CliConfigurationNames.ProjectConfigFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return $"'{path}' under .func/, which the CLI owns";
            }
        }

        return null;
    }
}
