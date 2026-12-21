// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Workloads;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Abstractions.TemplateFiltering;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using Microsoft.TemplateEngine.Edge.Settings;
using NSubstitute;
using CreationResultStatus = Microsoft.TemplateEngine.Edge.Template.CreationResultStatus;
using ITemplateCreationResult = Microsoft.TemplateEngine.Edge.Template.ITemplateCreationResult;

namespace Azure.Functions.Cli.Tests.Templates.Engine;

public sealed class TemplaterTests : IDisposable
{
    private readonly string _root;
    private readonly string _hive;

    public TemplaterTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "func-templater-tests-" + Guid.NewGuid().ToString("N"));
        _hive = Path.Combine(_root, "hive");
        Directory.CreateDirectory(_hive);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort cleanup of the temp hive
        }
    }

    [Fact]
    public async Task ListAsync_ReturnsInstalledTemplates()
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        TemplateResolutionResult result = await templater.ListAsync(CancellationToken.None);

        result.Templates.Select(template => template.Identity).Should().BeEquivalentTo(
        [
            TemplateFixtures.ItemTemplateIdentity,
            TemplateFixtures.ProjectTemplateIdentity,
            TemplateFixtures.OtherTypeTemplateIdentity,
            TemplateFixtures.UntypedTemplateIdentity,
        ]);
        result.Templates.Should().AllSatisfy(template => template.Template.Identity.Should().Be(template.Identity));
    }

    [Fact]
    public async Task ListAsync_NameMatchesAcrossTypes()
    {
        string packageDirectory = Path.Combine(_root, "shared");
        TemplateFixtures.WriteListedTemplate(packageDirectory, "Func.Item", "Function", ["shared"], type: "item");
        TemplateFixtures.WriteListedTemplate(packageDirectory, "Func.Project", "App", ["shared"], type: "project");
        TemplateFixtures.WriteListedTemplate(packageDirectory, "Func.Other", "Other", ["shared"], type: "other");
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync("shared", null, TestContext.Current.CancellationToken);

        matches.Select(match => match.Info.Identity).Should().BeEquivalentTo(["Func.Item", "Func.Project", "Func.Other"]);
    }

    [Fact]
    public async Task ListAsync_DisplayNameMatchDoesNotLoadHostConfiguration()
    {
        string packageDirectory = Path.Combine(_root, "functions");
        TemplateFixtures.WriteFunctionTemplate(packageDirectory, "Func.Tests.Http", "C#", hostJson: "{ not json");
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync("HTTP trigger", null, TestContext.Current.CancellationToken);

        matches.Should().ContainSingle().Which.Info.Identity.Should().Be("Func.Tests.Http");
    }

    [Fact]
    public void Settings_DisablesGlobalSettingsFileWatcher()
    {
        using Templater templater = CreateTemplater();

        templater.Settings.Environment.GetEnvironmentVariable(TemplateEngineEnvironment.DisableFileWatcherVariable).Should().Be("1");
        templater.Settings.Environment.GetEnvironmentVariables()[TemplateEngineEnvironment.DisableFileWatcherVariable].Should().Be("1");
    }

    [Fact]
    public async Task ListProjectTemplatesAsync_UsesEngineTypeAndLanguageFilters()
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        TemplateResolutionResult result = await templater.ListProjectTemplatesAsync("python", CancellationToken.None);

        result.Templates.Select(template => template.Identity).Should().Equal(TemplateFixtures.ProjectTemplateIdentity);
    }

    [Fact]
    public async Task ListItemTemplatesAsync_UsesEngineTypeAndLanguageFilters()
    {
        await TemplateFixtures.InstallAsync(TemplateFixtures.WriteBasicPackage(_root), _hive);
        string functions = Path.Combine(_root, "functions");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.Tests.Http.CSharp", "C#");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.Tests.Http.FSharp", "F#");
        await TemplateFixtures.InstallAsync(functions, _hive);
        using Templater templater = CreateTemplater();

        TemplateResolutionResult result = await templater.ListItemTemplatesAsync("C#", CancellationToken.None);

        result.Templates.Select(template => template.Identity).Should().Equal("Func.Tests.Http.CSharp");
        result.Matches[result.Templates[0]].MatchDisposition.Should()
            .Contain(info => info.Name == MatchInfo.BuiltIn.Type && info.Kind == MatchKind.Exact)
            .And.Contain(info => info.Name == MatchInfo.BuiltIn.Language && info.Kind == MatchKind.Exact);
    }

    [Fact]
    public async Task ListAsync_IncludesIdentityAndShortNameMatches()
    {
        string functions = Path.Combine(_root, "functions");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.A", "C#", name: "shared", shortName: "shared");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.B", "C#", shortName: "shared");
        TemplateFixtures.WriteFunctionTemplate(functions, "shared", "C#", shortName: "third");
        await TemplateFixtures.InstallAsync(functions, _hive);
        using Templater templater = CreateTemplater();

        IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync("SHARED", null, TestContext.Current.CancellationToken);

        matches.Select(match => match.Info.Identity).Should().BeEquivalentTo(["Func.A", "Func.B", "shared"]);
        matches.Single(match => match.Info.Identity == "shared").MatchDisposition.Should().Contain(
            info => info.Name == nameof(ITemplateInfo.Identity) && info.Kind == MatchKind.Exact);
    }

    [Fact]
    public async Task ListAsync_ReturnsBothExactShortNamesWithNativeMatchDetails()
    {
        string functions = Path.Combine(_root, "functions");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.A", "C#", name: "http");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.B", "C#");
        await TemplateFixtures.InstallAsync(functions, _hive);
        using Templater templater = CreateTemplater();

        IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync("HTTP", null, TestContext.Current.CancellationToken);

        matches.Select(match => match.Info.Identity).Should().BeEquivalentTo(["Func.A", "Func.B"]);
        matches.Single(match => match.Info.Identity == "Func.B").MatchDisposition.Should()
            .Contain(info => info.Name == MatchInfo.BuiltIn.ShortName && info.Kind == MatchKind.Exact);
    }

    [Theory]
    [InlineData("F#", "Func.Tests.Http.FSharp")]
    [InlineData(null, "Func.Tests.Http.CSharp", "Func.Tests.Http.FSharp")]
    public async Task ListAsync_NarrowsByLanguageWhenProvided(string? language, params string[] expected)
    {
        string functions = Path.Combine(_root, "functions");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.Tests.Http.CSharp", "C#");
        TemplateFixtures.WriteFunctionTemplate(functions, "Func.Tests.Http.FSharp", "F#");
        await TemplateFixtures.InstallAsync(functions, _hive);
        using Templater templater = CreateTemplater();

        IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync("http", language, TestContext.Current.CancellationToken);

        matches.Select(match => match.Info.Identity).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ListProjectTemplatesAsync_ReturnsMultipleApplicableTemplates()
    {
        string packageDirectory = TemplateFixtures.WriteInitProjectPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        TemplateResolutionResult result = await templater.ListProjectTemplatesAsync("python", CancellationToken.None);

        result.Templates.Select(template => template.Identity).Should().BeEquivalentTo(
            TemplateFixtures.InitProjectTemplateIdentity,
            $"{TemplateFixtures.InitProjectTemplateIdentity}.Alternative");
    }

    [Theory]
    [InlineData("FUNC-TESTS-PROJECT", TemplateFixtures.ProjectTemplateIdentity)]
    [InlineData("func-tests", null)]
    [InlineData("func-tests-item", TemplateFixtures.ItemTemplateIdentity)]
    public async Task ListAsync_MatchesExactShortName(string name, string? identity)
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        IReadOnlyList<ITemplateMatchInfo> matches = await templater.ListAsync(name, null, TestContext.Current.CancellationToken);

        string[] expected = identity is null ? [] : [identity];
        matches.Select(match => match.Info.Identity).Should().BeEquivalentTo(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ListAsync_InvalidNameThrows(string? name)
    {
        using Templater templater = CreateTemplater();

        Func<Task> act = () => templater.ListAsync(name!, null, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("name");
    }

    [Fact]
    public async Task ListProjectTemplatesAsync_KeepsEachCandidatesNativeMatchDetails()
    {
        string packageDirectory = TemplateFixtures.WriteInitProjectPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        TemplateResolutionResult result = await templater.ListProjectTemplatesAsync("python", CancellationToken.None);

        result.Templates.Should().HaveCount(2);
        result.Matches.Should().HaveCount(2);
        result.Matches.Values.Should().OnlyHaveUniqueItems();
        result.Templates.Should().AllSatisfy(template =>
        {
            result.Matches.Should().ContainKey(template);
            ITemplateMatchInfo match = result.Matches[template];
            match.Info.Should().BeSameAs(template.Template);
            match.MatchDisposition.Should().Contain(info =>
                info.Name == MatchInfo.BuiltIn.Type && info.Kind == MatchKind.Exact);
            match.MatchDisposition.Should().Contain(info =>
                info.Name == MatchInfo.BuiltIn.Language && info.Kind == MatchKind.Exact);
        });
    }

    [Fact]
    public async Task InstantiateAsync_EmptyChoiceValue_IsAcceptedByTheTemplateEngine()
    {
        await TemplateFixtures.InstallAsync(TemplateFixtures.WriteInitProjectPackage(_root), _hive);
        using Templater templater = CreateTemplater();
        FuncTemplateInfo template = await GetInitProjectTemplateAsync(templater);
        string output = Path.Combine(_root, "output");

        ITemplateCreationResult result = await template.InstantiateAsync(
            "App",
            output,
            new Dictionary<string, string> { ["TargetFramework"] = string.Empty },
            force: false,
            dryRun: false,
            TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(output, "App.txt")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("  ")]
    public async Task InstantiateAsync_UnknownChoiceValue_ReportsOnlyTheParameterName(string value)
    {
        await TemplateFixtures.InstallAsync(TemplateFixtures.WriteInitProjectPackage(_root), _hive);
        using Templater templater = CreateTemplater();
        FuncTemplateInfo template = await GetInitProjectTemplateAsync(templater);
        string output = Path.Combine(_root, "output");

        ITemplateCreationResult result = await template.InstantiateAsync(
            "App",
            output,
            new Dictionary<string, string> { ["TargetFramework"] = value },
            force: false,
            dryRun: true,
            TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.InvalidParamValues);
        result.ErrorMessage.Should().Be("TargetFramework");
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task ListAsync_UnfilteredCandidatesHaveNoMatchDetails()
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        TemplateResolutionResult result = await templater.ListAsync(CancellationToken.None);

        result.Templates.Should().NotBeEmpty();
        result.Matches.Should().BeEmpty();
    }

    [Fact]
    public async Task ListAsync_NewWorkload_IsDiscoveredByNextTemplater()
    {
        string firstRoot = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "first"), "First.Item", "First");
        string secondRoot = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "second"), "Second.Item", "Second");
        RuntimeWorkloadInfo firstWorkload = CreateWorkload(firstRoot);
        RuntimeWorkloadInfo secondWorkload = CreateWorkload(secondRoot, packageId: "Test.Workload.B");
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Returns([firstWorkload]);

        using (Templater first = CreateWorkloadTemplater(provider))
        {
            (await first.ListAsync(CancellationToken.None)).Templates.Should().ContainSingle()
                .Which.Identity.Should().Be("First.Item");
            string cachePath = Path.Combine(first.Settings.Paths.HostVersionSettingsDir, "templatecache.json");
            File.Exists(cachePath).Should().BeTrue();

            provider.GetRuntimeWorkloads().Returns([firstWorkload, secondWorkload]);
            (await first.ListAsync(CancellationToken.None)).Templates.Should().ContainSingle()
                .Which.Identity.Should().Be("First.Item");
        }

        using Templater next = CreateWorkloadTemplater(provider);
        TemplateResolutionResult result = await next.ListAsync(CancellationToken.None);

        result.Templates.Select(template => template.Identity).Should().BeEquivalentTo(["First.Item", "Second.Item"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListAsync_RemovedWorkloadRoot_DropsCachedTemplates(bool deleteDirectory)
    {
        string root = TemplateFixtures.WriteItemPackage(_root, "Test.Item", "Item");
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Returns([CreateWorkload(root)]);
        using (Templater first = CreateWorkloadTemplater(provider))
        {
            (await first.ListAsync(CancellationToken.None)).Templates.Should().ContainSingle();
        }

        if (deleteDirectory)
        {
            Directory.Delete(root, recursive: true);
        }
        else
        {
            provider.GetRuntimeWorkloads().Returns([]);
        }

        using Templater next = CreateWorkloadTemplater(provider);
        TemplateResolutionResult result = await next.ListAsync(CancellationToken.None);

        result.Templates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(-1, "Original")]
    [InlineData(0, "Original")]
    [InlineData(1, "Updated")]
    public async Task ListAsync_SameVersionWorkload_RefreshesOnlyWhenTimestampAdvances(int timestampOffsetDays, string expectedName)
    {
        string root = TemplateFixtures.WriteItemPackage(_root, "Test.Item", "Original");
        string metadataPath = Path.Combine(_root, "workload.json");
        File.WriteAllText(metadataPath, "{}");
        DateTime timestamp = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(root, timestamp);
        File.SetLastWriteTimeUtc(metadataPath, timestamp);
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Returns([CreateWorkload(root)]);
        using (Templater first = CreateWorkloadTemplater(provider))
        {
            (await first.ListAsync(CancellationToken.None)).Templates.Should().ContainSingle()
                .Which.Name.Should().Be("Original");
        }

        TemplateFixtures.WriteItemPackage(_root, "Test.Item", "Updated");
        Directory.SetLastWriteTimeUtc(root, timestamp.AddDays(Math.Min(timestampOffsetDays, 0)));
        File.SetLastWriteTimeUtc(metadataPath, timestamp.AddDays(timestampOffsetDays));
        using Templater next = CreateWorkloadTemplater(provider);
        TemplateResolutionResult result = await next.ListAsync(CancellationToken.None);

        result.Templates.Should().ContainSingle().Which.Name.Should().Be(expectedName);
    }

    [Fact]
    public async Task ListAsync_ChangedActiveWorkload_UsesNewRootDespiteRetainedOldPayload()
    {
        string oldRoot = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "v1"), "Test.Item", "Old");
        string newRoot = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "v2"), "Test.Item", "New");
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Returns([CreateWorkload(oldRoot)]);
        using (Templater first = CreateWorkloadTemplater(provider))
        {
            (await first.ListAsync(CancellationToken.None)).Templates.Should().ContainSingle()
                .Which.Name.Should().Be("Old");
        }

        provider.GetRuntimeWorkloads().Returns([CreateWorkload(newRoot, version: "2.0.0")]);
        using Templater next = CreateWorkloadTemplater(provider);
        TemplateResolutionResult result = await next.ListAsync(CancellationToken.None);

        FuncTemplateInfo template = result.Templates.Should().ContainSingle().Subject;
        template.Name.Should().Be("New");
        template.MountPointUri.Should().Be(newRoot);
        Directory.Exists(oldRoot).Should().BeTrue();
    }

    [Fact]
    public async Task ListAsync_DuplicateIdentity_UsesSourceOrderNotPackageVersion()
    {
        string newerRoot = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "newer"), "Test.Item", "Newer");
        string olderRoot = TemplateFixtures.WriteItemPackage(Path.Combine(_root, "older"), "Test.Item", "Older");
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Returns(
        [
            CreateWorkload(newerRoot, version: "9.0.0"),
            CreateWorkload(olderRoot, packageId: "Test.Workload.B"),
        ]);
        using Templater templater = CreateWorkloadTemplater(provider);

        TemplateResolutionResult result = await templater.ListAsync(CancellationToken.None);

        FuncTemplateInfo template = result.Templates.Should().ContainSingle().Subject;
        template.Name.Should().Be("Older");
        template.MountPointUri.Should().Be(olderRoot);
    }

    [Fact]
    public async Task ListAsync_ManagedTemplates_UseNativePriorityOverWorkloadTemplates()
    {
        string root = TemplateFixtures.WriteItemPackage(
            Path.Combine(_root, "workload"), TemplateFixtures.ItemTemplateIdentity, "Workload item");
        var provider = Substitute.For<IWorkloadProvider>();
        provider.GetRuntimeWorkloads().Returns([CreateWorkload(root)]);
        using (Templater first = CreateWorkloadTemplater(provider))
        {
            (await first.ListAsync(CancellationToken.None)).Templates.Should().ContainSingle()
                .Which.Name.Should().Be("Workload item");
        }

        string managedRoot = TemplateFixtures.WriteBasicPackage(Path.Combine(_root, "managed"));
        await TemplateFixtures.InstallAsync(managedRoot, _hive);
        using Templater next = CreateWorkloadTemplater(provider);
        TemplateResolutionResult result = await next.ListAsync(CancellationToken.None);

        result.Templates.Should().HaveCount(4);
        FuncTemplateInfo item = result.Templates.Should()
            .ContainSingle(template => template.Identity == TemplateFixtures.ItemTemplateIdentity).Subject;
        item.Name.Should().Be("Func Tests Item");
        item.MountPointUri.Should().Be(managedRoot);
    }

    [Fact]
    public async Task ListAsync_LoadsFuncHostDataOnDiscoveryAndCacheReload()
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root);
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using Templater templater = CreateTemplater();
            TemplateResolutionResult result = await templater.ListAsync(CancellationToken.None);

            FuncTemplateInfo item = result.Templates.Single(template => template.Identity == TemplateFixtures.ItemTemplateIdentity);
            item.HostConfigPlace.Should().EndWith("func.host.json");
            item.Template.Should().BeAssignableTo<ITemplateInfoHostJsonCache>()
                .Which.HostData.Should().NotBeNullOrWhiteSpace();
            item.HostData.SymbolInfo["AuthorizationLevel"].LongName.Should().Be("auth-level");
            item.HostData.SymbolInfo["AuthorizationLevel"].ShortName.Should().Be("a");
            item.HostData.UsageExamples.Should().Equal("azfunc new --auth-level anonymous");
            item.HostData.IsHidden.Should().BeFalse();
            result.Templates.Single(template => template.Identity == TemplateFixtures.ProjectTemplateIdentity)
                .HostData.SymbolInfo.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ListAsync_InvalidFuncHostFile_ThrowsInsteadOfUsingEmptyMetadata()
    {
        string packageDirectory = TemplateFixtures.WriteBasicPackage(_root, itemHostJson: "{");
        await TemplateFixtures.InstallAsync(packageDirectory, _hive);
        using Templater templater = CreateTemplater();

        Func<Task> act = () => templater.ListAsync(CancellationToken.None);

        await act.Should().ThrowAsync<JsonException>()
            .WithMessage($"*{TemplateFixtures.ItemTemplateIdentity}*func.host.json*");
    }

    [Fact]
    public async Task ListAsync_CanceledToken_ThrowsOperationCanceledException()
    {
        using Templater templater = CreateTemplater();
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        Func<Task> act = () => templater.ListAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ListVisibleTemplatesAsync_UsesNativeResultsAndBypassesEvaluationWhenIgnored()
    {
        string package = Path.Combine(_root, "constraints");
        TemplateFixtures.WriteFunctionTemplate(package, "Test.Allowed", "Python", name: "Allowed",
            constraints: """{"test":{"type":"test-list","args":"allowed"}}""");
        TemplateFixtures.WriteFunctionTemplate(package, "Test.Restricted", "Python", name: "Restricted",
            constraints: """{"test":{"type":"test-list","args":"restricted"}}""");
        TemplateFixtures.WriteFunctionTemplate(package, "Test.Unknown", "Python", name: "Unknown",
            constraints: """{"test":{"type":"unknown-list"}}""");
        TemplateFixtures.WriteFunctionTemplate(package, "Test.Hidden", "Python", name: "Hidden",
            hostJson: """{"isHidden":true}""",
            constraints: """{"test":{"type":"test-list","args":"hidden"}}""");
        await TemplateFixtures.InstallAsync(package, _hive);
        var constraint = Substitute.For<ITemplateConstraint>();
        constraint.Type.Returns("test-list");
        constraint.Evaluate(Arg.Any<string?>()).Returns(call => call.Arg<string?>() == "\"allowed\""
            ? TemplateConstraintResult.CreateAllowed(constraint)
            : TemplateConstraintResult.CreateRestricted(constraint, "Restricted for testing."));
        var factory = Substitute.For<ITemplateConstraintFactory>();
        factory.Id.Returns(Guid.NewGuid());
        factory.Type.Returns("test-list");
        factory.CreateTemplateConstraintAsync(Arg.Any<IEngineEnvironmentSettings>(), Arg.Any<CancellationToken>())
            .Returns(constraint);
        var component = Substitute.For<ICoreTemplateComponent>();
        component.InterfaceType.Returns(typeof(ITemplateConstraintFactory));
        component.Instance.Returns(factory);
        var components = new FuncTemplateComponentsProvider([component], [], Substitute.For<IInteractionService>()).Get();
        using Templater templater = new(Context(), _hive, components, EngineFileSystem());

        var filtered = await templater.ListVisibleTemplatesAsync(null, false, TestContext.Current.CancellationToken);

        filtered.Templates.Should().ContainSingle().Which.Identity.Should().Be("Test.Allowed");
        filtered.ConstrainedCount.Should().Be(2);
        constraint.Received(2).Evaluate(Arg.Any<string?>());
        constraint.ClearReceivedCalls();
        var ignored = await templater.ListVisibleTemplatesAsync(null, true, TestContext.Current.CancellationToken);
        ignored.Templates.Select(template => template.Identity).Should().Equal("Test.Allowed", "Test.Restricted", "Test.Unknown");
        ignored.ConstrainedCount.Should().Be(0);
        constraint.DidNotReceive().Evaluate(Arg.Any<string?>());

        var unmatched = await templater.ListVisibleTemplatesAsync("no match", false, TestContext.Current.CancellationToken);
        unmatched.Templates.Should().BeEmpty();
        unmatched.ConstrainedCount.Should().Be(0);
        constraint.DidNotReceive().Evaluate(Arg.Any<string?>());
    }

    [Fact]
    public async Task ListVisibleTemplatesAsync_CanceledToken_ThrowsOperationCanceledException()
    {
        using Templater templater = CreateTemplater();
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        Func<Task> act = () => templater.ListVisibleTemplatesAsync(null, false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ListAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        Templater templater = CreateTemplater();
        templater.Dispose();

        Func<Task> act = () => templater.ListAsync(CancellationToken.None);

        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public void Constructor_NullContext_Throws()
    {
        Action act = () => _ = new Templater(null!, _hive, [], EngineFileSystem());

        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_BlankSettingsLocation_Throws(string settingsLocation)
    {
        Action act = () => _ = new Templater(Context(), settingsLocation, [], EngineFileSystem());

        act.Should().Throw<ArgumentException>().WithParameterName("settingsLocation");
    }

    [Fact]
    public void Constructor_NullComponents_Throws()
    {
        Action act = () => _ = new Templater(Context(), _hive, null!, EngineFileSystem());

        act.Should().Throw<ArgumentNullException>().WithParameterName("components");
    }

    [Fact]
    public void Constructor_NullFileSystem_Throws()
    {
        Action act = () => _ = new Templater(Context(), _hive, [], null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("fileSystem");
    }

    [Fact]
    public void Settings_UseTheSuppliedSettingsLocation()
    {
        using Templater templater = CreateTemplater();

        templater.Settings.Paths.GlobalSettingsDir.Should().Be(_hive);
    }

    [Fact]
    public void Settings_RegisterRunnableProjectGenerators()
    {
        using Templater templater = CreateTemplater();

        templater.Settings.Components.OfType<IGenerator>().Should().NotBeEmpty();
    }

    [Fact]
    public void Constructor_RegistersSuppliedComponents()
    {
        TestComponent component = new();
        ICoreTemplateComponent registration = Substitute.For<ICoreTemplateComponent>();
        registration.InterfaceType.Returns(typeof(ITestComponent));
        registration.Instance.Returns(component);
        using Templater templater = new(Context(), _hive, [registration], EngineFileSystem());

        templater.Settings.Components.OfType<ITestComponent>().Should().ContainSingle()
            .Which.Should().BeSameAs(component);
    }

    [Fact]
    public void Dispose_CalledTwice_DoesNotThrow()
    {
        Templater templater = CreateTemplater();
        templater.Dispose();

        Action act = templater.Dispose;

        act.Should().NotThrow();
    }

    private TemplateEngineContext Context() => new(WorkingDirectory.FromExplicit(_root));

    private async Task<FuncTemplateInfo> GetInitProjectTemplateAsync(Templater templater)
    {
        TemplateResolutionResult result = await templater.ListProjectTemplatesAsync("python", CancellationToken.None);
        return result.Templates.Single(template => template.Identity == TemplateFixtures.InitProjectTemplateIdentity);
    }

    private Templater CreateTemplater()
        => new(Context(), _hive, new FuncTemplateComponentsProvider([], [], Substitute.For<IInteractionService>()).Get(),
            EngineFileSystem());

    private Templater CreateWorkloadTemplater(IWorkloadProvider provider)
    {
        WorkloadTemplateSource source = new(provider, new PhysicalFileSystem());
        WorkloadTemplatePackageProviderFactory factory = new(source);
        IReadOnlyList<ICoreTemplateComponent> components = new FuncTemplateComponentsProvider(
            [new TestTemplateComponent<ITemplatePackageProviderFactory>(factory)], [],
            Substitute.For<IInteractionService>()).Get();
        return new(Context(), _hive, components, EngineFileSystem());
    }

    private static Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem.IPhysicalFileSystem EngineFileSystem()
        => new TemplateEngineFileSystem(new Cli.IO.SystemFileSystem());

    private static RuntimeWorkloadInfo CreateWorkload(string templateRoot, string packageId = "Test.Workload.A", string version = "1.0.0")
        => TestWorkloads.CreateInfo(packageId, version) with
        {
            InstallDirectory = Path.GetDirectoryName(templateRoot)!,
            TemplateRoot = templateRoot,
        };

    private interface ITestComponent : IIdentifiedComponent
    {
    }

    private sealed class TestComponent : ITestComponent, IIdentifiedComponent
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class TestTemplateComponent<TInterface>(TInterface instance) : ICoreTemplateComponent
        where TInterface : IIdentifiedComponent
    {
        public Type InterfaceType => typeof(TInterface);

        public IIdentifiedComponent Instance { get; } = instance;
    }
}
