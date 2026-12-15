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
    [InlineData(null, true)]
    [InlineData("0.0", true)]
    [InlineData("0.5", true)]
    [InlineData("1.0", true)]
    [InlineData("1.0.0", true)]
    [InlineData("1.0.1", false)]
    [InlineData("1.1", false)]
    [InlineData("2.0", false)]
    public void GetIncompatibility_AcceptsContractVersionsFromZeroToOne(string? contract, bool compatible)
    {
        foreach (WorkloadKind kind in new[] { WorkloadKind.Workload, WorkloadKind.Content, WorkloadKind.Meta, WorkloadKind.RidPointer })
        {
            WorkloadIncompatibility? incompatibility = Checker().GetIncompatibility(Metadata(kind, contract is null ? null : Version.Parse(contract)));

            if (compatible)
            {
                incompatibility.Should().BeNull(kind.ToString());
            }
            else
            {
                incompatibility.Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerCli, "needs a newer Azure Functions CLI"), kind.ToString());
            }
        }
    }

    [Fact]
    public void GetIncompatibility_BelowTheMinimum_NeedsANewerWorkload()
    {
        WorkloadCompatibilityChecker checker = Checker(new Version(1, 0), new Version(2, 0));

        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(0, 0)))
            .Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerWorkload, "was built for an older Azure Functions CLI"));
        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, null))!.Kind.Should().Be(WorkloadIncompatibilityKind.NeedsNewerWorkload);
        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(1, 5))).Should().BeNull();
        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(2, 0))).Should().BeNull();
        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(2, 1)))!.Kind.Should().Be(WorkloadIncompatibilityKind.NeedsNewerCli);
    }

    [Fact]
    public void EnsureCompatible_ThrowsAnInvalidWorkloadExceptionSoCommandsStayGraceful()
    {
        Action act = () => Checker().EnsureCompatible("Contoso.Python", "1.1.0", "Python", Metadata(WorkloadKind.Workload, new Version(2, 0)));

        act.Should().Throw<InvalidWorkloadException>().Which.Should().BeOfType<IncompatibleWorkloadException>()
            .Which.Message.Should().Be("Python 1.1.0 needs a newer Azure Functions CLI. Update the CLI, or install a version this CLI supports.");
    }

    [Fact]
    public void IncompatibleWorkloadException_NamesTheNewestCompatibleVersion()
    {
        var refused = new IncompatibleWorkloadException("Contoso.Python", "1.1.0", "Python", new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason));

        refused.WithNewestCompatibleVersion("1.0.0").Message.Should().Be("Python 1.1.0 needs a newer Azure Functions CLI. Update the CLI, or install 1.0.0, the newest version this CLI supports.");
        WorkloadCompatibilityMessages.SkippedNewer(refused, "1.0.0", "Installed").Should().Be("Python 1.1.0 needs a newer Azure Functions CLI. Installed 1.0.0, the newest version this CLI supports. Update the CLI to get 1.1.0.");
    }

    private static WorkloadMetadata Metadata(WorkloadKind kind, Version? contract) => new()
    {
        Schema = WorkloadManifestSchema.PackageManifestV1Schema,
        Kind = kind,
        ContractVersion = contract,
    };

    private static WorkloadCompatibilityChecker Checker(Version? minimum = null, Version? maximum = null)
    {
        var provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns("5.0.0");
        return new WorkloadCompatibilityChecker(provider, minimum ?? WorkloadContract.Minimum, maximum ?? WorkloadContract.Maximum);
    }
}
