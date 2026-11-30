// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Update;
using Microsoft.Extensions.Options;
using NSubstitute;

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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
        CancellationToken cancellationToken = CancellationToken.None;
        SetMetadata(fileSystem, ValidJson("in-place"));

        // Act
        await reader.ReadAsync(cancellationToken);

        // Assert
        fileSystem.Received(1).OpenReadIfExists(_metadataPath);
    }

    [Fact]
    public async Task ReadAsync_ProcessPathIsSymlink_ReadsMetadataNextToLinkTarget()
    {
        // Arrange
        string linkPath = Path.GetFullPath(Path.Combine("fake", "links", "func.exe"));
        string targetDirectory = Path.GetFullPath(Path.Combine("fake", "packages", "func"));
        string targetMetadataPath = Path.Combine(targetDirectory, InstallationMetadataReader.MetadataFileName);
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader(linkPath);
        string targetPath = Path.Combine(targetDirectory, "func.exe");
        fileSystem.ResolveFinalLinkTarget(linkPath).Returns(targetPath);
        fileSystem.OpenReadIfExists(targetMetadataPath)
            .Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes(ValidJson("external"))));

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        metadata.UpdatePolicy.Should().Be(InstallationUpdatePolicy.External);
        metadata.ExecutablePath.Should().Be(targetPath);
        fileSystem.Received(1).ResolveFinalLinkTarget(linkPath);
        fileSystem.DidNotReceive().OpenReadIfExists(_metadataPath);
    }

    [Fact]
    public async Task ReadAsync_ProcessPathLinkCannotBeResolved_PropagatesIOException()
    {
        // Arrange
        string linkPath = Path.GetFullPath(Path.Combine("fake", "links", "func.exe"));
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader(linkPath);
        fileSystem.ResolveFinalLinkTarget(linkPath).Returns<string?>(_ => throw new IOException("broken link"));

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<IOException>().WithMessage("*broken link*");
        fileSystem.DidNotReceiveWithAnyArgs().OpenReadIfExists(default!);
    }

    [Fact]
    public async Task ReadAsync_RealSymlinkedProcessPath_ReadsMetadataNextToLinkTarget()
    {
        // Arrange
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string linksDirectory = Path.Combine(root, "Links");
        string packageDirectory = Path.Combine(root, "Packages", "func");
        Directory.CreateDirectory(linksDirectory);
        Directory.CreateDirectory(packageDirectory);
        try
        {
            string targetPath = Path.Combine(packageDirectory, "func.exe");
            string linkPath = Path.Combine(linksDirectory, "func.exe");
            await File.WriteAllTextAsync(targetPath, string.Empty, CancellationToken.None);
            await File.WriteAllTextAsync(
                Path.Combine(packageDirectory, InstallationMetadataReader.MetadataFileName),
                ValidJson("external"),
                CancellationToken.None);
            try
            {
                File.CreateSymbolicLink(linkPath, targetPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"Symbolic links are not available in this environment: {ex.Message}");
            }

            InstallationMetadataReader reader = new(
                new PhysicalFileSystem(),
                Options.Create(new CliEnvironmentOptions { BaseDirectory = linksDirectory, ProcessPath = linkPath }));

            // Act
            InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

            // Assert
            metadata.UpdatePolicy.Should().Be(InstallationUpdatePolicy.External);
            // Windows returns the on-disk casing, which can differ from TEMP's casing.
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string.Equals(metadata.ExecutablePath, targetPath, comparison)
                .Should().BeTrue($"'{metadata.ExecutablePath}' should resolve to '{targetPath}'");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("func.exe")]
    public async Task ReadAsync_ProcessPathNotFullyQualified_ReadsFromApplicationBaseDirectory(string processPath)
    {
        // Arrange
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        fileSystem.OpenReadIfExists(_metadataPath)
            .Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes(ValidJson("in-place"))));
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions { BaseDirectory = _baseDirectory, ProcessPath = processPath }));

        // Act
        InstallationMetadata metadata = await reader.ReadAsync(CancellationToken.None);

        // Assert
        fileSystem.DidNotReceiveWithAnyArgs().ResolveFinalLinkTarget(default!);
        fileSystem.Received(1).OpenReadIfExists(_metadataPath);
        metadata.ExecutablePath.Should().Be(processPath);
    }

    [Fact]
    public async Task ReadAsync_DefaultEnvironmentOptions_ReadsFromAppContextBaseDirectory()
    {
        // Arrange
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        fileSystem.ResolveFinalLinkTarget(Arg.Any<string>()).Returns((string?)null);
        string metadataPath = Path.Combine(AppContext.BaseDirectory, InstallationMetadataReader.MetadataFileName);
        fileSystem.OpenReadIfExists(metadataPath)
            .Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes(ValidJson("in-place"))));
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions()));

        // Act
        await reader.ReadAsync(CancellationToken.None);

        // Assert
        fileSystem.Received(1).OpenReadIfExists(metadataPath);
    }

    [Fact]
    public async Task ReadAsync_ValidMetadataAtLimit_ReturnsMetadata()
    {
        // Arrange
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
        fileSystem.OpenReadIfExists(_metadataPath)
            .Returns(new MemoryStream(new byte[InstallationMetadataReader.MaximumMetadataByteCount + 1]));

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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
        fileSystem.OpenReadIfExists(_metadataPath).Returns(new MemoryStream(payload));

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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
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
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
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
        fileSystem.ResolveFinalLinkTarget(Arg.Any<string>()).Returns((string?)null);
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions { BaseDirectory = baseDirectory }));

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        fileSystem.DidNotReceiveWithAnyArgs().OpenReadIfExists(default!);
    }

    [Fact]
    public async Task ReadAsync_MetadataAccessDenied_PropagatesUnauthorizedAccessException()
    {
        // Arrange
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
        fileSystem.OpenReadIfExists(_metadataPath)
            .Returns<Stream?>(_ => throw new UnauthorizedAccessException("access denied"));

        // Act
        Func<Task> act = () => reader.ReadAsync(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<UnauthorizedAccessException>().WithMessage("*access denied*");
    }

    [Fact]
    public async Task ReadAsync_PreCancelled_DoesNotReadMetadata()
    {
        // Arrange
        (InstallationMetadataReader reader, IFileSystem fileSystem) = CreateReader();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        // Act
        Func<Task> act = () => reader.ReadAsync(cancellation.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        fileSystem.DidNotReceiveWithAnyArgs().OpenReadIfExists(default!);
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

    private static (InstallationMetadataReader Reader, IFileSystem FileSystem) CreateReader(string? processPath = null)
    {
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        fileSystem.OpenReadIfExists(Arg.Any<string>()).Returns((Stream?)null);
        fileSystem.ResolveFinalLinkTarget(Arg.Any<string>()).Returns((string?)null);
        InstallationMetadataReader reader = new(
            fileSystem,
            Options.Create(new CliEnvironmentOptions
            {
                BaseDirectory = _baseDirectory,
                ProcessPath = processPath ?? Path.Combine(_baseDirectory, "func.exe"),
            }));
        return (reader, fileSystem);
    }

    private static void SetMetadata(IFileSystem fileSystem, string json)
    {
        fileSystem.OpenReadIfExists(_metadataPath)
            .Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes(json)));
    }

    private static string ValidJson(string policy) =>
        $$"""{"schemaVersion":1,"updatePolicy":"{{policy}}"}""";
}
