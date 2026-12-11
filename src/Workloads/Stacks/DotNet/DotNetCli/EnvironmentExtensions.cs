// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;

namespace Azure.Functions.Cli.Workloads.DotNet;

internal static class EnvironmentExtensions
{
    extension(Environment)
    {
        internal static bool TryResolveExecutable(string executableName, [NotNullWhen(true)] out string? resolvedPath)
            => TryResolveExecutable(executableName, Environment.GetEnvironmentVariable("PATH"), File.Exists, out resolvedPath);

        internal static bool TryResolveExecutable(
            string executableName, string? path, Func<string, bool> fileExists, [NotNullWhen(true)] out string? resolvedPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(executableName);
            ArgumentNullException.ThrowIfNull(fileExists);

            if (Path.IsPathFullyQualified(executableName))
            {
                string candidate = Path.GetFullPath(executableName);
                resolvedPath = fileExists(candidate) ? candidate : null;
                return resolvedPath is not null;
            }

            resolvedPath = null;
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            foreach (string entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string directory = entry.Trim('"');
                if (!Path.IsPathFullyQualified(directory))
                {
                    continue;
                }

                string candidate = Path.Combine(directory, executableName);
                if (fileExists(candidate))
                {
                    resolvedPath = candidate;
                    return true;
                }
            }

            return false;
        }
    }
}
