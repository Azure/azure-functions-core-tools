// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal interface IPythonDependencyManifestEditor
{
    public Task AddReferenceAsync(string outputPath, IFile target, PythonPackageReference reference, CancellationToken cancellationToken);
}

internal sealed class PythonDependencyManifestEditor(PythonDependencyManifestReplacement replacement, IPythonUnixManifestPermissions permissions)
    : IPythonDependencyManifestEditor
{
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    private readonly PythonDependencyManifestReplacement _replacement = replacement ?? throw new ArgumentNullException(nameof(replacement));
    private readonly IPythonUnixManifestPermissions _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));

    public async Task AddReferenceAsync(string outputPath, IFile target, PythonPackageReference reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PythonDependencyManifestTargets.EnsureSafeFile(outputPath, target);
        _permissions.EnsureRegularFile(target);
        using MemoryStream buffer = new();
        await using (Stream input = target.Open(new() { Mode = FileMode.Open, Access = FileAccess.Read, Options = FileOptions.Asynchronous }))
        {
            await input.CopyToAsync(buffer, cancellationToken);
        }

        byte[] bytes = buffer.ToArray();
        bool hasBom = bytes.AsSpan().StartsWith(_utf8.Preamble);
        string original;
        try
        {
            original = _utf8.GetString(bytes.AsSpan(hasBom ? _utf8.Preamble.Length : 0));
        }
        catch (DecoderFallbackException)
        {
            throw new PythonDependencyManifestException("The manifest is not UTF-8.");
        }

        if (original.Contains('\0'))
        {
            throw new PythonDependencyManifestException("The manifest is not a supported UTF-8 text file.");
        }

        string updated = target.Name.Equals(PythonPackageManagerDetector.PyProjectFileName, StringComparison.OrdinalIgnoreCase)
            ? PythonTomlDependencyEditor.AddReference(original, reference)
            : PythonRequirementsDependencyEditor.AddReference(original, reference);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(original, updated, StringComparison.Ordinal))
        {
            Commit(outputPath, target, bytes, null, cancellationToken);
            return;
        }

        if ((target.Attributes & FileAttributes.ReadOnly) != 0)
        {
            throw new UnauthorizedAccessException("The manifest is read-only.");
        }

        IFile staged = target.Directory!.GetFile($".func-{Path.GetRandomFileName()}.tmp");
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        bool stagedCreated = false;
        try
        {
            await using (Stream output = staged.Open(options))
            {
                stagedCreated = true;
                if (hasBom)
                {
                    await output.WriteAsync(_utf8.GetPreamble(), cancellationToken);
                }

                await output.WriteAsync(_utf8.GetBytes(updated), cancellationToken);
            }

            Commit(outputPath, target, bytes, staged, cancellationToken);
        }
        finally
        {
            if (stagedCreated)
            {
                try
                {
                    staged.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort: cleanup must not mask a failed or canceled update.
                }
            }
        }
    }

    private void Commit(string outputPath, IFile target, byte[] snapshot, IFile? staged, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string key = OperatingSystem.IsMacOS() ? target.FullName.Normalize() : target.FullName;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            key = key.ToUpperInvariant();
        }

        string name = "func-python-manifest-" + Convert.ToHexString(SHA256.HashData(_utf8.GetBytes(key)));
        // Commits must serialize across login sessions, including Unix processes with no login runtime directory.
        using Mutex gate = new(initiallyOwned: false, name, new NamedWaitHandleOptions { CurrentUserOnly = false, CurrentSessionOnly = false });
        try
        {
            if (!gate.WaitOne(0))
            {
                throw new PythonDependencyManifestException("Another process is updating this manifest. Retry after it completes.");
            }
        }
        catch (AbandonedMutexException)
        {
            // Ownership was granted. The previous process may have changed the file, so check the snapshot below.
        }

        try
        {
            PythonDependencyManifestTargets.EnsureSafeFile(outputPath, target);
            _permissions.EnsureRegularFile(target);
            using Stream current = target.Open(new() { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read | FileShare.Delete });
            VerifySnapshot(current, snapshot, cancellationToken);
            if (staged is not null)
            {
                _replacement.Replace(staged, target, cancellationToken);
            }
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private static void VerifySnapshot(Stream current, ReadOnlySpan<byte> snapshot, CancellationToken cancellationToken)
    {
        Span<byte> block = stackalloc byte[4096];
        while (!snapshot.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = current.Read(block[..Math.Min(block.Length, snapshot.Length)]);
            if (read == 0 || !snapshot[..read].SequenceEqual(block[..read]))
            {
                throw StaleSnapshot();
            }

            snapshot = snapshot[read..];
        }

        if (current.ReadByte() != -1)
        {
            throw StaleSnapshot();
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static PythonDependencyManifestException StaleSnapshot() =>
        new("The manifest changed while the reference was being prepared. Review the file and retry.");
}
