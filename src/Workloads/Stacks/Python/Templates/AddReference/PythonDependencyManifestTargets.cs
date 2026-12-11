// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using static Azure.Functions.Cli.Workloads.Python.PythonPackageManagerDetector;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal sealed class PythonDependencyManifestTargets(
    IFileSystem fileSystem, PythonPackageManagerDetector detector, IPythonUnixManifestPermissions permissions)
{
    private static readonly StringComparison _pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly PythonPackageManagerDetector _detector = detector ?? throw new ArgumentNullException(nameof(detector));
    private readonly IPythonUnixManifestPermissions _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));

    internal IFile Discover(string outputPath)
    {
        IDirectory root = _fileSystem.GetDirectory(outputPath);
        IFile active = GetActiveManifest(root);
        EnsureSafeFile(root, active);
        return active;
    }

    internal IFile Select(string outputPath, string targetPath)
    {
        IDirectory root = _fileSystem.GetDirectory(outputPath);
        IFile target = _fileSystem.GetFile(targetPath);
        if (!string.Equals(target.Name, RequirementsFileName, _pathComparison)
            && !string.Equals(target.Name, PyProjectFileName, _pathComparison))
        {
            throw new PythonDependencyManifestException($"Expected '{RequirementsFileName}' or '{PyProjectFileName}'.");
        }

        EnsureSafeFile(root, target);
        IFile active = GetActiveManifest(target.Directory!);
        if (!string.Equals(active.Name, target.Name, StringComparison.Ordinal))
        {
            throw new PythonDependencyManifestException($"This project's active dependency manifest is '{active.Name}'. Edit that manifest instead.");
        }

        return target;
    }

    internal static void EnsureSafeFile(string outputPath, IFile target) => EnsureSafeFile(target.FileSystem.GetDirectory(outputPath), target);

    private static void EnsureSafeFile(IDirectory root, IFile target)
    {
        string prefix = Path.EndsInDirectorySeparator(root.FullName) ? root.FullName : root.FullName + Path.DirectorySeparatorChar;
        if (!target.FullName.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new PythonDependencyManifestException("The manifest is outside the template output directory.");
        }

        string[] segments = target.FullName[prefix.Length..].Split(Path.DirectorySeparatorChar);
        IDirectory directory = root;
        foreach (string segment in segments.AsSpan(0, segments.Length - 1))
        {
            directory = directory.GetDirectory(segment);
            RejectLink(directory);
        }

        RejectLink(target);
    }

    private static void RejectLink(IFileSystemEntry entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new PythonDependencyManifestException("The manifest path contains a symbolic link or junction. Use a regular project file.");
        }
    }

    private IFile GetActiveManifest(IDirectory directory)
    {
        (PythonPackageManager? manager, bool workspaceMember) = _detector.Inspect(directory, _permissions.EnsureRegularFile);
        if (workspaceMember)
        {
            throw new PythonDependencyManifestException(
                "The app is a non-root member of a uv workspace. Use an independent uv project or edit the dependencies manually.");
        }

        IFile active = directory.GetFile(manager == PythonPackageManager.Uv ? PyProjectFileName : RequirementsFileName);
        if (!active.Exists)
        {
            throw new PythonDependencyManifestException($"Could not find '{active.Name}'. Create that manifest or declare the dependency manually.");
        }

        return active;
    }
}
