// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Templates;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Azure.Functions.Cli.Tests.Templates.Packages;
using Azure.Functions.Cli.Workloads.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Commands.Templates;

public sealed class TemplatesCommandTests : IAsyncDisposable
{
    private const string Feed = "https://feed.test/v3/index.json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-templates-command-" + Guid.NewGuid().ToString("N"));
    private readonly TestInteractionService _interaction = new();
    private readonly TemplateCatalog _catalog = Substitute.For<TemplateCatalog>(
        Options.Create(new TemplateCatalogOptions()), (Func<PackageSource, NuGetProtocolSourceClient>)(_ => null!));
    private readonly ServiceProvider _services;
    private readonly ITemplaterFactory _factory;

    public TemplatesCommandTests()
    {
        Directory.CreateDirectory(_root);
        byte[] archive = TemplatePackageArchives.MakeArchive();
        _catalog.GetSource(Arg.Any<string?>()).Returns(new PackageSource(Feed));
        _catalog.ResolveVersionAsync("test.templates", "1.0.0", Feed, false, Arg.Any<CancellationToken>()).Returns(NuGetVersion.Parse("1.0.0"));
        _catalog.OpenPackageAsync("test.templates", NuGetVersion.Parse("1.0.0"), Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(archive));
        var workloads = Substitute.For<IWorkloadTemplateSource>();
        workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _services = new ServiceCollection()
            .AddSingleton<IFileSystem>(new PhysicalFileSystem())
            .AddSingleton(workloads)
            .AddSingleton(new CliConfigurationPathsOptions(_root))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddTemplateCatalog()
            .AddSingleton(_catalog)
            .AddTemplating()
            .BuildServiceProvider();
        _factory = _services.GetRequiredService<ITemplaterFactory>();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Registration_ExposesOnlyTemplatesParentAsTopLevelCommand()
    {
        var services = new ServiceCollection().AddBuiltInCommands();

        services.Where(d => d.ServiceType == typeof(FuncCliCommand)).Should()
            .Contain(d => d.ImplementationType == typeof(TemplatesCommand))
            .And.NotContain(d => d.ImplementationType == typeof(TemplatesInstallCommand)
                || d.ImplementationType == typeof(TemplatesUninstallCommand) || d.ImplementationType == typeof(TemplatesUpdateCommand));
    }

    [Theory]
    [InlineData("1.0.0", false, "1.0.0")]
    [InlineData(null, true, "2.0.0-preview.1")]
    public async Task Install_ForwardsOptionsInstallsAndReportsSameVersionNoOp(string? version, bool prerelease, string resolvedVersion)
    {
        var parsedVersion = NuGetVersion.Parse(resolvedVersion);
        byte[] archive = TemplatePackageArchives.MakeArchive(resolvedVersion);
        _catalog.ResolvePackageAsync("test.templates", version, Feed, prerelease, Arg.Any<CancellationToken>())
            .Returns(new TemplatePackageReference("test.templates", parsedVersion, Feed));
        _catalog.ResolveVersionAsync("test.templates", resolvedVersion, Feed, false, Arg.Any<CancellationToken>()).Returns(parsedVersion);
        _catalog.OpenPackageAsync("test.templates", parsedVersion, Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(archive));
        var command = new TemplatesInstallCommand(_catalog, _factory, _interaction);
        string[] args = version is null
            ? ["test.templates", "--source", Feed, "--prerelease"]
            : ["test.templates", "--version", version, "--source", Feed];

        (await InvokeAsync(command, args)).Should().Be(0);
        (await InvokeAsync(command, args)).Should().Be(0);

        _interaction.Lines.Should().Contain(l => l.Contains($"Installed template package 'test.templates' {resolvedVersion}."))
            .And.Contain(l => l.Contains($"'test.templates' {resolvedVersion} is already installed."));
        await _catalog.Received(2).ResolvePackageAsync("test.templates", version, Feed, prerelease, Arg.Any<CancellationToken>());
        await _catalog.Received(1).OpenPackageAsync("test.templates", parsedVersion, Feed, Arg.Any<CancellationToken>());
        using Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Identifier.Should().Be("test.templates");
    }

    [Fact]
    public async Task Install_ResolutionFailureIsUserErrorAndDoesNotOpenHive()
    {
        var failure = new TemplatePackageException("Version not found.");
        _catalog.ResolvePackageAsync("test.templates", null, null, false, Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        var factory = Substitute.For<ITemplaterFactory>();
        var command = new TemplatesInstallCommand(_catalog, factory, _interaction);

        Func<Task> act = () => InvokeAsync(command, "test.templates");

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.InnerException.Should().BeSameAs(failure);
        factory.DidNotReceiveWithAnyArgs().Create(default!);
    }

    [Fact]
    public async Task Uninstall_RemovesInstalledPackage()
    {
        _catalog.ResolvePackageAsync("test.templates", null, null, false, Arg.Any<CancellationToken>())
            .Returns(new TemplatePackageReference("test.templates", NuGetVersion.Parse("1.0.0"), Feed));
        await InvokeAsync(new TemplatesInstallCommand(_catalog, _factory, _interaction), "test.templates");

        int exitCode = await InvokeAsync(new TemplatesUninstallCommand(_factory, _interaction), "test.templates");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("Uninstalled template package 'test.templates'."));
        using Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task Uninstall_UnknownPackageIsUserErrorWithPackageIdGuidance()
    {
        var command = new TemplatesUninstallCommand(_factory, _interaction);

        Func<Task> act = () => InvokeAsync(command, "test.templates");

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("not installed").And.Contain("NuGet package ID");
        error.InnerException.Should().BeOfType<TemplatePackageException>();
    }

    [Theory]
    [InlineData("1.0.0", "2.0.0", false)]
    [InlineData("2.0.0-preview.1", "2.0.0-preview.2", true)]
    public async Task Update_TargetsPackageCaseInsensitivelyUsingRecordedFeedAndInstallerPrereleasePolicy(
        string previousVersion, string latestVersion, bool prerelease)
    {
        await InstallForUpdateAsync("test.templates", previousVersion);
        await InstallForUpdateAsync("other.templates", "1.0.0");
        ConfigureArchive("test.templates", latestVersion);
        _catalog.GetSource(null).Returns(new PackageSource("https://changed.test/index.json"));
        _catalog.ResolveVersionAsync("test.templates", null, Feed, prerelease, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse(latestVersion));

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "TEST.TEMPLATES");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains($"Updated template package 'test.templates' from {previousVersion} to {latestVersion}."));
        using Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        var packages = await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken);
        packages.Should().Contain(p => p.Identifier == "test.templates" && p.Version == latestVersion)
            .And.Contain(p => p.Identifier == "other.templates" && p.Version == "1.0.0");
        packages.Single(p => p.Identifier == "test.templates").GetDetails().Should().Contain("NuGetSource", Feed);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().Contain(t => t.Identity == $"Test.{latestVersion}");
        await _catalog.DidNotReceive().ResolveVersionAsync(
            "other.templates", Arg.Is<string?>(version => version == null), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.9.0")]
    public async Task Update_NoNewerVersionReportsUpToDateWithoutDownloading(string latestVersion)
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse(latestVersion));
        _catalog.ClearReceivedCalls();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction));

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("'test.templates' 1.0.0 is up to date."));
        await _catalog.DidNotReceive().OpenPackageAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("2.0.0")]
    public async Task Update_MissingArchiveRepairsRecordedVersionBeforeCheckingForUpdates(string latestVersion)
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();
            File.Delete(package.MountPointUri);
        }

        ConfigureArchive("test.templates", latestVersion);
        _catalog.GetSource(null).Returns(new PackageSource("https://changed.test/index.json"));
        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse(latestVersion));
        _catalog.ClearReceivedCalls();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction));

        exitCode.Should().Be(0);
        if (latestVersion == "1.0.0")
        {
            _interaction.Lines.Should().Contain(l => l.Contains("Repaired template package 'test.templates' 1.0.0"));
        }
        else
        {
            _interaction.Lines.Should().Contain(l => l.Contains("Updated template package 'test.templates' from 1.0.0 to 2.0.0"));
        }

        await _catalog.Received(1).OpenPackageAsync("test.templates", NuGetVersion.Parse("1.0.0"), Feed, Arg.Any<CancellationToken>());
        using Templater reopened = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        var restored = (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        restored.Version.Should().Be(latestVersion);
        File.Exists(restored.MountPointUri).Should().BeTrue();
        restored.GetDetails().Should().Contain("NuGetSource", Feed);
        (await reopened.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be($"Test.{latestVersion}");
    }

    [Fact]
    public async Task Update_RepairFailureReportsRecoveryAndContinuesToNextPackage()
    {
        await InstallForUpdateAsync("a.templates", "1.0.0");
        await InstallForUpdateAsync("b.templates", "1.0.0");
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken))
                .Single(p => p.Identifier == "a.templates");
            File.Delete(package.MountPointUri);
        }

        _catalog.OpenPackageAsync("a.templates", NuGetVersion.Parse("1.0.0"), Feed, Arg.Any<CancellationToken>())
            .ThrowsAsync(new TemplatePackageException("Feed unavailable."));
        _catalog.ResolveVersionAsync("b.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("1.0.0"));

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction));

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(l => l.Contains("Could not repair the missing package archive")
            && l.Contains("Feed unavailable") && l.Contains("func templates install a.templates --version 1.0.0") && l.Contains(Feed));
        _interaction.Lines.Should().Contain(l => l.Contains("'b.templates' 1.0.0 is up to date"));
        await _catalog.DidNotReceive().ResolveVersionAsync("a.templates", Arg.Is<string?>(v => v == null),
            Feed, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_AllContinuesAfterCheckOrReplacementFailureAndReturnsNonzero(bool failCheck)
    {
        await InstallForUpdateAsync("a.templates", "1.0.0");
        await InstallForUpdateAsync("b.templates", "1.0.0");
        string[] ids = ["a.templates", "b.templates"];
        foreach (string id in ids)
        {
            ConfigureArchive(id, "2.0.0");
            _catalog.ResolveVersionAsync(id, null, Feed, false, Arg.Any<CancellationToken>()).Returns(NuGetVersion.Parse("2.0.0"));
        }

        var failure = new TemplatePackageException("Feed unavailable. Check your connection.");
        if (failCheck)
        {
            _catalog.ResolveVersionAsync("a.templates", null, Feed, false, Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        }
        else
        {
            _catalog.OpenPackageAsync("a.templates", NuGetVersion.Parse("2.0.0"), Feed, Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        }

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction));

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(l => l.StartsWith("ERROR: Update failed for template package 'a.templates'") && l.Contains("Feed unavailable"));
        _interaction.Lines.Should().Contain(l => l.Contains("Updated template package 'b.templates' from 1.0.0 to 2.0.0."));
        using Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        var packages = await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken);
        packages.Should().Contain(p => p.Identifier == "b.templates" && p.Version == "2.0.0");
        if (failCheck)
        {
            packages.Should().Contain(p => p.Identifier == "a.templates" && p.Version == "1.0.0");
        }
        else
        {
            packages.Should().NotContain(p => p.Identifier == "a.templates");
            _interaction.Lines.Should().Contain(l => l.Contains("previous version may have been removed")
                && l.Contains("func templates install a.templates") && l.Contains("--source"));
        }
    }

    [Fact]
    public async Task Update_CheckOnlyReportsEachResultAndLeavesHiveUnchanged()
    {
        await InstallForUpdateAsync("a.templates", "1.0.0");
        await InstallForUpdateAsync("b.templates", "1.0.0");
        await InstallForUpdateAsync("c.templates", "1.0.0");
        _catalog.ResolveVersionAsync("a.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0"));
        _catalog.ResolveVersionAsync("b.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .ThrowsAsync(new TemplatePackageException("Feed unavailable."));
        _catalog.ResolveVersionAsync("c.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("1.0.0"));
        var filesBefore = SnapshotFiles();
        _catalog.ClearReceivedCalls();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "--check-only");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(l => l.Contains("Update available") && l.Contains("'a.templates'") && l.Contains("1.0.0 to 2.0.0"))
            .And.Contain(l => l.Contains("Update check failed") && l.Contains("'b.templates'") && l.Contains("Feed unavailable"))
            .And.Contain(l => l.Contains("'c.templates' 1.0.0 is up to date"));
        SnapshotFiles().Should().BeEquivalentTo(filesBefore);
        await _catalog.DidNotReceive().OpenPackageAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("--check-only")]
    [InlineData("--dry-run")]
    public async Task Update_CheckOnlyTargetsRecordedFeedAndDoesNotRepairMissingArchive(string option)
    {
        const string otherFeed = "https://other.test/v3/index.json";
        await InstallForUpdateAsync("other.templates", "1.0.0");
        _catalog.GetSource(otherFeed).Returns(new PackageSource(otherFeed));
        ConfigureArchive("test.templates", "1.0.0");
        _catalog.ResolveVersionAsync("test.templates", "1.0.0", otherFeed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("1.0.0"));
        _catalog.OpenPackageAsync("test.templates", NuGetVersion.Parse("1.0.0"), otherFeed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive()));
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new TemplatePackageReference("test.templates", NuGetVersion.Parse("1.0.0"), otherFeed),
                TestContext.Current.CancellationToken);
            var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken))
                .Single(p => p.Identifier == "test.templates");
            File.Delete(package.MountPointUri);
        }

        _catalog.ResolveVersionAsync("test.templates", null, otherFeed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0"));
        var filesBefore = SnapshotFiles();
        _catalog.ClearReceivedCalls();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "TEST.TEMPLATES", option);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("Update available") && l.Contains("'test.templates'") && l.Contains("1.0.0 to 2.0.0"));
        _interaction.Lines.Should().Contain(l => l.Contains("local package archive is missing"));
        SnapshotFiles().Should().BeEquivalentTo(filesBefore);
        await _catalog.Received(1).ResolveVersionAsync("test.templates", null, otherFeed, false, Arg.Any<CancellationToken>());
        await _catalog.DidNotReceive().ResolveVersionAsync("other.templates", Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await _catalog.DidNotReceive().OpenPackageAsync(Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Update_CheckOnlyReportsMissingArchiveWhenPackageIsUpToDate()
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();
            File.Delete(package.MountPointUri);
        }

        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("1.0.0"));

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "--check-only");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("1.0.0 is up to date") && l.Contains("local package archive is missing"));
    }

    [Fact]
    public async Task Update_CheckOnlyIncludesPrereleasesForPrereleaseInstallation()
    {
        await InstallForUpdateAsync("test.templates", "2.0.0-preview.1");
        _catalog.ResolveVersionAsync("test.templates", null, Feed, true, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0-preview.2"));

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "--check-only");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("2.0.0-preview.1 to 2.0.0-preview.2"));
    }

    [Fact]
    public async Task Update_CheckOnlyWithEmptyHiveDoesNotCreateStorage()
    {
        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "--check-only");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("No managed template packages installed."));
        Directory.GetFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_CheckOnlyDoesNotRecreateMissingPackagesDirectory()
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();
            File.Delete(package.MountPointUri);
            Directory.Delete(Path.GetDirectoryName(package.MountPointUri)!);
        }

        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("1.0.0"));
        var filesBefore = SnapshotFiles();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "--check-only");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("'test.templates' 1.0.0 is up to date"));
        Directory.Exists(Path.Combine(_root, "templates", "packages")).Should().BeFalse();
        SnapshotFiles().Should().BeEquivalentTo(filesBefore);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_EmptyInventoryReportsNoManagedPackages(bool checkOnly)
    {
        string[] args = checkOnly ? ["--check-only"] : [];
        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), args);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("No managed template packages installed."));
    }

    [Theory]
    [InlineData("missing.templates", "not installed", false)]
    [InlineData("not a package", "NuGet package ID", false)]
    [InlineData("missing.templates", "not installed", true)]
    [InlineData("not a package", "NuGet package ID", true)]
    public async Task Update_InvalidOrUnknownPackageIsUserError(string packageId, string message, bool checkOnly)
    {
        var command = new TemplatesUpdateCommand(_factory, _interaction);
        string[] args = checkOnly ? [packageId, "--check-only"] : [packageId];

        Func<Task> act = () => InvokeAsync(command, args);

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain(message);
        error.InnerException.Should().BeOfType<TemplatePackageException>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_StorageFailuresAreUserErrorsWithInnerException(bool denied)
    {
        var factory = Substitute.For<ITemplaterFactory>();
        Exception failure = denied ? new UnauthorizedAccessException("Denied.") : new IOException("Unavailable.");
        factory.Create(Arg.Any<TemplateEngineContext>()).Throws(failure);
        var command = new TemplatesUpdateCommand(factory, _interaction);

        Func<Task> act = () => InvokeAsync(command);

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("local template storage");
        error.InnerException.Should().BeSameAs(failure);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Update_CancellationDuringCheckOrReplacementPropagatesWithoutReportingSuccess(bool duringDownload, bool checkOnly)
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        ConfigureArchive("test.templates", "2.0.0");
        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0"));
        if (duringDownload)
        {
            _catalog.OpenPackageAsync("test.templates", NuGetVersion.Parse("2.0.0"), Feed, Arg.Any<CancellationToken>())
                .ThrowsAsync(new OperationCanceledException());
        }
        else
        {
            _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>())
                .ThrowsAsync(new OperationCanceledException());
        }

        var command = new TemplatesUpdateCommand(_factory, _interaction);

        string[] args = checkOnly ? ["--check-only"] : [];
        Func<Task> act = () => InvokeAsync(command, args);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _interaction.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_CancellationAfterFailedReplacementKeepsRecoveryGuidanceVisible()
    {
        await InstallForUpdateAsync("a.templates", "1.0.0");
        await InstallForUpdateAsync("b.templates", "1.0.0");
        using var cancellation = new CancellationTokenSource();
        _catalog.ResolveVersionAsync("a.templates", null, Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0"));
        _catalog.ResolveVersionAsync("a.templates", "2.0.0", Feed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0"));
        _catalog.OpenPackageAsync("a.templates", NuGetVersion.Parse("2.0.0"), Feed, Arg.Any<CancellationToken>())
            .ThrowsAsync(new TemplatePackageException("Feed unavailable."));
        _catalog.ResolveVersionAsync("b.templates", null, Feed, false, Arg.Any<CancellationToken>()).Returns(call =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<NuGetVersion>(call.Arg<CancellationToken>());
        });
        var root = new RootCommand();
        root.Subcommands.Add(new TemplatesUpdateCommand(_factory, _interaction));

        Func<Task> act = () => root.Parse(["update"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _interaction.Lines.Should().Contain(l => l.Contains("previous version may have been removed")
            && l.Contains("func templates install a.templates --version 1.0.0") && l.Contains(Feed));
    }

    [Fact]
    public async Task Update_CanceledTokenDoesNotCreateEngine()
    {
        var factory = Substitute.For<ITemplaterFactory>();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var command = new TemplatesUpdateCommand(factory, _interaction);
        var root = new RootCommand();
        root.Subcommands.Add(command);

        Func<Task> act = () => root.Parse(["update"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.IsCancellationRequested.Should().BeTrue();
        factory.DidNotReceiveWithAnyArgs().Create(default!);
    }

    [Fact]
    public async Task Update_ForwardsLinkedInvocationCancellationToken()
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        using var cancellation = new CancellationTokenSource();
        bool canceledInTemplater = false;
        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>()).Returns(call =>
        {
            var token = call.Arg<CancellationToken>();
            cancellation.Cancel();
            canceledInTemplater = token.IsCancellationRequested;
            return Task.FromResult(NuGetVersion.Parse("1.0.0"));
        });
        var command = new TemplatesUpdateCommand(_factory, _interaction);
        var root = new RootCommand();
        root.Subcommands.Add(command);

        Func<Task> act = () => root.Parse(["update", "test.templates"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        canceledInTemplater.Should().BeTrue();
    }

    [Fact]
    public async Task Update_CheckOnlyCancellationAfterVersionResolverReturnsDoesNotReportResult()
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        using var cancellation = new CancellationTokenSource();
        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>()).Returns(call =>
        {
            cancellation.Cancel();
            return Task.FromResult(NuGetVersion.Parse("2.0.0"));
        });
        var root = new RootCommand();
        root.Subcommands.Add(new TemplatesUpdateCommand(_factory, _interaction));

        Func<Task> act = () => root.Parse(["update", "--check-only"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _interaction.Lines.Should().BeEmpty();
    }

    [Fact]
    public void Update_ConstructorsRejectNullDependencies()
    {
        Action noFactory = () => _ = new TemplatesUpdateCommand(null!, _interaction);
        Action noInteraction = () => _ = new TemplatesUpdateCommand(_factory, null!);

        noFactory.Should().Throw<ArgumentNullException>().WithParameterName("templaterFactory");
        noInteraction.Should().Throw<ArgumentNullException>().WithParameterName("interaction");
    }

    [Fact]
    public void Parent_ContainsOnlyApprovedSubcommandsWithoutProjectPath()
    {
        var parent = new TemplatesCommand(
            new TemplatesInstallCommand(_catalog, _factory, _interaction), new TemplatesUninstallCommand(_factory, _interaction),
            new TemplatesUpdateCommand(_factory, _interaction));

        parent.Subcommands.Select(c => c.Name).Should().Equal("install", "uninstall", "update");
        parent.Arguments.Should().BeEmpty();
        parent.Subcommands.SelectMany(c => c.Options).Should().NotContain(o => o.Name == "--stack" || o.Name == "--skip");
    }

    private async Task InstallForUpdateAsync(string id, string version)
    {
        ConfigureArchive(id, version);
        using Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        await templater.InstallPackageAsync(new TemplatePackageReference(id, NuGetVersion.Parse(version), Feed),
            TestContext.Current.CancellationToken);
    }

    private void ConfigureArchive(string id, string version)
    {
        var parsed = NuGetVersion.Parse(version);
        byte[] archive = TemplatePackageArchives.MakeArchive(version, id: id);
        _catalog.ResolveVersionAsync(id, version, Feed, false, Arg.Any<CancellationToken>()).Returns(parsed);
        _catalog.OpenPackageAsync(id, parsed, Feed, Arg.Any<CancellationToken>()).Returns(_ => new MemoryStream(archive));
    }

    private Dictionary<string, byte[]> SnapshotFiles()
        => Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);

    private static Task<int> InvokeAsync(FuncCliCommand command, params string[] arguments)
    {
        var root = new RootCommand();
        root.Subcommands.Add(command);
        return root.Parse([command.Name, .. arguments]).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
