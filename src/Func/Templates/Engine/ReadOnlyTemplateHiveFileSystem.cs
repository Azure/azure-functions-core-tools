// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Forwards template engine reads while preventing physical changes inside the template hive.
/// </summary>
/// <param name="fileSystem">The underlying file system.</param>
/// <param name="hivePath">The root of the template hive.</param>
internal sealed class ReadOnlyTemplateHiveFileSystem(IPhysicalFileSystem fileSystem, string hivePath) : IPhysicalFileSystem
{
    private readonly IPhysicalFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly string _hivePath = Path.GetFullPath(
        !string.IsNullOrWhiteSpace(hivePath) ? hivePath : throw new ArgumentException("Supply the template hive path.", nameof(hivePath)));

    public bool DirectoryExists(string directory) => _fileSystem.DirectoryExists(directory);
    public bool FileExists(string file) => _fileSystem.FileExists(file);
    public string GetCurrentDirectory() => _fileSystem.GetCurrentDirectory();
    public IEnumerable<string> EnumerateFileSystemEntries(string directoryName, string pattern, SearchOption searchOption)
        => _fileSystem.EnumerateFileSystemEntries(directoryName, pattern, searchOption);
    public string ReadAllText(string path) => _fileSystem.ReadAllText(path);
    public byte[] ReadAllBytes(string path) => _fileSystem.ReadAllBytes(path);
    public IEnumerable<string> EnumerateDirectories(string path, string pattern, SearchOption searchOption)
        => _fileSystem.EnumerateDirectories(path, pattern, searchOption);
    public IEnumerable<string> EnumerateFiles(string path, string pattern, SearchOption searchOption)
        => _fileSystem.EnumerateFiles(path, pattern, searchOption);
    public Stream OpenRead(string path) => _fileSystem.OpenRead(path);
    public FileAttributes GetFileAttributes(string file) => _fileSystem.GetFileAttributes(file);
    public IDisposable WatchFileChanges(string filePath, FileSystemEventHandler fileChanged)
        => _fileSystem.WatchFileChanges(filePath, fileChanged);
    public DateTime GetLastWriteTimeUtc(string file) => _fileSystem.GetLastWriteTimeUtc(file);
    public string PathRelativeTo(string target, string relativeTo) => _fileSystem.PathRelativeTo(target, relativeTo);

    public Stream CreateFile(string path)
    {
        ThrowIfHiveMutation(path);
        return _fileSystem.CreateFile(path);
    }

    public void CreateDirectory(string path)
    {
        if (IsInsideHive(path))
        {
            if (_fileSystem.DirectoryExists(path))
            {
                return;
            }

            ThrowIfHiveMutation(path);
        }

        _fileSystem.CreateDirectory(path);
    }

    public void FileCopy(string sourcePath, string targetPath, bool overwrite)
    {
        ThrowIfHiveMutation(targetPath);
        _fileSystem.FileCopy(sourcePath, targetPath, overwrite);
    }

    public void DirectoryDelete(string path, bool recursive)
    {
        ThrowIfHiveMutation(path);
        _fileSystem.DirectoryDelete(path, recursive);
    }

    public void WriteAllText(string path, string value)
    {
        ThrowIfHiveMutation(path);
        _fileSystem.WriteAllText(path, value);
    }

    public void FileDelete(string path)
    {
        ThrowIfHiveMutation(path);
        _fileSystem.FileDelete(path);
    }

    public void SetFileAttributes(string file, FileAttributes attributes)
    {
        ThrowIfHiveMutation(file);
        _fileSystem.SetFileAttributes(file, attributes);
    }

    public void SetLastWriteTimeUtc(string file, DateTime lastWriteTimeUtc)
    {
        ThrowIfHiveMutation(file);
        _fileSystem.SetLastWriteTimeUtc(file, lastWriteTimeUtc);
    }

    private bool IsInsideHive(string path)
    {
        string relativePath = Path.GetRelativePath(_hivePath, Path.GetFullPath(path));
        return relativePath == "."
            || (!Path.IsPathRooted(relativePath)
                && relativePath != ".."
                && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private void ThrowIfHiveMutation(string path)
    {
        if (IsInsideHive(path))
        {
            throw new InvalidOperationException(
                $"The template engine attempted to modify the template hive during an update check: '{path}'.");
        }
    }
}
