// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using NSubstitute;
using NuGet.Versioning;

using static Azure.Functions.Cli.Tests.Templates.Packages.TemplatePackageArchives;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplatePackageLifecycleTests : IAsyncDisposable
{
    private const string Feed = "https://templates.test/v3/index.json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-template-installer-" + Guid.NewGuid().ToString("N"));
    private readonly ArchiveCatalog _catalog = new();
    private readonly TemplateFixtures _templates = new();
    private readonly IFileSystem _fileSystem;
    private readonly IPhysicalFileSystem _storage;
    private readonly IWorkloadTemplateSource _workloads = Substitute.For<IWorkloadTemplateSource>();
    private readonly ServiceProvider _services;
    private readonly ITemplaterFactory _factory;
    private readonly TemplateNuGetInstallerFactory _installerFactory;

    public TemplatePackageLifecycleTests()
    {
        _storage = _templates.GetFileSystem(Path.Combine(_root, "templates"));
        _fileSystem = _templates.CreateInstallerFileSystem(Path.Combine(_root, "templates"));
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _services = CreateServices(_root);
        _factory = _services.GetRequiredService<ITemplaterFactory>();
        _installerFactory = _services.GetServices<ICoreTemplateComponent>()
            .Select(component => component.Instance).OfType<TemplateNuGetInstallerFactory>().Single();
        _catalog.Archive = MakeArchive();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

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
        _storage.FileExists(package.MountPointUri).Should().BeTrue();
        package.LastChangeTime.Should().Be(_storage.GetLastWriteTimeUtc(package.MountPointUri));
        Path.GetFileName(package.MountPointUri).Should().Be("test.templates.1.0.0.nupkg");
        _storage.EnumerateFiles(Path.GetDirectoryName(package.MountPointUri)!, "*", SearchOption.AllDirectories)
            .Should().Equal(package.MountPointUri);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
        _catalog.Downloads.Should().Equal((Feed, "1.0.0"));
        _storage.FileExists(Path.Combine(templater.Settings.Paths.GlobalSettingsDir, "packages.json")).Should().BeTrue();
        _storage.FileExists(Path.Combine(templater.Settings.Paths.HostVersionSettingsDir, "templatecache.json")).Should().BeTrue();
        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public async Task Install_SameVersionIgnoresFeedAndPackageIdCasing()
    {
        await InstallAsync();

        var result = await InstallAsync("TEST.TEMPLATES", "1.0", "https://other.test/index.json");

        result.Should().Be(TemplatePackageInstallResult.AlreadyInstalled);
        _catalog.Downloads.Should().HaveCount(1);
        (await ReadPackageAsync()).GetDetails()["NuGetSource"].Should().Be(Feed);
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
        _storage.EnumerateFiles(Path.Combine(_root, "templates"), "*.nupkg", SearchOption.AllDirectories).Should().BeEmpty();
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
        _storage.EnumerateFiles(Path.Combine(_root, "templates"), "*.nupkg", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Install_FailedReplacementRemovesPriorVersionWithoutRestoringIt()
    {
        await InstallAsync();
        var previousPath = (await ReadPackageAsync()).MountPointUri;
        _catalog.FailDownload = true;

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*previous version may have been removed*");
        _storage.FileExists(previousPath).Should().BeFalse();
        using var templater = CreateTemplater();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_RetryAfterFailedReplacementRestoresOriginalVersion(bool reopen)
    {
        using var templater = CreateTemplater();
        await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        var path = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle();
        _catalog.FailDownload = true;
        Func<Task> replace = () => templater.InstallPackageAsync(Reference("2.0.0"), TestContext.Current.CancellationToken);
        await replace.Should().ThrowAsync<TemplatePackageException>();
        _storage.FileExists(path).Should().BeFalse();
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        _catalog.FailDownload = false;
        using var reopened = reopen ? CreateTemplater() : null;
        var retryTemplater = reopened ?? templater;

        var result = await retryTemplater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);

        result.Should().Be(TemplatePackageInstallResult.Installed);
        (await retryTemplater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");
        _storage.FileExists(path).Should().BeTrue();
        (await retryTemplater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be("Test.1.0.0");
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
        _storage.FileDelete(path);
        using var reopened = reopen ? CreateTemplater() : null;
        var retryTemplater = reopened ?? templater;

        var result = await retryTemplater.InstallPackageAsync(Reference(source: repairFeed), TestContext.Current.CancellationToken);

        result.Should().Be(TemplatePackageInstallResult.Installed);
        _storage.FileExists(path).Should().BeTrue();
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
        _storage.FileDelete(path);
        _catalog.FailDownload = true;

        Func<Task> repair = () => templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<TemplatePackageException>().WithMessage("*Feed unavailable*retry installation*");
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        _storage.FileExists(path).Should().BeFalse();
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
        _storage.FileDelete(path);
        _storage.CreateDirectory(path);

        Func<Task> repair = () => templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);

        await repair.Should().ThrowAsync<TemplatePackageException>().WithMessage("*Could not repair*Cannot remove*");
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle();
        _catalog.Downloads.Should().HaveCount(1);
    }

    [Fact]
    public async Task Install_InvalidVersionFailsBeforeRemovingExistingVersion()
    {
        await InstallAsync();

        Func<Task> act = () => InstallAsync("1.*");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*exact NuGet version*");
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
        _storage.EnumerateFiles(Path.Combine(_root, "templates"), "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Install_OrphanedTargetFileIsReplaceable()
    {
        await InstallAsync();
        var oldPath = (await ReadPackageAsync()).MountPointUri;
        await UninstallAsync("test.templates");
        _storage.WriteAllText(oldPath, "interrupted download");
        using (var interrupted = CreateTemplater())
        {
            (await interrupted.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }

        var result = await InstallAsync();

        result.Should().Be(TemplatePackageInstallResult.Installed);
        using var templater = CreateTemplater();
        var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        package.MountPointUri.Should().Be(oldPath);
        _storage.ReadAllBytes(oldPath).Should().Equal(_catalog.Archive);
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
        _storage.EnumerateFiles(Path.Combine(_root, "templates"), "*.nupkg", SearchOption.AllDirectories).Should().BeEmpty();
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

        _storage.FileExists(path).Should().BeFalse();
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
        _storage.FileDelete(package.MountPointUri);

        await UninstallAsync(package.Identifier);

        using var reopened = CreateTemplater();
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uninstall_HomeCasingAlias_PreservesStoredPathAndRemovesRegistration(bool removeArchive)
    {
        Directory.CreateDirectory(_root);
        string alias = Path.Combine(Path.GetDirectoryName(_root)!, Path.GetFileName(_root).ToUpperInvariant());
        Assert.SkipUnless(Directory.Exists(alias), "Requires a case-insensitive filesystem.");
        await using var originalServices = CreateServices(_root, virtualize: false);
        var originalFactory = originalServices.GetRequiredService<ITemplaterFactory>();
        string originalPath;
        using (var original = originalFactory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await original.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
            originalPath = (await original.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        }

        if (removeArchive)
        {
            File.Delete(originalPath);
        }

        await using var services = CreateServices(alias, virtualize: false);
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
    [Trait("Category", "Integration")]
    public async Task Uninstall_HomeUnicodeNormalizationAlias_RemovesRegistration()
    {
        string home = Path.Combine(_root, "hom\u00e9");
        string alias = Path.Combine(_root, "home\u0301");
        Directory.CreateDirectory(home);
        Assert.SkipUnless(Directory.Exists(alias), "Requires a normalization-insensitive filesystem.");
        await using var originalServices = CreateServices(home, virtualize: false);
        var originalFactory = originalServices.GetRequiredService<ITemplaterFactory>();
        using (var templater = originalFactory.Create(new(WorkingDirectory.FromExplicit(home))))
        {
            await templater.InstallPackageAsync(Reference(), TestContext.Current.CancellationToken);
        }

        await using var aliasServices = CreateServices(alias, virtualize: false);
        using (var templater = aliasServices.GetRequiredService<ITemplaterFactory>().Create(new(WorkingDirectory.FromExplicit(alias))))
        {
            await templater.UninstallPackageAsync("test.templates", TestContext.Current.CancellationToken);
        }

        using var reopened = originalFactory.Create(new(WorkingDirectory.FromExplicit(home)));
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task Uninstall_ReportsUnknownPackage()
    {
        string marker = Path.Combine(_root, "templates", "keep");
        _storage.CreateDirectory(marker);
        Func<Task> act = () => UninstallAsync("test.templates");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*not installed*");
        _storage.DirectoryExists(marker).Should().BeTrue();
        _catalog.Downloads.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_WorkloadTemplatesAreNotManagedUpdateTargets()
    {
        string workloadRoot = Path.Combine(_root, "templates", "workload-templates");
        _storage.CreateDirectory(workloadRoot);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(workloadRoot, "workload.templates", "1.0.0", DateTime.UtcNow)]);
        using Templater templater = _services.GetRequiredService<ITemplaterFactory>()
            .Create(new(WorkingDirectory.FromExplicit(_root)));

        List<TemplatePackageUpdateResult> results = [];
        await foreach (var result in templater.UpdatePackagesAsync(null, TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        async Task UpdateWorkloadAsync()
        {
            await foreach (var result in templater.UpdatePackagesAsync("workload.templates", TestContext.Current.CancellationToken))
            {
                results.Add(result);
            }
        }

        results.Should().BeEmpty();
        await ((Func<Task>)UpdateWorkloadAsync).Should().ThrowAsync<TemplatePackageException>().WithMessage("*not installed*");
        _catalog.Resolutions.Should().BeEmpty();
        _catalog.Downloads.Should().BeEmpty();
        _storage.DirectoryExists(workloadRoot).Should().BeTrue();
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
        _storage.FileExists(package.MountPointUri).Should().BeFalse();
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
        _storage.EnumerateFiles(Path.Combine(_root, "templates"), "*.nupkg", SearchOption.AllDirectories).Should().BeEmpty();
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
    public async Task Verifier_AcceptsSignedArchiveWithoutPublisherTrustAndRejectsTamperedContent()
    {
        var signed = await SignArchiveAsync(_catalog.Archive);
        var verifier = new TemplatePackageVerifier();
        using var original = new MemoryStream(signed);
        await verifier.VerifyAsync(original, "test.templates", NuGetVersion.Parse("1.0.0"), TestContext.Current.CancellationToken);
        using var tampered = new MemoryStream();
        await tampered.WriteAsync(signed, TestContext.Current.CancellationToken);
        using (var zip = new ZipArchive(tampered, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("injected.txt").Open());
            writer.Write("modified after signing");
        }

        tampered.Position = 0;
        Func<Task> act = () => verifier.VerifyAsync(tampered, "test.templates", NuGetVersion.Parse("1.0.0"), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*integrity*");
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

    private ServiceProvider CreateServices(string home, bool virtualize = true)
    {
        ServiceCollection services = new();
        services
            .AddSingleton<IFileSystem>(virtualize ? _fileSystem : new PhysicalFileSystem())
            .AddSingleton(_workloads)
            .AddSingleton(new CliConfigurationPathsOptions(home))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddTemplateCatalog()
            .AddSingleton<TemplateCatalog>(_catalog)
            .AddTemplating();
        if (virtualize)
        {
            services.AddSingleton<ITemplaterFactory>(provider =>
                _templates.CreateFactory(
                    provider.GetRequiredService<CliConfigurationPathsOptions>(),
                    provider.GetRequiredService<IFuncTemplateComponentProvider>()));
        }

        return services.BuildServiceProvider();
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

    private sealed class ArchiveCatalog(TemplateCatalogOptions options) : TemplateCatalog(
        Microsoft.Extensions.Options.Options.Create(options), _ => throw new InvalidOperationException("No networking in installer tests."))
    {
        public ArchiveCatalog()
            : this(new TemplateCatalogOptions { Source = Feed })
        {
        }

        internal TemplateCatalogOptions Options { get; } = options;

        internal byte[] Archive { get; set; } = [];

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

            return Task.FromResult<Stream>(new MemoryStream(Archive, writable: false));
        }
    }
}
