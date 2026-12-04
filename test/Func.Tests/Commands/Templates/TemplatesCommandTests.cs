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
        Substitute.For<IHttpClientFactory>(), Options.Create(new TemplateSearchOptions()), NullLogger<TemplateSearch>.Instance);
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
                || d.ImplementationType == typeof(TemplatesUninstallCommand)
                || d.ImplementationType == typeof(TemplatesSearchCommand));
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
    public void Parent_ContainsOnlyApprovedSubcommandsWithoutProjectPath()
    {
        var parent = new TemplatesCommand(
            new TemplatesSearchCommand(_search, _interaction),
            new TemplatesInstallCommand(_catalog, _factory, _interaction),
            new TemplatesUninstallCommand(_factory, _interaction));

        parent.Subcommands.Select(c => c.Name).Should().Equal("search", "install", "uninstall");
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
