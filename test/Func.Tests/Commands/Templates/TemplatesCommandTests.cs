// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.Text.Json;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Templates;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Azure.Functions.Cli.Tests.Templates;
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
    private readonly IWorkloadTemplateSource _workloads = Substitute.For<IWorkloadTemplateSource>();

    public TemplatesCommandTests()
    {
        Directory.CreateDirectory(_root);
        byte[] archive = TemplatePackageArchives.MakeArchive();
        _catalog.GetSource(Arg.Any<string?>()).Returns(new PackageSource(Feed));
        _catalog.ResolveVersionAsync("test.templates", "1.0.0", Feed, false, Arg.Any<CancellationToken>()).Returns(NuGetVersion.Parse("1.0.0"));
        _catalog.OpenPackageAsync("test.templates", NuGetVersion.Parse("1.0.0"), Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(archive));
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _services = new ServiceCollection()
            .AddSingleton<IFileSystem>(new PhysicalFileSystem())
            .AddSingleton(_workloads)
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
                || d.ImplementationType == typeof(TemplatesUninstallCommand) || d.ImplementationType == typeof(TemplatesListCommand));
        services.Should().Contain(d => d.ServiceType == typeof(TemplatesListCommand)
            && d.ImplementationType == typeof(TemplatesListCommand));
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
    [InlineData(null, false)]
    [InlineData("plain", false)]
    [InlineData("json", true)]
    [InlineData("JSON", true)]
    public async Task List_ReturnsSortedManagedPackagesWithRecordedSourcesWithoutContactingFeed(string? format, bool json)
    {
        const string otherFeed = "https://other.test/v3/index.json";
        const string otherId = "Alpha.Templates";
        var version = NuGetVersion.Parse("1.0.0");
        _catalog.GetSource(otherFeed).Returns(new PackageSource(otherFeed));
        _catalog.ResolveVersionAsync(otherId, "1.0.0", otherFeed, false, Arg.Any<CancellationToken>()).Returns(version);
        _catalog.OpenPackageAsync(otherId, version, otherFeed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive(id: otherId, includeTemplate: false)));
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new("test.templates", version, Feed), TestContext.Current.CancellationToken);
            await templater.InstallPackageAsync(new(otherId, version, otherFeed), TestContext.Current.CancellationToken);
        }

        _catalog.ClearReceivedCalls();
        var command = new TemplatesListCommand(_factory, _interaction);

        int exitCode = await InvokeAsync(command, format is null ? [] : ["--format", format]);

        exitCode.Should().Be(0);
        _catalog.ReceivedCalls().Should().BeEmpty();
        if (json)
        {
            _interaction.Lines.Should().ContainSingle();
            using var document = JsonDocument.Parse(_interaction.Lines.Single()["JSON: ".Length..]);
            document.RootElement.EnumerateArray().Select(p => p.GetProperty("packageId").GetString())
                .Should().Equal(otherId, "test.templates");
            document.RootElement.EnumerateArray().Select(p => p.GetProperty("version").GetString())
                .Should().Equal("1.0.0", "1.0.0");
            document.RootElement.EnumerateArray().Select(p => p.GetProperty("source").GetString())
                .Should().Equal(otherFeed, Feed);
        }
        else
        {
            _interaction.Lines.Should().Equal(
                "TABLE: [Package ID, Version, Source]",
                $"  ROW: [{otherId}, 1.0.0, {otherFeed}]",
                $"  ROW: [test.templates, 1.0.0, {Feed}]");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_ExcludesWorkloadTemplatesAndExplainsEmptyState(bool json)
    {
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().NotBeEmpty();
        }

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction), json ? ["--format", "json"] : []);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().ContainSingle();
        if (json)
        {
            _interaction.Lines.Single().Should().Be("JSON: []");
        }
        else
        {
            _interaction.Lines.Single().Should().Contain("No user-installed template packages")
                .And.Contain("func templates install <package-id>");
        }
    }

    [Fact]
    public async Task List_RejectsUnknownFormat()
    {
        var command = new TemplatesListCommand(_factory, _interaction);

        Func<Task> act = () => InvokeAsync(command, "--format", "xml");

        var error = await act.Should().ThrowAsync<GracefulException>();
        error.Which.IsUserError.Should().BeTrue();
        error.Which.Message.Should().Contain("--format").And.Contain("plain, json");
    }

    [Theory]
    [InlineData(true, "templates", "list", "--format", "json")]
    [InlineData(true, "templates", "list", "--format=JSON")]
    [InlineData(true, "templates", "list", "--format=json", "--bad-option")]
    [InlineData(false, "templates", "list")]
    [InlineData(false, "templates", "list", "--format", "plain")]
    [InlineData(false, "templates", "list", "--format", "jsonl")]
    [InlineData(false, "templates", "install", "json")]
    [InlineData(false, "templates", "list", "--format")]
    [InlineData(false, "--version", "templates", "list", "--format")]
    [InlineData(false, "--version", "templates", "list", "--format=json", "--format=plain")]
    public void List_AdvisoryPolicyUsesParsedFormatWithoutChangingParserState(bool expected, params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);
        var parsed = root.Parse(args, new ParserConfiguration { EnablePosixBundling = false });
        var action = parsed.Action;
        var errors = parsed.Errors.ToArray();

        bool suppress = TemplatesListCommand.ShouldSuppressAdvisories(parsed);

        suppress.Should().Be(expected);
        parsed.Action.Should().BeSameAs(action);
        parsed.Errors.Should().Equal(errors);
    }

    [Theory]
    [InlineData("--format")]
    [InlineData("--format=json", "--format=plain")]
    public async Task List_AdvisoryPolicyPreservesVersionActionForMalformedOptions(params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);
        var parsed = root.Parse(["--version", "templates", "list", .. args], new ParserConfiguration { EnablePosixBundling = false });
        var action = parsed.Action;
        using StringWriter stdout = new();
        using StringWriter stderr = new();

        TemplatesListCommand.ShouldSuppressAdvisories(parsed).Should().BeFalse();
        int exitCode = await parsed.InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = stdout,
            Error = stderr,
        }, TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        parsed.Action.Should().BeSameAs(action);
        stderr.ToString().Should().BeEmpty();
    }

    [Fact]
    public void List_AdvisoryPolicyRejectsNullParseResult()
    {
        FluentActions.Invoking(() => TemplatesListCommand.ShouldSuppressAdvisories(null!))
            .Should().ThrowExactly<ArgumentNullException>().WithParameterName("parseResult");
    }

    [Fact]
    public void List_NullDependenciesAreRejected()
    {
        Action missingFactory = () => _ = new TemplatesListCommand(null!, _interaction);
        Action missingInteraction = () => _ = new TemplatesListCommand(_factory, null!);

        missingFactory.Should().Throw<ArgumentNullException>().WithParameterName("templaterFactory");
        missingInteraction.Should().Throw<ArgumentNullException>().WithParameterName("interaction");
    }

    [Fact]
    public void Parent_ContainsOnlyApprovedSubcommandsWithoutProjectPath()
    {
        var parent = new TemplatesCommand(
            new TemplatesInstallCommand(_catalog, _factory, _interaction), new TemplatesUninstallCommand(_factory, _interaction),
            new TemplatesListCommand(_factory, _interaction));

        parent.Subcommands.Select(c => c.Name).Should().Equal("install", "uninstall", "list");
        parent.Arguments.Should().BeEmpty();
        parent.Subcommands.SelectMany(c => c.Options).Should().NotContain(o => o.Name == "--stack" || o.Name == "--skip");
    }

    private static Task<int> InvokeAsync(FuncCliCommand command, params string[] arguments)
    {
        var root = new RootCommand();
        root.Subcommands.Add(command);
        return root.Parse([command.Name, .. arguments]).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
