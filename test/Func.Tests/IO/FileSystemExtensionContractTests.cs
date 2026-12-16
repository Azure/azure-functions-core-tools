// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Tests.IO;

public sealed class FileSystemExtensionContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_RespectsOverwriteAndPreCancelledToken(bool useInMemoryFileSystem)
    {
        using FileSystemContext context = CreateContext(useInMemoryFileSystem);
        IFile file = context.Root.GetFile("content.txt");
        using MemoryStream first = new(Encoding.UTF8.GetBytes("first"));
        await file.WriteAsync(first, overwrite: false, TestContext.Current.CancellationToken);

        using MemoryStream replacement = new(Encoding.UTF8.GetBytes("replacement"));
        await Assert.ThrowsAsync<IOException>(
            () => file.WriteAsync(replacement, overwrite: false, TestContext.Current.CancellationToken));
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("first");

        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => file.WriteAsync(replacement, overwrite: true, cancellation.Token));
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("first");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAllTextAsync_ConvenienceOverloadsWorkAcrossImplementations(bool useInMemoryFileSystem)
    {
        using FileSystemContext context = CreateContext(useInMemoryFileSystem);
        IFile file = context.Root.GetFile("content.txt");

        await file.WriteAllTextAsync("first", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(
            () => file.WriteAllTextAsync("second", overwrite: false));
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("first");

        await file.WriteAllTextAsync("updated", TestContext.Current.CancellationToken);
        (await file.ReadAllTextAsync(TestContext.Current.CancellationToken)).Should().Be("updated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Glob_FiltersIncludedFilesAndPreservesFilesystemOwnership(bool useInMemoryFileSystem)
    {
        using FileSystemContext context = CreateContext(useInMemoryFileSystem);
        IDirectory root = context.Root;
        root.GetDirectory(Path.Combine("src", "bin")).Create();
        await root.GetFile("host.json").WriteAllTextAsync("{}", TestContext.Current.CancellationToken);
        await root.GetFile(Path.Combine("src", "app.json"))
            .WriteAllTextAsync("{}", TestContext.Current.CancellationToken);
        await root.GetFile(Path.Combine("src", "bin", "output.json"))
            .WriteAllTextAsync("{}", TestContext.Current.CancellationToken);

        IEnumerable<IFile> matches = root.Glob(["**/*.json"], ["**/bin/**"]);

        matches.Select(root.GetRelativePath).Should()
            .BeEquivalentTo("host.json", Path.Combine("src", "app.json"));
        matches.Should().OnlyContain(file => ReferenceEquals(file.FileSystem, context.FileSystem));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryExtensions_CheckContainmentEmptinessAndNearestFile(bool useInMemoryFileSystem)
    {
        using FileSystemContext context = CreateContext(useInMemoryFileSystem);
        IDirectory root = context.Root;
        IDirectory leaf = root.GetDirectory(Path.Combine("nested", "leaf"));
        root.IsEmpty().Should().BeTrue();
        leaf.Create();
        root.IsEmpty().Should().BeFalse();

        IFile rootMarker = root.GetFile("marker.txt");
        IFile nestedMarker = root.GetFile(Path.Combine("nested", "marker.txt"));
        await rootMarker.WriteAllTextAsync("root", TestContext.Current.CancellationToken);
        await nestedMarker.WriteAllTextAsync("nested", TestContext.Current.CancellationToken);

        leaf.GetFile("item.txt").IsWithin(root).Should().BeTrue();
        root.GetFile(Path.Combine("..", "outside.txt")).IsWithin(root).Should().BeFalse();
        leaf.GetRelativePath(nestedMarker).Should().Be(Path.Combine("..", "marker.txt"));
        leaf.FindFileUpward("marker.txt")!.FullName.Should().Be(nestedMarker.FullName);
    }

    private static FileSystemContext CreateContext(bool useInMemoryFileSystem)
    {
        IFileSystem fileSystem = useInMemoryFileSystem ? new InMemoryFileSystem() : new SystemFileSystem();
        IDirectory root = fileSystem.TempDirectory.GetDirectory($"filesystem-contract-{Guid.NewGuid():N}");
        root.Create();
        return new(fileSystem, root);
    }

    private sealed class FileSystemContext(IFileSystem fileSystem, IDirectory root) : IDisposable
    {
        public IFileSystem FileSystem { get; } = fileSystem;

        public IDirectory Root { get; } = root;

        public void Dispose() => Root.Delete(recursive: true);
    }
}
