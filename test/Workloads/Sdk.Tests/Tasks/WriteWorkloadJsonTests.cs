// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Build.Framework;
using NSubstitute;

namespace Azure.Functions.Cli.Workloads.Sdk.Tasks.Tests;

public sealed class WriteWorkloadJsonTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

    public WriteWorkloadJsonTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Execute_ContentKind_WritesMinimalJson()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");

        bool result = task.Execute();

        result.Should().BeTrue();
        File.Exists(outputPath).Should().BeTrue();

        JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.GetProperty("$schema").GetString().Should().Be("https://example.com/schema.json");
        doc.RootElement.GetProperty("kind").GetString().Should().Be("content");
        doc.RootElement.TryGetProperty("entryPoint", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("packages", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("runtimeIdentifier", out _).Should().BeFalse();
        doc.RootElement.TryGetProperty("stack", out _).Should().BeFalse();
    }

    [Fact]
    public void Execute_WorkloadKind_WritesEntryPoint()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(
            outputPath,
            kind: "workload",
            entryPointAssemblyPath: "My.Workload.dll",
            entryPointType: "My.Namespace.MyWorkload");

        bool result = task.Execute();

        result.Should().BeTrue();
        JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.GetProperty("kind").GetString().Should().Be("workload");

        JsonElement entryPoint = doc.RootElement.GetProperty("entryPoint");
        entryPoint.GetProperty("assemblyPath").GetString().Should().Be("My.Workload.dll");
        entryPoint.GetProperty("type").GetString().Should().Be("My.Namespace.MyWorkload");
        doc.RootElement.TryGetProperty("templateRoot", out _).Should().BeFalse();
    }

    [Fact]
    public void Execute_WorkloadWithTemplateRoot_WritesTemplateRoot()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload",
            entryPointAssemblyPath: "My.Workload.dll", entryPointType: "My.Namespace.MyWorkload");
        task.TemplateRoot = "content/templates";

        task.Execute().Should().BeTrue();

        using JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.GetProperty("templateRoot").GetString().Should().Be("content/templates");
    }

    [Fact]
    public void Execute_StackWorkload_WritesItsDeclaredDescriptor()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload",
            entryPointAssemblyPath: "Contoso.DevKit.dll", entryPointType: "DevKit.Workload");
        task.PackageId = "Contoso.DevKit";
        task.StackIdentifier = "comet";
        task.WorkerRuntime = "native";
        task.DisplayName = "Comet SDK";
        task.Description = "Tools for Comet.";

        task.Execute().Should().BeTrue();

        using JsonDocument doc = ParseOutput(outputPath);
        JsonElement stack = doc.RootElement.GetProperty("stack");
        stack.GetProperty("stackIdentifier").GetString().Should().Be("comet");
        stack.GetProperty("workerRuntime").GetString().Should().Be("native");
        stack.GetProperty("displayName").GetString().Should().Be("Comet SDK");
        stack.GetProperty("description").GetString().Should().Be("Tools for Comet.");
    }

    [Theory]
    [InlineData("two tags", "native", "Comet")]
    [InlineData("comet", "native,other", "Comet")]
    [InlineData("comet", "native", " ")]
    [InlineData("", "native", "Comet")]
    public void Execute_InvalidStackDeclaration_RejectsPackage(string id, string runtime, string title)
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload",
            entryPointAssemblyPath: "DevKit.dll", entryPointType: "DevKit.Workload");
        task.StackIdentifier = id;
        task.WorkerRuntime = runtime;
        task.DisplayName = title;

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Theory]
    [InlineData("content")]
    [InlineData("meta")]
    [InlineData("rid-pointer")]
    public void Execute_NonWorkloadWithTemplateRoot_Fails(string kind)
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind);
        task.TemplateRoot = "content/templates";
        if (kind == "rid-pointer")
        {
            task.InnerPackages = [CreateTaskItem("My.Package.win-x64", "win-x64")];
        }

        task.Execute().Should().BeFalse();

        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_WithInnerPackages_WritesPackagesMap()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");
        task.InnerPackages =
        [
            CreateTaskItem("My.Package.win-x64", "win-x64"),
            CreateTaskItem("My.Package.linux-x64", "linux-x64"),
        ];

        bool result = task.Execute();

        result.Should().BeTrue();
        JsonDocument doc = ParseOutput(outputPath);
        JsonElement packages = doc.RootElement.GetProperty("packages");
        packages.GetProperty("win-x64").GetString().Should().Be("My.Package.win-x64");
        packages.GetProperty("linux-x64").GetString().Should().Be("My.Package.linux-x64");
    }

    [Fact]
    public void Execute_NoEntryPointFields_OmitsEntryPoint()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "meta");

        task.Execute();

        JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.TryGetProperty("entryPoint", out _).Should().BeFalse();
    }

    [Fact]
    public void Execute_WorkloadWithEmptyEntryPointAssemblyPath_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload",
            entryPointAssemblyPath: "", entryPointType: "Some.Type");

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_WorkloadWithEmptyEntryPointType_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload",
            entryPointAssemblyPath: "Some.dll", entryPointType: "");

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_EmptyInnerPackages_OmitsPackages()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");
        task.InnerPackages = [];

        task.Execute();

        JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.TryGetProperty("packages", out _).Should().BeFalse();
    }

    [Fact]
    public void Execute_RidImplementation_WritesRuntimeIdentifier()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");
        task.RuntimeIdentifier = "win-x64";

        task.Execute().Should().BeTrue();

        JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.GetProperty("runtimeIdentifier").GetString().Should().Be("win-x64");
    }

    [Fact]
    public void Execute_RidPointerWithoutInnerPackages_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_NonPointerWithInnerPackages_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");
        task.InnerPackages = [CreateTaskItem("My.Package.win-x64", "win-x64")];

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_PointerWithRuntimeIdentifier_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");
        task.RuntimeIdentifier = "win-x64";
        task.InnerPackages = [CreateTaskItem("My.Package.win-x64", "win-x64")];

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_UppercaseRuntimeIdentifier_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");
        task.RuntimeIdentifier = "WIN-X64";

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_PointerWithMismatchedImplementationId_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");
        task.InnerPackages = [CreateTaskItem("Other.Package.win-x64", "win-x64")];

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_PointerWithDuplicateRuntimeIdentifiers_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");
        task.InnerPackages =
        [
            CreateTaskItem("My.Package.win-x64", "win-x64"),
            CreateTaskItem("My.Package.win-x64", "win-x64"),
        ];

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_PointerWithNonLowercaseRuntimeIdentifier_Fails()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");
        task.InnerPackages = [CreateTaskItem("My.Package.WIN-X64", "WIN-X64")];

        task.Execute().Should().BeFalse();
        File.Exists(outputPath).Should().BeFalse();
    }

    [Fact]
    public void Execute_CreatesOutputDirectory()
    {
        string nestedDir = Path.Combine(_tempDir, "nested", "deep");
        string outputPath = Path.Combine(nestedDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");

        bool result = task.Execute();

        result.Should().BeTrue();
        Directory.Exists(nestedDir).Should().BeTrue();
        File.Exists(outputPath).Should().BeTrue();
    }

    [Fact]
    public void Execute_SameContent_DoesNotRewrite()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "content");
        task.Execute();

        DateTime firstWriteTime = File.GetLastWriteTimeUtc(outputPath);

        // Small delay to ensure timestamp would differ if rewritten.
        Thread.Sleep(50);

        WriteWorkloadJson task2 = CreateTask(outputPath, kind: "content");
        task2.Execute();

        DateTime secondWriteTime = File.GetLastWriteTimeUtc(outputPath);
        secondWriteTime.Should().Be(firstWriteTime);
    }

    [Fact]
    public void Execute_DifferentContent_Rewrites()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task1 = CreateTask(outputPath, kind: "content");
        task1.Execute();

        string contentBefore = File.ReadAllText(outputPath);

        WriteWorkloadJson task2 = CreateTask(outputPath, kind: "workload",
            entryPointAssemblyPath: "A.dll", entryPointType: "A.Type");
        task2.Execute();

        string contentAfter = File.ReadAllText(outputPath);
        contentAfter.Should().NotBe(contentBefore);
    }

    [Fact]
    public void Execute_OutputIsValidJson()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "rid-pointer");
        task.InnerPackages = [CreateTaskItem("Pkg.win-x64", "win-x64")];
        task.PackageId = "Pkg";

        task.Execute();

        // Should not throw — validates well-formed JSON.
        string json = File.ReadAllText(outputPath);
        JsonDocument.Parse(json);
    }

    [Fact]
    public void Execute_WithRequirements_WritesThemUnderTheV2Schema()
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload", entryPointAssemblyPath: "A.dll", entryPointType: "A.Type");
        task.MinCliVersion = "5.1.0-preview.2";
        task.RequiredCapabilities = [CreateTaskItem("functions-reporter.raw-writers.v1", string.Empty)];

        task.Execute().Should().BeTrue();

        using JsonDocument doc = ParseOutput(outputPath);
        doc.RootElement.GetProperty("$schema").GetString().Should().Be("https://aka.ms/func-workloads/package/v2/schema.json");
        doc.RootElement.GetProperty("minCliVersion").GetString().Should().Be("5.1.0-preview.2");
        doc.RootElement.GetProperty("requiredCapabilities").EnumerateArray().Select(e => e.GetString()).Should().Equal("functions-reporter.raw-writers.v1");
    }

    [Theory]
    [InlineData("five", "a.v1")]
    [InlineData("5.1.0", "Bad Name")]
    [InlineData("5", "a.v1")]
    [InlineData("5.1.0", "unversioned")]
    public void Execute_InvalidRequirements_Fails(string minCliVersion, string capability)
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload", entryPointAssemblyPath: "A.dll", entryPointType: "A.Type");
        task.MinCliVersion = minCliVersion;
        task.RequiredCapabilities = [CreateTaskItem(capability, string.Empty)];

        task.Execute().Should().BeFalse();
    }

    // Same cases as the CLI's WorkloadMetadataReaderTests, so a package the SDK packs is never rejected at install.
    [Theory]
    [InlineData("5.0", false)]
    [InlineData("5.0.0.1", false)]
    [InlineData("05.0.0", false)]
    [InlineData("5.0.0+build.1", false)]
    [InlineData("5.0.0-rc.01", false)]
    [InlineData("5.0.0-", false)]
    [InlineData(" 5.0.0", false)]
    [InlineData("5.0.0", true)]
    [InlineData("5.0.0-rc.3", true)]
    [InlineData("5.0.0-rc.3.ci.12", true)]
    [InlineData("5.0.0-rc.0", true)]
    public void Execute_MinCliVersion_UsesStrictSemVer(string minCliVersion, bool valid)
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        IBuildEngine engine = Substitute.For<IBuildEngine>();
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload", entryPointAssemblyPath: "A.dll", entryPointType: "A.Type");
        task.BuildEngine = engine;
        task.MinCliVersion = minCliVersion;

        task.Execute().Should().Be(valid);

        if (!valid)
        {
            engine.Received().LogErrorEvent(Arg.Is<BuildErrorEventArgs>(e => e.Message!.Contains($"WorkloadMinCliVersion '{minCliVersion}' is not a valid version", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_WorkloadWithoutMinimum_FailsTheBuild(bool withCapability)
    {
        string outputPath = Path.Combine(_tempDir, "workload.json");
        IBuildEngine engine = Substitute.For<IBuildEngine>();
        WriteWorkloadJson task = CreateTask(outputPath, kind: "workload", entryPointAssemblyPath: "A.dll", entryPointType: "A.Type");
        task.BuildEngine = engine;
        task.MinCliVersion = string.Empty;
        task.RequiredCapabilities = withCapability ? [CreateTaskItem("functions-reporter.raw-writers.v1", string.Empty)] : [];

        task.Execute().Should().BeFalse();

        engine.Received().LogErrorEvent(Arg.Is<BuildErrorEventArgs>(e => e.Message == "A workload that loads into the CLI (WorkloadKind 'workload') must set WorkloadMinCliVersion to the lowest Azure Functions CLI version it supports (for example '5.0.0')."));
        File.Exists(outputPath).Should().BeFalse();
    }

    private static WriteWorkloadJson CreateTask(
        string outputPath,
        string kind,
        string schema = "https://example.com/schema.json",
        string entryPointAssemblyPath = "",
        string entryPointType = "")
    {
        return new WriteWorkloadJson
        {
            BuildEngine = Substitute.For<IBuildEngine>(),
            OutputPath = outputPath,
            Schema = schema,
            Kind = kind,
            PackageId = "My.Package",
            EntryPointAssemblyPath = entryPointAssemblyPath,
            EntryPointType = entryPointType,
            InnerPackages = [],
            MinCliVersion = kind == "workload" ? "5.0.0" : string.Empty,
        };
    }

    private static ITaskItem CreateTaskItem(string itemSpec, string runtimeIdentifier)
    {
        ITaskItem item = Substitute.For<ITaskItem>();
        item.ItemSpec.Returns(itemSpec);
        item.GetMetadata("RuntimeIdentifier").Returns(runtimeIdentifier);
        return item;
    }

    private static JsonDocument ParseOutput(string path)
    {
        string json = File.ReadAllText(path);
        return JsonDocument.Parse(json);
    }
}
