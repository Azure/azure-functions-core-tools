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
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Azure.Functions.Cli.Tests.Templates;
using Azure.Functions.Cli.Tests.Templates.Packages;
using Azure.Functions.Cli.Workloads.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NuGet.Configuration;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Commands.Templates;

public sealed class TemplatesCommandTests : IAsyncDisposable
{
    private const string Feed = "https://feed.test/v3/index.json";
    private static readonly TemplateSearchResult _timerTemplate = new(
        "Contoso.Functions.Templates", "1.2.0", "Contoso.Timer", "Timer trigger", ["timer"], null, null, ["Trigger"])
    {
        Tags = new Dictionary<string, string> { ["language"] = "C#" },
        Parameters = [new("schedule", "choice", null, [new("hourly", "Hourly", null)])],
        Stacks = ["dotnet", "python"],
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "func-templates-command-" + Guid.NewGuid().ToString("N"));
    private readonly TestInteractionService _interaction = new();
    private readonly TemplateSearch _search = Substitute.For<TemplateSearch>(
        Substitute.For<IHttpClientFactory>(), Options.Create(new TemplateSearchOptions()), Substitute.For<ITemplateSearchCache>(), NullLogger<TemplateSearch>.Instance);
    private readonly TemplateCatalog _catalog = Substitute.For<TemplateCatalog>(
        Options.Create(new TemplateCatalogOptions()), (Func<PackageSource, NuGetProtocolSourceClient>)(_ => null!));
    private readonly ServiceProvider _services;
    private readonly ITemplaterFactory _factory;
    private readonly IWorkloadTemplateSource _workloads = Substitute.For<IWorkloadTemplateSource>();
    private readonly InstalledProjectStackCatalog _stacks = new(
        [new TestProjectStack("python", "Python", "python", new LanguageDescriptor("python", "Python"))]);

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
            .AddSingleton(_stacks)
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
                || d.ImplementationType == typeof(TemplatesUninstallCommand)
                || d.ImplementationType == typeof(TemplatesSearchCommand)
                || d.ImplementationType == typeof(TemplatesListCommand)
                || d.ImplementationType == typeof(TemplatesDetailsCommand)
                || d.ImplementationType == typeof(TemplatesUpdateCommand));
        services.Should().Contain(d => d.ServiceType == typeof(TemplatesSearchCommand)
            && d.ImplementationType == typeof(TemplatesSearchCommand));
        services.Should().Contain(d => d.ServiceType == typeof(TemplatesDetailsCommand)
            && d.ImplementationType == typeof(TemplatesDetailsCommand));
        services.Should().Contain(d => d.ServiceType == typeof(TemplatesListCommand)
            && d.ImplementationType == typeof(TemplatesListCommand));
        services.Should().Contain(d => d.ServiceType == typeof(TemplatesUpdateCommand)
            && d.ImplementationType == typeof(TemplatesUpdateCommand));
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
        error.Message.Should().Contain("not installed").And.Contain("package ID").And.NotContainEquivalentOf("nuget");
        error.InnerException.Should().BeOfType<TemplatePackageException>();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("default", false)]
    [InlineData("DeFaUlT", false)]
    [InlineData("table", false)]
    [InlineData("TaBlE", false)]
    [InlineData("json", true)]
    [InlineData("JSON", true)]
    public async Task List_ReturnsVisibleTemplatesFromManagedAndWorkloadSourcesWithoutContactingFeed(string? format, bool json)
    {
        const string emptyPackageId = "empty.templates";
        var version = NuGetVersion.Parse("1.0.0");
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root, itemHostJson: """{"isHidden":true}""");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);
        _catalog.OpenPackageAsync("test.templates", version, Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive(includeSecondTemplate: true)));
        _catalog.ResolveVersionAsync(emptyPackageId, "1.0.0", Feed, false, Arg.Any<CancellationToken>()).Returns(version);
        _catalog.OpenPackageAsync(emptyPackageId, version, Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive(id: emptyPackageId, includeTemplate: false)));
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new("test.templates", version, Feed), TestContext.Current.CancellationToken);
            await templater.InstallPackageAsync(new(emptyPackageId, version, Feed), TestContext.Current.CancellationToken);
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
            var items = document.RootElement.EnumerateArray().ToArray();
            items.Select(item => item.GetProperty("name").GetString()).Should().Equal(
                "Func Tests Other Type", "Func Tests Project", "Func Tests Untyped", "Test", "Timer trigger");
            items.Select(item => item.GetProperty("identity").GetString()).Should().Equal(
                TemplateFixtures.OtherTypeTemplateIdentity, TemplateFixtures.ProjectTemplateIdentity,
                TemplateFixtures.UntypedTemplateIdentity, "Test.1.0.0", "Test.Timer");
            items[1].GetProperty("language").GetString().Should().Be("python");
            items[1].GetProperty("type").GetString().Should().Be("project");
            items[4].GetProperty("shortNames").EnumerateArray().Select(name => name.GetString()).Should().Equal("timer", "clock");
            items[4].GetProperty("language").GetString().Should().Be("Python");
            items[4].GetProperty("stack").GetString().Should().Be("python");
            items[4].GetProperty("type").GetString().Should().Be("item");
            items.All(item => !item.TryGetProperty("packageId", out _)).Should().BeTrue();
            items[2].TryGetProperty("language", out _).Should().BeFalse();
            items[2].TryGetProperty("type", out _).Should().BeFalse();
        }
        else
        {
            _interaction.Lines.Should().Equal(
                "RULE: Project templates",
                "TABLE: [Template, Short names, Language]",
                "  ROW: [Func Tests Project, func-tests-project, python]",
                "HINT: Create a Functions project with 'func init <short-name>'.",
                "",
                "RULE: Item templates",
                "TABLE: [Template, Short names, Language]",
                "  ROW: [Test, test, ]",
                "  ROW: [Timer trigger, timer, clock, Python]",
                "HINT: Add a function with 'func new <short-name>' in an initialized Functions project.",
                "",
                "RULE: Templates of type 'solution'",
                "TABLE: [Template, Short names, Language]",
                "  ROW: [Func Tests Other Type, func-tests-other-type, ]",
                "",
                "RULE: Templates without a type",
                "TABLE: [Template, Short names, Language]",
                "  ROW: [Func Tests Untyped, func-tests-untyped, ]");
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task List_ConstrainedMatchesShowHintAndIgnoreRestoresResults(bool ignoreConstraints, bool json)
    {
        string package = Path.Combine(_root, "constraints");
        TemplateFixtures.WriteFunctionTemplate(package, "Test.Missing", "Python", name: "Unavailable",
            constraints: """{"stack":{"type":"func-stack","args":{"name":"missing"}}}""");
        TemplateFixtures.WriteFunctionTemplate(package, "Test.Installed", "Python", name: "Installed",
            constraints: """{"stack":{"type":"func-stack","args":{"name":"PYTHON","attributes":{"model":"v9"}}}}""");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(package, "Test.Workload", "1.0.0", DateTime.UtcNow)]);
        var command = new TemplatesListCommand(_factory, _interaction);

        List<string> args = ["Unavailable"];
        if (ignoreConstraints)
        {
            args.Add("--ignore-constraints");
        }

        if (json)
        {
            args.AddRange(["--format", "json"]);
        }

        (await InvokeAsync(command, [.. args])).Should().Be(0);

        if (json)
        {
            using var document = JsonDocument.Parse(_interaction.Lines.Should().ContainSingle().Subject["JSON: ".Length..]);
            document.RootElement.GetArrayLength().Should().Be(ignoreConstraints ? 1 : 0);
            if (ignoreConstraints)
            {
                document.RootElement[0].GetProperty("identity").GetString().Should().Be("Test.Missing");
            }
        }
        else if (ignoreConstraints)
        {
            _interaction.Lines.Should().Contain(line => line.Contains("Unavailable")).And.NotContain(line => line.Contains("hidden"));
        }
        else
        {
            _interaction.Lines.Should().ContainSingle().Which.Should().Contain("1 template(s)").And.Contain("--ignore-constraints");
        }
    }

    [Fact]
    public async Task List_FiltersVariantsBeforeGroupingAndIgnoresInstalledStackAttributeRequirements()
    {
        string package = Path.Combine(_root, "constraints");
        TemplateFixtures.WriteListedTemplate(package, "Test.Missing", "Unavailable", ["missing"],
            groupIdentity: "Test.Group", language: "Go", precedence: 10, stack: "go");
        TemplateFixtures.WriteListedTemplate(package, "Test.Installed", "Available", ["available"],
            groupIdentity: "Test.Group", language: "Python", stack: "python",
            constraints: """{"stack":{"type":"func-stack","args":{"name":"PYTHON","attributes":{"model":"v9"}}}}""");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(package, "Test.Workload", "1.0.0", DateTime.UtcNow)]);

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction));

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Equal(
            "RULE: Item templates",
            "TABLE: [Template, Short names, Language]",
            "  ROW: [Available, available, Python]",
            "HINT: Add a function with 'func new <short-name>' in an initialized Functions project.");
    }

    [Fact]
    public async Task List_PassesOnlyListingModeToTemplater()
    {
        var factory = Substitute.For<ITemplaterFactory>();
        factory.Create(Arg.Any<TemplateEngineContext>())
            .Returns(call => _factory.Create(call.Arg<TemplateEngineContext>()));
        var command = new TemplatesListCommand(factory, _interaction);

        (await InvokeAsync(command)).Should().Be(0);

        factory.Received(1).Create(Arg.Is<TemplateEngineContext>(context =>
            context.EvaluateInstalledStacks && context.Project == null && context.Bundle == null));
    }

    [Fact]
    public async Task List_TableCollapsesExplicitGroupsAndKeepsUngroupedTemplatesSeparate()
    {
        string package = Path.Combine(_root, "grouped");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.CSharp", "HTTP trigger", ["httptrigger", "http-cs"],
            groupIdentity: "Test.Http", language: "C#");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.Python", "HTTP trigger", ["httptrigger", "http-py"],
            groupIdentity: "Test.Http", language: "Python");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.Python2", "HTTP trigger", ["HTTPTRIGGER"],
            groupIdentity: "test.http", language: "python");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.Loose", "HTTP trigger", ["httptrigger"], language: "Go");
        TemplateFixtures.WriteListedTemplate(package, "Test.Proj.Java", "Functions project", ["func-proj", "java"],
            groupIdentity: "Test.Http", language: "Java", type: "project");
        TemplateFixtures.WriteListedTemplate(package, "Test.Proj.Go", "Functions project", ["func-proj", "go"],
            groupIdentity: "Test.Http", language: "Go", type: "project");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(package, "Test.Workload", "1.0.0", DateTime.UtcNow)]);

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction));

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Equal(
            "RULE: Project templates",
            "TABLE: [Template, Short names, Language]",
            "  ROW: [Functions project, func-proj, go, java, Go, Java]",
            "HINT: Create a Functions project with 'func init <short-name>'.",
            "",
            "RULE: Item templates",
            "TABLE: [Template, Short names, Language]",
            "  ROW: [HTTP trigger, httptrigger, http-cs, http-py, C#, Python]",
            "  ROW: [HTTP trigger, httptrigger, Go]",
            "HINT: Add a function with 'func new <short-name>' in an initialized Functions project.");
    }

    [Fact]
    public async Task List_TableNamesGroupsAfterHighestPrecedenceTemplateAndSortsByThatName()
    {
        string package = Path.Combine(_root, "precedence");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.Low", "Alpha HTTP", ["http-low"], groupIdentity: "Test.Http");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.High", "Zulu HTTP", ["http-high"], groupIdentity: "Test.Http",
            precedence: 10);
        TemplateFixtures.WriteListedTemplate(package, "Test.Tie.Second", "Gamma tie", ["tie-gamma"], groupIdentity: "Test.Tie",
            precedence: 5);
        TemplateFixtures.WriteListedTemplate(package, "Test.Tie.First", "Beta tie", ["tie-beta"], groupIdentity: "Test.Tie",
            precedence: 5);
        TemplateFixtures.WriteListedTemplate(package, "Test.Middle", "Middle", ["middle"]);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(package, "Test.Workload", "1.0.0", DateTime.UtcNow)]);

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction));

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Equal(
            "RULE: Item templates",
            "TABLE: [Template, Short names, Language]",
            "  ROW: [Beta tie, tie-beta, tie-gamma, ]",
            "  ROW: [Middle, middle, ]",
            "  ROW: [Zulu HTTP, http-low, http-high, ]",
            "HINT: Add a function with 'func new <short-name>' in an initialized Functions project.");
    }

    [Fact]
    public async Task List_JsonKeepsOneEntryPerGroupedTemplate()
    {
        string package = Path.Combine(_root, "grouped");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.CSharp", "HTTP trigger", ["httptrigger"],
            groupIdentity: "Test.Http", language: "C#");
        TemplateFixtures.WriteListedTemplate(package, "Test.Http.Python", "HTTP trigger", ["httptrigger"],
            groupIdentity: "Test.Http", language: "Python");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(package, "Test.Workload", "1.0.0", DateTime.UtcNow)]);

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction), "--format", "json");

        exitCode.Should().Be(0);
        using var document = JsonDocument.Parse(_interaction.Lines.Single()["JSON: ".Length..]);
        document.RootElement.EnumerateArray().Select(item => (item.GetProperty("identity").GetString(), item.GetProperty("language").GetString()))
            .Should().Equal(("Test.Http.CSharp", "C#"), ("Test.Http.Python", "Python"));
    }

    [Theory]
    [InlineData("tests project", "Func Tests Project")]
    [InlineData("TESTS-PRO", "Func Tests Project")]
    [InlineData("ClOcK", "Timer trigger")]
    [InlineData("  TrIgGeR  ", "Timer trigger")]
    public async Task List_FilterMatchesNamesAndEveryShortNameIgnoringCase(string filter, string expectedName)
    {
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);
        var version = NuGetVersion.Parse("1.0.0");
        _catalog.OpenPackageAsync("test.templates", version, Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive(includeSecondTemplate: true)));
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new("test.templates", version, Feed), TestContext.Current.CancellationToken);
        }

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction), filter, "--format", "json");

        exitCode.Should().Be(0);
        using var document = JsonDocument.Parse(_interaction.Lines.Single()["JSON: ".Length..]);
        document.RootElement.EnumerateArray().Select(item => item.GetProperty("name").GetString())
            .Should().Equal(expectedName);
    }

    [Fact]
    public async Task List_DoesNotCollapseTemplatesWithTheSameNameAndShortName()
    {
        string first = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "first"), "Test.First", "Shared");
        string second = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "second"), "Test.Second", "Shared");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadTemplateRoot(first, "First.Workload", "1.0.0", DateTime.UtcNow),
            new WorkloadTemplateRoot(second, "Second.Workload", "1.0.0", DateTime.UtcNow),
        ]);

        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction), "func-tests-item", "--format", "json");

        exitCode.Should().Be(0);
        using var document = JsonDocument.Parse(_interaction.Lines.Single()["JSON: ".Length..]);
        document.RootElement.EnumerateArray().Select(item => item.GetProperty("identity").GetString())
            .Should().Equal("Test.First", "Test.Second");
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
        _interaction.Lines.Should().NotContain(l => l.Contains("run 'func templates update' to repair it"));
        _interaction.Lines.Should().Contain(l => l.Contains("'b.templates' 1.0.0 is up to date"));
        using Templater reopened = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        (await reopened.GetManagedPackagesAsync(TestContext.Current.CancellationToken))
            .Should().NotContain(p => p.Identifier == "a.templates");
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
    public async Task Update_CheckOnlyReportsEachResultAndLeavesPackagesUnchanged()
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
        _catalog.ClearReceivedCalls();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "--check-only");

        exitCode.Should().Be(1);
        _interaction.Lines.Should().Contain(l => l.Contains("Update available") && l.Contains("'a.templates'") && l.Contains("1.0.0 to 2.0.0"))
            .And.Contain(l => l.Contains("Update check failed") && l.Contains("'b.templates'") && l.Contains("Feed unavailable"))
            .And.Contain(l => l.Contains("'c.templates' 1.0.0 is up to date"));
        (await GetInstalledVersionsAsync()).Should().HaveCount(3).And.OnlyContain(p => p.Value == "1.0.0");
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
        string archive;
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new TemplatePackageReference("test.templates", NuGetVersion.Parse("1.0.0"), otherFeed),
                TestContext.Current.CancellationToken);
            archive = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken))
                .Single(p => p.Identifier == "test.templates").MountPointUri;
            File.Delete(archive);
        }

        _catalog.ResolveVersionAsync("test.templates", null, otherFeed, false, Arg.Any<CancellationToken>())
            .Returns(NuGetVersion.Parse("2.0.0"));
        _catalog.ClearReceivedCalls();

        int exitCode = await InvokeAsync(new TemplatesUpdateCommand(_factory, _interaction), "TEST.TEMPLATES", option);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain(l => l.Contains("Update available") && l.Contains("'test.templates'") && l.Contains("1.0.0 to 2.0.0"));
        _interaction.Lines.Should().Contain(l => l.Contains("local package archive is missing")
            && l.Contains("run 'func templates update' to repair it"));
        File.Exists(archive).Should().BeFalse();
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
    [InlineData("not a package", "remote package ID", false)]
    [InlineData("missing.templates", "not installed", true)]
    [InlineData("not a package", "remote package ID", true)]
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
    public async Task List_EmptyHiveExplainsHowToInstallTemplates(bool json)
    {
        int exitCode = await InvokeAsync(new TemplatesListCommand(_factory, _interaction), json ? ["--format", "json"] : []);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().ContainSingle();
        if (json)
        {
            _interaction.Lines.Single().Should().Be("JSON: []");
        }
        else
        {
            _interaction.Lines.Single().Should().Contain("No templates found")
                .And.Contain("func workload install <id>").And.Contain("func templates install <package-id>");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_UnmatchedFilterReportsNoMatches(bool json)
    {
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);

        int exitCode = await InvokeAsync(
            new TemplatesListCommand(_factory, _interaction), json ? ["missing", "--format", "json"] : ["missing"]);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().ContainSingle();
        if (json)
        {
            _interaction.Lines.Single().Should().Be("JSON: []");
        }
        else
        {
            _interaction.Lines.Single().Should().Contain("No templates match 'missing'")
                .And.Contain("func templates list");
        }
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("plain")]
    [InlineData("yaml")]
    public async Task List_RejectsUnknownFormatBeforeOpeningTemplateHive(string format)
    {
        var factory = Substitute.For<ITemplaterFactory>();
        var command = new TemplatesListCommand(factory, _interaction);
        var root = new RootCommand();
        root.Subcommands.Add(command);
        var parsed = root.Parse(["list", "--format", format]);
        using StringWriter stderr = new();

        int exitCode = await parsed.InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Error = stderr,
        }, TestContext.Current.CancellationToken);

        exitCode.Should().NotBe(0);
        stderr.ToString().Should().Contain(format);
        factory.DidNotReceiveWithAnyArgs().Create(default!);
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
    public async Task Update_CheckOnlyChecksCancellationAfterVersionResolution()
    {
        await InstallForUpdateAsync("test.templates", "1.0.0");
        using CancellationTokenSource cancellation = new();
        _catalog.ResolveVersionAsync("test.templates", null, Feed, false, Arg.Any<CancellationToken>()).Returns(_ =>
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
        factory.DidNotReceiveWithAnyArgs().CreateForCheckOnly(default!);
    }

    [Fact]
    public async Task List_InvalidHostMetadataIsAnActionableUserError()
    {
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root, itemHostJson: "{");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);

        Func<Task> act = () => InvokeAsync(new TemplatesListCommand(_factory, _interaction));

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("Update or reinstall").And.Contain("contact its publisher")
            .And.Contain(TemplateFixtures.ItemTemplateIdentity).And.Contain(templateRoot).And.Contain("func.host.json");
        error.InnerException.Should().BeOfType<JsonException>();
    }

    [Theory]
    [InlineData(true, "templates", "list", "--format", "json")]
    [InlineData(true, "templates", "list", "--format=JSON")]
    [InlineData(true, "templates", "list", "--format=json", "--bad-option")]
    [InlineData(true, "templates", "list", "timer", "--format", "json")]
    [InlineData(false, "templates", "list")]
    [InlineData(false, "templates", "list", "--format", "default")]
    [InlineData(false, "templates", "list", "--format", "DEFAULT")]
    [InlineData(false, "templates", "list", "--format", "table")]
    [InlineData(false, "templates", "list", "--format", "TABLE")]
    [InlineData(false, "templates", "list", "--format", "plain")]
    [InlineData(false, "templates", "list", "--format", "jsonl")]
    [InlineData(false, "templates", "list", "--format", "1")]
    [InlineData(false, "templates", "install", "json")]
    [InlineData(false, "templates", "list", "--format")]
    [InlineData(false, "--version", "templates", "list", "--format")]
    [InlineData(false, "--version", "templates", "list", "--format=1")]
    [InlineData(false, "--version", "templates", "list", "--format=json", "--format=default")]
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
    [InlineData("--format=1")]
    [InlineData("--format=json", "--format=default")]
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

    [Theory]
    [InlineData(true, "templates", "search", "timer", "--format", "json")]
    [InlineData(true, "templates", "search", "timer", "--format=JSON")]
    [InlineData(true, "templates", "search", "timer", "--format=json", "--bad-option")]
    [InlineData(false, "templates", "search", "timer")]
    [InlineData(false, "templates", "search", "timer", "--format", "table")]
    [InlineData(false, "templates", "search", "timer", "--format", "jsonl")]
    [InlineData(false, "templates", "search", "timer", "--format", "1")]
    [InlineData(false, "templates", "list", "--format", "json")]
    [InlineData(false, "templates", "search", "timer", "--format")]
    [InlineData(false, "--version", "templates", "search", "timer", "--format")]
    [InlineData(false, "--version", "templates", "search", "timer", "--format=1")]
    [InlineData(false, "--version", "templates", "search", "timer", "--format=json", "--format=table")]
    public void Search_AdvisoryPolicyUsesParsedFormatWithoutChangingParserState(bool expected, params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);
        var parsed = root.Parse(args, new ParserConfiguration { EnablePosixBundling = false });
        var action = parsed.Action;
        var errors = parsed.Errors.ToArray();

        bool suppress = TemplatesSearchCommand.ShouldSuppressAdvisories(parsed);

        suppress.Should().Be(expected);
        parsed.Action.Should().BeSameAs(action);
        parsed.Errors.Should().Equal(errors);
    }

    [Theory]
    [InlineData("--format")]
    [InlineData("--format=1")]
    [InlineData("--format=json", "--format=table")]
    public async Task Search_AdvisoryPolicyPreservesVersionActionForMalformedOptions(params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);
        var parsed = root.Parse(["--version", "templates", "search", "timer", .. args], new ParserConfiguration { EnablePosixBundling = false });
        var action = parsed.Action;
        using StringWriter stdout = new();
        using StringWriter stderr = new();

        TemplatesSearchCommand.ShouldSuppressAdvisories(parsed).Should().BeFalse();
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
    public void Search_AdvisoryPolicyRejectsNullParseResult()
    {
        FluentActions.Invoking(() => TemplatesSearchCommand.ShouldSuppressAdvisories(null!))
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
    public async Task Search_RendersTemplatesWithOwningPackageAndInstallHint()
    {
        _search.SearchAsync("timer", Arg.Any<CancellationToken>()).Returns([_timerTemplate]);

        int exitCode = await InvokeAsync(new TemplatesSearchCommand(_search, _interaction), "timer");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain("TABLE: [Template, Short names, Language, Stacks, Package ID, Version]")
            .And.Contain("  ROW: [Timer trigger, timer, C#, dotnet, python, Contoso.Functions.Templates, 1.2.0]")
            .And.Contain(l => l.Contains("Showing 1 template."))
            .And.Contain(l => l.Contains("func templates install <package-id>"));
    }

    [Fact]
    public async Task Search_DefaultFormatAliasRendersTable()
    {
        _search.SearchAsync("timer", Arg.Any<CancellationToken>()).Returns([_timerTemplate]);

        int exitCode = await InvokeAsync(new TemplatesSearchCommand(_search, _interaction), "timer", "--format", "default");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain("TABLE: [Template, Short names, Language, Stacks, Package ID, Version]");
    }

    [Fact]
    public async Task Search_ForceRefreshBypassesCache()
    {
        _search.SearchAsync("timer", true, Arg.Any<CancellationToken>()).Returns([_timerTemplate]);

        int exitCode = await InvokeAsync(new TemplatesSearchCommand(_search, _interaction), "timer", "--force-refresh");

        exitCode.Should().Be(0);
        await _search.Received(1).SearchAsync("timer", true, Arg.Any<CancellationToken>());
        await _search.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Search_MissingOrBlankNameIsRejectedBeforeSearching(string? name)
    {
        string[] arguments = name is null ? [] : [name];

        int exitCode = await InvokeAsync(new TemplatesSearchCommand(_search, _interaction), arguments);

        exitCode.Should().NotBe(0);
        await _search.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("json")]
    [InlineData("JSON")]
    public async Task Search_JsonFormatEmitsTemplateAndPackageFields(string format)
    {
        _search.SearchAsync("timer", Arg.Any<CancellationToken>()).Returns([_timerTemplate]);

        int exitCode = await InvokeAsync(new TemplatesSearchCommand(_search, _interaction), "timer", "--format", format);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().ContainSingle().Which.Should().Be(
            "JSON: [{\"name\":\"Timer trigger\",\"identity\":\"Contoso.Timer\",\"precedence\":0,\"shortNames\":[\"timer\"],\"classifications\":[\"Trigger\"]," +
            "\"tags\":{\"language\":\"C#\"},\"stacks\":[\"dotnet\",\"python\"]," +
            "\"parameters\":[{\"name\":\"schedule\",\"dataType\":\"choice\",\"choices\":[{\"value\":\"hourly\",\"displayName\":\"Hourly\"}]}]," +
            "\"packageId\":\"Contoso.Functions.Templates\",\"packageVersion\":\"1.2.0\"}]");
    }

    [Fact]
    public void Search_InvalidFormatIsRejectedByParser()
    {
        var root = new RootCommand();
        root.Subcommands.Add(new TemplatesSearchCommand(_search, _interaction));

        ParseResult result = root.Parse(["search", "timer", "--format", "yaml"]);

        result.Errors.Should().ContainSingle().Which.Message.Should().Contain("yaml");
    }

    [Theory]
    [InlineData("search", "timer", "--format", "1")]
    [InlineData("search", "timer", "--format=0")]
    public void Search_FormatNumericValuesAreRejectedByParser(params string[] args)
    {
        var root = TestParser.CreateRoot(_interaction);

        ParseResult result = root.Parse(["templates", .. args]);

        result.Errors.Should().ContainSingle().Which.Message.Should().Contain("Use one of:").And.Contain("json");
    }

    [Fact]
    public async Task Search_NoMatchesWarnsAndSucceeds()
    {
        _search.SearchAsync("missing", Arg.Any<CancellationToken>()).Returns([]);

        int exitCode = await InvokeAsync(new TemplatesSearchCommand(_search, _interaction), "missing");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Equal("WARNING: No templates match 'missing'.");
    }

    [Fact]
    public async Task Search_IndexFailureIsUserError()
    {
        var failure = new TemplateSearchException("Template search is not configured.");
        _search.SearchAsync("timer", Arg.Any<CancellationToken>()).ThrowsAsync(failure);

        Func<Task> act = () => InvokeAsync(new TemplatesSearchCommand(_search, _interaction), "timer");

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Be(failure.Message);
        error.InnerException.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task Details_JsonReportsInstalledTemplatePackage()
    {
        var version = NuGetVersion.Parse("1.0.0");
        _catalog.OpenPackageAsync("test.templates", version, Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive(includeSecondTemplate: true)));
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new("test.templates", version, Feed), TestContext.Current.CancellationToken);
        }

        int exitCode = await InvokeAsync(new TemplatesDetailsCommand(_factory, _interaction), "CLOCK", "--format", "json");

        exitCode.Should().Be(0);
        using var document = JsonDocument.Parse(_interaction.Lines.Single()["JSON: ".Length..]);
        JsonElement item = document.RootElement.EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("identity").GetString().Should().Be("Test.Timer");
        item.GetProperty("stack").GetString().Should().Be("python");
        JsonElement package = item.GetProperty("package");
        package.GetProperty("kind").GetString().Should().Be("templatePackage");
        package.GetProperty("id").GetString().Should().Be("test.templates");
        package.GetProperty("version").GetString().Should().Be("1.0.0");
        package.GetProperty("feed").GetString().Should().Be(Feed);
        package.TryGetProperty("uninstallCommand", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("Healthy template")]
    [InlineData(TemplateFixtures.ItemTemplateShortName)]
    public async Task Details_UnrelatedInvalidHostMetadataDoesNotBlockLookup(string reference)
    {
        string templateRoot = TemplateFixtures.WriteItemPackage(_root, "Test", "Healthy template");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Healthy.Workload", "2.0.0", DateTime.UtcNow)]);
        var version = NuGetVersion.Parse("1.0.0");
        _catalog.OpenPackageAsync("test.templates", version, Feed, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(TemplatePackageArchives.MakeArchive(invalidHost: true)));
        using (Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root))))
        {
            await templater.InstallPackageAsync(new("test.templates", version, Feed), TestContext.Current.CancellationToken);
        }

        int exitCode = await InvokeAsync(new TemplatesDetailsCommand(_factory, _interaction), reference);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain("  Name    Healthy template").And.Contain("  Package    Healthy.Workload");
    }

    [Fact]
    public async Task Details_InvalidHostMetadataOnMatchIsAnActionableUserError()
    {
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root, itemHostJson: "{");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);

        Func<Task> act = () => InvokeAsync(new TemplatesDetailsCommand(_factory, _interaction), TemplateFixtures.ItemTemplateShortName);

        var error = (await act.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain(TemplateFixtures.ItemTemplateIdentity).And.Contain("func.host.json");
        error.InnerException.Should().BeOfType<JsonException>();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("TaBlE", false)]
    [InlineData("DeFaUlT", false)]
    [InlineData(" JSON ", true)]
    public async Task Details_ReportsWorkloadOriginAndVisibleOptions(string? format, bool json)
    {
        string templateRoot = Path.Combine(_root, "workload-templates", "http");
        Directory.CreateDirectory(Path.Combine(templateRoot, ".template.config"));
        await File.WriteAllTextAsync(Path.Combine(templateRoot, ".template.config", "template.json"), """
            {
              "identity": "Test.Http",
              "name": "HTTP trigger",
              "shortName": "http",
              "author": "func-tests",
              "tags": { "type": "item", "language": "Python" },
              "symbols": {
                "AuthLevel": {
                  "type": "parameter", "datatype": "choice", "defaultValue": "function", "description": "Auth level.",
                  "defaultIfOptionWithoutValue": "anonymous",
                  "choices": [ { "choice": "function" }, { "choice": "anonymous" } ]
                },
                "Route": { "type": "parameter", "datatype": "text", "isRequired": true, "description": "Route." },
                "Prefix": { "type": "parameter", "datatype": "string", "isRequired": "SetPrefix", "defaultValue": "" },
                "Padding": { "type": "parameter", "datatype": "string", "isRequired": true, "isEnabled": "SetPrefix", "defaultValue": "  " },
                "SetPrefix": { "type": "parameter", "datatype": "bool" },
                "Disabled": { "type": "parameter", "datatype": "string", "isEnabled": false },
                "Internal": { "type": "parameter", "datatype": "text" }
              }
            }
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(templateRoot, ".template.config", "func.host.json"), """
            {
              "symbolInfo": {
                "AuthLevel": { "longName": "auth-level", "shortName": "a" },
                "Route": { "longName": "route" },
                "Prefix": { "longName": "prefix" },
                "Padding": { "longName": "padding" },
                "Disabled": { "longName": "disabled" },
                "Internal": { "longName": "internal", "isHidden": true }
              }
            }
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(templateRoot, "function.txt"), "content", TestContext.Current.CancellationToken);
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(Path.GetDirectoryName(templateRoot)!, "Test.Workload", "2.0.0", DateTime.UtcNow)]);

        string[] args = format is null ? ["Test.Http"] : ["Test.Http", "--format", format];
        int exitCode = await InvokeAsync(new TemplatesDetailsCommand(_factory, _interaction), args);

        exitCode.Should().Be(0);
        if (json)
        {
            using var document = JsonDocument.Parse(_interaction.Lines.Single()["JSON: ".Length..]);
            JsonElement item = document.RootElement.EnumerateArray().Should().ContainSingle().Subject;
            item.GetProperty("package").GetProperty("id").GetString().Should().Be("Test.Workload");
            var options = item.GetProperty("options").EnumerateArray().ToDictionary(option => option.GetProperty("option").GetString()!);
            options["--auth-level"].GetProperty("defaultValue").GetString().Should().Be("function");
            options["--auth-level"].GetProperty("defaultIfOptionWithoutValue").GetString().Should().Be("anonymous");
            options["--route"].GetProperty("required").GetBoolean().Should().BeTrue();
            options["--prefix"].GetProperty("required").GetBoolean().Should().BeFalse();
            options["--prefix"].GetProperty("requiredCondition").GetString().Should().Be("SetPrefix");
            options["--prefix"].GetProperty("defaultValue").GetString().Should().BeEmpty();
            options["--padding"].GetProperty("required").GetBoolean().Should().BeTrue();
            options["--padding"].GetProperty("enabledCondition").GetString().Should().Be("SetPrefix");
            options["--padding"].GetProperty("defaultValue").GetString().Should().Be("  ");
            options["--disabled"].GetProperty("disabled").GetBoolean().Should().BeTrue();
            options.Should().NotContainKey("--internal");
            return;
        }

        _interaction.Lines.Should().Contain([
            "  Name    HTTP trigger",
            "  Identity    Test.Http",
            "  Author    func-tests",
            "  Language    Python",
            "  Provided by    Workload",
            "  Package    Test.Workload",
            "  Version    2.0.0",
            "TABLE: [Option, Type, Default, Requirements, Description]",
            "  ROW: [--auth-level, -a, choice: function, anonymous, function\nWithout a value: anonymous, , Auth level.]",
            "  ROW: [--route, text, , Required, Route.]",
            "  ROW: [--prefix, string, \"\", Required if SetPrefix, ]",
            "  ROW: [--padding, string, \"  \", Required\nEnabled if SetPrefix, ]",
            "  ROW: [--disabled, string, , Disabled, ]",
        ]);
        _interaction.Lines.Should().NotContain(line => line.StartsWith("  Remove with", StringComparison.Ordinal));
        _interaction.Lines.Should().NotContain(line => line.Contains("--internal"));
    }

    [Fact]
    public async Task Details_HiddenTemplatesMatchOnlyByIdentity()
    {
        string templateRoot = TemplateFixtures.WriteBasicPackage(_root, itemHostJson: """{"isHidden":true}""");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>())
            .Returns([new WorkloadTemplateRoot(templateRoot, "Test.Workload", "2.0.0", DateTime.UtcNow)]);
        var command = new TemplatesDetailsCommand(_factory, _interaction);

        int exitCode = await InvokeAsync(command, TemplateFixtures.ItemTemplateIdentity.ToUpperInvariant());
        Func<Task> byShortName = () => InvokeAsync(command, TemplateFixtures.ItemTemplateShortName);

        exitCode.Should().Be(0);
        _interaction.Lines.Should().Contain("  Hidden    yes");
        var error = (await byShortName.Should().ThrowAsync<GracefulException>()).Which;
        error.IsUserError.Should().BeTrue();
        error.Message.Should().Contain("No template matches").And.Contain("func templates list");
    }

    [Fact]
    public async Task Details_ReportsEveryTemplateSharingAShortName()
    {
        string first = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "first"), "Test.First", "Shared");
        string second = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "second"), "Test.Second", "Shared");
        _workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new WorkloadTemplateRoot(first, "First.Workload", "1.0.0", DateTime.UtcNow),
            new WorkloadTemplateRoot(second, "Second.Workload", "1.0.0", DateTime.UtcNow),
        ]);

        int exitCode = await InvokeAsync(new TemplatesDetailsCommand(_factory, _interaction), "func-tests-item");

        exitCode.Should().Be(0);
        _interaction.Lines.Should().ContainInOrder(
            "HINT: 2 templates match 'func-tests-item'. Pass a template identity to show only one.",
            "RULE: Test.First",
            "  Package    First.Workload",
            "HINT: This template has no options.",
            "RULE: Test.Second",
            "  Package    Second.Workload");
    }

    [Theory]
    [InlineData(true, "templates", "details", "timer", "--format", "json")]
    [InlineData(true, "templates", "details", "timer", "--format=JSON")]
    [InlineData(true, "templates", "details", "timer", "--format", " JSON ")]
    [InlineData(true, "templates", "details", "timer", "--format", "json", "--bad-option")]
    [InlineData(false, "templates", "details", "timer")]
    [InlineData(false, "templates", "details", "timer", "--format", "table")]
    [InlineData(false, "templates", "details", "timer", "--format")]
    [InlineData(false, "--version", "templates", "details", "timer", "--format")]
    [InlineData(false, "--version", "templates", "details", "timer", "--format", "1")]
    public void Details_AdvisoryPolicyUsesParsedFormat(bool expected, params string[] args)
    {
        var parsed = TestParser.CreateRoot(_interaction).Parse(args, new ParserConfiguration { EnablePosixBundling = false });
        var action = parsed.Action;
        var errors = parsed.Errors.ToArray();

        var command = parsed.CommandResult.Command.Should().BeOfType<TemplatesDetailsCommand>().Subject;
        command.SuppressAdvisories(parsed).Should().Be(expected);
        command.ReservesStandardOutput(parsed).Should().BeFalse();
        parsed.Action.Should().BeSameAs(action);
        parsed.Errors.Should().Equal(errors);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("01")]
    [InlineData("2")]
    [InlineData("json,table")]
    public async Task Details_RejectsUndocumentedFormatsBeforeOpeningTemplateHive(string format)
    {
        var factory = Substitute.For<ITemplaterFactory>();
        var root = new RootCommand();
        root.Subcommands.Add(new TemplatesDetailsCommand(factory, _interaction));
        var parsed = root.Parse(["details", "timer", "--format", format]);
        using StringWriter output = new();
        using StringWriter error = new();

        int exitCode = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);

        exitCode.Should().NotBe(0);
        error.ToString().Should().Contain("--format must be one of: table, default, json.");
        factory.DidNotReceiveWithAnyArgs().Create(default!);
    }

    [Fact]
    public void Details_NullDependenciesAreRejected()
    {
        Action missingFactory = () => _ = new TemplatesDetailsCommand(null!, _interaction);
        Action missingInteraction = () => _ = new TemplatesDetailsCommand(_factory, null!);

        missingFactory.Should().Throw<ArgumentNullException>().WithParameterName("templaterFactory");
        missingInteraction.Should().Throw<ArgumentNullException>().WithParameterName("interaction");
    }

    [Fact]
    public void Parent_ContainsOnlyApprovedSubcommandsWithoutProjectPath()
    {
        var parent = new TemplatesCommand(
            new TemplatesSearchCommand(_search, _interaction),
            new TemplatesInstallCommand(_catalog, _factory, _interaction),
            new TemplatesUninstallCommand(_factory, _interaction),
            new TemplatesListCommand(_factory, _interaction),
            new TemplatesDetailsCommand(_factory, _interaction),
            new TemplatesUpdateCommand(_factory, _interaction));

        parent.Subcommands.Select(c => c.Name).Should().Equal("search", "install", "uninstall", "list", "details", "update");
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

    private async Task<Dictionary<string, string?>> GetInstalledVersionsAsync()
    {
        using Templater templater = _factory.Create(new(WorkingDirectory.FromExplicit(_root)));
        return (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).ToDictionary(p => p.Identifier, p => p.Version);
    }

    private static Task<int> InvokeAsync(FuncCliCommand command, params string[] arguments)
    {
        var root = new RootCommand();
        root.Subcommands.Add(command);
        return root.Parse([command.Name, .. arguments]).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
