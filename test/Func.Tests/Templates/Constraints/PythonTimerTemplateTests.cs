// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.TemplateEngine.Edge.Template;
using NSubstitute;
using Status = Microsoft.TemplateEngine.Abstractions.Constraints.TemplateConstraintResult.Status;

namespace Azure.Functions.Cli.Tests.Templates.Constraints;

public sealed class PythonTimerTemplateTests : IAsyncDisposable
{
    private const string Identity = "Azure.Functions.Cli.Python.TimerTrigger.Python";
    private readonly TempDirectory _root = new PhysicalFileSystem().CreateTempDirectory();
    private readonly ServiceProvider _services;

    public PythonTimerTemplateTests()
    {
        WorkloadTemplateRoot root = new(Path.Combine(AppContext.BaseDirectory, "python-templates"),
            "Func.Tests.PythonTemplates", "1.0.0", DateTime.UtcNow);
        _services = new ServiceCollection()
            .AddSingleton(new CliConfigurationPathsOptions(Path.Combine(_root.Path, "home")))
            .AddSingleton(Substitute.For<IInteractionService>())
            .AddSingleton<IWorkloadTemplateSource>(new FixedTemplateSource(root))
            .AddTemplating()
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _root.Dispose();
    }

    [Theory]
    [InlineData("v2", Status.Allowed)]
    [InlineData("v1", Status.Restricted)]
    [InlineData(null, Status.NotEvaluated)]
    public async Task HttpAndTimer_RequirePythonV2(string? model, Status expected)
    {
        using Templater templater = CreateTemplater(model);
        TemplateSelection selection = await templater.SelectTemplatesAsync("item", null, TestContext.Current.CancellationToken);
        if (expected == Status.Allowed)
        {
            selection.Available.Templates.Select(template => template.ShortName).Should().BeEquivalentTo(["httptrigger", "timertrigger"]);
        }
        else
        {
            selection.Available.Templates.Should().BeEmpty();
            selection.Excluded.Select(template => template.Match.Info.ShortNameList.Single()).Should().BeEquivalentTo(["httptrigger", "timertrigger"]);
            selection.Excluded.Should().AllSatisfy(template => template.Reason.Should().Contain(expected.ToString()).And.Contain("programmingModel"));
        }
    }

    [Fact]
    public async Task Timer_ModelAlone_AllowsWithoutInterpreterVersion()
    {
        using Templater templater = CreateTemplater("v2");
        var template = (await templater.ListAsync(TestContext.Current.CancellationToken)).Templates
            .Single(value => value.Identity == Identity);
        string output = Path.Combine(_root.Path, "output");

        var result = await template.InstantiateAsync("NightlyTimer", output,
            ReadOnlyDictionary<string, string>.Empty, force: false, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string contents = File.ReadAllText(Path.Combine(output, "functions", "function_NightlyTimer.py"));
        contents.Should().Contain("azure.functions").And.Contain("bp = func.Blueprint()")
            .And.Contain("bp.timer_trigger(schedule=\"0 */5 * * * *\"")
            .And.Contain("name=\"function_NightlyTimer\"");
        Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Should().ContainSingle();
    }

    private Templater CreateTemplater(string? model)
    {
        var directory = WorkingDirectory.FromExplicit(Path.Combine(_root.Path, "project"));
        IReadOnlyDictionary<string, string> attributes = model is null
            ? ReadOnlyDictionary<string, string>.Empty
            : new Dictionary<string, string> { ["programmingModel"] = model };
        return _services.GetRequiredService<ITemplaterFactory>()
            .Create(new(directory, new(directory, "python", "python", attributes)));
    }

    private sealed class FixedTemplateSource(WorkloadTemplateRoot root) : IWorkloadTemplateSource
    {
        public Task<IReadOnlyList<WorkloadTemplateRoot>> GetRootsAsync(CancellationToken cancellation = default)
            => Task.FromResult<IReadOnlyList<WorkloadTemplateRoot>>([root]);
    }
}
