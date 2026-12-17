// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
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
                incompatibility.Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerCli, "requires a newer version of the Azure Functions CLI"), kind.ToString());
            }
        }
    }

    [Theory]
    [InlineData(null, nameof(WorkloadIncompatibilityKind.NeedsNewerWorkload))]
    [InlineData("0.0", nameof(WorkloadIncompatibilityKind.NeedsNewerWorkload))]
    [InlineData("0.5", nameof(WorkloadIncompatibilityKind.NeedsNewerWorkload))]
    [InlineData("1.0", null)]
    [InlineData("1.1", nameof(WorkloadIncompatibilityKind.NeedsNewerCli))]
    public void GetAssemblyIncompatibility_RefusesAnAssemblyWithoutAContractTheSdkWrites(string? contract, string? expected)
        => (Checker().GetAssemblyIncompatibility(contract is null ? null : Version.Parse(contract))?.Kind.ToString()).Should().Be(expected);

    [Fact]
    public void GetIncompatibility_BelowTheMinimum_NeedsANewerWorkload()
    {
        WorkloadCompatibilityChecker checker = Checker(new Version(1, 0), new Version(2, 0));

        checker.GetIncompatibility(Metadata(WorkloadKind.Workload, new Version(0, 0)))
            .Should().Be(new WorkloadIncompatibility(WorkloadIncompatibilityKind.NeedsNewerWorkload, "was built for an older version of the Azure Functions CLI"));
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
            .Which.Message.Should().Be("Version 1.1.0 of the Python workload requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
    }

    [Fact]
    public void Messages_NameTheWorkloadAndVersionAndSayWhatToDo()
    {
        WorkloadIncompatibility needsNewerCli = new(WorkloadIncompatibilityKind.NeedsNewerCli, WorkloadCompatibilityMessages.NeedsNewerCliReason);
        var newest = new IncompatibleWorkloadException("Contoso.Python", "2.0.0", "Python", needsNewerCli);
        WorkloadFallback python = new("Python", "Contoso.Python", "2.0.0", "1.4.0");
        WorkloadFallback node = new("Node.js", "Contoso.Node", "5.0.0", "4.2.0");
        WorkloadFallback java = new("Java", "Contoso.Java", "3.0.0", "2.9.0");

        newest.Message.Should().Be("Version 2.0.0 of the Python workload requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
        newest.WithNoCompatibleVersion().Message.Should().Be("No version of the Python workload works with this CLI. The latest version (2.0.0) requires a newer version of the Azure Functions CLI. Update the CLI and try again.");
        WorkloadCompatibilityMessages.InstalledOlder(newest, "1.4.0").Should().Be("Installed Python 1.4.0. The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI.");
        WorkloadCompatibilityMessages.AlreadyLatestCompatible(newest, "1.4.0").Should().Be("Python 1.4.0 is the latest version that works with this CLI. The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI.");
        WorkloadCompatibilityMessages.OlderVersionPrompt([python]).Should().Be("The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0 instead?");
        WorkloadCompatibilityMessages.OlderVersionPrompt([python, node]).Should().Be("The latest versions of the Python (2.0.0) and Node.js (5.0.0) workloads require a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0 and Node.js 4.2.0 instead?");
        WorkloadCompatibilityMessages.OlderVersionPrompt([python, node, java]).Should().Be("The latest versions of the Python (2.0.0), Node.js (5.0.0), and Java (3.0.0) workloads require a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0, Node.js 4.2.0, and Java 2.9.0 instead?");
        WorkloadCompatibilityMessages.Declined.Should().Be("Nothing was installed. Update the Azure Functions CLI, then run the command again.");
        WorkloadCompatibilityMessages.SkippedInstalled("Python", "2.0.0", needsNewerCli, "python").Should().Be("Version 2.0.0 of the Python workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall python, then func workload install python.");
        WorkloadCompatibilityMessages.BinaryMismatch(new WorkloadReference("Python", "1.4.0", "python"), "5.0.0", "Method not found: 'X.Y()'.").Should().Be("Python 1.4.0 was built for a different version of the Azure Functions CLI than 5.0.0 and can't run (Method not found: 'X.Y()'). Update the CLI, or run func workload update python.");
    }

    [Theory]
    [InlineData("default", "", "")]
    [InlineData("https://contoso.example/v3/index.json", "", " --source https://contoso.example/v3/index.json")]
    [InlineData("https://contoso.example/v3/index.json?sig=secret", " Add the same --source you installed it from.", "")]
    [InlineData("https://user:secret@contoso.example/v3/index.json", " Add the same --source you installed it from.", "")]
    [InlineData("", " Add --source if you installed it from another source.", "")]
    public void SkippedDamaged_ReinstallsThePointerFromTheSourceItCameFrom(string source, string guidance, string sourceOption)
    {
        string recorded = source == "default" ? Constants.DefaultNuGetSource.Url : source;
        WorkloadEntry ridPackage = new()
        {
            PackageId = "Contoso.Node.win-x64",
            PackageVersion = "4.2.0",
            DisplayName = "Node.js",
            RuntimeIdentifier = "win-x64",
            IsImplicitlyInstalled = true,
            Source = recorded,
            LogicalPackage = new LogicalPackage { PackageId = "Contoso.Node", PackageVersion = "4.2.0", Source = recorded },
        };

        WorkloadCompatibilityMessages.SkippedDamaged(ridPackage, "No workload.json found").Should().Be($"Version 4.2.0 of the Node.js workload can't be read (No workload.json found), so it wasn't loaded. Reinstall it with the command below.{guidance}");
        WorkloadCompatibilityMessages.ReinstallCommand(ridPackage).Should().Be($"func workload install Contoso.Node --version 4.2.0 --exact --force{sourceOption}");
    }

    [Fact]
    public void SkippedDamaged_LocalPackage_ReinstallsFromTheSameFile()
    {
        string pointer = Path.Combine(Path.GetTempPath(), "packages", "Contoso.Node.4.2.0.nupkg");
        WorkloadEntry ridPackage = new()
        {
            PackageId = "Contoso.Node.win-x64",
            PackageVersion = "4.2.0",
            Source = Path.Combine(Path.GetTempPath(), "packages", "Contoso.Node.win-x64.4.2.0.nupkg"),
            LogicalPackage = new LogicalPackage { PackageId = "Contoso.Node", PackageVersion = "4.2.0", Source = pointer },
        };
        WorkloadEntry package = new() { PackageId = "Contoso.Python", PackageVersion = "1.4.0", Source = new Uri(pointer).AbsoluteUri };

        WorkloadCompatibilityMessages.SkippedDamaged(ridPackage, "x").Should().EndWith("so it wasn't loaded. Reinstall it with the command below.");
        WorkloadCompatibilityMessages.ReinstallCommand(ridPackage).Should().Be($"func workload install \"{pointer}\" --force");
        WorkloadCompatibilityMessages.ReinstallCommand(package).Should().Be($"func workload install \"{pointer}\" --force");
        WorkloadCompatibilityMessages.SkippedUnreadable("Python", "1.4.0", "The file is locked").Should().Be("Version 1.4.0 of the Python workload's package details couldn't be read (The file is locked), so it wasn't loaded. Close any program that's using the file or restore read access, then run the command again.");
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
