// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.FileProviders;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Utils;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

/// <summary>
/// Gives the installer and template engine a shared in-memory filesystem with no disk backing.
/// </summary>
internal sealed class VirtualTemplateFileSystem(string home) : InMemoryFileSystem(home, Substitute.For<IPhysicalFileSystem>()), IFileSystem
{
    public VirtualTemplateFileSystem()
        : this(Path.GetFullPath($"virtual-template-home-{Guid.NewGuid():N}"))
    {
    }

    public string Home { get; } = home;

    public Task<string?> ReadAllTextIfExistsAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(FileExists(path) ? ReadAllText(path) : null);
    }

    public Stream? OpenReadIfExists(string path) => FileExists(path) ? OpenRead(path) : null;

    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAllText(path, contents);
        return Task.CompletedTask;
    }

    public async Task SaveStreamToFileAsync(string filePath, Stream content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var file = CreateFile(filePath);
        await content.CopyToAsync(file, cancellationToken);
    }

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false)
    {
        FileCopy(sourcePath, destinationPath, overwrite);
        FileDelete(sourcePath);
    }

    public void CopyFile(string sourcePath, string destinationPath) => FileCopy(sourcePath, destinationPath, overwrite: true);

    public void DeleteFile(string path) => FileDelete(path);

    public Task DeleteFileIfExistsAsync(string path)
    {
        if (FileExists(path))
        {
            FileDelete(path);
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

    public void DeleteDirectory(string path) => DirectoryDelete(path, recursive: true);

    public IReadOnlyList<string> GetFiles(string directoryPath) => [.. EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories)];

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
