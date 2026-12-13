// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Workloads.Compatibility;

public sealed class WorkloadCompatibilityCheckerTests
{
    [Theory]
    [InlineData("5.0.0", null, true)]
    [InlineData("5.0.0", "5.0.0", true)]
    [InlineData("5.0.0", "4.9.0", true)]
    [InlineData("5.0.0", "5.0.1", false)]
    [InlineData("5.0.0-rc.1", "5.0.0", false)]
    [InlineData("5.0.0", "5.0.0-rc.1", true)]
    [InlineData("5.0.0-rc.3.dev", "5.0.0-rc.3", true)]
    [InlineData("5.0.0-rc.2.dev", "5.0.0-rc.3", false)]
    [InlineData("5.0.0-rc.3", "5.0.0", false)]
    [InlineData("5.0.0-rc.2.dev", "5.0.0-rc.2", true)]
    [InlineData("5.0.0-rc.2.ci.123", "5.0.0-rc.2", true)]
    [InlineData("5.0.0-dev", "5.0.0", false)]
    [InlineData("5.0.0-ci.123", "5.0.0", false)]
    [InlineData("5.0.1-dev", "5.0.0", true)]
    public void GetIncompatibilityReason_ComparesMinCliVersion(string cliVersion, string? minimum, bool compatible)
    {
        WorkloadCompatibilityChecker checker = Checker(cliVersion);

        string? reason = checker.GetIncompatibilityReason(Metadata(minimum));

        if (compatible)
        {
            reason.Should().BeNull();
        }
        else
        {
            reason.Should().Be($"requires Azure Functions CLI {minimum} or later (running {cliVersion})");
        }
    }

    [Fact]
    public void GetIncompatibilityReason_CliWithoutAComparableVersion_RefusesAnyMinimum()
    {
        WorkloadCompatibilityChecker checker = Checker("unknown");

        checker.GetIncompatibilityReason(Metadata("5.0.0-rc.3")).Should().Be("requires Azure Functions CLI 5.0.0-rc.3 or later (this CLI can't establish its version: running 'unknown')");
        checker.GetIncompatibilityReason(Metadata(null)).Should().BeNull("a package without a minimum asks nothing of the CLI version");
    }

    [Fact]
    public void GetIncompatibilityReason_ListsOnlyMissingCapabilities()
    {
        WorkloadCompatibilityChecker checker = Checker("5.0.0", "functions-reporter.raw-writers.v1");

        string? reason = checker.GetIncompatibilityReason(Metadata(null, "functions-reporter.raw-writers.v1", "a.v1", "b.v1"));

        reason.Should().Be("requires CLI capabilities 'a.v1', 'b.v1', which Azure Functions CLI 5.0.0 does not provide");
        checker.GetIncompatibilityReason(Metadata(null, "functions-reporter.raw-writers.v1")).Should().BeNull();
    }

    [Fact]
    public void EnsureCompatible_ThrowsAnInvalidWorkloadExceptionSoCommandsStayGraceful()
    {
        WorkloadCompatibilityChecker checker = Checker("5.0.0");

        Action act = () => checker.EnsureCompatible("Contoso.Node", "2.0.0", Metadata("6.0.0"));

        act.Should().Throw<InvalidWorkloadException>().Which.Should().BeOfType<IncompatibleWorkloadException>()
            .Which.Message.Should().Be("Workload 'Contoso.Node@2.0.0' is not compatible with this CLI: requires Azure Functions CLI 6.0.0 or later (running 5.0.0). Update the CLI, or install a workload version compatible with this CLI.");
    }

    [Theory]
    [InlineData("functions-reporter.raw-writers.v1", true)]
    [InlineData("a.v12", true)]
    [InlineData("a", false)]
    [InlineData("contract.v", false)]
    [InlineData("contract.v1x", false)]
    [InlineData("contract-v1", false)]
    [InlineData("Upper.v1", false)]
    [InlineData(".leading", false)]
    [InlineData("trailing-", false)]
    [InlineData("double..v1", false)]
    [InlineData("", false)]
    public void CapabilityName_Validates(string name, bool valid)
        => WorkloadCapabilityName.IsValid(name).Should().Be(valid);

    private static WorkloadMetadata Metadata(string? minimum, params string[] capabilities) => new()
    {
        Schema = WorkloadManifestSchema.PackageManifestV2Schema,
        MinCliVersion = minimum,
        RequiredCapabilities = capabilities.Length == 0 ? null : capabilities,
    };

    private static WorkloadCompatibilityChecker Checker(string version, params string[] capabilities)
    {
        var provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns(version);
        return new WorkloadCompatibilityChecker(provider, capabilities);
    }
}
