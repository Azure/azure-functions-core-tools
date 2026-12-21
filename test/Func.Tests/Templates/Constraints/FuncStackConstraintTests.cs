// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Constraints;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Edge.Template;
using NSubstitute;
using Status = Microsoft.TemplateEngine.Abstractions.Constraints.TemplateConstraintResult.Status;

namespace Azure.Functions.Cli.Tests.Templates.Constraints;

public sealed class FuncStackConstraintTests : IAsyncDisposable
{
    private const string NodeV4 = """
        {"stack":{"type":"func-stack","args":{"name":"node","attributes":{"programmingModel":"v4"}}}}
        """;
    private readonly TempDirectory _root = new PhysicalFileSystem().CreateTempDirectory();
    private readonly ServiceProvider _services;
    private readonly List<IProjectStack> _installedStacks = [];

    public FuncStackConstraintTests()
    {
        Directory.CreateDirectory(TemplatesDirectory);
        WorkloadTemplateRoot root = new(TemplatesDirectory, "Func.Tests.StackTemplates", "1.0.0", DateTime.UtcNow);
        _services = new ServiceCollection()
            .AddSingleton(new CliConfigurationPathsOptions(Path.Combine(_root.Path, "home")))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddSingleton<IWorkloadTemplateSource>(new FixedTemplateSource(root))
            .AddSingleton<InstalledProjectStackCatalog>(_ => new(_installedStacks))
            .AddSingleton<Cli.IO.IFileSystem, Cli.IO.SystemFileSystem>()
            .AddTemplating()
            .BuildServiceProvider();
    }

