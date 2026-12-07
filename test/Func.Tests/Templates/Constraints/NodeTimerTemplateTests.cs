// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Edge.Template;
using NSubstitute;
using CliIO = Azure.Functions.Cli.IO;
using Status = Microsoft.TemplateEngine.Abstractions.Constraints.TemplateConstraintResult.Status;

namespace Azure.Functions.Cli.Tests.Templates.Constraints;

public sealed class NodeTimerTemplateTests : IAsyncDisposable
{
    private readonly CliIO.TempDirectory _root = new CliIO.SystemFileSystem().CreateTempDirectory();
    private readonly ServiceProvider _services;

    public NodeTimerTemplateTests()
    {
        WorkloadTemplateRoot root = new(Path.Combine(AppContext.BaseDirectory, "node-templates"),
            "Func.Tests.NodeTemplates", "1.0.0", DateTime.UtcNow);
        _services = new ServiceCollection()
            .AddSingleton(new CliConfigurationPathsOptions(Path.Combine(_root.FullName, "home")))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddSingleton<IWorkloadTemplateSource>(new FixedTemplateSource(root))
            .AddSingleton<Azure.Functions.Cli.IO.IFileSystem, Azure.Functions.Cli.IO.SystemFileSystem>()
            .AddTemplating()
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _root.Dispose();
    }

    [Theory]
    [InlineData("JavaScript", "v4", Status.Allowed)]
    [InlineData("JavaScript", "v3", Status.Restricted)]
    [InlineData("JavaScript", null, Status.NotEvaluated)]
    [InlineData("TypeScript", "v4", Status.Allowed)]
    [InlineData("TypeScript", "v3", Status.Restricted)]
    [InlineData("TypeScript", null, Status.NotEvaluated)]
    public async Task Timer_EvaluatesShippedConstraint(string language, string? model, Status expected)
    {
        using Templater templater = CreateTemplater(language, model);
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates
            .Single(value => value.Identity == $"Azure.Functions.Cli.Node.TimerTrigger.{language}");

        var result = await templater.EvaluateConstraintsAsync(template, TestContext.Current.CancellationToken);

        var constraint = result.Should().ContainSingle().Subject;
        constraint.EvaluationStatus.Should().Be(expected);
        $"{constraint.LocalizedErrorMessage} {constraint.CallToAction}".Should().NotContainEquivalentOf("func init");
    }

    [Theory]
    [InlineData("JavaScript", "js")]
    [InlineData("TypeScript", "ts")]
    public async Task Timer_CreatesRunnableV4Registration(string language, string extension)
    {
        using Templater templater = CreateTemplater(language, "v4");
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates
            .Single(value => value.Identity == $"Azure.Functions.Cli.Node.TimerTrigger.{language}");
        string output = Path.Combine(_root.FullName, "output");

        var result = await template.InstantiateAsync("NightlyTimer", output,
            ReadOnlyDictionary<string, string>.Empty, force: false, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string contents = File.ReadAllText(Path.Combine(output, "src", "functions", $"NightlyTimer.{extension}"));
        contents.Should().Contain("@azure/functions").And.Contain("app.timer('NightlyTimer'")
            .And.Contain("schedule: '0 */5 * * * *'");
        Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Should().ContainSingle();
    }

    private Templater CreateTemplater(string language, string? model)
    {
        var directory = new Azure.Functions.Cli.IO.SystemFileSystem().GetDirectory(
            Path.Combine(_root.FullName, "project"));
        IReadOnlyDictionary<string, string> attributes = model is null
            ? ReadOnlyDictionary<string, string>.Empty
            : new Dictionary<string, string> { ["programmingModel"] = model };
        return _services.GetRequiredService<ITemplaterFactory>()
            .Create(new(directory, new(directory, "node", language, attributes)));
    }

    private sealed class FixedTemplateSource(WorkloadTemplateRoot root) : IWorkloadTemplateSource
    {
        public Task<IReadOnlyList<WorkloadTemplateRoot>> GetRootsAsync(CancellationToken cancellation = default)
            => Task.FromResult<IReadOnlyList<WorkloadTemplateRoot>>([root]);
    }
}
