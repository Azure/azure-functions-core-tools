// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Loading;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Workloads.Loading;

public class WorkloadAssemblyCompatibilityCheckerTests
{
    private const string PackageId = "Fixture.Package";
    private const string AssemblyPath = "fixture.dll";

    private static readonly string _fixturePath = Path.Combine(
        AppContext.BaseDirectory, "tools", "any", "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.dll");

    // The fixture is built against the same Abstractions project as the test host.
    private static readonly Version _referencedVersion = typeof(Workload).Assembly.GetName().Version!;

    [Theory]
    [InlineData("1.2.0.0", "1.2.0.0", true)]
    [InlineData("1.2.9.9", "1.2.0.0", true)]
    [InlineData("1.2.0.0", "1.3.0.0", true)]
    [InlineData("1.9.0.0", "2.0.0.0", true)]
    [InlineData("1.3.0.0", "1.2.9.9", false)]
    [InlineData("2.0.0.0", "1.9.0.0", false)]
    public void IsCompatible_ComparesMajorAndMinorOnly(string referenced, string bundled, bool expected)
    {
        bool result = WorkloadAssemblyCompatibilityChecker.IsCompatible(Version.Parse(referenced), Version.Parse(bundled));

        result.Should().Be(expected);
    }

    [Fact]
    public void Validate_ReferencedVersionIsSatisfied_Succeeds()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(new SystemFileSystem(), new Version(_referencedVersion.Major, _referencedVersion.Minor));

        FluentActions.Invoking(() => checker.Validate(PackageId, _fixturePath)).Should().NotThrow();
    }

    [Fact]
    public void Validate_ReferencedVersionIsNewer_Throws()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(new SystemFileSystem(), new Version(_referencedVersion.Major - 1, 99));

        InvalidWorkloadException ex = FluentActions.Invoking(() => checker.Validate(PackageId, _fixturePath))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{PackageId}]");
        ex.Message.Should().Contain($"requires Azure.Functions.Cli.Abstractions {_referencedVersion.Major}.{_referencedVersion.Minor}");
        ex.Message.Should().Contain($"this CLI provides {_referencedVersion.Major - 1}.99");
    }

    [Fact]
    public void Validate_MixedCaseAbstractionsReferenceIsStillChecked()
    {
        byte[] assemblyImage = File.ReadAllBytes(_fixturePath);
        byte[] originalName = Encoding.UTF8.GetBytes("Azure.Functions.Cli.Abstractions");
        byte[] mixedCaseName = Encoding.UTF8.GetBytes("azure.functions.cli.abstractions");
        int nameOffset = assemblyImage.AsSpan().IndexOf(originalName);
        nameOffset.Should().BeGreaterThanOrEqualTo(0);
        assemblyImage.AsSpan(nameOffset + originalName.Length).IndexOf(originalName).Should().Be(-1);
        mixedCaseName.CopyTo(assemblyImage.AsSpan(nameOffset));

        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.GetFile(AssemblyPath).Open(Arg.Any<FileStreamOptions>())
            .Returns(_ => new MemoryStream(assemblyImage));
        var checker = new WorkloadAssemblyCompatibilityChecker(
            fileSystem,
            new Version(_referencedVersion.Major - 1, 99));

        FluentActions.Invoking(() => checker.Validate(PackageId, AssemblyPath))
            .Should().ThrowExactly<InvalidWorkloadException>();
    }

    [Fact]
    public void Validate_NoAbstractionsReference_Succeeds()
    {
        string path = typeof(FluentActions).Assembly.Location;
        var checker = new WorkloadAssemblyCompatibilityChecker(new SystemFileSystem(), new Version(0, 0));

        FluentActions.Invoking(() => checker.Validate(PackageId, path)).Should().NotThrow();
    }

    [Fact]
    public void Validate_InvalidAssembly_ThrowsInvalidWorkload()
    {
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.GetFile(AssemblyPath).Open(Arg.Any<FileStreamOptions>())
            .Returns(_ => new MemoryStream("not an assembly"u8.ToArray()));
        var checker = new WorkloadAssemblyCompatibilityChecker(fileSystem);

        InvalidWorkloadException ex = FluentActions.Invoking(() => checker.Validate(PackageId, AssemblyPath))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().Contain("invalid assembly metadata");
        ex.InnerException.Should().BeOfType<BadImageFormatException>();
    }

    [Fact]
    public void Validate_AssemblyMissing_PropagatesFileNotFound()
    {
        var fileSystem = Substitute.For<IFileSystem>();
        var failure = new FileNotFoundException("Assembly was not found.", AssemblyPath);
        fileSystem.GetFile(AssemblyPath).Open(Arg.Any<FileStreamOptions>()).Returns(_ => throw failure);
        var checker = new WorkloadAssemblyCompatibilityChecker(fileSystem);

        FluentActions.Invoking(() => checker.Validate(PackageId, AssemblyPath))
            .Should().ThrowExactly<FileNotFoundException>().Which.Should().BeSameAs(failure);
    }

    [Fact]
    public void Ctor_NullVersion_Throws()
        => FluentActions.Invoking(() => new WorkloadAssemblyCompatibilityChecker(Substitute.For<IFileSystem>(), null!))
            .Should().ThrowExactly<ArgumentNullException>();

    [Fact]
    public void Ctor_NullFileSystem_Throws()
        => FluentActions.Invoking(() => new WorkloadAssemblyCompatibilityChecker(null!)).Should().ThrowExactly<ArgumentNullException>();
}
