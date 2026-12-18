// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Loading;

namespace Azure.Functions.Cli.Tests.Workloads.Loading;

public class WorkloadAssemblyCompatibilityCheckerTests
{
    private const string PackageId = "Fixture.Package";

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
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(_referencedVersion.Major, _referencedVersion.Minor));

        FluentActions.Invoking(() => checker.Validate(PackageId, _fixturePath)).Should().NotThrow();
    }

    [Fact]
    public void Validate_ReferencedVersionIsNewer_Throws()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(_referencedVersion.Major - 1, 99));

        InvalidWorkloadException ex = FluentActions.Invoking(() => checker.Validate(PackageId, _fixturePath))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{PackageId}]");
        ex.Message.Should().Contain($"requires Azure.Functions.Cli.Abstractions {_referencedVersion.Major}.{_referencedVersion.Minor}");
        ex.Message.Should().Contain($"this CLI provides {_referencedVersion.Major - 1}.99");
    }

    [Fact]
    public void Validate_NoAbstractionsReference_Succeeds()
    {
        string path = typeof(FluentActions).Assembly.Location;
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(0, 0));

        FluentActions.Invoking(() => checker.Validate(PackageId, path)).Should().NotThrow();
    }

    [Fact]
    public void Validate_InvalidAssembly_ThrowsInvalidWorkload()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not an assembly");
            var checker = new WorkloadAssemblyCompatibilityChecker();

            InvalidWorkloadException ex = FluentActions.Invoking(() => checker.Validate(PackageId, path))
                .Should().ThrowExactly<InvalidWorkloadException>().Which;

            ex.Message.Should().Contain("invalid assembly metadata");
            ex.InnerException.Should().BeOfType<BadImageFormatException>();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Ctor_NullVersion_Throws()
        => FluentActions.Invoking(() => new WorkloadAssemblyCompatibilityChecker(null!)).Should().ThrowExactly<ArgumentNullException>();
}
