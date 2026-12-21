// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Loading;

namespace Azure.Functions.Cli.Tests.Workloads.Loading;

public class WorkloadAssemblyCompatibilityCheckerTests
{
    private const string PackageId = "Fixture.Package";

    private static readonly Version _referencedVersion = typeof(Workload).Assembly.GetName().Version!;

    [Theory]
    [InlineData("1.2.0.0", "1.2.0.0", true)]
    [InlineData("1.2.9.9", "1.2.0.0", true)]
    [InlineData("1.2.0.0", "1.3.0.0", true)]
    [InlineData("1.9.0.0", "2.0.0.0", false)]
    [InlineData("1.3.0.0", "1.2.9.9", false)]
    [InlineData("2.0.0.0", "1.9.0.0", false)]
    public void IsCompatible_RequiresMatchingMajorAndSupportedMinor(string referenced, string bundled, bool expected)
    {
        bool result = WorkloadAssemblyCompatibilityChecker.IsCompatible(Version.Parse(referenced), Version.Parse(bundled));

        result.Should().Be(expected);
    }

    [Fact]
    public void Validate_ReferencedVersionIsSatisfied_Succeeds()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(_referencedVersion.Major, _referencedVersion.Minor));

        FluentActions.Invoking(() => checker.Validate(PackageId, [CreateReference("Azure.Functions.Cli.Abstractions", _referencedVersion)]))
            .Should().NotThrow();
    }

    [Fact]
    public void Validate_DefaultCheckerAcceptsBundledAbstractionsVersion()
    {
        FluentActions.Invoking(() => new WorkloadAssemblyCompatibilityChecker().Validate(
                PackageId,
                [CreateReference("Azure.Functions.Cli.Abstractions", _referencedVersion)]))
            .Should().NotThrow();
    }

    [Fact]
    public void Validate_ReferencedMajorVersionIsOlder_Throws()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(2, 0));

        InvalidWorkloadException ex = FluentActions.Invoking(() => checker.Validate(
                PackageId,
                [CreateReference("Azure.Functions.Cli.Abstractions", new Version(1, 9))]))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{PackageId}]");
        ex.Message.Should().Contain("requires Azure.Functions.Cli.Abstractions 1.9");
        ex.Message.Should().Contain("this CLI provides 2.0");
    }

    [Fact]
    public void Validate_MixedCaseAbstractionsReferenceIsStillChecked()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(
            new Version(_referencedVersion.Major - 1, 99));

        FluentActions.Invoking(() => checker.Validate(
                PackageId,
                [CreateReference("azure.functions.cli.abstractions", _referencedVersion)]))
            .Should().ThrowExactly<InvalidWorkloadException>();
    }

    [Fact]
    public void Validate_NoAbstractionsReference_Succeeds()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(0, 0));

        FluentActions.Invoking(() => checker.Validate(PackageId, [CreateReference("System.Runtime", new Version(1, 0))]))
            .Should().NotThrow();
    }

    [Fact]
    public void Validate_ReferenceWithoutVersion_Throws()
    {
        var checker = new WorkloadAssemblyCompatibilityChecker();

        InvalidWorkloadException ex = FluentActions.Invoking(() => checker.Validate(
                PackageId,
                [new AssemblyName("Azure.Functions.Cli.Abstractions")]))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().Contain("has no version");
    }

    [Fact]
    public void Validate_NullReferences_Throws()
        => FluentActions.Invoking(() => new WorkloadAssemblyCompatibilityChecker().Validate(PackageId, null!))
            .Should().ThrowExactly<ArgumentNullException>();

    [Fact]
    public void Ctor_NullVersion_Throws()
        => FluentActions.Invoking(() => new WorkloadAssemblyCompatibilityChecker(null!)).Should().ThrowExactly<ArgumentNullException>();

    private static AssemblyName CreateReference(string name, Version version)
        => new($"{name}, Version={version}");
}
