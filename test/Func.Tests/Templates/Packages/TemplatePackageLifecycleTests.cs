// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Runtime.Versioning;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using NSubstitute;
using NuGet.Versioning;

using static Azure.Functions.Cli.Tests.Templates.Packages.TemplatePackageArchives;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplatePackageLifecycleTests : IAsyncDisposable
{
    private const string Feed = "https://templates.test/v3/index.json";
    private readonly VirtualTemplateFileSystem _fileSystem = new();
    private readonly string _root;
    private readonly ArchiveCatalog _catalog = new();
    private readonly IWorkloadTemplateSource _workloads = Substitute.For<IWorkloadTemplateSource>();
    private readonly ServiceProvider _services;
    private readonly ITemplaterFactory _factory;
    private readonly TemplateNuGetInstallerFactory _installerFactory;

    public TemplatePackageLifecycleTests()
    {
        _root = _fileSystem.Home;
        _fileSystem.CreateDirectory(_root);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _services = CreateServices(_root);
        _factory = _services.GetRequiredService<ITemplaterFactory>();
        _installerFactory = _services.GetServices<ICoreTemplateComponent>()
            .Select(component => component.Instance).OfType<TemplateNuGetInstallerFactory>().Single();
        _catalog.Archive = MakeArchive();
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public async Task Install_PersistsRemoteIdentityAndFeedAndSupportsDiscoveryAfterReopen()
    {
        var result = await InstallAsync();

        result.Should().Be(TemplatePackageInstallResult.Installed);
        using var templater = CreateTemplater();
        var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        package.Should().BeOfType<TemplateNuGetPackage>();
        package.Identifier.Should().Be("test.templates");
        package.Version.Should().Be("1.0.0");
        package.IsLocalPackage.Should().BeFalse();
        package.GetDetails().Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["PackageId"] = "test.templates",
            ["Version"] = "1.0.0",
            ["NuGetSource"] = Feed,
        });
        FileExists(package.MountPointUri).Should().BeTrue();
        package.LastChangeTime.Should().Be(_fileSystem.GetLastWriteTimeUtc(package.MountPointUri));
        Path.GetFileName(package.MountPointUri).Should().Be("test.templates.1.0.0.nupkg");
        GetFiles(Path.GetDirectoryName(package.MountPointUri)!, "*")
            .Should().Equal(package.MountPointUri);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
        _catalog.Downloads.Should().Equal((Feed, "1.0.0"));
    }

    [Fact]
    public async Task Install_ReplacementPreservesOriginalPackageIdSpelling()
    {
        const string id = "Test.Templates";
        _catalog.Archive = MakeArchive(id: id);
        await InstallAsync(id, "1.0.0", Feed);
        _catalog.Archive = MakeArchive("2.0.0", id: id);

        await InstallAsync("TEST.TEMPLATES", "2.0.0", Feed);

        var package = await ReadPackageAsync();
        package.Identifier.Should().Be(id);
        package.Version.Should().Be("2.0.0");
        Path.GetFileName(package.MountPointUri).Should().Be("Test.Templates.2.0.0.nupkg");
        await UninstallAsync("test.templates");
        using var reopened = CreateTemplater();
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("0.9.0")]
    [InlineData("1.0.0.4")]
    public async Task Install_ReplacesVersionAndRefreshesDiscoveryWithoutForcedRebuild(string version)
    {
        await InstallAsync();
        _catalog.Archive = MakeArchive(version);

        await InstallAsync(version);

        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be(version);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be($"Test.{version}");
    }

    [Fact]
    public async Task Install_PackageChangesInvalidateDiscoveryInSameTemplater()
    {
        using var templater = CreateTemplater();
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
        await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");

        await templater.InstallPackageAsync(Reference("2.0.0"), TestContext.Current.CancellationToken);

        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.2.0.0");
        await templater.UninstallPackageAsync("test.templates", TestContext.Current.CancellationToken);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Install_DoesNotPreScanTemplatesOrValidateHostMetadata(bool includeTemplate, bool invalidHost)
    {
        _catalog.Archive = MakeArchive(includeTemplate: includeTemplate, invalidHost: invalidHost);

        var result = await InstallAsync();

        result.Should().Be(TemplatePackageInstallResult.Installed);
        (await ReadPackageAsync()).Version.Should().Be("1.0.0");
    }

    [Theory]
    [InlineData("Template")]
    [InlineData("Other")]
    [InlineData("FuncTemplate,Other")]
    public async Task Install_RejectsPackagesWithoutOnlyFuncTemplateType(string types)
    {
        _catalog.Archive = MakeArchive(types: types);

        Func<Task> act = () => InstallAsync();

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*must be a FuncTemplate package*");
        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        GetFiles(_root, "*.nupkg").Should().BeEmpty();
    }

    [Theory]
    [InlineData("other.templates", "1.0.0")]
    [InlineData("test.templates", "2.0.0")]
    public async Task Install_RejectsWrongPackageIdentity(string id, string version)
    {
        _catalog.Archive = MakeArchive(version, id: id);

        Func<Task> act = () => InstallAsync();

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*does not match*");
        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        GetFiles(_root, "*.nupkg").Should().BeEmpty();
    }

    [Fact]
    public async Task Install_RejectsInvalidReplacementAndPreservesPriorVersion()
    {
        await InstallAsync();
        TemplateNuGetPackage previous = (await ReadPackageAsync()).Should().BeOfType<TemplateNuGetPackage>().Subject;
        string previousPath = previous.MountPointUri;
        _catalog.Archive = MakeArchive("2.0.0", types: "Other");

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*must be a FuncTemplate package*");
        FileExists(previousPath).Should().BeTrue();
        _catalog.LastDownload.Should().BeAssignableTo<Stream>().Which.CanRead.Should().BeFalse();
        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_RetryAfterFailedPreflightKeepsOriginalVersion(bool reopen)
    {
        using var templater = CreateTemplater();
        await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        var path = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle();
        _catalog.FailDownload = true;
        Func<Task> replace = () => templater.InstallPackageAsync(Reference("2.0.0"), TestContext.Current.CancellationToken);
        await replace.Should().ThrowAsync<TemplatePackageException>();
        FileExists(path).Should().BeTrue();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
        _catalog.FailDownload = false;
        _catalog.Archive = MakeArchive("2.0.0");
        using var reopened = reopen ? CreateTemplater() : null;
        var retryTemplater = reopened ?? templater;

        var result = await retryTemplater.InstallPackageAsync(Reference("2.0.0"), TestContext.Current.CancellationToken);

        result.Should().Be(TemplatePackageInstallResult.Installed);
        (await retryTemplater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("2.0.0");
        FileExists(path).Should().BeFalse();
        (await retryTemplater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.2.0.0");
        using var verification = CreateTemplater();
        (await verification.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle();
        (await verification.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_MissingArchiveReinstallsSameVersion(bool reopen)
    {
        const string repairFeed = "https://repair.test/index.json";
        using var templater = CreateTemplater();
        await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        var path = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle();
        DeleteFile(path);
        using var reopened = reopen ? CreateTemplater() : null;
        var retryTemplater = reopened ?? templater;

        var result = await retryTemplater.InstallPackageAsync(Reference(source: repairFeed), TestContext.Current.CancellationToken);

        result.Should().Be(TemplatePackageInstallResult.Installed);
        FileExists(path).Should().BeTrue();
        (await retryTemplater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle();
        (await retryTemplater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
        _catalog.Downloads.Should().HaveCount(2);
        using var verification = CreateTemplater();
        (await verification.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.GetDetails()["NuGetSource"].Should().Be(repairFeed);
        (await verification.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
    }

    [Fact]
    public async Task Install_MissingArchiveReportsDownloadFailureAndCanBeRetried()
    {
        using var templater = CreateTemplater();
        await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        var path = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        DeleteFile(path);
        _catalog.FailDownload = true;

        Func<Task> repair = () => templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<TemplatePackageException>().WithMessage("*Feed unavailable*Check --source*");
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");
        FileExists(path).Should().BeFalse();
        _catalog.FailDownload = false;
        (await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken))
            .Should().Be(TemplatePackageInstallResult.Installed);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
    }

    [Fact]
    public async Task Install_MissingArchiveReportsFailureToRemoveStaleRegistration()
    {
        using var templater = CreateTemplater();
        await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        var path = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        DeleteFile(path);
        _fileSystem.LockedFiles.Add(path);

        Func<Task> repair = () => templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<TemplatePackageException>().WithMessage("*Could not repair*Cannot remove*");
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle();
        _catalog.Downloads.Should().HaveCount(2);
    }

    [Fact]
    public async Task Install_InvalidVersionFailsBeforeRemovingExistingVersion()
    {
        await InstallAsync();

        Func<Task> act = () => InstallAsync("1.*");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*exact version*");
        (await ReadPackageAsync()).Version.Should().Be("1.0.0");
        _catalog.Downloads.Should().HaveCount(1);
    }

    [Theory]
    [InlineData("https://user:secret@feed.test/index.json")]
    [InlineData("https://feed.test/index.json?token=secret")]
    [InlineData("https://feed.test/index.json#secret")]
    public async Task Install_RejectsCredentialBearingSourcesWithoutPersistingOrEchoingThem(string source)
    {
        Func<Task> act = () => InstallAsync("test.templates", "1.0.0", source);

        var error = await act.Should().ThrowAsync<TemplatePackageException>();
        error.Which.ToString().Should().NotContain("secret");
        _catalog.Downloads.Should().BeEmpty();
        GetFiles(_root, "*").Should().BeEmpty();
    }

    [Fact]
    public async Task Install_OrphanedTargetFileIsReplaceable()
    {
        await InstallAsync();
        var oldPath = (await ReadPackageAsync()).MountPointUri;
        await UninstallAsync("test.templates");
        await _fileSystem.WriteAllTextAsync(oldPath, "interrupted download", TestContext.Current.CancellationToken);
        using (var interrupted = CreateTemplater())
        {
            (await interrupted.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }

        var result = await InstallAsync();

        result.Should().Be(TemplatePackageInstallResult.Installed);
        using var templater = CreateTemplater();
        var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        package.MountPointUri.Should().Be(oldPath);
        ReadAllBytes(oldPath).Should().Equal(_catalog.Archive);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
    }

    [Fact]
    public async Task Install_MidDownloadFailureReportsDownloadErrorAndLeavesNothingInstalled()
    {
        _catalog.DownloadException = new IOException("The response ended prematurely.");
        const string source = "https://templates.test/feeds/sensitive-path/index.json";

        Func<Task> act = () => InstallAsync("test.templates", "1.0.0", source);

        var error = await act.Should().ThrowAsync<TemplatePackageException>();
        error.WithMessage("*Could not download 'test.templates' 1.0.0.*Check your network connection and --source*");
        error.Which.Message.Should().NotContain("sensitive-path");
        error.Which.Message.Should().NotContain("local template storage");
        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        GetFiles(_root, "*.nupkg").Should().BeEmpty();
    }

    [Fact]
    public async Task Install_NullPackageIsRejected()
    {
        using var templater = CreateTemplater();

        Func<Task> act = () => templater.InstallPackageAsync(null!, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("package");
    }

    [Fact]
    public async Task Uninstall_RemovesRegistrationContentAndDiscoveryWithoutContactingFeed()
    {
        await InstallAsync();
        var path = (await ReadPackageAsync()).MountPointUri;
        _catalog.FailDownload = true;

        await UninstallAsync("TEST.TEMPLATES");

        FileExists(path).Should().BeFalse();
        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
        _catalog.Downloads.Should().HaveCount(1);
    }

    [Fact]
    public async Task Uninstall_MissingArchive_RemovesRegistration()
    {
        await InstallAsync();
        var package = await ReadPackageAsync();
        DeleteFile(package.MountPointUri);

        await UninstallAsync(package.Identifier);

        using var reopened = CreateTemplater();
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task Uninstall_ReportsUnknownPackage()
    {
        Func<Task> act = () => UninstallAsync("test.templates");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*not installed*");
        _fileSystem.DirectoryExists(_root).Should().BeTrue();
        _catalog.Downloads.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_WorkloadTemplatesAreNotManagedUpdateTargets(bool checkOnly)
    {
        string workloadRoot = Path.Combine(_root, "workload-templates");
        _fileSystem.CreateDirectory(workloadRoot);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(workloadRoot, "workload.templates", "1.0.0", DateTime.UtcNow)]);
        using Templater templater = _services.GetRequiredService<ITemplaterFactory>()
            .Create(new(WorkingDirectory.FromExplicit(_root)));

        List<TemplatePackageUpdateResult> results = [];
        await foreach (var result in templater.UpdatePackagesAsync(null, checkOnly, TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        async Task UpdateWorkloadAsync()
        {
            await foreach (var result in templater.UpdatePackagesAsync("workload.templates", checkOnly, TestContext.Current.CancellationToken))
            {
                results.Add(result);
            }
        }

        results.Should().BeEmpty();
        await ((Func<Task>)UpdateWorkloadAsync).Should().ThrowAsync<TemplatePackageException>().WithMessage("*not installed*");
        _catalog.Resolutions.Should().BeEmpty();
        _catalog.Downloads.Should().BeEmpty();
        _fileSystem.DirectoryExists(workloadRoot).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_CheckOnlyReadsRealRegistrationsWithoutHiveWrites(bool removeHostVersionDirectory)
    {
        await InstallAsync();
        _catalog.LatestVersion = "2.0.0";
        string settingsDirectory = Path.Combine(_root, "templates");
        string[] registrationFiles = GetFiles(settingsDirectory, "packages.json");
        registrationFiles.Should().ContainSingle();
        string registrationFile = registrationFiles[0];
        Cli.IO.IFile registration = _fileSystem.FileSystem.GetFile(registrationFile);
        registration.Attributes |= FileAttributes.ReadOnly;

        if (removeHostVersionDirectory)
        {
            using Templater templater = CreateTemplater();
            _fileSystem.DeleteDirectory(templater.Settings.Paths.HostVersionSettingsDir);
        }

        IFileSystem fileSystem = CreateReadOnlyFileSystem();
        ReadOnlyTrackingFileSystem engineFileSystem = new(_fileSystem.FileSystem);
        await using ServiceProvider checkServices = CreateServices(_root, fileSystem, engineFileSystem);
        ITemplaterFactory factory = checkServices.GetRequiredService<ITemplaterFactory>();
        using Templater check = factory.CreateForCheckOnly(new(WorkingDirectory.FromExplicit(_root)));

        List<TemplatePackageUpdateResult> results = [];
        await foreach (TemplatePackageUpdateResult result in check.UpdatePackagesAsync(
            null, checkOnly: true, TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        results.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new TemplatePackageUpdateResult("test.templates", "1.0.0", "2.0.0", null));
        engineFileSystem.WriteAttempts.Should().BeEmpty();
        AssertNoFileSystemWrites(fileSystem);
        (registration.Attributes & FileAttributes.ReadOnly).Should().Be(FileAttributes.ReadOnly);
    }

    [Fact]
    public async Task Update_CheckOnlyDoesNotCreateAMissingHive()
    {
        IFileSystem fileSystem = CreateReadOnlyFileSystem();
        ReadOnlyTrackingFileSystem engineFileSystem = new(_fileSystem.FileSystem);
        await using ServiceProvider checkServices = CreateServices(_root, fileSystem, engineFileSystem);
        ITemplaterFactory factory = checkServices.GetRequiredService<ITemplaterFactory>();
        using Templater check = factory.CreateForCheckOnly(new(WorkingDirectory.FromExplicit(_root)));

        List<TemplatePackageUpdateResult> results = [];
        await foreach (TemplatePackageUpdateResult result in check.UpdatePackagesAsync(
            null, checkOnly: true, TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        results.Should().BeEmpty();
        _fileSystem.DirectoryExists(Path.Combine(_root, "templates")).Should().BeFalse();
        engineFileSystem.WriteAttempts.Should().BeEmpty();
        AssertNoFileSystemWrites(fileSystem);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public async Task Update_MissingArchiveStatusReflectsOperationStart(
        bool checkOnly, bool failRepair, bool expectedRepaired)
    {
        await InstallAsync();
        using (Templater templater = CreateTemplater())
        {
            TemplateNuGetPackage package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken))
                .OfType<TemplateNuGetPackage>().Single();
            DeleteFile(package.MountPointUri);
        }

        if (failRepair)
        {
            _catalog.FailDownload = true;
        }

        using Templater check = CreateTemplater();
        List<TemplatePackageUpdateResult> results = [];
        await foreach (TemplatePackageUpdateResult updateResult in check.UpdatePackagesAsync(
            "test.templates", checkOnly, TestContext.Current.CancellationToken))
        {
            results.Add(updateResult);
        }

        TemplatePackageUpdateResult result = results.Should().ContainSingle().Subject;
        result.MissingArchive.Should().BeTrue();
        result.Repaired.Should().Be(expectedRepaired);
    }

    [Fact]
    public async Task Installer_UpdateChecksAndUpdatesUseSerializedFeedNotCurrentDefault()
    {
        await InstallAsync();
        _catalog.Options.Source = "https://changed.test/index.json";
        _catalog.LatestVersion = "2.0.0";
        _catalog.Archive = MakeArchive("2.0.0");
        using var templater = CreateTemplater();
        var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();

        var checks = await package.ManagedProvider.GetLatestVersionsAsync([package], TestContext.Current.CancellationToken);
        var updates = await package.ManagedProvider.UpdateAsync([new UpdateRequest(package, "2.0.0")], TestContext.Current.CancellationToken);

        checks.Should().ContainSingle().Which.Success.Should().BeTrue();
        checks.Single().LatestVersion.Should().Be("2.0.0");
        updates.Should().ContainSingle().Which.Success.Should().BeTrue();
        _catalog.Resolutions.Should().Contain((Feed, null, false));
        _catalog.Downloads.Should().Equal((Feed, "1.0.0"), (Feed, "2.0.0"));
        using var reopened = CreateTemplater();
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("2.0.0");
        (await reopened.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.2.0.0");
    }

    [Fact]
    public async Task Installer_PrereleaseUpdateChecksAllowPrereleases()
    {
        _catalog.Archive = MakeArchive("1.0.0-preview.1");
        await InstallAsync("1.0.0-preview.1");
        _catalog.LatestVersion = "1.0.0-preview.2";
        var package = await ReadPackageAsync();

        var checks = await package.Installer.GetLatestVersionAsync([package], package.ManagedProvider, TestContext.Current.CancellationToken);

        checks.Should().ContainSingle().Which.LatestVersion.Should().Be("1.0.0-preview.2");
        _catalog.Resolutions.Should().Contain((Feed, null, true));
    }

    [Fact]
    public async Task Installer_UpdateFailureDoesNotRestorePreviousPackage()
    {
        await InstallAsync();
        using var templater = CreateTemplater();
        var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();
        _catalog.FailDownload = true;

        var results = await package.ManagedProvider.UpdateAsync([new UpdateRequest(package, "2.0.0")], TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.Success.Should().BeFalse();
        FileExists(package.MountPointUri).Should().BeFalse();
        using var reopened = CreateTemplater();
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task Installer_SerializationRoundTripsAndRejectsWrongFactoryOrMissingDetails()
    {
        await InstallAsync();
        var package = await ReadPackageAsync();
        var installer = (ISerializableInstaller)package.Installer;
        var data = installer.Serialize(package);

        var restored = installer.Deserialize(package.ManagedProvider, data);

        restored.Identifier.Should().Be(package.Identifier);
        restored.Version.Should().Be(package.Version);
        restored.MountPointUri.Should().Be(package.MountPointUri);
        restored.GetDetails().Should().BeEquivalentTo(package.GetDetails());
        Action wrongFactory = () => installer.Deserialize(package.ManagedProvider,
            new TemplatePackageData(Guid.NewGuid(), data.MountPointUri, data.LastChangeTime, data.Details));
        wrongFactory.Should().Throw<ArgumentException>();
        Action missingDetails = () => installer.Deserialize(package.ManagedProvider,
            new TemplatePackageData(data.InstallerId, data.MountPointUri, data.LastChangeTime, new Dictionary<string, string>()));
        missingDetails.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Installer_Deserialize_PreservesStoredPathWithoutCheckingInstallDirectory()
    {
        await InstallAsync();
        var package = await ReadPackageAsync();
        var installer = (ISerializableInstaller)package.Installer;
        var data = installer.Serialize(package);
        string storedPath = Path.Combine(_root, "other", "package.nupkg");

        var restored = installer.Deserialize(package.ManagedProvider,
            new TemplatePackageData(data.InstallerId, storedPath, data.LastChangeTime, data.Details));

        restored.MountPointUri.Should().Be(storedPath);
    }

    [Fact]
    public async Task Installer_Deserialize_DirectoryAliasPreservesSerializedMountPath()
    {
        await InstallAsync();
        var package = await ReadPackageAsync();
        var installer = (ISerializableInstaller)package.Installer;
        var data = installer.Serialize(package);
        string alias = Path.Combine(Path.GetDirectoryName(data.MountPointUri)!, ".", Path.GetFileName(data.MountPointUri));

        var restored = installer.Deserialize(package.ManagedProvider,
            new TemplatePackageData(data.InstallerId, alias, data.LastChangeTime, data.Details));

        restored.MountPointUri.Should().Be(alias);
    }

    [Fact]
    public async Task Resolve_CancellationIsPropagatedBeforeDownload()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        Func<Task> act = () => _catalog.ResolvePackageAsync("test.templates", "1.0.0", Feed, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _catalog.Downloads.Should().BeEmpty();
    }

    [Fact]
    public async Task Installer_DownloadCancellationPropagatesWithoutWritingTarget()
    {
        using var cancellation = new CancellationTokenSource();
        _catalog.BeforeDownload = cancellation.Cancel;
        using var templater = CreateTemplater();

        Func<Task> act = () => templater.InstallPackageAsync(Reference(), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        GetFiles(_root, "*.nupkg").Should().BeEmpty();
    }

    [Theory]
    [InlineData("file:///local/feed")]
    [InlineData("https://user:secret@feed.test/index.json")]
    public async Task Installer_RejectsInvalidSourcesWithoutEchoingThem(string source)
    {
        using var templater = CreateTemplater();

        Func<Task> act = () => templater.InstallPackageAsync(Reference(source: source), TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<TemplatePackageException>();
        error.Which.Message.Should().NotContain("secret");
        _catalog.Downloads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("C:\\templates\\package.nupkg", null, false)]
    [InlineData("test.templates", "1.*", false)]
    [InlineData("test.templates", "1.0.0", true)]
    [InlineData("test.templates", null, true)]
    public async Task Installer_CanInstallOnlyRemoteIdsWithExactOrUnspecifiedVersions(string id, string? version, bool expected)
    {
        using var templater = CreateTemplater();
        var installer = _installerFactory.CreateInstaller(templater.Settings, Path.Combine(_root, "packages"));

        var supported = await installer.CanInstallAsync(new InstallRequest(id, version), TestContext.Current.CancellationToken);

        supported.Should().Be(expected);
    }

    [Fact]
    public void Factory_InvalidEngineOrInstallPathIsRejected()
    {
        using var templater = CreateTemplater();

        Action noSettings = () => _installerFactory.CreateInstaller(null!, _root);
        Action noPath = () => _installerFactory.CreateInstaller(templater.Settings, "");

        noSettings.Should().Throw<ArgumentNullException>().WithParameterName("settings");
        noPath.Should().Throw<ArgumentException>().WithParameterName("installPath");
    }

    [Theory]
    [InlineData("not a zip file", false)]
    [InlineData("<package><metadata>", true)]
    [InlineData("<package><metadata><id>test.templates</id><version>invalid</version></metadata></package>", true)]
    public async Task Verifier_MalformedArchivesAreReportedAsPackageErrors(string contents, bool nuspec)
    {
        using var archive = new MemoryStream();
        if (nuspec)
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true);
            using var writer = new StreamWriter(zip.CreateEntry("test.nuspec").Open());
            writer.Write(contents);
        }
        else
        {
            await archive.WriteAsync(System.Text.Encoding.UTF8.GetBytes(contents), TestContext.Current.CancellationToken);
        }

        archive.Position = 0;
        Func<Task> act = () => new TemplatePackageVerifier().VerifyAsync(
            archive, "test.templates", NuGetVersion.Parse("1.0.0"), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplatePackageException>();
    }

    [Fact]
    public async Task Verifier_RejectsUnsignedArchive()
    {
        var verifier = new TemplatePackageVerifier();
        using var archive = new MemoryStream(_catalog.Archive);

        Func<Task> act = () => verifier.VerifyAsync(archive, "test.templates", NuGetVersion.Parse("1.0.0"), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*requires a primary author signature*");
    }

    [Fact]
    public async Task Verifier_AcceptsSignedArchiveFromAllowlistedPublisher()
    {
        (byte[] signed, string fingerprint) = await SignArchiveAsync(_catalog.Archive);
        using var archive = new MemoryStream(signed);
        var verifier = new AllowlistedFixtureTemplatePackageVerifier(fingerprint, fingerprint);

        await verifier.VerifyAsync(archive, "test.templates", NuGetVersion.Parse("1.0.0"), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Verifier_RejectsOtherwiseValidSignatureFromPublisherNotOnAllowlist()
    {
        (byte[] signed, string fingerprint) = await SignArchiveAsync(_catalog.Archive);
        using var archive = new MemoryStream(signed);
        var verifier = new AllowlistedFixtureTemplatePackageVerifier(fingerprint, new string('0', 64));

        Func<Task> act = () => verifier.VerifyAsync(archive, "test.templates", NuGetVersion.Parse("1.0.0"), TestContext.Current.CancellationToken);

        var failure = await act.Should().ThrowAsync<TemplatePackageException>();
        failure.Which.Message.Should().Contain("does not match any certificate fingerprint in the allow list")
            .And.Contain("Use a package signed by an approved publisher.")
            .And.NotContain("certificate trust store");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Factory_PreparedArchiveRetainsTheDownloadUntilConsumedOrReleased(bool consume)
    {
        Guid token;
        using (var prepared = await _installerFactory.PreparePackageAsync(Reference(), TestContext.Current.CancellationToken))
        {
            token = prepared.Token;
            _catalog.LastDownload.Should().BeAssignableTo<Stream>().Which.CanRead.Should().BeTrue();
            if (consume)
            {
                await using var archive = _installerFactory.TakePreparedArchive(token);
                archive.Should().BeSameAs(_catalog.LastDownload);
                archive.Position.Should().Be(0);
            }
        }

        _catalog.LastDownload.Should().BeAssignableTo<Stream>().Which.CanRead.Should().BeFalse();
        Action takeAgain = () => _installerFactory.TakePreparedArchive(token);
        takeAgain.Should().Throw<TemplatePackageException>().WithMessage("*no longer available*");
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("verifier")]
    [InlineData("fileSystem")]
    public void Factory_NullDependenciesAreRejected(string parameter)
    {
        Action act = () => _ = new TemplateNuGetInstallerFactory(
            parameter == "catalog" ? null! : _catalog,
            parameter == "verifier" ? null! : new TemplatePackageVerifier(),
            parameter == "fileSystem" ? null! : _fileSystem);

        act.Should().Throw<ArgumentNullException>().WithParameterName(parameter);
    }

    private ServiceProvider CreateServices(
        string home, IFileSystem? fileSystem = null, Cli.IO.IFileSystem? templateFileSystem = null)
        => CreateServices(home, fileSystem ?? _fileSystem, templateFileSystem ?? _fileSystem.FileSystem, _workloads, _catalog);

    private static ServiceProvider CreateServices(
        string home, IFileSystem fileSystem, Cli.IO.IFileSystem templateFileSystem, IWorkloadTemplateSource workloads, ArchiveCatalog catalog)
        => new ServiceCollection()
            .AddSingleton(fileSystem)
            .AddSingleton(templateFileSystem)
            .AddSingleton(workloads)
            .AddSingleton(new CliConfigurationPathsOptions(home))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddTemplateCatalog()
            .AddSingleton<TemplatePackageVerifier, FixtureTemplatePackageVerifier>()
            .AddSingleton<TemplateCatalog>(catalog)
            .AddTemplating()
            .BuildServiceProvider();

    private IFileSystem CreateReadOnlyFileSystem()
    {
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        fileSystem.GetFileInfo(Arg.Any<string>())
            .Returns(call => _fileSystem.GetFileInfo(call.Arg<string>()));
        return fileSystem;
    }

    private static void AssertNoFileSystemWrites(IFileSystem fileSystem)
    {
        string[] writeMethods =
        [
            nameof(IFileSystem.WriteAllTextAsync),
            nameof(IFileSystem.SaveStreamToFileAsync),
            nameof(IFileSystem.MoveFile),
            nameof(IFileSystem.CopyFile),
            nameof(IFileSystem.DeleteFile),
            nameof(IFileSystem.DeleteFileIfExistsAsync),
            nameof(IFileSystem.CreateDirectory),
            nameof(IFileSystem.CreateTempDirectory),
            nameof(IFileSystem.CopyDirectory),
            nameof(IFileSystem.DeleteDirectory),
            nameof(IFileSystem.ExtractZip),
            nameof(IFileSystem.ExtractTarGz),
        ];

        fileSystem.ReceivedCalls().Should().NotContain(call => writeMethods.Contains(call.GetMethodInfo().Name));
    }

    private bool FileExists(string path) => _fileSystem.FileExists(path);

    private void DeleteFile(string path) => _fileSystem.DeleteFile(path);

    private string[] GetFiles(string directory, string searchPattern) => [.. _fileSystem.FileSystem.GetDirectory(directory)
        .EnumerateFiles(searchPattern, SearchOption.AllDirectories).Select(file => file.FullName)];

    private byte[] ReadAllBytes(string path)
    {
        using var source = _fileSystem.OpenReadIfExists(path)!;
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        return bytes.ToArray();
    }

    private Templater CreateTemplater() => _factory.Create(new(WorkingDirectory.FromExplicit(_root)));

    private static TemplatePackageReference Reference(string version = "1.0.0", string source = Feed)
        => new("test.templates", NuGetVersion.Parse(version), source);

    private Task<TemplatePackageInstallResult> InstallAsync(string version = "1.0.0") => InstallAsync("test.templates", version, Feed);

    private async Task<TemplatePackageInstallResult> InstallAsync(string packageId, string version, string source)
    {
        var package = await _catalog.ResolvePackageAsync(packageId, version, source, false, TestContext.Current.CancellationToken);
        using var templater = CreateTemplater();
        return await templater.InstallPackageAsync(package, TestContext.Current.CancellationToken);
    }

    private async Task UninstallAsync(string packageId)
    {
        using var templater = CreateTemplater();
        await templater.UninstallPackageAsync(packageId, TestContext.Current.CancellationToken);
    }

    private async Task<IManagedTemplatePackage> ReadPackageAsync()
    {
        using var templater = CreateTemplater();
        return (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();
    }

    /// <summary>
    /// Covers home-path aliasing that only real case- or normalization-insensitive volumes produce.
    /// </summary>
    public sealed class PhysicalPathAliasTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "func-template-alias-" + Guid.NewGuid().ToString("N"));
        private readonly ArchiveCatalog _catalog = new() { Archive = MakeArchive() };
        private readonly IWorkloadTemplateSource _workloads = Substitute.For<IWorkloadTemplateSource>();

        public PhysicalPathAliasTests()
        {
            Directory.CreateDirectory(_root);
            _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup: Windows agents can briefly hold newly written hive files open.
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Uninstall_HomeCasingAlias_PreservesStoredPathAndRemovesRegistration(bool removeArchive)
        {
            string alias = Path.Combine(Path.GetDirectoryName(_root)!, Path.GetFileName(_root).ToUpperInvariant());
            Assert.SkipUnless(Directory.Exists(alias), "Requires a case-insensitive filesystem.");
            await using var originalServices = CreateServices(_root);
            var originalFactory = originalServices.GetRequiredService<ITemplaterFactory>();
            string originalPath;
            using (var templater = originalFactory.Create(new(WorkingDirectory.FromExplicit(_root))))
            {
                await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
                originalPath = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
            }

            if (removeArchive)
            {
                File.Delete(originalPath);
            }

            await using var services = CreateServices(alias);
            var factory = services.GetRequiredService<ITemplaterFactory>();
            using (var templater = factory.Create(new(WorkingDirectory.FromExplicit(alias))))
            {
                var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
                package.MountPointUri.Should().Be(originalPath);
                await templater.UninstallPackageAsync("TEST.TEMPLATES", TestContext.Current.CancellationToken);
            }

            File.Exists(originalPath).Should().BeFalse();
            using var reopened = originalFactory.Create(new(WorkingDirectory.FromExplicit(_root)));
            (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }

        [Fact]
        public async Task Uninstall_HomeUnicodeNormalizationAlias_RemovesRegistration()
        {
            string home = Path.Combine(_root, "hom\u00e9");
            string alias = Path.Combine(_root, "home\u0301");
            Directory.CreateDirectory(home);
            Assert.SkipUnless(Directory.Exists(alias), "Requires a normalization-insensitive filesystem.");
            await using var originalServices = CreateServices(home);
            var originalFactory = originalServices.GetRequiredService<ITemplaterFactory>();
            using (var templater = originalFactory.Create(new(WorkingDirectory.FromExplicit(home))))
            {
                await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
            }

            await using var aliasServices = CreateServices(alias);
            using (var templater = aliasServices.GetRequiredService<ITemplaterFactory>().Create(new(WorkingDirectory.FromExplicit(alias))))
            {
                await templater.UninstallPackageAsync("test.templates", TestContext.Current.CancellationToken);
            }

            using var reopened = originalFactory.Create(new(WorkingDirectory.FromExplicit(home)));
            (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }

        private ServiceProvider CreateServices(string home)
            => TemplatePackageLifecycleTests.CreateServices(home, new PhysicalFileSystem(), new Cli.IO.SystemFileSystem(), _workloads, _catalog);
    }

    public sealed class VirtualFileSystemTests
    {
        [Fact]
        public async Task Install_SameVersionIgnoresFeedAndPackageIdCasing()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var fileSystem = new VirtualTemplateFileSystem();
            var catalog = new ArchiveCatalog { Archive = MakeArchive() };
            var workloads = Substitute.For<IWorkloadTemplateSource>();
            workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
            await using var services = CreateServices(fileSystem.Home, fileSystem, fileSystem.FileSystem, workloads, catalog);
            var factory = services.GetRequiredService<ITemplaterFactory>();
            var context = new TemplateEngineContext(WorkingDirectory.FromExplicit(fileSystem.Home));
            using (var installer = factory.Create(context))
            {
                await installer.InstallPackageAsync(Reference(), cancellationToken);
            }

            var reference = await catalog.ResolvePackageAsync("TEST.TEMPLATES", "1.0", "https://other.test/index.json", false, cancellationToken);
            TemplatePackageInstallResult result;
            using (var reopened = factory.Create(context))
            {
                result = await reopened.InstallPackageAsync(reference, cancellationToken);
            }

            result.Should().Be(TemplatePackageInstallResult.AlreadyInstalled);
            catalog.Downloads.Should().HaveCount(1);
            using var reader = factory.Create(context);
            (await reader.GetManagedPackagesAsync(cancellationToken)).Single().GetDetails()["NuGetSource"].Should().Be(Feed);
        }
    }

    private sealed class ArchiveCatalog(TemplateCatalogOptions options) : TemplateCatalog(
        Microsoft.Extensions.Options.Options.Create(options), _ => throw new InvalidOperationException("No networking in installer tests."))
    {
        public ArchiveCatalog()
            : this(new TemplateCatalogOptions { Source = Feed })
        {
        }

        internal TemplateCatalogOptions Options { get; } = options;

        internal byte[] Archive { get; set; } = [];

        internal Stream? LastDownload { get; private set; }

        internal string LatestVersion { get; set; } = "1.0.0";

        internal bool FailDownload { get; set; }

        internal Exception? DownloadException { get; set; }

        internal Action? BeforeDownload { get; set; }

        internal List<(string Source, string Version)> Downloads { get; } = [];

        internal List<(string Source, string? Version, bool Prerelease)> Resolutions { get; } = [];

        public override Task<NuGetVersion> ResolveVersionAsync(
            string packageId, string? version, string? source, bool prerelease, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Resolutions.Add((source!, version, prerelease));
            return version is not null
                ? base.ResolveVersionAsync(packageId, version, source, prerelease, cancellationToken)
                : Task.FromResult(NuGetVersion.Parse(LatestVersion));
        }

        public override Task<Stream> OpenPackageAsync(
            string packageId, NuGetVersion version, string? source, CancellationToken cancellationToken)
        {
            BeforeDownload?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            Downloads.Add((source!, version.ToNormalizedString()));
            if (FailDownload)
            {
                throw new TemplatePackageException("Feed unavailable. Check --source.");
            }

            if (DownloadException is not null)
            {
                throw DownloadException;
            }

            Stream download = new MemoryStream(Archive, writable: false);
            LastDownload = download;
            return Task.FromResult(download);
        }
    }

    private sealed class ReadOnlyTrackingFileSystem(Cli.IO.IFileSystem inner) : Cli.IO.IFileSystem
    {
        private readonly Cli.IO.IFileSystem _inner = inner;

        internal List<string> WriteAttempts { get; } = [];

        public Cli.IO.IDirectory CurrentDirectory => Wrap(_inner.CurrentDirectory);

        public Cli.IO.IDirectory TempDirectory => Wrap(_inner.TempDirectory);

        public Cli.IO.IFile GetFile(string path) => Wrap(_inner.GetFile(path));

        public Cli.IO.IDirectory GetDirectory(string path) => Wrap(_inner.GetDirectory(path));

        [return: NotNullIfNotNull(nameof(file))]
        private TrackingFile? Wrap(Cli.IO.IFile? file) => file is null ? null : new(this, file);

        [return: NotNullIfNotNull(nameof(directory))]
        private TrackingDirectory? Wrap(Cli.IO.IDirectory? directory) => directory is null ? null : new(this, directory);

        private InvalidOperationException RejectWrite(string operation)
        {
            WriteAttempts.Add(operation);
            return new InvalidOperationException($"Unexpected template hive write: {operation}.");
        }

        private abstract class TrackingEntry(ReadOnlyTrackingFileSystem fileSystem, Cli.IO.IFileSystemEntry inner)
        {
            protected ReadOnlyTrackingFileSystem Owner { get; } = fileSystem;

            public Cli.IO.IFileSystem FileSystem => Owner;

            public string FullName => inner.FullName;

            public string Name => inner.Name;

            public bool Exists => inner.Exists;

            public DateTime LastWriteTimeUtc
            {
                get => inner.LastWriteTimeUtc;
                set => throw Owner.RejectWrite("SetLastWriteTimeUtc");
            }

            public FileAttributes Attributes
            {
                get => inner.Attributes;
                set => throw Owner.RejectWrite("SetAttributes");
            }

            [UnsupportedOSPlatform("windows")]
            public UnixFileMode UnixFileMode
            {
                get => inner.UnixFileMode;
                set => throw Owner.RejectWrite("SetUnixFileMode");
            }
        }

        private sealed class TrackingFile(ReadOnlyTrackingFileSystem fileSystem, Cli.IO.IFile inner)
            : TrackingEntry(fileSystem, inner), Cli.IO.IFile
        {
            public long Length => inner.Length;

            public Cli.IO.IDirectory? Directory => Owner.Wrap(inner.Directory);

            public Stream Create(bool overwrite = true) => throw Owner.RejectWrite("CreateFile");

            public Stream Open(FileStreamOptions options) => options.Access == FileAccess.Read && options.Mode == FileMode.Open
                ? inner.Open(options)
                : throw Owner.RejectWrite("OpenWrite");

            public Task<string> ReadAllTextAsync(CancellationToken cancellationToken = default) => inner.ReadAllTextAsync(cancellationToken);

            public Task WriteAllTextAsync(string contents, bool overwrite, CancellationToken cancellationToken)
                => throw Owner.RejectWrite("WriteAllText");

            public Cli.IO.IFile CopyTo(string destinationPath, bool overwrite = false) => throw Owner.RejectWrite("FileCopy");

            public Cli.IO.IFile MoveTo(string destinationPath, bool overwrite = false) => throw Owner.RejectWrite("FileMove");

            public Cli.IO.IFile? ResolveFinalLinkTarget() => Owner.Wrap(inner.ResolveFinalLinkTarget());

            public void Delete() => throw Owner.RejectWrite("FileDelete");
        }

        private sealed class TrackingDirectory(ReadOnlyTrackingFileSystem fileSystem, Cli.IO.IDirectory inner)
            : TrackingEntry(fileSystem, inner), Cli.IO.IDirectory
        {
            public Cli.IO.IDirectory? Parent => Owner.Wrap(inner.Parent);

            public Cli.IO.IFile GetFile(string relativePath) => Owner.Wrap(inner.GetFile(relativePath));

            public Cli.IO.IDirectory GetDirectory(string relativePath) => Owner.Wrap(inner.GetDirectory(relativePath));

            public void Create() => throw Owner.RejectWrite("CreateDirectory");

            public void Create(UnixFileMode unixCreateMode) => throw Owner.RejectWrite("CreateDirectory");

            public Cli.IO.IDirectory? ResolveFinalLinkTarget() => Owner.Wrap(inner.ResolveFinalLinkTarget());

            public Cli.IO.IDirectory MoveTo(string destinationPath) => throw Owner.RejectWrite("DirectoryMove");

            public void Delete(bool recursive = false) => throw Owner.RejectWrite("DirectoryDelete");

            public IEnumerable<Cli.IO.IFile> EnumerateFiles(
                string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly)
                => inner.EnumerateFiles(searchPattern, searchOption).Select(file => (Cli.IO.IFile)Owner.Wrap(file));

            public IEnumerable<Cli.IO.IDirectory> EnumerateDirectories(
                string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly)
                => inner.EnumerateDirectories(searchPattern, searchOption).Select(directory => (Cli.IO.IDirectory)Owner.Wrap(directory));
        }
    }
}
