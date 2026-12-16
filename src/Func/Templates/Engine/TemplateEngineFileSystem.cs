// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using EnginePhysicalFileSystem = Microsoft.TemplateEngine.Utils.PhysicalFileSystem;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Exposes a CLI <see cref="IFileSystem"/> to the template engine, so template creation and post actions share one
/// file system.
/// </summary>
/// <param name="fileSystem">The CLI file system to forward engine operations to.</param>
internal sealed class TemplateEngineFileSystem(IFileSystem fileSystem) : IPhysicalFileSystem
{
    // Only used for path arithmetic, which keeps relative paths identical to the engine's own implementation.
    private static readonly EnginePhysicalFileSystem _pathCalculator = new();

    /// <summary>
    /// Gets the CLI file system that backs the engine operations.
    /// </summary>
    public IFileSystem FileSystem { get; } = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public bool DirectoryExists(string directory) => FileSystem.GetDirectory(directory).Exists;

    public bool FileExists(string file) => FileSystem.GetFile(file).Exists;

    public Stream CreateFile(string path) => FileSystem.GetFile(path).Create();

    public void CreateDirectory(string path) => FileSystem.GetDirectory(path).Create();

    public string GetCurrentDirectory() => FileSystem.CurrentDirectory.FullName;

    public IEnumerable<string> EnumerateFileSystemEntries(string directoryName, string pattern, SearchOption searchOption)
        => EnumerateDirectories(directoryName, pattern, searchOption).Concat(EnumerateFiles(directoryName, pattern, searchOption));

    public IEnumerable<string> EnumerateDirectories(string path, string pattern, SearchOption searchOption)
        => FileSystem.GetDirectory(path).EnumerateDirectories(pattern, searchOption).Select(directory => directory.FullName);

    public IEnumerable<string> EnumerateFiles(string path, string pattern, SearchOption searchOption)
        => FileSystem.GetDirectory(path).EnumerateFiles(pattern, searchOption).Select(file => file.FullName);

    public void FileCopy(string sourcePath, string targetPath, bool overwrite)
        => FileSystem.GetFile(sourcePath).CopyTo(targetPath, overwrite);

    public void DirectoryDelete(string path, bool recursive) => FileSystem.GetDirectory(path).Delete(recursive);

    public string ReadAllText(string path)
    {
        using StreamReader reader = new(FileSystem.GetFile(path).OpenRead());
        return reader.ReadToEnd();
    }

    public byte[] ReadAllBytes(string path)
    {
        using Stream stream = FileSystem.GetFile(path).OpenRead();
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public void WriteAllText(string path, string value)
    {
        using Stream stream = FileSystem.GetFile(path).Open(new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
        });
        using StreamWriter writer = new(stream, leaveOpen: true);
        writer.Write(value);
    }

    public Stream OpenRead(string path) => FileSystem.GetFile(path).OpenRead();

    public void FileDelete(string path) => FileSystem.GetFile(path).Delete();

    public FileAttributes GetFileAttributes(string file) => GetEntry(file).Attributes;

    public void SetFileAttributes(string file, FileAttributes attributes) => GetEntry(file).Attributes = attributes;

    public DateTime GetLastWriteTimeUtc(string file) => GetEntry(file).LastWriteTimeUtc;

    public void SetLastWriteTimeUtc(string file, DateTime lastWriteTimeUtc) => GetEntry(file).LastWriteTimeUtc = lastWriteTimeUtc;

    public string PathRelativeTo(string target, string relativeTo) => _pathCalculator.PathRelativeTo(target, relativeTo);

    // The CLI runs one command and exits, so engine settings never need to be reloaded after a change.
    public IDisposable WatchFileChanges(string filePath, FileSystemEventHandler fileChanged) => NoOpDisposable.Instance;

    // Engine callers pass files and directories to the same members, as File.GetAttributes accepts both.
    private IFileSystemEntry GetEntry(string path)
        => FileSystem.GetDirectory(path) is { Exists: true } directory ? directory : FileSystem.GetFile(path);

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();

        public void Dispose()
        {
        }
    }
}
