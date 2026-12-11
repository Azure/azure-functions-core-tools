// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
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
using NuGet.Configuration;

namespace Azure.Functions.Cli.Tests.Commands.Templates;

[Trait("Category", "Integration")]
public sealed class TemplatesCliProcessTests(ITestOutputHelper output) : IDisposable
{
    private readonly ITestOutputHelper _output = output ?? throw new ArgumentNullException(nameof(output));
    private readonly string _root = Directory.CreateTempSubdirectory("func-templates-cli-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Install_SignedPackageFromExplicitSourceIsRegisteredWithItsFeed()
    {
        byte[] archive = await TemplatePackageArchives.SignArchiveAsync(TemplatePackageArchives.MakeArchive());
        await using LoopbackTemplateFeed feed = new();
        feed.Add("1.0.0", archive);
        string home = Path.Combine(_root, "signed-home");

        var result = await RunCliAsync(home, ["templates", "install", "test.templates", "--source", feed.Source, "--version", "1.0.0"]);

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        await AssertCliPackageAsync(home, "1.0.0", feed.Source, archive);
        await File.WriteAllTextAsync(new CliConfigurationPathsOptions(home).VersionCachePath, "9999.0.0", TestContext.Current.CancellationToken);

        var listed = await RunCliAsync(home, ["templates", "list", "--format", "json"]);

        listed.ExitCode.Should().Be(0, listed.StandardOutput + listed.StandardError);
        using var document = JsonDocument.Parse(listed.StandardOutput);
        var template = document.RootElement.EnumerateArray().Should().ContainSingle().Subject;
        template.GetProperty("name").GetString().Should().Be("Test");
        template.GetProperty("identity").GetString().Should().Be("Test.1.0.0");
        template.GetProperty("shortNames").EnumerateArray().Select(name => name.GetString()).Should().Equal("test");
        template.GetProperty("type").GetString().Should().Be("item");
        template.TryGetProperty("packageId", out _).Should().BeFalse();

        var defaultTable = await RunCliAsync(home, ["templates", "list"]);
        var explicitDefault = await RunCliAsync(home, ["templates", "list", "--format", "default"]);
        var caseInsensitiveDefault = await RunCliAsync(home, ["templates", "list", "--format", "DEFAULT"]);
        var explicitTable = await RunCliAsync(home, ["templates", "list", "--format", "table"]);

        defaultTable.ExitCode.Should().Be(0, defaultTable.StandardOutput + defaultTable.StandardError);
        defaultTable.StandardOutput.Should().Contain("Template").And.Contain("Short names").And.Contain("Test");
        explicitDefault.ExitCode.Should().Be(0, explicitDefault.StandardOutput + explicitDefault.StandardError);
        explicitDefault.StandardOutput.Should().Be(defaultTable.StandardOutput);
        caseInsensitiveDefault.ExitCode.Should().Be(0, caseInsensitiveDefault.StandardOutput + caseInsensitiveDefault.StandardError);
        caseInsensitiveDefault.StandardOutput.Should().Be(defaultTable.StandardOutput);
        explicitTable.ExitCode.Should().Be(0, explicitTable.StandardOutput + explicitTable.StandardError);
        explicitTable.StandardOutput.Should().Be(defaultTable.StandardOutput);

        var filtered = await RunCliAsync(home, ["templates", "list", "TeS", "--format", "json"]);

        filtered.ExitCode.Should().Be(0, filtered.StandardOutput + filtered.StandardError);
        using var filteredDocument = JsonDocument.Parse(filtered.StandardOutput);
        filteredDocument.RootElement.EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("identity").GetString().Should().Be("Test.1.0.0");

        var unmatched = await RunCliAsync(home, ["templates", "list", "test.templates", "--format", "json"]);

        unmatched.ExitCode.Should().Be(0, unmatched.StandardOutput + unmatched.StandardError);
        unmatched.StandardOutput.Trim().Should().Be("[]");
    }

    [Fact]
    public async Task List_EmptyHiveOutsideProjectEmitsJsonWithoutSetupOutput()
    {
        var result = await RunCliAsync(Path.Combine(_root, "empty-home"), ["templates", "list", "--format", "json"]);

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardOutput.Trim().Should().Be("[]");
    }

    [Fact]
    public async Task List_ConstraintsHideUnavailableStacksAndIgnoreRestoresJson()
    {
        string home = Path.Combine(_root, "constrained-home");
        string package = Path.Combine(_root, "constrained-templates");
        TemplateFixtures.WriteListedTemplate(package, "Test.Unavailable", "Unavailable", ["unavailable"], stack: "unavailable");
        TemplateFixtures.WriteListedTemplate(package, "Test.Hidden", "Hidden", ["hidden"],
            constraints: """{"unknown":{"type":"unregistered"}}""");
        await TemplateFixtures.InstallAsync(package, Path.Combine(home, "templates"));

        var filtered = await RunCliAsync(home, ["templates", "list", "--format", "json"]);
        var hint = await RunCliAsync(home, ["templates", "list", "Unavailable"]);
        var ignored = await RunCliAsync(home, ["templates", "list", "--ignore-constraints", "--format", "json"]);

        filtered.ExitCode.Should().Be(0, filtered.StandardOutput + filtered.StandardError);
        filtered.StandardOutput.Trim().Should().Be("[]");
        hint.ExitCode.Should().Be(0, hint.StandardOutput + hint.StandardError);
        hint.StandardOutput.Should().Contain("1 template(s)").And.Contain("--ignore-constraints");
        ignored.ExitCode.Should().Be(0, ignored.StandardOutput + ignored.StandardError);
        using var document = JsonDocument.Parse(ignored.StandardOutput);
        document.RootElement.EnumerateArray().Select(template => template.GetProperty("identity").GetString())
            .Should().Equal("Test.Hidden", "Test.Unavailable");
    }

    [Fact]
    public async Task List_HelpDescribesTableAndJsonFormats()
    {
        var result = await RunCliAsync(Path.Combine(_root, "help-home"), ["templates", "list", "--help"]);

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardOutput.Should().Contain("Output format: default (table) or json.")
            .And.Contain("--ignore-constraints").And.NotContain("plain");
    }

    [Theory]
    [InlineData(true, "--format", "json")]
    [InlineData(true, "--format=JSON")]
    [InlineData(false)]
    [InlineData(false, "--format=default")]
    [InlineData(false, "--format=DEFAULT")]
    [InlineData(false, "--format=table")]
    [InlineData(false, "--format=TABLE")]
    public async Task List_CachedVersionNoticeDoesNotCorruptJson(bool json, params string[] options)
    {
        const string cachedVersion = "9999.0.0";
        string home = Path.Combine(_root, "advisory-home");
        Directory.CreateDirectory(home);
        CliConfigurationPathsOptions paths = new(home);
        await File.WriteAllTextAsync(paths.VersionCachePath, cachedVersion, TestContext.Current.CancellationToken);

        var result = await RunCliAsync(home, ["templates", "list", .. options]);

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardError.Should().BeEmpty();
        if (json)
        {
            result.StandardOutput.Should().NotContain("A newer version").And.NotContain(cachedVersion);
            using var document = JsonDocument.Parse(result.StandardOutput);
            document.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
            document.RootElement.GetArrayLength().Should().Be(0);
        }
        else
        {
            result.StandardOutput.Should().Contain("No templates found")
                .And.Contain("A newer version").And.Contain(cachedVersion);
        }
    }

    [Theory]
    [InlineData(true, "--format", "json")]
    [InlineData(true, "--format=JSON")]
    [InlineData(false)]
    [InlineData(false, "--format=table")]
    public async Task Search_CachedVersionNoticeDoesNotCorruptJson(bool json, params string[] options)
    {
        const string cachedVersion = "9999.0.0";
        string home = Path.Combine(_root, "search-advisory-home");
        Directory.CreateDirectory(home);
        CliConfigurationPathsOptions paths = new(home);
        await File.WriteAllTextAsync(paths.VersionCachePath, cachedVersion, TestContext.Current.CancellationToken);
        await using LoopbackTemplateFeed feed = new();
        Dictionary<string, string> environment = new() { ["FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL"] = feed.SearchIndexUrl };

        var result = await RunCliAsync(home, ["templates", "search", "TiMeR", .. options], environment);

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardError.Should().BeEmpty();
        if (json)
        {
            result.StandardOutput.Should().NotContain("A newer version").And.NotContain(cachedVersion);
            using var document = JsonDocument.Parse(result.StandardOutput);
            var template = document.RootElement.EnumerateArray().Should().ContainSingle().Subject;
            template.GetProperty("identity").GetString().Should().Be("Test.Timer");
            template.GetProperty("packageId").GetString().Should().Be("test.templates");
        }
        else
        {
            result.StandardOutput.Should().Contain("Timer trigger").And.Contain("test.templates")
                .And.Contain("A newer version").And.Contain(cachedVersion);
        }
    }

    [Fact]
    public async Task Search_JsonFailureSuppressesCachedVersionNotice()
    {
        const string cachedVersion = "9999.0.0";
        string home = Path.Combine(_root, "search-failure-advisory-home");
        Directory.CreateDirectory(home);
        CliConfigurationPathsOptions paths = new(home);
        await File.WriteAllTextAsync(paths.VersionCachePath, cachedVersion, TestContext.Current.CancellationToken);
        await using LoopbackTemplateFeed feed = new();
        Dictionary<string, string> environment = new() { ["FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL"] = feed.SearchIndexUrl + "-missing" };

        var result = await RunCliAsync(home, ["templates", "search", "timer", "--format=json"], environment);

        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("HTTP 404")
            .And.NotContain("A newer version").And.NotContain(cachedVersion);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("exit_code").GetInt32().Should().Be(1);
        document.RootElement.GetProperty("error").GetString().Should().Contain("HTTP 404");
    }

    [Fact]
    public async Task Search_JsonMissingNameWritesParseErrorAsJson()
    {
        var result = await RunCliAsync(Path.Combine(_root, "search-missing-name-home"), ["templates", "search", "--format", "json"]);

        result.ExitCode.Should().Be(1);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("exit_code").GetInt32().Should().Be(1);
        document.RootElement.GetProperty("error").GetString().Should().Contain("missing");
        result.StandardOutput.Should().NotContain("Usage:");
        result.StandardError.Should().NotContain("Usage:");
    }

    [Fact]
    public async Task Update_UsesRecordedFeedReportsNoOpAndFailedReplacementWithoutRollback()
    {
        await using LoopbackTemplateFeed feed = new();
        feed.Add("1.0.0", TemplatePackageArchives.MakeArchive());
        byte[] replacement = TemplatePackageArchives.MakeArchive("2.0.0");
        feed.Add("2.0.0", replacement);
        feed.Add("4.0.0-preview.1", TemplatePackageArchives.MakeArchive("4.0.0-preview.1"));
        string home = Path.Combine(_root, "update-home");
        (await RunCliAsync(home, ["templates", "install", "test.templates", "--version", "1.0.0", "--source", feed.Source]))
            .ExitCode.Should().Be(0);
        Dictionary<string, string> environment = new() { ["FUNC_CLI_TEMPLATES_SOURCE"] = CliProcessTestRunner.UnusedSource };

        var updated = await RunCliAsync(home, ["templates", "update", "TEST.TEMPLATES"], environment);
        var noOp = await RunCliAsync(home, ["templates", "update"], environment);

        updated.ExitCode.Should().Be(0, updated.StandardOutput + updated.StandardError);
        updated.StandardOutput.Should().Contain("Updated template package 'test.templates' from 1.0.0 to 2.0.0.");
        noOp.ExitCode.Should().Be(0, noOp.StandardOutput + noOp.StandardError);
        noOp.StandardOutput.Should().Contain("is up to date");
        await AssertCliPackageAsync(home, "2.0.0", feed.Source, replacement);

        var listed = await RunCliAsync(home, ["templates", "list", "--format", "json"]);

        listed.ExitCode.Should().Be(0, listed.StandardOutput + listed.StandardError);
        using (var document = JsonDocument.Parse(listed.StandardOutput))
        {
            document.RootElement.EnumerateArray().Should().ContainSingle()
                .Which.GetProperty("identity").GetString().Should().Be("Test.2.0.0");
        }

        feed.Add("3.0.0", TemplatePackageArchives.MakeArchive("3.0.0", types: "Other"));
        var failed = await RunCliAsync(home, ["templates", "update"], environment);

        failed.ExitCode.Should().Be(1, failed.StandardOutput + failed.StandardError);
        (failed.StandardOutput + failed.StandardError).Should().Contain("previous version may have been removed")
            .And.Contain("func templates install test.templates")
            .And.Contain("--version 2.0.0")
            .And.Contain(feed.Source);
        using Templater templater = CreateFactory(home).Create(Context());
        (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();

        var recovered = await RunCliAsync(home,
            ["templates", "install", "test.templates", "--version", "2.0.0", "--source", feed.Source], environment);

        recovered.ExitCode.Should().Be(0, recovered.StandardOutput + recovered.StandardError);
        await AssertCliPackageAsync(home, "2.0.0", feed.Source, replacement);
    }

    [Fact]
    public async Task Install_UsesConfiguredFeedAndFailedReplacementLeavesNothingUntilRetry()
    {
        await using LoopbackTemplateFeed feed = new();
        byte[] stable = TemplatePackageArchives.MakeArchive();
        byte[] prerelease = TemplatePackageArchives.MakeArchive("3.0.0-preview.1");
        feed.Add("1.0.0", stable);
        feed.Add("3.0.0-preview.1", prerelease);
        File.WriteAllText(Path.Combine(_root, "NuGet.Config"), $"""
            <configuration>
              <packageSources><clear /><add key="ignored" value="{CliProcessTestRunner.UnusedSource}" /></packageSources>
            </configuration>
            """);
        string home = Path.Combine(_root, "cli-home");
        Dictionary<string, string> environment = new() { ["FUNC_CLI_TEMPLATES_SOURCE"] = feed.Source };

        (await RunCliAsync(home, ["templates", "install", "test.templates"], environment)).ExitCode.Should().Be(0);
        await AssertCliPackageAsync(home, "1.0.0", feed.Source, stable);
        (await RunCliAsync(home, ["templates", "install", "test.templates", "--prerelease"], environment)).ExitCode.Should().Be(0);
        await AssertCliPackageAsync(home, "3.0.0-preview.1", feed.Source, prerelease);
        feed.Add("2.0.0", TemplatePackageArchives.MakeArchive("2.0.0", types: "Dependency"));

        var failed = await RunCliAsync(home, ["templates", "install", "test.templates", "--version", "2.0.0"], environment);

        failed.ExitCode.Should().Be(1, failed.StandardOutput + failed.StandardError);
        (failed.StandardOutput + failed.StandardError).Should().Contain("previous version may have been removed");
        using (Templater templater = CreateFactory(home).Create(Context()))
        {
            (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }

        (await RunCliAsync(home, ["templates", "install", "test.templates", "--version", "1.0.0"], environment)).ExitCode.Should().Be(0);
        await AssertCliPackageAsync(home, "1.0.0", feed.Source, stable);
        (await RunCliAsync(home, ["templates", "uninstall", "test.templates"], environment)).ExitCode.Should().Be(0);
        using (Templater templater = CreateFactory(home).Create(Context()))
        {
            (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
        }
    }

    private Task<CliProcessTestRunner.CliResult> RunCliAsync(string home, string[] args, IReadOnlyDictionary<string, string>? environment = null)
        => new CliProcessTestRunner(_output).RunAsync(
            _root, home, Path.Combine(_root, "workload-home"), _root, args, TestContext.Current.CancellationToken, environment);

    private async Task AssertCliPackageAsync(string home, string version, string source, byte[] archive)
    {
        using Templater templater = CreateFactory(home).Create(Context());
        var package = (await templater.GetManagedPackagesAsync(TestContext.Current.CancellationToken)).Should().ContainSingle().Subject;
        package.Should().BeOfType<TemplateNuGetPackage>();
        package.Version.Should().Be(version);
        package.IsLocalPackage.Should().BeFalse();
        package.GetDetails().Should().Contain(TemplateNuGetPackage.SourceKey, source);
        Path.GetFileName(package.MountPointUri).Should().Be($"test.templates.{version}.nupkg");
        File.ReadAllBytes(package.MountPointUri).Should().Equal(archive);
        (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Should().ContainSingle()
            .Which.Identity.Should().Be($"Test.{version}");
    }

    private TemplateEngineContext Context() => new(WorkingDirectory.FromExplicit(_root));

    private static ITemplaterFactory CreateFactory(string home)
    {
        var workloads = Substitute.For<IWorkloadTemplateSource>();
        workloads.GetRootsAsync(Arg.Any<CancellationToken>()).Returns([]);
        return new ServiceCollection()
            .AddSingleton<IFileSystem>(new PhysicalFileSystem())
            .AddSingleton(workloads)
            .AddSingleton(new CliConfigurationPathsOptions(home))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddTemplateCatalog()
            .AddSingleton(Substitute.For<TemplateCatalog>(
                Options.Create(new TemplateCatalogOptions()), (Func<PackageSource, NuGetProtocolSourceClient>)(_ => null!)))
            .AddSingleton<Cli.IO.IFileSystem, Cli.IO.SystemFileSystem>()
            .AddTemplating()
            .BuildServiceProvider()
            .GetRequiredService<ITemplaterFactory>();
    }

    /// <summary>
    /// Serves a test package feed and template search index over loopback HTTP.
    /// </summary>
    private sealed class LoopbackTemplateFeed : IAsyncDisposable
    {
        private const string PackageId = "test.templates";
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, byte[]> _packages = [];
        private readonly Lock _gate = new();
        private readonly string _address;
        private readonly Task _server;

        public LoopbackTemplateFeed()
        {
            _listener.Start();
            _address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
            _server = ServeAsync(_stop.Token);
        }

        public string Source => _address + "index.json";

        public string SearchIndexUrl => _address + "search.json";

        public void Add(string version, byte[] package)
        {
            lock (_gate)
            {
                _packages[version.ToLowerInvariant()] = package;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            try
            {
                await _server;
            }
            catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException)
            {
                // Stopping the listener aborts the pending accept; that is the expected shutdown path.
            }
            finally
            {
                _stop.Dispose();
            }
        }

        private byte[]? Resolve(string path)
        {
            lock (_gate)
            {
                if (path == "/index.json")
                {
                    return Encoding.UTF8.GetBytes(
                        $$"""{"version":"3.0.0","resources":[{"@id":"{{_address}}flat/","@type":"PackageBaseAddress/3.0.0"},{"@id":"{{_address}}registration/","@type":"RegistrationsBaseUrl/3.6.0"}]}""");
                }

                if (path == "/search.json")
                {
                    return Encoding.UTF8.GetBytes(
                        """{"TemplatePackages":[{"Name":"test.templates","Version":"1.0.0","Templates":[{"Identity":"Test.Timer","Name":"Timer trigger","ShortNameList":["timer"]}]}]}""");
                }

                if (path == $"/registration/{PackageId}/index.json")
                {
                    string items = string.Join(",", _packages.Keys.Select(version =>
                        $$"""{"catalogEntry":{"id":"{{PackageId}}","version":"{{version}}","listed":true},"packageContent":"{{_address}}flat/{{PackageId}}/{{version}}/{{PackageId}}.{{version}}.nupkg"}"""));
                    return Encoding.UTF8.GetBytes(
                        $$"""{"count":1,"items":[{"count":{{_packages.Count}},"lower":"0.0.0","upper":"999.0.0","items":[{{items}}]}]}""");
                }

                if (path == $"/flat/{PackageId}/index.json")
                {
                    string versions = string.Join(",", _packages.Keys.Select(v => $"\"{v}\""));
                    return Encoding.UTF8.GetBytes($$"""{"versions":[{{versions}}]}""");
                }

                foreach ((string version, byte[] package) in _packages)
                {
                    if (path == $"/flat/{PackageId}/{version}/{PackageId}.{version}.nupkg")
                    {
                        return package;
                    }
                }

                return null;
            }
        }

        private async Task ServeAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken);
                await using NetworkStream stream = client.GetStream();
                using StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                string request = await reader.ReadLineAsync(cancellationToken) ?? throw new InvalidDataException("Missing HTTP request.");
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellationToken)))
                {
                }

                byte[]? body = Resolve(request.Split(' ')[1]);
                string headers = $"HTTP/1.1 {(body is null ? "404 Not Found" : "200 OK")}\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken);
                await stream.WriteAsync(body ?? [], cancellationToken);
            }
        }
    }
}
