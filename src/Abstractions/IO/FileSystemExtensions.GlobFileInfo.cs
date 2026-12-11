// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.FileSystemGlobbing.Abstractions;

namespace Azure.Functions.Cli.IO;

public static partial class FileSystemExtensions
{
    private sealed class GlobFileInfo(IFile file, GlobDirectoryInfo parent) : FileInfoBase
    {
        private readonly IFile _file = file ?? throw new ArgumentNullException(nameof(file));
        private readonly GlobDirectoryInfo _parent = parent ?? throw new ArgumentNullException(nameof(parent));

        public override string Name => _file.Name;

        public override string FullName => _file.FullName;

        public override DirectoryInfoBase ParentDirectory => _parent;
    }
}
