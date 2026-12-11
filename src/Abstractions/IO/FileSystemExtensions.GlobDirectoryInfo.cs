// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.FileSystemGlobbing.Abstractions;

namespace Azure.Functions.Cli.IO;

public static partial class FileSystemExtensions
{
    private sealed class GlobDirectoryInfo(IDirectory directory, bool isParentPath = false) : DirectoryInfoBase
    {
        private readonly IDirectory _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        private readonly bool _isParentPath = isParentPath;

        public override string Name => _isParentPath ? ".." : _directory.Name;

        public override string FullName => _directory.FullName;

        public override DirectoryInfoBase? ParentDirectory =>
            _directory.Parent is { } parent ? new GlobDirectoryInfo(parent) : null;

        public override IEnumerable<FileSystemInfoBase> EnumerateFileSystemInfos()
        {
            foreach (IFile file in _directory.EnumerateFiles())
            {
                yield return new GlobFileInfo(file, this);
            }

            foreach (IDirectory childDirectory in _directory.EnumerateDirectories())
            {
                yield return new GlobDirectoryInfo(childDirectory);
            }
        }

        public override DirectoryInfoBase? GetDirectory(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (path == "..")
            {
                // The filesystem root is its own parent, matching shell path resolution.
                return new GlobDirectoryInfo(_directory.Parent ?? _directory, isParentPath: true);
            }

            return new GlobDirectoryInfo(_directory.GetDirectory(path));
        }

        public override FileInfoBase? GetFile(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return new GlobFileInfo(_directory.GetFile(path), this);
        }
    }
}
