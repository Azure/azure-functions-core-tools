// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.TestHelpers.Common.IO;
using Azure.Functions.Cli.Update;
using Microsoft.Extensions.Options;
using NSubstitute;
using CliIO = global::Azure.Functions.Cli.IO;
using IFileSystem = global::Azure.Functions.Cli.IO.IFileSystem;

namespace Azure.Functions.Cli.Tests.Update;

public sealed class InstallationMetadataReaderTests
{
    private static readonly string _baseDirectory =
        Path.GetFullPath(Path.Combine("fake", "install")) + Path.DirectorySeparatorChar;
    private static readonly string _metadataPath =
        Path.Combine(_baseDirectory, InstallationMetadataReader.MetadataFileName);
    private static readonly byte[] _invalidUtf8 = [0xC3, 0x28];

    [Theory]
    [InlineData("in-place", (int)InstallationUpdatePolicy.InPlace)]
    [InlineData("external", (int)InstallationUpdatePolicy.External)]
    public async Task ReadAsync_ValidMetadata_ReturnsPolicy(string policy, int expectedPolicy)
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        SetMetadata(fileSystem, ValidJson(policy));

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        metadata.UpdatePolicy.Should().Be((InstallationUpdatePolicy)expectedPolicy);
    }

    [Fact]
    public async Task ReadAsync_ValidMetadata_ReadsFromApplicationBaseDirectory()
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        CancellationToken cancellationToken = CancellationToken.None;
        SetMetadata(fileSystem, ValidJson("in-place"));

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(cancellationToken);

        // Assert
        metadata.UpdatePolicy.Should().Be(InstallationUpdatePolicy.InPlace);
    }

    [Fact]
    public async Task ReadAsync_ProcessPathIsSymlink_ReadsMetadataNextToLinkTarget()
    {
        // Arrange
        string linkPath = Path.GetFullPath(Path.Combine("fake", "links", "func.exe"));
        string targetDirectory = Path.GetFullPath(Path.Combine("fake", "packages", "func"));
        string targetMetadataPath = Path.Combine(targetDirectory, InstallationMetadataReader.MetadataFileName);
        InMemoryFileSystem fileSystem = CreateFileSystem();
        string targetPath = Path.Combine(targetDirectory, "func.exe");
        CliIO.IFile link = Substitute.For<CliIO.IFile>();
        link.ResolveFinalLinkTarget().Returns(fileSystem.GetFile(targetPath));
        IFileSystem fileSystemWithLink = Substitute.For<IFileSystem>();
        fileSystemWithLink.GetFile(Arg.Any<string>()).Returns(call => fileSystem.GetFile(call.Arg<string>()));
        fileSystemWithLink.GetFile(linkPath).Returns(link);
        fileSystem.AddFile(targetMetadataPath, ValidJson("external"));
        InstallationMetadataReader reader = CreateReader(fileSystemWithLink, linkPath);

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        metadata.UpdatePolicy.Should().Be(InstallationUpdatePolicy.External);
        metadata.ExecutablePath.Should().Be(targetPath);
        link.Received(1).ResolveFinalLinkTarget();
        fileSystemWithLink.DidNotReceive().GetFile(_metadataPath);
    }

    [Fact]
    public async Task ReadAsync_ProcessPathLinkCannotBeResolved_PropagatesIOException()
    {
        // Arrange
        string linkPath = Path.GetFullPath(Path.Combine("fake", "links", "func.exe"));
        InMemoryFileSystem fileSystem = CreateFileSystem();
        CliIO.IFile link = Substitute.For<CliIO.IFile>();
        link.ResolveFinalLinkTarget().Returns<CliIO.IFile?>(_ => throw new IOException("broken link"));
        IFileSystem fileSystemWithLink = Substitute.For<IFileSystem>();
        fileSystemWithLink.GetFile(Arg.Any<string>()).Returns(call => fileSystem.GetFile(call.Arg<string>()));
        fileSystemWithLink.GetFile(linkPath).Returns(link);
        InstallationMetadataReader reader = CreateReader(fileSystemWithLink, linkPath);

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<IOException>().WithMessage("*broken link*");
        fileSystemWithLink.DidNotReceive().GetFile(_metadataPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("func.exe")]
    public async Task ReadAsync_ProcessPathNotFullyQualified_ReadsFromApplicationBaseDirectory(string processPath)
    {
        // Arrange
        InMemoryFileSystem fileSystem = CreateFileSystem();
        SetMetadata(fileSystem, ValidJson("in-place"));
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions { BaseDirectory = _baseDirectory, ProcessPath = processPath }));

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        metadata.UpdatePolicy.Should().Be(InstallationUpdatePolicy.InPlace);
        metadata.ExecutablePath.Should().Be(processPath);
    }

    [Fact]
    public async Task ReadAsync_DefaultEnvironmentOptions_ReadsFromAppContextBaseDirectory()
    {
        // Arrange
        InMemoryFileSystem fileSystem = CreateFileSystem();
        string metadataPath = Path.Combine(AppContext.BaseDirectory, InstallationMetadataReader.MetadataFileName);
        fileSystem.AddFile(metadataPath, ValidJson("in-place"));
        if (Environment.ProcessPath is { Length: > 0 } processPath)
        {
            fileSystem.AddEmptyFile(processPath);
        }
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions()));

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        metadata.UpdatePolicy.Should().Be(InstallationUpdatePolicy.InPlace);
    }

    [Fact]
    public async Task ReadAsync_ValidMetadataAtLimit_ReturnsMetadata()
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        string json = ValidJson("in-place");
        string paddedJson = json.PadRight(InstallationMetadataReader.MaximumMetadataByteCount);
        Encoding.UTF8.GetByteCount(paddedJson).Should().Be(InstallationMetadataReader.MaximumMetadataByteCount);
        SetMetadata(fileSystem, paddedJson);

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        metadata.Should().Be(new InstallationMetadata(InstallationUpdatePolicy.InPlace, Path.Combine(_baseDirectory, "func.exe")));
    }

    [Fact]
    public async Task ReadAsync_MissingFile_ThrowsFileNotFoundException()
    {
        // Arrange
        (InstallationMetadataReader reader, _) = CreateReader();

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        FileNotFoundException exception = (await act.Should().ThrowAsync<FileNotFoundException>()).Which;
        exception.FileName.Should().Be(_metadataPath);
        exception.Message.Should().Contain("Could not determine the update policy");
        exception.Message.Should().Contain(Constants.DocsUrl);
    }

    [Fact]
    public async Task ReadAsync_OversizedFile_ThrowsInstallationMetadataTooLargeException()
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        fileSystem.AddFile(_metadataPath, new byte[InstallationMetadataReader.MaximumMetadataByteCount + 1]);

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        InstallationMetadataTooLargeException exception =
            (await act.Should().ThrowAsync<InstallationMetadataTooLargeException>()).Which;
        exception.InnerException.Should().BeOfType<InvalidDataException>();
    }

    [Theory]
    [MemberData(nameof(InvalidJsonPayloads))]
    public async Task ReadAsync_InvalidJson_ThrowsInvalidInstallationMetadataException(byte[] payload)
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        fileSystem.AddFile(_metadataPath, payload);

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        InvalidInstallationMetadataException exception =
            (await act.Should().ThrowAsync<InvalidInstallationMetadataException>()).Which;
        exception.InnerException.Should().BeAssignableTo<System.Text.Json.JsonException>();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"updatePolicy":"in-place"}""")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"updatePolicy":"in-place","future":true}""")]
    [InlineData("""{"schemaVersion":2,"schemaVersion":1,"updatePolicy":"in-place"}""")]
    [InlineData("""{"schemaVersion":1,"updatePolicy":"external","updatePolicy":"in-place"}""")]
    [InlineData("null")]
    public async Task ReadAsync_MissingOrUnknownProperty_ThrowsInvalidInstallationMetadataException(string json)
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        SetMetadata(fileSystem, json);

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidInstallationMetadataException>();
    }

    [Fact]
    public async Task ReadAsync_UnsupportedSchema_ThrowsUnsupportedInstallationMetadataSchemaException()
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        SetMetadata(fileSystem, """{"schemaVersion":2,"updatePolicy":"in-place"}""");

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<UnsupportedInstallationMetadataSchemaException>();
    }

    [Fact]
    public async Task ReadAsync_UnsupportedSchemaWithUnknownProperty_ThrowsUnsupportedInstallationMetadataSchemaException()
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        SetMetadata(fileSystem, """{"schemaVersion":2,"newField":1}""");

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<UnsupportedInstallationMetadataSchemaException>();
    }

    [Fact]
    public async Task ReadAsync_UnknownUpdatePolicy_ThrowsInvalidInstallationMetadataException()
    {
        // Arrange
        (InstallationMetadataReader reader, InMemoryFileSystem fileSystem) = CreateReader();
        SetMetadata(fileSystem, ValidJson("managed"));

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidInstallationMetadataException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("func")]
    public async Task ReadAsync_InvalidApplicationBaseDirectory_ThrowsInvalidOperationException(string baseDirectory)
    {
        // Arrange
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions { BaseDirectory = baseDirectory, ProcessPath = string.Empty }));

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        fileSystem.DidNotReceive().GetFile(Arg.Any<string>());
    }

    [Fact]
    public async Task ReadAsync_MetadataAccessDenied_PropagatesUnauthorizedAccessException()
    {
        // Arrange
        InMemoryFileSystem fileSystem = CreateFileSystem();
        fileSystem.AddEmptyFile(Path.Combine(_baseDirectory, "func.exe"));
        CliIO.IFile metadataFile = Substitute.For<CliIO.IFile>();
        metadataFile.Open(Arg.Any<FileStreamOptions>())
            .Returns<Stream>(_ => throw new UnauthorizedAccessException("access denied"));
        IFileSystem fileSystemWithDeniedFile = Substitute.For<IFileSystem>();
        fileSystemWithDeniedFile.GetFile(Arg.Any<string>()).Returns(call => fileSystem.GetFile(call.Arg<string>()));
        fileSystemWithDeniedFile.GetFile(_metadataPath).Returns(metadataFile);
        InstallationMetadataReader reader = CreateReader(fileSystemWithDeniedFile);

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*access denied*");
    }

    [Fact]
    public async Task ReadAsync_PreCancelled_DoesNotReadMetadata()
    {
        // Arrange
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        InstallationMetadataReader reader = CreateReader(fileSystem);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        // Act
        Func<Task> act = () => reader.ReadAsync(cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        fileSystem.DidNotReceive().GetFile(Arg.Any<string>());
    }

    [Fact]
    public void Constructor_NullFileSystem_ThrowsArgumentNullException()
    {
        Action act = () => _ = new InstallationMetadataReader(
            null!,
            Options.Create(new CliEnvironmentOptions { BaseDirectory = _baseDirectory }));

        act.Should().Throw<ArgumentNullException>().WithParameterName("fileSystem");
    }

    [Fact]
    public void Constructor_NullEnvironmentOptions_ThrowsArgumentNullException()
    {
        Action act = () => _ = new InstallationMetadataReader(Substitute.For<IFileSystem>(), null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("environmentOptions");
    }

    public static TheoryData<byte[]> InvalidJsonPayloads =>
    [
        Encoding.UTF8.GetBytes("{"),
        _invalidUtf8,
    ];

    private static (InstallationMetadataReader Reader, InMemoryFileSystem FileSystem) CreateReader()
    {
        InMemoryFileSystem fileSystem = CreateFileSystem();
        fileSystem.AddEmptyFile(Path.Combine(_baseDirectory, "func.exe"));
        return (CreateReader(fileSystem), fileSystem);
    }

    private static InstallationMetadataReader CreateReader(IFileSystem fileSystem, string? processPath = null) =>
        new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions
            {
                BaseDirectory = _baseDirectory,
                ProcessPath = processPath ?? Path.Combine(_baseDirectory, "func.exe"),
            }));

    private static void SetMetadata(InMemoryFileSystem fileSystem, string json) =>
        fileSystem.AddFile(_metadataPath, json);

    private static InMemoryFileSystem CreateFileSystem() => new();

    private static string ValidJson(string policy) =>
        $$"""{"schemaVersion":1,"updatePolicy":"{{policy}}"}""";
}
