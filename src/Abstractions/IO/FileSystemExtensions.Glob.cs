// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.FileSystemGlobbing;

namespace Azure.Functions.Cli.IO;

public static partial class FileSystemExtensions
{
    extension(IDirectory directory)
    {
        /// <summary>
        /// Finds files matching a glob pattern, such as <c>**/*.json</c>, relative to this directory.
        /// </summary>
        /// <remarks>
        /// Patterns use <c>/</c> as the separator and match case-insensitively. Leading
        /// <c>..</c> segments can match files
        /// outside this directory; callers that require containment must filter the results.
        /// </remarks>
        /// <param name="pattern">The glob pattern to include.</param>
        /// <returns>The matching files.</returns>
        /// <exception cref="ArgumentException">
        /// <paramref name="pattern"/> is <see langword="null"/>, empty, or whitespace.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        public IEnumerable<IFile> Glob(string pattern)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
            return directory.Glob([pattern]);
        }

        /// <summary>
        /// Finds files matching any <paramref name="include"/> glob and no
        /// <paramref name="exclude"/> glob, relative to this directory.
        /// </summary>
        /// <remarks>
        /// Patterns use <c>/</c> as the separator and match case-insensitively. Leading
        /// <c>..</c> segments can match files
        /// outside this directory; callers that require containment must filter the results.
        /// </remarks>
        /// <param name="include">The glob patterns to include.</param>
        /// <param name="exclude">The glob patterns to exclude.</param>
        /// <returns>The matching files.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="include"/> is <see langword="null"/>.</exception>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        public IEnumerable<IFile> Glob(IEnumerable<string> include, IEnumerable<string>? exclude = null)
        {
            ArgumentNullException.ThrowIfNull(include);

            Matcher matcher = new();
            matcher.AddIncludePatterns(include);
            if (exclude is not null)
            {
                matcher.AddExcludePatterns(exclude);
            }

            return matcher.Execute(new GlobDirectoryInfo(directory)).Files.Select(m => directory.GetFile(m.Path));
        }
    }
}
