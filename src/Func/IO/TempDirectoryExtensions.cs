// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.IO;

internal static class TempDirectoryExtensions
{
    extension(IFileSystem fileSystem)
    {
        /// <summary>
        /// Gets the directory for temporary files.
        /// </summary>
        /// <returns>The system temporary directory.</returns>
        internal IDirectory GetTempDirectory()
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            return fileSystem.GetDirectory(Path.GetTempPath());
        }

        /// <summary>
        /// Creates a uniquely named temporary directory.
        /// </summary>
        /// <param name="prefix">An optional prefix for the directory name.</param>
        /// <returns>The created directory, which is deleted when disposed.</returns>
        internal TempDirectory CreateTempDirectory(string? prefix = null)
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            return fileSystem.GetTempDirectory().CreateTempSubDirectory(prefix);
        }
    }

    extension(IDirectory directory)
    {
        /// <summary>
        /// Creates a uniquely named subdirectory, creating this directory first if needed.
        /// </summary>
        /// <param name="prefix">An optional prefix for the subdirectory name.</param>
        /// <returns>The created directory, which is deleted when disposed.</returns>
        /// <exception cref="ArgumentException"><paramref name="prefix"/> contains characters that are not valid in a file name.</exception>
        internal TempDirectory CreateTempSubDirectory(string? prefix = null)
        {
            ArgumentNullException.ThrowIfNull(directory);
            if (prefix?.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("The prefix contains characters that are not valid in a file name.", nameof(prefix));
            }

            directory.Create();
            IDirectory candidate;
            do
            {
                candidate = directory.GetDirectory(prefix + Path.GetRandomFileName());
            }
            while (candidate.Exists);

            candidate.Create();
            return new TempDirectory(candidate);
        }
    }
}
