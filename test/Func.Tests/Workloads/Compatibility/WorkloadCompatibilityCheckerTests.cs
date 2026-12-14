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
    [InlineData("1.0", true)]
    [InlineData("1.0.0", true)]
    [InlineData("1.1", false)]
    [InlineData("2.0", false)]
    [InlineData("0.9", false)]
    public void GetIncompatibility_MatchesTheContractVersionExactly(string contract, bool compatible)
    {
        WorkloadIncompatibility? incompatibility = Checker().GetIncompatibility(Metadata(WorkloadKind.Workload, Version.Parse(contract)));

        if (compatible)
        {
            incompatibility.Should().BeNull();
        }
        else
        {
            incompatibility.Should().NotBeNull();
        }
    }

    [Fact]
    public void GetIncompatibility_NewerContract_NeedsANewerCli()
    {
        WorkloadIncompatibility? incompatibility = Checker().GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(2, 0)));

        incompatibility.Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerCli, "needs a newer Azure Functions CLI"));
    }

    [Fact]
    public void GetIncompatibility_OlderContract_NeedsANewerWorkload()
    {
        WorkloadCompatibilityChecker checker = Checker([], new Version(2, 0));

        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(1, 0)))
            .Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerWorkload, "was built for an older Azure Functions CLI"));
    }

    [Fact]
    public void GetIncompatibility_ListsEverySupportedContract()
    {
        WorkloadCompatibilityChecker checker = Checker([], new Version(1, 0), new Version(2, 0));

        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(1, 0))).Should().BeNull();
        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(2, 0))).Should().BeNull();
        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(3, 0)))!.Kind.Should().Be(WorkloadIncompatibilityKind.NeedsNewerCli);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.0")]
    public void GetIncompatibility_WorkloadWithoutAContractVersion_IsAPreviewPackage(string? contract)
    {
        WorkloadIncompatibility? incompatibility = Checker().GetIncompatibility(Metadata(WorkloadKind.Workload, contract is null ? null : Version.Parse(contract)));

        incompatibility.Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerWorkload, "was built for a preview CLI"));
    }

    [Fact]
    public void GetIncompatibility_OtherKindsWithoutAContractVersion_AreCompatible()
    {
        WorkloadCompatibilityChecker checker = Checker();

        foreach (WorkloadKind kind in new[] { WorkloadKind.Content, WorkloadKind.Meta, WorkloadKind.RidPointer })
        {
            checker.GetIncompatibility(Metadata(kind, null)).Should().BeNull();
            checker.GetIncompatibility(Metadata(kind, new Version(0, 0))).Should().BeNull();
        }
    }

    [Fact]
    public void GetIncompatibility_ContentWithAnUnlistedContract_IsRefused()
    {
        Checker().GetIncompatibility(Metadata(WorkloadKind.Content, new Version(2, 0)))!.Kind.Should().Be(WorkloadIncompatibilityKind.NeedsNewerCli);
    }

    [Fact]
    public void GetIncompatibilityReason_ListsOnlyMissingCapabilities()
    {
        WorkloadCompatibilityChecker checker = Checker(["functions-reporter.raw-writers.v1"]);

        string? reason = checker.GetIncompatibilityReason(Metadata(WorkloadKind.Workload, new Version(1, 0), "functions-reporter.raw-writers.v1", "a.v1", "b.v1"));

        reason.Should().Be("needs the CLI capabilities 'a.v1', 'b.v1', which this Azure Functions CLI doesn't provide");
        checker.GetIncompatibilityReason(Metadata(WorkloadKind.Workload, new Version(1, 0), "functions-reporter.raw-writers.v1")).Should().BeNull();
    }

    [Fact]
    public void EnsureCompatible_ThrowsAnInvalidWorkloadExceptionSoCommandsStayGraceful()
    {
        Action act = () => Checker().EnsureCompatible("Contoso.Python", "1.1.0", "Python", Metadata(WorkloadKind.Workload, new Version(2, 0)));

        act.Should().Throw<InvalidWorkloadException>().Which.Should().BeOfType<IncompatibleWorkloadException>()
            .Which.Message.Should().Be("Python 1.1.0 needs a newer Azure Functions CLI. Update the CLI, or install a version this CLI supports.");
    }

    [Fact]
    public void EnsureCompatible_MissingCapability_DoesNotPromiseThatUpdatingTheCliHelps()
    {
        Action act = () => Checker().EnsureCompatible("Contoso.Python", "1.1.0", null, Metadata(WorkloadKind.Workload, new Version(1, 0), "a.v1"));

        act.Should().Throw<IncompatibleWorkloadException>().Which.Message.Should().Be(
            "Contoso.Python 1.1.0 needs the CLI capability 'a.v1', which this Azure Functions CLI doesn't provide. Install a version this CLI supports.");
    }

    [Fact]
    public void IncompatibleWorkloadException_NamesTheNewestCompatibleVersion()
    {
        var refused = new IncompatibleWorkloadException("Contoso.Python", "1.1.0", "Python", new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));

        refused.WithNewestCompatibleVersion("1.0.0").Message.Should().Be("Python 1.1.0 needs a newer Azure Functions CLI. Update the CLI, or install 1.0.0, the newest version this CLI supports.");
        WorkloadCompatibilityMessages.SkippedNewer(refused, "1.0.0", "Installed").Should().Be("Python 1.1.0 needs a newer Azure Functions CLI. Installed 1.0.0, the newest version this CLI supports. Update the CLI to get 1.1.0.");
    }

    [Fact]
    public void SkippedInstalled_PreviewPackage_SaysToRunUpdate()
    {
        string message = WorkloadCompatibilityMessages.SkippedInstalled("Python", "1.0.0-rc.2", new(WorkloadIncompatibilityKind.NeedsNewerWorkload, WorkloadCompatibilityMessages.PreviewReason), "python");

        message.Should().Be("Python 1.0.0-rc.2 was built for a preview CLI. Run func workload update python.");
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

    private static WorkloadMetadata Metadata(WorkloadKind kind, Version? contract, params string[] capabilities) => new()
    {
        Schema = WorkloadManifestSchema.PackageManifestV2Schema,
        Kind = kind,
        ContractVersion = contract,
        RequiredCapabilities = capabilities.Length == 0 ? null : capabilities,
    };

    private static WorkloadCompatibilityChecker Checker(string[]? capabilities = null, params Version[] contracts)
    {
        var provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns("5.0.0");
        return new WorkloadCompatibilityChecker(provider, capabilities ?? [], contracts.Length == 0 ? WorkloadContract.Supported : contracts);
    }
}
