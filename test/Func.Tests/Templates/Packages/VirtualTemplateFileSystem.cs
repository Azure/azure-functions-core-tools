// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Tests.IO;
using Microsoft.Extensions.FileProviders;
using NSubstitute;
using IFileSystem = Azure.Functions.Cli.Common.IFileSystem;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

/// <summary>
/// Gives the installer and template engine a shared in-memory filesystem with no disk backing.
/// </summary>
internal sealed class VirtualTemplateFileSystem(string home) : IFileSystem
{
    public VirtualTemplateFileSystem()
        : this(Path.GetFullPath($"virtual-template-home-{Guid.NewGuid():N}"))
    {
    }

    public string Home { get; } = home;

    public InMemoryFileSystem FileSystem { get; } = new();

    /// <summary>
    /// Gets paths whose deletion fails as if another process held them open.
    /// </summary>
    public HashSet<string> LockedFiles { get; } = [];

    public bool FileExists(string path) => FileSystem.FileExists(path);

    public bool DirectoryExists(string path) => FileSystem.DirectoryExists(path);

    public void CreateDirectory(string path) => FileSystem.GetDirectory(path).Create();

    public DateTime GetLastWriteTimeUtc(string path) => DirectoryExists(path)
        ? FileSystem.GetDirectory(path).LastWriteTimeUtc
        : FileSystem.GetFile(path).LastWriteTimeUtc;

    public Task<string?> ReadAllTextIfExistsAsync(string path, CancellationToken cancellationToken)
        => FileSystem.GetFile(path).ReadAllTextIfExistsAsync(cancellationToken);

    public Stream? OpenReadIfExists(string path) => FileSystem.GetFile(path).OpenReadIfExists();

    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return FileSystem.GetFile(path).EnsureDirectory().WriteAllTextAsync(contents, cancellationToken);
    }

    public Task SaveStreamToFileAsync(string filePath, Stream content, CancellationToken cancellationToken)
        => FileSystem.GetFile(filePath).WriteAsync(content, cancellationToken);

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false)
        => FileSystem.GetFile(sourcePath).MoveTo(destinationPath, overwrite);

    public void CopyFile(string sourcePath, string destinationPath)
        => FileSystem.GetFile(sourcePath).CopyTo(destinationPath, overwrite: true);

    public void DeleteFile(string path)
    {
        if (LockedFiles.Contains(path))
        {
            throw new IOException($"The process cannot access the file '{path}' because it is being used by another process.");
        }

        FileSystem.GetFile(path).Delete();
    }

    public Task DeleteFileIfExistsAsync(string path)
    {
        if (FileExists(path))
        {
            DeleteFile(path);
        }

        return Task.CompletedTask;
    }

    public TempDirectory CreateTempDirectory() => CreateTempDirectory(Home);

    public TempDirectory CreateTempDirectory(string parentDirectory)
    {
        string path = Path.Combine(parentDirectory, Path.GetRandomFileName());
        CreateDirectory(path);
        return new(path, this);
    }

    public void DeleteDirectory(string path) => FileSystem.GetDirectory(path).Delete(recursive: true);

    public IReadOnlyList<string> GetFiles(string directoryPath)
        => [.. FileSystem.GetDirectory(directoryPath).EnumerateFiles("*", SearchOption.AllDirectories).Select(file => file.FullName)];

    public IFileInfo GetFileInfo(string path)
    {
        var info = Substitute.For<IFileInfo>();
        info.PhysicalPath.Returns(path);
        info.Exists.Returns(_ => FileExists(path));
        info.LastModified.Returns(_ => new DateTimeOffset(GetLastWriteTimeUtc(path)));
        return info;
    }

    public void CopyDirectory(string sourcePath, string destinationPath) => throw new NotSupportedException();

    public string? ResolveFinalLinkTarget(string path) => throw new NotSupportedException();

    public void ExtractZip(string zipPath, string destinationDirectory) => throw new NotSupportedException();

    public void ExtractTarGz(string tarGzPath, string destinationDirectory) => throw new NotSupportedException();

    public Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken) => throw new NotSupportedException();
}