    private string TemplatesDirectory => Path.Combine(_root.Path, "templates");

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _root.Dispose();
    }

    [Theory]
    [InlineData("node", "programmingModel", "v4", Status.Allowed)]
    [InlineData("NODE", "programmingModel", "v4", Status.Allowed)]
    [InlineData("node", "ProgrammingModel", "v4", Status.Allowed)]
    [InlineData("node", "programmingmodel", "v4", Status.Allowed)]
    [InlineData("python", "programmingModel", "v4", Status.Restricted)]
    [InlineData("node", "programmingModel", "v3", Status.Restricted)]
    [InlineData("node", "programmingModel", "V4", Status.Restricted)]
    [InlineData("node", null, null, Status.NotEvaluated)]
    [InlineData(null, null, null, Status.NotEvaluated)]
    public async Task Evaluate_ProjectFacts_ReturnsNativeStatusAndReason(string? stack, string? key, string? value, Status expected)
    {
        WriteTemplate(NodeV4);
        IReadOnlyDictionary<string, string> attributes = key is null
            ? ReadOnlyDictionary<string, string>.Empty : new Dictionary<string, string> { [key] = value! };
        using Templater templater = CreateTemplater(stack, attributes);
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        var result = results.Should().ContainSingle().Subject;
        result.EvaluationStatus.Should().Be(expected);
        if (stack is null)
        {
            result.CallToAction.Should().Be("Run 'azfunc new app' first.");
        }
        else if (key is null)
        {
            result.LocalizedErrorMessage.Should().Contain("'programmingModel' = 'v4'");
            result.CallToAction.Should().Be("Verify the project files and installed stack workload, or choose a compatible template.");
        }
        else if (expected == Status.Restricted)
        {
            result.LocalizedErrorMessage.Should().Contain(stack == "python" ? "'node'" : "'v4'");
            result.LocalizedErrorMessage.Should().Contain($"'{(stack == "python" ? stack : value)}'");
        }
    }

    [Fact]
    public async Task Evaluate_ProjectMode_DoesNotResolveInstalledStacks()
    {
        WriteTemplate(NodeV4);
        using Templater templater = CreateTemplater("node", new Dictionary<string, string> { ["programmingModel"] = "v4" });
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(Status.Allowed);
        _services.GetRequiredService<Lazy<InstalledProjectStackCatalog>>().IsValueCreated.Should().BeFalse();
    }

    [Fact]
    public async Task Evaluate_ListingMode_UsesInstalledStackInsteadOfProjectAndAttributes()
    {
        WriteTemplate(NodeV4, stackTag: "python");
        _installedStacks.Add(new TestProjectStack("NODE", "Node", "node", new LanguageDescriptor("javascript", "JavaScript")));
        var directory = WorkingDirectory.FromExplicit(_root.Path);
        using Templater templater = _services.GetRequiredService<ITemplaterFactory>().Create(new(
            directory, new(directory, "python"), evaluateInstalledStacks: true));
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(Status.Allowed);
    }

    [Theory]
    [InlineData(true, Status.Allowed)]
    [InlineData(false, Status.Restricted)]
    public async Task Evaluate_ListingMode_SynthesizedConstraintRequiresInstalledStack(bool installed, Status expected)
    {
        WriteTemplate("{}", stackTag: "node");
        if (installed)
        {
            _installedStacks.Add(new TestProjectStack("NODE", "Node", "node", new LanguageDescriptor("javascript", "JavaScript")));
        }

        using Templater templater = _services.GetRequiredService<ITemplaterFactory>().Create(new(
            WorkingDirectory.FromExplicit(_root.Path), evaluateInstalledStacks: true));
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(expected);
    }

    [Fact]
    public async Task Evaluate_ListingMode_StillRejectsMalformedAttributes()
    {
        WriteTemplate("""{"stack":{"type":"func-stack","args":{"name":"node","attributes":{"model":4}}}}""");
        _installedStacks.Add(new TestProjectStack("node", "Node", "node", new LanguageDescriptor("javascript", "JavaScript")));
        using Templater templater = _services.GetRequiredService<ITemplaterFactory>().Create(new(
            WorkingDirectory.FromExplicit(_root.Path), evaluateInstalledStacks: true));
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(Status.NotEvaluated);
    }

    [Fact]
    public async Task Evaluate_StackOnlyRequirement_AllowsAdditionalProjectAttributes()
    {
        WriteTemplate("""{"stack":{"type":"func-stack","args":{"name":"node"}}}""");
        using Templater templater = CreateTemplater("node", new Dictionary<string, string> { ["programmingModel"] = "v3" });
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(Status.Allowed);
    }

    [Theory]
    [InlineData("node", Status.Allowed)]
    [InlineData("NODE", Status.Allowed)]
    [InlineData("python", Status.Restricted)]
    [InlineData(null, Status.NotEvaluated)]
    public async Task Evaluate_StackTagWithoutConstraint_EvaluatesSynthesizedConstraint(string? stack, Status expected)
    {
        WriteTemplate("{}", stackTag: "node");
        using Templater templater = CreateTemplater(stack);
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(expected);
    }

    [Fact]
    public async Task Evaluate_StackTagWithAuthoredConstraint_DoesNotSynthesize()
    {
        WriteTemplate(NodeV4, stackTag: "python");
        using Templater templater = CreateTemplater("node", new Dictionary<string, string> { ["programmingModel"] = "v4" });
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(Status.Allowed);
    }

    [Theory]
    [InlineData("""{"stack":{"type":"func-stack"}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":[]}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":"node"}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"node","attributes":"v4"}}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"node","attributes":{"model":4}}}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"node","version":"v4"}}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"node","attributes":{"a:b":"v4"}}}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"node","attributes":{"model":"","Model":"v4"}}}}""")]
    [InlineData("""{"stack":{"type":"func-stack","args":{"name":"node","attributes":{"model":"v4","Model":"v4"}}}}""")]
    public async Task Evaluate_MalformedDeclaration_BlocksWithAuthorGuidance(string constraints)
    {
        WriteTemplate(constraints);
        using Templater templater = CreateTemplater("node");
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        var result = results.Should().ContainSingle().Subject;
        result.EvaluationStatus.Should().Be(Status.NotEvaluated);
        $"{result.LocalizedErrorMessage} {result.CallToAction}".Should()
            .Contain("Report this to the template author.");
    }

    [Theory]
    [InlineData("""{"stack":{"Type":"func-stack","Args":{"name":"node"}}}""", Status.Allowed)]
    [InlineData("""{"stack":{"Type":"func-stack","args":{"name":"python"}}}""", Status.Restricted)]
    [InlineData("""
        {"stack":{"type":"func-stack","args":{"name":"node"}},"Stack":{"type":"func-stack","args":{"name":"python"}}}
        """, Status.Restricted)]
    public async Task Evaluate_NativeFieldCasing_IsSupported(string constraints, Status expected)
    {
        WriteTemplate(constraints);
        using Templater templater = CreateTemplater("node");
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().Contain(result => result.EvaluationStatus == expected);
        results.Should().NotContain(result => result.EvaluationStatus == Status.NotEvaluated);
    }

    [Theory]
    [InlineData("programmingModel")]
    [InlineData("PROGRAMMINGMODEL")]
    public async Task BindSymbol_UsesNativeHostBindingWithCaseInsensitiveAttributeName(string key)
    {
        WriteTemplate(NodeV4, $$$"""{"Model":{"type":"bind","binding":"host:func:stack:attribute:{{{key}}}","replaces":"__MODEL__"}}""");
        using Templater templater = CreateTemplater("node", new Dictionary<string, string> { ["programmingModel"] = "v4" });
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();
        string output = Path.Combine(_root.Path, "output");

        ITemplateCreationResult result = await template.InstantiateAsync(
            "Bound", output, ReadOnlyDictionary<string, string>.Empty, force: false, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(output, "Function.txt")).Should().Be("model=v4");
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public async Task Evaluate_TemplateJsonWithByteOrderMark_IsRead(string encodingName)
    {
        Encoding encoding = encodingName == "utf-8" ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) : Encoding.Unicode;
        WriteTemplate(NodeV4, encoding: encoding);
        using Templater templater = CreateTemplater("node", new Dictionary<string, string> { ["programmingModel"] = "v4" });
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(Status.Allowed);
    }

    [Theory]
    [InlineData("node", Status.Allowed)]
    [InlineData("python", Status.Restricted)]
    public async Task Evaluate_ConstraintInAdditionalConfigFile_IsEvaluated(string stack, Status expected)
    {
        WriteTemplate("{}", additionalConfigFiles: """["extra.template.json"]""",
            fragment: """{"constraints":{"stack":{"type":"func-stack","args":{"name":"node"}}}}""");
        using Templater templater = CreateTemplater(stack);
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates.Single();

        var results = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.EvaluationStatus.Should().Be(expected);
    }

    [Fact]
    public async Task Factory_Cancelled_DoesNotCreateConstraint()
    {
        FuncStackConstraintFactory factory = new(new(() => new InstalledProjectStackCatalog([])));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        var create = () => factory.CreateTemplateConstraintAsync(Substitute.For<IEngineEnvironmentSettings>(), cancellation.Token);

        await create.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Factory_NullSettings_Throws()
    {
        FuncStackConstraintFactory factory = new(new(() => new InstalledProjectStackCatalog([])));

        var create = () => factory.CreateTemplateConstraintAsync(null!, TestContext.Current.CancellationToken);

        await create.Should().ThrowAsync<ArgumentNullException>().WithParameterName("environmentSettings");
    }

    [Fact]
    public void ProjectConstraint_NullHost_Throws()
    {
        var create = () => new ProjectFuncStackConstraint(null!);
        create.Should().Throw<ArgumentNullException>().WithParameterName("host");
    }

    [Fact]
    public void Factory_NullStacks_Throws()
    {
        var create = () => new FuncStackConstraintFactory(null!);
        create.Should().Throw<ArgumentNullException>().WithParameterName("stacks");
    }

    [Fact]
    public void InstalledConstraint_NullStacks_Throws()
    {
        var create = () => new InstalledFuncStackConstraint(null!);
        create.Should().Throw<ArgumentNullException>().WithParameterName("stacks");
    }

    private Templater CreateTemplater(string? stack, IReadOnlyDictionary<string, string>? attributes = null)
    {
        var directory = WorkingDirectory.FromExplicit(Path.Combine(_root.Path, "project"));
        TemplateEngineProjectContext? project = stack is null ? null : new(directory, stack, attributes: attributes);
        return _services.GetRequiredService<ITemplaterFactory>().Create(new(directory, project));
    }

    private void WriteTemplate(
        string constraints, string symbols = "{}", Encoding? encoding = null, string? additionalConfigFiles = null,
        string? fragment = null, string? stackTag = null)
    {
        string directory = Path.Combine(TemplatesDirectory, "item");
        string additionalConfig = additionalConfigFiles is null ? string.Empty : $"\n  \"additionalConfigFiles\": {additionalConfigFiles},";
        string tags = stackTag is null ? """{"type":"item"}""" : $$"""{"type":"item","stack":"{{stackTag}}"}""";
        Directory.CreateDirectory(Path.Combine(directory, ".template.config"));
        File.WriteAllText(Path.Combine(directory, ".template.config", "template.json"),
            $$"""
            {
              "identity": "Func.Tests.Constraint",
              "name": "Func Tests Constraint",
              "shortName": "func-tests-constraint",
              "tags": {{tags}},
              "constraints": {{constraints}},{{additionalConfig}}
              "symbols": {{symbols}}
            }
            """,
            encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (fragment is not null)
        {
            File.WriteAllText(Path.Combine(directory, ".template.config", "extra.template.json"), fragment);
        }

        File.WriteAllText(Path.Combine(directory, "Function.txt"), "model=__MODEL__");
    }

    private sealed class FixedTemplateSource(WorkloadTemplateRoot root) : IWorkloadTemplateSource
    {
        public Task<IReadOnlyList<WorkloadTemplateRoot>> GetRootsAsync(CancellationToken cancellation = default)
            => Task.FromResult<IReadOnlyList<WorkloadTemplateRoot>>([root]);
    }
}
