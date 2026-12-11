// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal sealed class PythonDependencyManifestReplacement(
    IPythonUnixManifestPermissions permissions, Action<IFile, IFile, IFile> replaceWindowsFile)
{
    private readonly IPythonUnixManifestPermissions _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    private readonly Action<IFile, IFile, IFile> _replaceWindowsFile =
        replaceWindowsFile ?? throw new ArgumentNullException(nameof(replaceWindowsFile));

    public PythonDependencyManifestReplacement(IPythonUnixManifestPermissions permissions)
        : this(permissions, (staged, target, backup) => File.Replace(staged.FullName, target.FullName, backup.FullName))
    {
    }

    internal void Replace(IFile staged, IFile target, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            ReplaceWindows(staged, target, cancellationToken);
        }
        else
        {
            _permissions.EnsureCanReplace(target, staged);
            UnixFileMode mode = target.UnixFileMode;
            staged.UnixFileMode = mode;
            if (staged.UnixFileMode != mode)
            {
                throw new PythonDependencyManifestException("The manifest's Unix access permissions could not be preserved. Edit the file manually.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            staged.MoveTo(target.FullName, overwrite: true);
        }
    }

    internal void ReplaceWindows(IFile staged, IFile target, CancellationToken cancellationToken)
    {
        IFile backup = target.Directory!.GetFile($".func-{Path.GetRandomFileName()}.backup");
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _replaceWindowsFile(staged, target, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (backup.Exists)
            {
                RecoverBackup(target, backup);
            }

            throw;
        }

        try
        {
            backup.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the manifest edit committed, and the original remains available in the backup.
        }
    }

    private static void RecoverBackup(IFile target, IFile backup)
    {
        if (target.Exists)
        {
            throw RetainedBackup(backup);
        }

        try
        {
            backup.MoveTo(target.FullName, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw RetainedBackup(backup);
        }
    }

    private static PythonDependencyManifestException RetainedBackup(IFile backup) =>
        new($"Could not restore the manifest automatically. Recover the original from '{backup.FullName}'.");
}
