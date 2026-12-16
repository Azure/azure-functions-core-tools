// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.IO;

/// <summary>
/// Provides file system access directly through <see cref="System.IO"/>.
/// </summary>
internal sealed partial class SystemFileSystem : IFileSystem
{
    /// <inheritdoc />
    public IDirectory CurrentDirectory => GetDirectory(Environment.CurrentDirectory);

    /// <inheritdoc />
    public IDirectory TempDirectory => GetDirectory(Path.GetTempPath());

    /// <inheritdoc />
    public IFile GetFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new SystemFile(this, Path.GetFullPath(path));
    }

    /// <inheritdoc />
    public IDirectory GetDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new SystemDirectory(this, Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
    }
}
