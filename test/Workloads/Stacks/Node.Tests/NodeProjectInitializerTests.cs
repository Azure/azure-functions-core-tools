// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Node.Tests;

public class NodeProjectInitializerTests : IDisposable
{
    [Fact]
    public void Constructor_NullStack_Throws()
    {
        FluentActions.Invoking(() => new NodeProjectInitializer(null!))
            .Should().ThrowExactly<ArgumentNullException>().WithParameterName("stack");
    }

    private readonly DirectoryInfo _projectDir;

    public NodeProjectInitializerTests()
    {
        _projectDir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "func-node-init-" + Guid.NewGuid().ToString("N")));
    }

    public void Dispose()
    {
        try
        {
            if (_projectDir.Exists)
            {
                _projectDir.Delete(recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Stack_IsNode()
    {
        new NodeProjectInitializer(NodeWorkloadTests.Stack).Stack.Descriptor.Identifier.Should().Be("node");
    }

    [Fact]
    public async Task InitializeAsync_UnsupportedLanguage_Throws()
    {
        ArgumentException ex = (await FluentActions.Awaiting(() => RunAsync(language: "ruby", force: false)).Should().ThrowAsync<ArgumentException>()).Which;

        ex.Message.Should().Contain("ruby");
    }

    [Fact]
    public async Task InitializeAsync_AliasTs_ScaffoldsTypeScript()
    {
        await RunAsync(language: "ts", force: false);

        File.Exists(Path.Combine(_projectDir.FullName, "tsconfig.json")).Should().BeTrue();
    }

    [Fact]
    public async Task InitializeAsync_AliasJs_ScaffoldsJavaScript()
    {
        await RunAsync(language: "js", force: false);

        File.Exists(Path.Combine(_projectDir.FullName, "package.json")).Should().BeTrue();
        File.Exists(Path.Combine(_projectDir.FullName, "tsconfig.json")).Should().BeFalse();
    }

    [Fact]
    public void GetInitOptions_RegistersBundleAndNpmOptions()
    {
        RootCommand root = [];
        IReadOnlyList<Option> options = new NodeProjectInitializer(NodeWorkloadTests.Stack).GetInitOptions(new InitOptionRegistry(root));
        IReadOnlyList<string> names = [.. options.Select(o => o.Name)];

        names.Should().Contain("--no-bundles");
        names.Should().Contain("--bundles-channel");
        names.Should().Contain("--skip-npm-install");
        options.Should().OnlyContain(option =>
            option.Description != null &&
            !string.IsNullOrWhiteSpace(option.Description) &&
            !option.Description.Contains('\r') &&
            !option.Description.Contains('\n'));
    }

    [Fact]
    public async Task InitializeAsync_DefaultsToJavaScript()
    {
        await RunAsync(language: null, force: false);

        File.Exists(Path.Combine(_projectDir.FullName, "package.json")).Should().BeTrue();
        File.Exists(Path.Combine(_projectDir.FullName, "tsconfig.json")).Should().BeFalse();

        using var pkg = JsonDocument.Parse(File.ReadAllText(Path.Combine(_projectDir.FullName, "package.json")));
        pkg.RootElement.GetProperty("main").GetString().Should().Be("src/functions/*.js");
    }

    [Fact]
    public async Task InitializeAsync_TypeScript_WritesTsConfigAndTsPackageJson()
    {
        await RunAsync(language: "typescript", force: false);

        File.Exists(Path.Combine(_projectDir.FullName, "tsconfig.json")).Should().BeTrue();
        using var pkg = JsonDocument.Parse(File.ReadAllText(Path.Combine(_projectDir.FullName, "package.json")));
        pkg.RootElement.GetProperty("scripts").GetProperty("build").GetString().Should().Contain("tsc");
    }

    [Fact]
    public async Task InitializeAsync_SubstitutesProjectName()
    {
        await RunAsync(language: null, force: false, projectName: "My Cool App");

        using var pkg = JsonDocument.Parse(File.ReadAllText(Path.Combine(_projectDir.FullName, "package.json")));
        pkg.RootElement.GetProperty("name").GetString().Should().Be("my-cool-app");
    }

    [Fact]
    public async Task InitializeAsync_WritesCommonScaffolding()
    {
        await RunAsync(language: null, force: false);

        File.Exists(Path.Combine(_projectDir.FullName, ".funcignore")).Should().BeTrue();
        File.Exists(Path.Combine(_projectDir.FullName, ".gitignore")).Should().BeTrue();
        Directory.Exists(Path.Combine(_projectDir.FullName, "src", "functions")).Should().BeTrue();

        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(_projectDir.FullName, "local.settings.json")));
        settings.RootElement.GetProperty("Values").GetProperty("FUNCTIONS_WORKER_RUNTIME").GetString().Should().Be("node");
    }

    [Fact]
    public async Task InitializeAsync_AppendsExtensionBundle_IntoExistingHostJson()
    {
        File.WriteAllText(Path.Combine(_projectDir.FullName, "host.json"), "{ \"version\": \"2.0\" }");

        await RunAsync(language: null, force: false);

        JsonNode? bundle = JsonNode.Parse(File.ReadAllText(Path.Combine(_projectDir.FullName, "host.json")))!["extensionBundle"];
        bundle.Should().NotBeNull();
        bundle!["id"]!.GetValue<string>().Should().Be("Microsoft.Azure.Functions.ExtensionBundle");
    }

    [Fact]
    public async Task InitializeAsync_IsIdempotent_WithoutForce()
    {
        await RunAsync(language: null, force: false);
        const string userEdit = "{ \"name\": \"user-edited\" }";
        File.WriteAllText(Path.Combine(_projectDir.FullName, "package.json"), userEdit);

        await RunAsync(language: null, force: false);

        File.ReadAllText(Path.Combine(_projectDir.FullName, "package.json")).Should().Be(userEdit);
    }

    [Fact]
    public async Task InitializeAsync_ForceOverwrites()
    {
        await RunAsync(language: null, force: false);
        File.WriteAllText(Path.Combine(_projectDir.FullName, "package.json"), "stale");

        await RunAsync(language: null, force: true);

        File.ReadAllText(Path.Combine(_projectDir.FullName, "package.json")).Should().Contain("@azure/functions");
    }

    [Fact]
    public async Task InitializeAsync_NoBundle_WritesMinimalHostJsonWithoutExtensionBundle()
    {
        await RunAsync(language: null, force: false, args: ["--no-bundles"]);

        string hostJsonPath = Path.Combine(_projectDir.FullName, "host.json");
        File.Exists(hostJsonPath).Should().BeTrue("host.json should be created even with --no-bundles");
        string content = File.ReadAllText(hostJsonPath);
        content.Should().Contain("\"version\"");
        content.Should().NotContain("extensionBundle");
    }

    [Fact]
    public async Task InitializeAsync_BundlesChannel_Preview_WritesPreviewBundleId()
    {
        await RunAsync(language: null, force: false, args: ["--bundles-channel", "Preview"]);

        JsonNode? bundle = JsonNode.Parse(File.ReadAllText(Path.Combine(_projectDir.FullName, "host.json")))!["extensionBundle"];
        bundle!["id"]!.GetValue<string>().Should().Be("Microsoft.Azure.Functions.ExtensionBundle.Preview");
    }

    [Fact]
    public async Task InitializeAsync_RunsNpmInstallByDefault()
    {
        int npmCalls = 0;
        await RunAsync(language: null, force: false, configure: init =>
        {
            init.RunNpmInstall = (_, _) =>
            {
                npmCalls++;
                return Task.FromResult((0, string.Empty));
            };
        });

        npmCalls.Should().Be(1);
    }

    [Fact]
    public async Task InitializeAsync_SkipNpmInstall_DoesNotInvokeNpm()
    {
        int npmCalls = 0;
        await RunAsync(language: null, force: false, args: ["--skip-npm-install"], configure: init =>
        {
            init.RunNpmInstall = (_, _) =>
            {
                npmCalls++;
                return Task.FromResult((0, string.Empty));
            };
        });

        npmCalls.Should().Be(0);
    }

    [Fact]
    public async Task InitializeAsync_NpmInstallFailure_DoesNotThrow()
    {
        await RunAsync(language: null, force: false, configure: init =>
        {
            init.RunNpmInstall = (_, _) => Task.FromResult((1, "npm: command not found"));
        });

        File.Exists(Path.Combine(_projectDir.FullName, "package.json")).Should().BeTrue();
    }

    [Theory]
    [InlineData("javascript")]
    [InlineData("typescript")]
    public async Task InitializeAsync_FreshProject_DetectsDeclaredAttributes(string language)
    {
        await RunAsync(language, force: false);
        LanguageDescriptor descriptor = NodeWorkloadTests.Stack.SupportedLanguages.Single(value => value.IsMatch(language));
        var directory = WorkingDirectory.FromExplicit(_projectDir.FullName);
        NodeFunctionsProject project = new(directory, NodeWorkloadTests.Stack, descriptor, NSubstitute.Substitute.For<INpmCliRunner>());
        InitContext context = new(directory, ProjectName: null, Language: descriptor, Force: false);
        NodeProjectInitializer initializer = new(NodeWorkloadTests.Stack);
        IReadOnlyDictionary<string, string> declared =
            await initializer.GetNewProjectAttributesAsync(context, TestContext.Current.CancellationToken);

        IReadOnlyDictionary<string, string> attributes = await project.DetectAttributesAsync(TestContext.Current.CancellationToken);

        attributes.Should().Equal(declared);
        attributes.Should().Contain("programmingModel", "v4");
    }

    private Task RunAsync(
        string? language,
        bool force,
        string? projectName = "test",
        string[]? args = null,
        Action<NodeProjectInitializer>? configure = null)
    {
        NodeProjectInitializer initializer = new(NodeWorkloadTests.Stack)
        {
            // Stub by default so tests don't spawn real npm.
            RunNpmInstall = (_, _) => Task.FromResult((0, string.Empty)),
        };
        configure?.Invoke(initializer);

        InitContext context = new(
            WorkingDirectory.FromExplicit(_projectDir.FullName),
            ProjectName: projectName,
            Language: language is null ? null : initializer.Stack.SupportedLanguages.SingleOrDefault(l => l.IsMatch(language)) ?? new(language, language),
            Force: force);

        RootCommand root = [];
        var registry = new InitOptionRegistry(root);
        initializer.GetInitOptions(registry);

        ParseResult parseResult = root.Parse(args ?? []);
        return initializer.InitializeAsync(context, parseResult);
    }
}
