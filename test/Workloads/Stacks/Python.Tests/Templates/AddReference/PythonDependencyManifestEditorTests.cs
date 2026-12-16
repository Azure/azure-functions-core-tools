// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Workloads.Python.Templates.AddReference;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.Extensions;

namespace Azure.Functions.Cli.Workloads.Python.Tests.Templates.AddReference;

public sealed class PythonDependencyManifestEditorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "python-edit-" + Guid.NewGuid().ToString("N"));
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly IDirectory _directory = Substitute.For<IDirectory>();
    private readonly IFile _target = Substitute.For<IFile>();
    private readonly IPythonUnixManifestPermissions _permissions = Substitute.For<IPythonUnixManifestPermissions>();
    private readonly PythonDependencyManifestEditor _editor;

    public PythonDependencyManifestEditorTests()
    {
        Directory.CreateDirectory(_root);
        _directory.FullName.Returns(_root);
        _directory.FileSystem.Returns(_fileSystem);
        _fileSystem.GetDirectory(_root).Returns(_directory);
        _target.Name.Returns("requirements.txt");
        _target.FullName.Returns(Path.Combine(_root, "requirements.txt"));
        _target.Directory.Returns(_directory);
        _target.FileSystem.Returns(_fileSystem);
        _target.Exists.Returns(_ => File.Exists(_target.FullName));
        _target.Attributes.Returns(_ => File.GetAttributes(_target.FullName));
        _target.Open(Arg.Any<FileStreamOptions>()).Returns(call => new FileStream(_target.FullName, call.Arg<FileStreamOptions>()));
        _directory.GetFile(Arg.Any<string>()).Returns(call => CreateStagingFile(call.Arg<string>()));
        _editor = new(new(_permissions), _permissions);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(false, "\n")]
    [InlineData(true, "\r\n")]
    public async Task AddReferenceAsync_PreservesExistingBytes(bool bom, string newline)
    {
        UTF8Encoding encoding = new(bom);
        string content = $"# Crème{newline}azure-functions";
        File.WriteAllText(_target.FullName, content, encoding);

        await _editor.AddReferenceAsync(_root, _target, new("httpx", "==1.0"), TestContext.Current.CancellationToken);

        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes(content + newline + "httpx==1.0" + newline)];
        File.ReadAllBytes(_target.FullName).Should().Equal(expected);
        Directory.GetFiles(_root).Should().Equal(_target.FullName);
    }

    [Fact]
    public async Task AddReferenceAsync_CancellationDuringStaging_PreservesManifestAndRemovesStage()
    {
        const string Original = "azure-functions\n";
        File.WriteAllText(_target.FullName, Original);
        using CancellationTokenSource cancellation = new();
        _directory.GetFile(Arg.Any<string>()).Returns(call => CreateStagingFile(call.Arg<string>(), cancellation.Cancel));

        Func<Task> act = () => _editor.AddReferenceAsync(_root, _target, new("httpx", ""), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllText(_target.FullName).Should().Be(Original);
        Directory.GetFiles(_root).Should().Equal(_target.FullName);
    }

    [Fact]
    public async Task AddReferenceAsync_WriteFails_PreservesManifestAndRemovesStage()
    {
        const string Original = "azure-functions\n";
        File.WriteAllText(_target.FullName, Original);
        _directory.GetFile(Arg.Any<string>()).Returns(call =>
            CreateStagingFile(call.Arg<string>(), () => throw new IOException("Unable to write the staged manifest.")));
        CancellationToken token = TestContext.Current.CancellationToken;

        Func<Task> act = () => _editor.AddReferenceAsync(_root, _target, new("httpx", ""), token);

        await act.Should().ThrowAsync<IOException>();
        File.ReadAllText(_target.FullName).Should().Be(Original);
        Directory.GetFiles(_root).Should().Equal(_target.FullName);
    }

    [Theory]
    [InlineData("azure-functions\nnumpy\n")]
    [InlineData("django\n")]
    [InlineData("")]
    public async Task AddReferenceAsync_ConcurrentEditIsNotOverwritten(string current)
    {
        File.WriteAllText(_target.FullName, "azure-functions\n");
        _directory.GetFile(Arg.Any<string>()).Returns(call =>
            CreateStagingFile(call.Arg<string>(), () => File.WriteAllText(_target.FullName, current)));
        CancellationToken token = TestContext.Current.CancellationToken;

        Func<Task> act = () => _editor.AddReferenceAsync(_root, _target, new("httpx", ""), token);

        await act.Should().ThrowAsync<PythonDependencyManifestException>().WithMessage("*changed*retry*");
        File.ReadAllText(_target.FullName).Should().Be(current);
        Directory.GetFiles(_root).Should().Equal(_target.FullName);
    }

    [Fact]
    public async Task AddReferenceAsync_UnpreservableUnixPermissionsLeaveOriginalUntouched()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions are checked on Unix only.");
        const string Original = "azure-functions\n";
        File.WriteAllText(_target.FullName, Original);
        _permissions.When(permissions => permissions.EnsureCanReplace(_target, Arg.Any<IFile>()))
            .Throw(new PythonDependencyManifestException("Cannot preserve the manifest's permissions."));
        CancellationToken token = TestContext.Current.CancellationToken;

        Func<Task> act = () => _editor.AddReferenceAsync(_root, _target, new("httpx", ""), token);

        await act.Should().ThrowAsync<PythonDependencyManifestException>().WithMessage("*permissions*");
        File.ReadAllText(_target.FullName).Should().Be(Original);
        Directory.GetFiles(_root).Should().Equal(_target.FullName);
    }

    [Fact]
    public async Task AddReferenceAsync_NonRegularFile_IsRejectedBeforeOpening()
    {
        File.WriteAllText(_target.FullName, string.Empty);
        _permissions.When(permissions => permissions.EnsureRegularFile(_target))
            .Throw(new PythonDependencyManifestException("This is not a regular file."));

        Func<Task> act = () => _editor.AddReferenceAsync(_root, _target, new("httpx", ""), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PythonDependencyManifestException>().WithMessage("*not a regular file*");
        _ = _target.DidNotReceiveWithAnyArgs().Open(default(FileStreamOptions)!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplaceWindows_OriginalMovedDuringFailedReplacement_RecoversOrReportsBackup(bool canRecover)
    {
        const string Original = "azure-functions\n";
        File.WriteAllText(_target.FullName, Original);
        IFile staged = CreateStagingFile("staged.tmp");
        File.WriteAllText(staged.FullName, "azure-functions\nhttpx\n");
        string? backupPath = null;
        PythonDependencyManifestReplacement replacement = new(_permissions, (_, target, backup) =>
        {
            backupPath = backup.FullName;
            File.Move(target.FullName, backup.FullName);
            if (!canRecover)
            {
                backup.Configure().MoveTo(target.FullName, overwrite: false).Throws(new IOException("Unable to recover the backup."));
            }

            throw new IOException("Unable to replace the manifest.");
        });

        Action act = () => replacement.ReplaceWindows(staged, _target, TestContext.Current.CancellationToken);

        if (canRecover)
        {
            act.Should().Throw<IOException>().WithMessage("Unable to replace the manifest.");
            File.ReadAllText(_target.FullName).Should().Be(Original);
            File.Exists(backupPath).Should().BeFalse();
        }
        else
        {
            act.Should().Throw<PythonDependencyManifestException>().WithMessage($"*Recover the original from '{backupPath}'*");
            File.Exists(_target.FullName).Should().BeFalse();
            File.ReadAllText(backupPath!).Should().Be(Original);
        }
    }

    private IFile CreateStagingFile(string filename, Action? write = null)
    {
        string path = Path.Combine(_root, filename);
        IFile file = Substitute.For<IFile>();
        file.FullName.Returns(path);
        file.Exists.Returns(_ => File.Exists(path));
        file.Open(Arg.Any<FileStreamOptions>()).Returns(call => write is null
            ? new FileStream(path, call.Arg<FileStreamOptions>())
            : new InterceptedWriteStream(path, call.Arg<FileStreamOptions>(), write));
        file.When(staged => staged.Delete()).Do(_ => File.Delete(path));
        file.MoveTo(_target.FullName, Arg.Any<bool>()).Returns(call =>
        {
            File.Move(path, _target.FullName, overwrite: call.Arg<bool>());
            return _target;
        });
        return file;
    }

    private sealed class InterceptedWriteStream(string path, FileStreamOptions options, Action write) : FileStream(path, options)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            write();
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
