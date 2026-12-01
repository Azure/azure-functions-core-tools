// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.Options;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using NSubstitute;
using NuGet.Packaging.Signing;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplatePackageServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Directory.GetCurrentDirectory(), "template-packages-" + Guid.NewGuid().ToString("N"));
    private readonly ArchiveCatalog _catalog;
    private readonly TestFactory _factory;
    private readonly TemplatePackageService _service;
    private readonly TemplatePackageVerifier _verifier;
    private readonly IWorkloadTemplateSource _workloads = Substitute.For<IWorkloadTemplateSource>();
    private readonly IFileSystem _fileSystem = Substitute.For<IFileSystem>();
    private readonly IInteractionService _interaction = Substitute.For<IInteractionService>();
    private readonly List<string> _temporaryDirectories = [];

    public TemplatePackageServiceTests()
    {
        Directory.CreateDirectory(_root);
        _catalog = new ArchiveCatalog();
        _factory = new TestFactory(Path.Combine(_root, "templates"));
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        var fileSystem = new PhysicalFileSystem();
        _fileSystem.CreateTempDirectory().Returns(_ =>
        {
            var directory = fileSystem.CreateTempDirectory(_root);
            _temporaryDirectories.Add(directory.Path);
            return directory;
        });
        _fileSystem.OpenReadIfExists(Arg.Any<string>()).Returns(c => fileSystem.OpenReadIfExists(c.Arg<string>()));
        _fileSystem.DirectoryExists(Arg.Any<string>()).Returns(c => fileSystem.DirectoryExists(c.Arg<string>()));
        _fileSystem.SaveStreamToFileAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(c => fileSystem.SaveStreamToFileAsync(c.ArgAt<string>(0), c.ArgAt<Stream>(1), c.ArgAt<CancellationToken>(2)));
        _verifier = new TemplatePackageVerifier();
        _service = new TemplatePackageService(_catalog, new TemplatePackageValidator(), _factory,
            _fileSystem, _workloads, _verifier, _interaction);
        _catalog.Archive = MakeArchive();
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Verifier_NullArchiveIsRejected()
    {
        Func<Task> act = () => _verifier.VerifyAsync(null!, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("archive");
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("validator")]
    [InlineData("factory")]
    [InlineData("fileSystem")]
    [InlineData("workloadTemplates")]
    [InlineData("verifier")]
    [InlineData("interaction")]
    public void Constructor_NullDependenciesAreRejected(string parameter)
    {
        Action act = () => _ = new TemplatePackageService(
            parameter == "catalog" ? null! : _catalog,
            parameter == "validator" ? null! : new TemplatePackageValidator(),
            parameter == "factory" ? null! : _factory,
            parameter == "fileSystem" ? null! : _fileSystem,
            parameter == "workloadTemplates" ? null! : _workloads,
            parameter == "verifier" ? null! : _verifier,
            parameter == "interaction" ? null! : _interaction);

        act.Should().Throw<ArgumentNullException>().WithParameterName(parameter);
    }

    [Fact]
    public async Task Install_PreflightFailureDoesNotCreateOrMutateHive()
    {
        _catalog.Archive = MakeArchive(includeTemplates: false);

        Func<Task> act = () => InstallAsync("1.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*at least one template identity*");
        Directory.Exists(_factory.HivePath).Should().BeFalse();
        _factory.Installations.Should().Be(0);
        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_SignedAndUnsignedPackagesUseInProcessIntegrityVerification(bool signed)
    {
        File.WriteAllText(Path.Combine(_root, "NuGet.Config"), """
            <configuration>
              <config><add key="signatureValidationMode" value="require" /></config>
              <trustedSigners><clear /><author name="unrelated">
                <certificate fingerprint="0000000000000000000000000000000000000000000000000000000000000000"
                  hashAlgorithm="SHA256" allowUntrustedRoot="false" />
              </author></trustedSigners>
            </configuration>
            """);
        if (signed)
        {
            _catalog.Archive = await SignArchiveAsync(_catalog.Archive);
        }

        await InstallAsync("1.0.0");

        await AssertInstalledVersionAsync("1.0.0");
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_TamperedSignedArchiveLeavesInstallationUntouchedAndCleansDownload()
    {
        await InstallAsync("1.0.0");
        int installations = _factory.Installations;
        byte[] archive = await SignArchiveAsync(MakeArchive("2.0.0"));
        using var stream = new MemoryStream();
        stream.Write(archive);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("tampered.txt").Open());
            writer.Write("changed after signing");
        }

        _catalog.Archive = stream.ToArray();
        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*integrity*");
        AssertTemporaryFilesRemoved();
        _factory.Installations.Should().Be(installations);
        _factory.Uninstallations.Should().Be(0);
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task InstallAndUninstall_AreVisibleToFreshDiscoveryAndUseManagedNuGetIdentity()
    {
        await InstallAsync("1.0.0");

        using (var templater = _factory.Create(Context()))
        {
            (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().HaveCount(4);
            var installed = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
            installed.Identifier.Should().Be("test.templates");
            _factory.Request!.PackageIdentifier.Should().EndWith("package.nupkg");
            File.Exists(_factory.Request.PackageIdentifier).Should().BeFalse("the download is cleaned up after installation");
            installed.MountPointUri.Should().StartWith(_factory.HivePath).And.NotBe(_factory.Request.PackageIdentifier);
            File.ReadAllBytes(installed.MountPointUri).Should().Equal(_catalog.Archive);
            _factory.Request.Details.Should().NotContainKey("NuGetSources");
            _factory.Request.Force.Should().BeTrue();
        }

        await _service.UninstallAsync("TEST.TEMPLATES", TestContext.Current.CancellationToken);

        using var after = _factory.Create(Context());
        (await after.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
    }

    [Fact]
    public async Task Install_SameVersionIsNoOpRegardlessOfSource()
    {
        await InstallAsync("1.0.0");
        int installations = _factory.Installations;
        int downloads = _catalog.Downloads;

        bool changed = await InstallAsync("1.0.0");
        bool sourceChange = await _service.InstallAsync("test.templates", "1.0.0", "https://other.test/index.json", false, TestContext.Current.CancellationToken);

        changed.Should().BeFalse();
        sourceChange.Should().BeFalse();
        _factory.Installations.Should().Be(installations);
        _catalog.Downloads.Should().Be(downloads);
    }

    [Fact]
    public async Task Install_ForceReplacesOrphanedArchiveWithoutRegistration()
    {
        string packageDirectory = Path.Combine(_factory.HivePath, "packages");
        Directory.CreateDirectory(packageDirectory);
        string orphanedArchive = Path.Combine(packageDirectory, "test.templates.1.0.0.nupkg");
        File.WriteAllBytes(orphanedArchive, [1, 2, 3]);
        using (Templater templater = _factory.Create(Context()))
        {
            (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }

        await InstallAsync("1.0.0");

        _factory.Request!.Force.Should().BeTrue();
        File.ReadAllBytes(orphanedArchive).Should().Equal(_catalog.Archive);
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Install_PassesOnlyTheStagedArchiveToTheEngine()
    {
        await _service.InstallAsync("test.templates", "1.0.0", null, false, TestContext.Current.CancellationToken);

        _factory.Request!.Details.Should().NotContainKey("NuGetSources");
        _factory.Request.Version.Should().BeNull();
        _factory.Request.Force.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_KeepsVerifiedArchiveOpenThroughProviderInstall(bool failAfterInstall)
    {
        Stream? staged = null;
        bool? openDuringInstall = null;
        var physicalFileSystem = new PhysicalFileSystem();
        _fileSystem.OpenReadIfExists(Arg.Any<string>()).Returns(call =>
        {
            string path = call.Arg<string>();
            Stream? stream = physicalFileSystem.OpenReadIfExists(path);
            if (Path.GetFileName(path) == "package.nupkg")
            {
                staged = stream;
            }

            return stream;
        });
        _factory.BeforeInstall = () => openDuringInstall = staged?.CanRead;
        _factory.FailInstall = failAfterInstall;

        if (failAfterInstall)
        {
            Func<Task> act = () => InstallAsync("1.0.0");
            await act.Should().ThrowAsync<IOException>().WithMessage("provider failed");
        }
        else
        {
            await InstallAsync("1.0.0");
        }

        openDuringInstall.Should().BeTrue();
        staged.Should().NotBeNull();
        staged!.CanRead.Should().BeFalse();
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_ReplacesAndAllowsExplicitDowngradeUsingManagedArchiveStorage()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        await InstallAsync("2.0.0");
        _catalog.Archive = MakeArchive();

        await InstallAsync("1.0.0");

        using var templater = _factory.Create(Context());
        var installed = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single();
        installed.Version.Should().Be("1.0.0");
        File.ReadAllBytes(installed.MountPointUri).Should().Equal(_catalog.Archive);
        _factory.Installations.Should().Be(3);
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_ExplicitPrereleaseVersionDoesNotRequirePrereleaseSwitch()
    {
        _catalog.Archive = MakeArchive("1.0.0-preview.1");

        await InstallAsync("1.0.0-preview.1");

        await AssertInstalledVersionAsync("1.0.0-preview.1");
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("2.0.0-preview.1")]
    public async Task Install_ArchiveVersionMismatchDoesNotReplace(string requestedVersion)
    {
        await InstallAsync("1.0.0");

        Func<Task> act = () => InstallAsync(requestedVersion);

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*does not match*");
        _factory.Installations.Should().Be(1);
        _factory.Uninstallations.Should().Be(0);
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Theory]
    [InlineData("Dependency", false)]
    [InlineData("Template", false)]
    [InlineData("FuncTemplate,FuncCliWorkload", false)]
    [InlineData("FuncTemplate,FuncCliWorkloadRidPackage", false)]
    [InlineData("FuncTemplate", true)]
    public async Task Install_InvalidPackageTypeOrHostMetadataFailsBeforeMutation(string packageTypes, bool brokenHost)
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0", packageTypes, brokenHost ? "{" : null);

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>();
        _factory.Installations.Should().Be(1);
        _factory.Uninstallations.Should().Be(0);
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_HostMetadataIsOptional(bool orphanHost)
    {
        _catalog.Archive = MakeArchive(includeHost: false, includeOrphanHost: orphanHost);

        await InstallAsync("1.0.0");

        await AssertInstalledVersionAsync("1.0.0");
        _factory.Installations.Should().Be(1);
        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExistingPackageWithoutHostMetadataCanBeRemovedReplacedOrRecovered(bool uninstall, bool failAfterMutation)
    {
        string legacyArchive = Path.Combine(_root, "legacy.nupkg");
        File.WriteAllBytes(legacyArchive, MakeArchive(includeHost: false));
        using (var templater = _factory.Create(Context()))
        {
            var result = await templater.InstallAsync(new InstallRequest(legacyArchive), TestContext.Current.CancellationToken);
            result.Success.Should().BeTrue(result.ErrorMessage ?? string.Empty);
        }

        _catalog.Archive = MakeArchive("2.0.0");
        _factory.FailCache = failAfterMutation;
        Func<Task> act = uninstall
            ? () => _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken)
            : () => InstallAsync("2.0.0");

        if (failAfterMutation)
        {
            await act.Should().ThrowAsync<IOException>().WithMessage("cache failed");
            await AssertInstalledVersionAsync("1.0.0");
        }
        else
        {
            await act();
            if (uninstall)
            {
                using var templater = _factory.Create(Context());
                (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
            }
            else
            {
                await AssertInstalledVersionAsync("2.0.0");
            }
        }

        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Install_RejectsEmptyOrUndiscoverableDeclarationsAndPreservesPreviousInstallation(bool includeTemplates, bool invalidTemplate)
    {
        await InstallAsync("1.0.0");
        int installations = _factory.Installations;
        _catalog.Archive = MakeArchive("2.0.0", includeTemplates: includeTemplates, invalidTemplate: invalidTemplate);

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>();
        _factory.Installations.Should().Be(installations);
        _factory.Uninstallations.Should().Be(0);
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_InvalidSharedIdentityFailsBeforeMutatingHive(bool replacement)
    {
        await InstallAsync("1.0.0");
        if (replacement)
        {
            _catalog.Archive = MakeArchive(packageId: "other.templates", includeOnlyItemTemplate: true);
            await _service.InstallAsync("other.templates", "1.0.0", null, false, TestContext.Current.CancellationToken);
        }

        int installations = _factory.Installations;
        int uninstallations = _factory.Uninstallations;
        _catalog.Archive = MakeArchive(replacement ? "2.0.0" : "1.0.0", invalidTemplate: true,
            packageId: "other.templates", includeOnlyItemTemplate: true);

        Func<Task> act = () => _service.InstallAsync("other.templates", replacement ? "2.0.0" : "1.0.0",
            null, false, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplatePackageException>();
        _factory.Installations.Should().Be(installations);
        _factory.Uninstallations.Should().Be(uninstallations);
        using var templater = _factory.Create(Context());
        var packages = await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken);
        packages.Should().Contain(package => package.Identifier == "test.templates" && package.Version == "1.0.0");
        packages.Count(package => package.Identifier == "other.templates").Should().Be(replacement ? 1 : 0);
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_PackageIdMismatchFailsBeforeMutation()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0", packageId: "other.templates");

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*does not match*");
        _factory.Installations.Should().Be(1);
        _factory.Uninstallations.Should().Be(0);
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Install_InvalidDuplicateIdentityInsideArchiveFailsBeforeMutation()
    {
        using var buffer = new MemoryStream();
        buffer.Write(MakeArchive(includeOnlyItemTemplate: true));
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("invalid/.template.config/template.json").Open());
            writer.Write($$"""{"identity":"{{TemplateFixtures.ItemTemplateIdentity}}"}""");
        }

        _catalog.Archive = buffer.ToArray();
        Func<Task> act = () => InstallAsync("1.0.0");

        await act.Should().ThrowAsync<TemplatePackageException>();
        Directory.Exists(_factory.HivePath).Should().BeFalse();
        _factory.Installations.Should().Be(0);
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_ValidDuplicateIdentitiesInsideArchiveRemainSupported()
    {
        using var buffer = new MemoryStream();
        buffer.Write(MakeArchive(includeOnlyItemTemplate: true));
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            string declaration;
            using (var reader = new StreamReader(zip.GetEntry("item/.template.config/template.json")!.Open()))
            {
                declaration = reader.ReadToEnd();
            }

            using var writer = new StreamWriter(zip.CreateEntry("duplicate/.template.config/template.json").Open());
            writer.Write(declaration);
        }

        _catalog.Archive = buffer.ToArray();

        await InstallAsync("1.0.0");

        using var templater = _factory.Create(Context());
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle();
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be(TemplateFixtures.ItemTemplateIdentity);
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_CacheFailureRestoresPreviousRegistryArchiveAndDiscovery()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        _factory.FailCache = true;

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<IOException>().WithMessage("cache failed");
        File.Exists(_factory.Request!.PackageIdentifier).Should().BeFalse();
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Install_CacheFailureWithoutPreviousPackageRemovesPartialInstallation()
    {
        _factory.FailCache = true;

        Func<Task> act = () => InstallAsync("1.0.0");

        await act.Should().ThrowAsync<IOException>().WithMessage("cache failed");
        AssertTemporaryFilesRemoved();
        using var templater = _factory.Create(Context());
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
    }

    [Fact]
    public async Task Install_ProviderFailureAfterMutationRestoresPreviousInstallation()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        _factory.FailInstall = true;

        Func<Task> act = () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<IOException>().WithMessage("provider failed");
        File.Exists(_factory.Request!.PackageIdentifier).Should().BeFalse();
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Uninstall_CacheFailureRestoresPreviousInstallation()
    {
        await InstallAsync("1.0.0");
        _factory.FailCache = true;

        Func<Task> act = () => _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<IOException>().WithMessage("cache failed");
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_WithOverlappingTemplateIdentityVerifiesExpectedIdentities(bool uninstall)
    {
        _catalog.Archive = MakeArchive(itemNameOverride: "First package");
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive(packageId: "other.templates", itemNameOverride: "Second package", includeOnlyItemTemplate: true);
        await _service.InstallAsync("other.templates", "1.0.0", null, false, TestContext.Current.CancellationToken);
        (await GetWinningItemNameAsync()).Should().Be("Second package");

        _factory.FailCache = true;
        Func<Task> act;
        if (uninstall)
        {
            act = () => _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken);
        }
        else
        {
            _catalog.Archive = MakeArchive("2.0.0", itemNameOverride: "Replacement package");
            act = () => InstallAsync("2.0.0");
        }

        await act.Should().ThrowAsync<IOException>().WithMessage("cache failed");

        using var templater = _factory.Create(Context());
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates
            .Select(template => template.Identity)
            .Should().BeEquivalentTo([
                TemplateFixtures.ItemTemplateIdentity,
                TemplateFixtures.ProjectTemplateIdentity,
                TemplateFixtures.OtherTypeTemplateIdentity,
                TemplateFixtures.UntypedTemplateIdentity,
            ]);
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken))
            .Select(package => (package.Identifier, package.Version))
            .Should().BeEquivalentTo([("test.templates", "1.0.0"), ("other.templates", "1.0.0")]);
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_RecoveryFailureReportsIncompleteEffectsAndCleansTemporaryFiles()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        _factory.FailCache = true;
        _factory.FailRecoveryInstall = true;

        Func<Task> act = () => InstallAsync("2.0.0");

        var failure = (await act.Should().ThrowAsync<TemplatePackageException>()
            .WithMessage("*missing or partially installed*Recovery failed*cannot recover*")).Which;
        failure.InnerException.Should().BeOfType<IOException>().Which.Message.Should().Be("cannot recover");
        AssertTemporaryFilesRemoved();
        using var templater = _factory.Create(Context());
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("uninstall", "missing")]
    [InlineData("replace", "missing")]
    [InlineData("reinstall", "missing")]
    [InlineData("uninstall", "corrupt")]
    [InlineData("replace", "corrupt")]
    [InlineData("reinstall", "corrupt")]
    [InlineData("uninstall", "invalid-metadata")]
    [InlineData("replace", "invalid-metadata")]
    [InlineData("reinstall", "invalid-metadata")]
    [InlineData("uninstall", "undiscoverable")]
    [InlineData("replace", "undiscoverable")]
    [InlineData("reinstall", "undiscoverable")]
    [InlineData("uninstall", "tampered-signature")]
    [InlineData("replace", "tampered-signature")]
    [InlineData("reinstall", "tampered-signature")]
    public async Task BrokenInstalledArchiveCanBeRemovedOrReplaced(string operation, string damage)
    {
        if (damage == "tampered-signature")
        {
            _catalog.Archive = await SignArchiveAsync(_catalog.Archive);
        }

        await InstallAsync("1.0.0");
        string installedArchive;
        using (var templater = _factory.Create(Context()))
        {
            installedArchive = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        }

        if (damage == "missing")
        {
            File.Delete(installedArchive);
        }
        else if (damage == "tampered-signature")
        {
            using var archive = ZipFile.Open(installedArchive, ZipArchiveMode.Update);
            using var writer = new StreamWriter(archive.CreateEntry("tampered.txt").Open());
            writer.Write("changed after signing");
        }
        else
        {
            byte[] damagedArchive = damage switch
            {
                "corrupt" => [1, 2, 3],
                "invalid-metadata" => MakeArchive("1.0.0", hostJson: "{"),
                "undiscoverable" => MakeArchive("1.0.0", invalidTemplate: true),
                _ => throw new ArgumentOutOfRangeException(nameof(damage)),
            };
            File.WriteAllBytes(installedArchive, damagedArchive);
        }

        string version = operation == "reinstall" ? "1.0.0" : "2.0.0";
        _catalog.Archive = MakeArchive(version);

        if (operation == "uninstall")
        {
            await _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken);
            using var templater = _factory.Create(Context());
            (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
            (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
        }
        else
        {
            (await InstallAsync(version)).Should().BeTrue();
            await AssertInstalledVersionAsync(version);
        }

        _interaction.Received(1).WriteWarning(Arg.Is<string>(message => message.Contains("cannot be restored")));
        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData("uninstall")]
    [InlineData("replace")]
    [InlineData("reinstall")]
    public async Task BrokenInstalledArchive_FailureAfterMutationWarnsAndRemovesPartialPackage(string operation)
    {
        await InstallAsync("1.0.0");
        string installedArchive;
        using (var templater = _factory.Create(Context()))
        {
            installedArchive = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        }

        File.Delete(installedArchive);
        string version = operation == "reinstall" ? "1.0.0" : "2.0.0";
        _catalog.Archive = MakeArchive(version);
        _factory.FailCache = true;
        Func<Task> act = operation == "uninstall"
            ? () => _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken)
            : () => InstallAsync(version);

        await act.Should().ThrowAsync<IOException>().WithMessage("cache failed");

        _interaction.Received(1).WriteWarning(Arg.Is<string>(message => message.Contains("cannot be restored")));
        using var after = _factory.Create(Context());
        (await after.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        (await after.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrokenInstalledArchive_CancellationAfterMutationWarnsAndRemovesPartialPackage(bool uninstall)
    {
        await InstallAsync("1.0.0");
        string installedArchive;
        using (var templater = _factory.Create(Context()))
        {
            installedArchive = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        }

        File.Delete(installedArchive);
        _catalog.Archive = MakeArchive("2.0.0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _factory.CancelCache = cancellation;
        Func<Task> act = uninstall
            ? () => _service.UninstallAsync("test.templates", cancellation.Token)
            : () => _service.InstallAsync("test.templates", "2.0.0", null, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();

        _interaction.Received(1).WriteWarning(Arg.Is<string>(message => message.Contains("cannot be restored")));
        using var after = _factory.Create(Context());
        (await after.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        (await after.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().BeEmpty();
        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrokenInstalledArchive_UninstallFailureDoesNotRemoveExistingRegistration(bool uninstall)
    {
        await InstallAsync("1.0.0");
        string installedArchive;
        using (var templater = _factory.Create(Context()))
        {
            installedArchive = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Single().MountPointUri;
        }

        File.Delete(installedArchive);
        _catalog.Archive = MakeArchive("2.0.0");
        _factory.FailUninstall = true;
        Func<Task> act = uninstall
            ? () => _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken)
            : () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<IOException>().WithMessage("uninstall failed");

        _factory.Uninstallations.Should().Be(1);
        using var after = _factory.Create(Context());
        (await after.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");
        _interaction.Received(1).WriteWarning(Arg.Is<string>(message => message.Contains("cannot be restored")));
        AssertTemporaryFilesRemoved();
    }

    [Fact]
    public async Task Install_CancellationDuringMutationRestoresPreviousInstallation()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _factory.CancelCache = cancellation;

        Func<Task> act = () => _service.InstallAsync("test.templates", "2.0.0", null, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(_factory.Request!.PackageIdentifier).Should().BeFalse();
        _factory.CancelCache = null;
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Install_CancellationDuringProviderInstallRestoresPreviousInstallation()
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _factory.CancelInstall = cancellation;

        Func<Task> act = () => _service.InstallAsync("test.templates", "2.0.0", null, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _factory.CancelInstall.Should().BeNull();
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Install_CancellationBeforeMutationLeavesPreviousInstallationUntouched()
    {
        await InstallAsync("1.0.0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        Func<Task> act = () => _service.InstallAsync("test.templates", "2.0.0", null, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _factory.Installations.Should().Be(1);
        _factory.Uninstallations.Should().Be(0);
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringSecondLookupDoesNotRecoverUnchangedPackage(bool uninstall)
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _factory.LookupCount = 0;
        _factory.CancelLookup = cancellation;
        int installations = _factory.Installations;
        int uninstallations = _factory.Uninstallations;

        Func<Task> act = uninstall
            ? () => _service.UninstallAsync("test.templates", cancellation.Token)
            : () => _service.InstallAsync("test.templates", "2.0.0", null, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _factory.CancelLookup.Should().BeNull();
        _factory.Installations.Should().Be(installations);
        _factory.Uninstallations.Should().Be(uninstallations);
        await AssertInstalledVersionAsync("1.0.0");
        AssertTemporaryFilesRemoved();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackupFailureNeverMutatesPreviousInstallation(bool uninstall)
    {
        await InstallAsync("1.0.0");
        _catalog.Archive = MakeArchive("2.0.0");
        _fileSystem.SaveStreamToFileAsync(Arg.Is<string>(path => path.EndsWith("previous.nupkg")), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new IOException("backup failed"));

        Func<Task> act = uninstall
            ? () => _service.UninstallAsync("test.templates", TestContext.Current.CancellationToken)
            : () => InstallAsync("2.0.0");

        await act.Should().ThrowAsync<IOException>().WithMessage("backup failed");
        _factory.Installations.Should().Be(1);
        _factory.Uninstallations.Should().Be(0);
        AssertTemporaryFilesRemoved();
        await AssertInstalledVersionAsync("1.0.0");
    }

    [Fact]
    public async Task Uninstall_WorkloadOwnedIdReportsGuidanceAndNeverRemovesRoot()
    {
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns(
            [new WorkloadTemplateRoot(_root, "workload.templates", "1.0.0", DateTime.UtcNow)]);

        Func<Task> act = () => _service.UninstallAsync("workload.templates", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplatePackageException>().WithMessage("*func workload uninstall workload.templates*");
        Directory.Exists(_root).Should().BeTrue();
    }

    private Task<bool> InstallAsync(string version)
        => _service.InstallAsync("test.templates", version, null, false, TestContext.Current.CancellationToken);

    private async Task AssertInstalledVersionAsync(string version)
    {
        using var templater = _factory.Create(Context());
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Which.Version.Should().Be(version);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().HaveCount(4);
    }

    private async Task<string> GetWinningItemNameAsync()
    {
        using var templater = _factory.Create(Context());
        return (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates
            .Single(template => template.Identity == TemplateFixtures.ItemTemplateIdentity).Name;
    }

    private TemplateEngineContext Context() => new(WorkingDirectory.FromExplicit(_root));

    private void AssertTemporaryFilesRemoved() => _temporaryDirectories.Should().OnlyContain(path => !Directory.Exists(path));

    private async Task<byte[]> SignArchiveAsync(byte[] archive)
    {
        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=Template Tests Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(3));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Template Tests Author", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], true));
        using var certificate = request.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1),
            RandomNumberGenerator.GetBytes(16));
        using var author = certificate.CopyWithPrivateKey(key);
        using var signingCertificate = new X509Certificate2(author);
        using var signRequest = new AuthorSignPackageRequest(signingCertificate, NuGet.Common.HashAlgorithmName.SHA256);
        using var input = new MemoryStream(archive);
        using var output = new MemoryStream();
        using (var signed = new SignedPackageArchive(input, output))
        {
            byte[] hash = await signed.GetArchiveHashAsync(NuGet.Common.HashAlgorithmName.SHA256, TestContext.Current.CancellationToken);
            var content = new SignatureContent(SigningSpecifications.V1, NuGet.Common.HashAlgorithmName.SHA256, Convert.ToBase64String(hash));
            var cms = new SignedCms(new ContentInfo(content.GetBytes()));
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, author)
            {
                IncludeOption = X509IncludeOption.EndCertOnly,
                DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"),
            };
            signer.Certificates.Add(root);
            foreach (CryptographicAttributeObject attribute in SigningUtility.CreateSignedAttributes(signRequest, [author, root]))
            {
                signer.SignedAttributes.Add(attribute);
            }

            cms.ComputeSignature(signer);
            using var signature = new MemoryStream(cms.Encode());
            await signed.AddSignatureAsync(signature, TestContext.Current.CancellationToken);
        }

        return output.ToArray();
    }

    private byte[] MakeArchive(
        string version = "1.0.0", string types = "FuncTemplate", string? hostJson = null, bool includeTemplates = true,
        bool invalidTemplate = false, string packageId = "test.templates", string? itemNameOverride = null,
        bool includeOnlyItemTemplate = false, bool includeHost = true, bool includeOrphanHost = false)
    {
        string directory = TemplateFixtures.WriteBasicPackage(_root, hostJson);
        if (invalidTemplate)
        {
            File.WriteAllText(Path.Combine(directory, "item", ".template.config", "template.json"),
                $$"""{"identity":"{{TemplateFixtures.ItemTemplateIdentity}}"}""");
        }
        else if (itemNameOverride is not null)
        {
            string itemConfig = Path.Combine(directory, "item", ".template.config", "template.json");
            string templateJson = File.ReadAllText(itemConfig).Replace("\"name\": \"Func Tests Item\"", $"\"name\": \"{itemNameOverride}\"", StringComparison.Ordinal);
            File.WriteAllText(itemConfig, templateJson);
        }

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            IEnumerable<string> paths = includeTemplates ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories) : [];
            if (includeOnlyItemTemplate)
            {
                paths = paths.Where(path => Path.GetRelativePath(directory, path)
                    .StartsWith($"item{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));
            }

            if (!includeHost)
            {
                paths = paths.Where(path => !path.EndsWith("func.host.json", StringComparison.OrdinalIgnoreCase));
            }

            foreach (string path in paths)
            {
                archive.CreateEntryFromFile(path, Path.GetRelativePath(directory, path).Replace('\\', '/'));
            }

            if (includeOrphanHost)
            {
                using var host = new StreamWriter(archive.CreateEntry("orphan/.template.config/func.host.json").Open());
                host.Write("{}");
            }

            using var writer = new StreamWriter(archive.CreateEntry("test.templates.nuspec").Open());
            writer.Write($"""
                <package><metadata><id>{packageId}</id><version>{version}</version><authors>test</authors>
                <description>Test templates</description><packageTypes>
                {string.Join("", types.Split(',').Select(t => $"<packageType name=\"{t}\" />"))}
                </packageTypes></metadata></package>
                """);
        }

        return output.ToArray();
    }

    private sealed class ArchiveCatalog() : TemplateCatalog(Options.Create(new TemplateCatalogOptions
    {
        Source = "https://feed.test/index.json",
    }), _ => throw new InvalidOperationException("No networking in engine tests."))
    {
        internal int Downloads { get; private set; }

        public override Task<Stream> OpenPackageAsync(
            string packageId, NuGetVersion version, string? source, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Downloads++;
            return Task.FromResult<Stream>(new MemoryStream(Archive, writable: false));
        }

        internal byte[] Archive { get; set; } = [];
    }

    private sealed class TestFactory(string hive) : ITemplaterFactory
    {
        public string HivePath => hive;

        internal bool FailCache { get; set; }

        internal bool FailInstall { get; set; }

        internal bool FailUninstall { get; set; }

        internal bool FailRecoveryInstall { get; set; }

        internal int Uninstallations { get; set; }

        internal int Installations { get; set; }

        internal InstallRequest? Request { get; set; }

        internal Action? BeforeInstall { get; set; }

        internal CancellationTokenSource? CancelInstall { get; set; }

        internal CancellationTokenSource? CancelCache { get; set; }

        internal CancellationTokenSource? CancelLookup { get; set; }

        internal int LookupCount { get; set; }

        public Templater Create(TemplateEngineContext context) => new FaultTemplater(context, HivePath, this);

        public Templater CreateForPackageScan(TemplateEngineContext context, string settingsLocation)
            => new(context, settingsLocation, new FuncTemplateComponentsProvider([], [], Substitute.For<IInteractionService>()).Get());

        private sealed class FaultTemplater(TemplateEngineContext context, string hive, TestFactory factory)
            : Templater(context, hive, new FuncTemplateComponentsProvider([], [], Substitute.For<IInteractionService>()).Get())
        {
            internal override async Task<IReadOnlyList<IManagedTemplatePackage>> GetManagedPackagesAsync(CancellationToken cancellationToken)
            {
                factory.LookupCount++;
                if (factory.LookupCount == 2 && factory.CancelLookup is { } cancellation)
                {
                    factory.CancelLookup = null;
                    await cancellation.CancelAsync();
                }

                cancellationToken.ThrowIfCancellationRequested();
                return await base.GetManagedPackagesAsync(cancellationToken);
            }

            internal override async Task<InstallResult> InstallAsync(InstallRequest request, CancellationToken cancellationToken)
            {
                factory.Installations++;
                factory.Request = request;
                factory.BeforeInstall?.Invoke();
                if (factory.FailRecoveryInstall && Path.GetFileName(request.PackageIdentifier) == "previous.nupkg")
                {
                    throw new IOException("cannot recover");
                }

                if (factory.CancelInstall is { } cancellation)
                {
                    factory.CancelInstall = null;
                    await cancellation.CancelAsync();
                }

                InstallResult result = await base.InstallAsync(request, cancellationToken);
                if (factory.FailInstall)
                {
                    factory.FailInstall = false;
                    throw new IOException("provider failed");
                }

                return result;
            }

            internal override async Task<UninstallResult> UninstallAsync(IManagedTemplatePackage package, CancellationToken cancellationToken)
            {
                factory.Uninstallations++;
                if (factory.FailUninstall)
                {
                    factory.FailUninstall = false;
                    throw new IOException("uninstall failed");
                }

                return await base.UninstallAsync(package, cancellationToken);
            }

            internal override async Task RefreshAsync(CancellationToken cancellationToken)
            {
                await base.RefreshAsync(cancellationToken);
                if (factory.CancelCache is { } cancellation)
                {
                    factory.CancelCache = null;
                    await cancellation.CancelAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (factory.FailCache)
                {
                    factory.FailCache = false;
                    throw new IOException("cache failed");
                }
            }
        }
    }
}
