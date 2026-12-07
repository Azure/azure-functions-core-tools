// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Commands;

internal sealed record CommandDirectory
{
    public CommandDirectory(IDirectory directory, bool wasExplicit, string? originalPath = null)
    {
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        WasExplicit = wasExplicit;
        OriginalPath = originalPath;
    }

    public IDirectory Directory { get; }

    public bool WasExplicit { get; }

    public string? OriginalPath { get; }

    public bool Exists => Directory.Exists;

    public string DisplayPath => OriginalPath ?? Directory.FullName;

    public static CommandDirectory FromCurrentDirectory(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return new(fileSystem.CurrentDirectory, wasExplicit: false);
    }

    public static CommandDirectory FromExplicitPath(string path, IFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(fileSystem);
        return new(fileSystem.GetDirectory(path), wasExplicit: true, originalPath: path);
    }
}
