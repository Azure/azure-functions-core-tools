// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.DotNet.Tests;

public sealed class DotNetTemplateTests : IAsyncLifetime
{
    private const string CSharp = "C#";
    private const string FSharp = "F#";

    private readonly TemplateTestHost _host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData("func-proj", "func-proj")]
    [InlineData("csharp", "fsharp")]
    public async Task Project_Discovery_ExposesDistinctLanguageVariants(string csharpShortName, string fsharpShortName)
    {
        ITemplateInfo csharp = await GetTemplateAsync(csharpShortName, "project", CSharp);
        ITemplateInfo fsharp = await GetTemplateAsync(fsharpShortName, "project", FSharp);

        csharp.Identity.Should().Be("Azure.Functions.Cli.DotNet.Project.CSharp");
        fsharp.Identity.Should().Be("Azure.Functions.Cli.DotNet.Project.FSharp");
        csharp.GroupIdentity.Should().NotBeNullOrWhiteSpace().And.Be(fsharp.GroupIdentity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Project_Options_GenerateConsistentStandaloneProject(bool noHttp, bool noTelemetry)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project");
        Dictionary<string, string?> parameters = [];
        if (noHttp)
        {
            parameters["NoHttp"] = "true";
        }

        if (noTelemetry)
        {
            parameters["NoTelemetry"] = "true";
        }

        ITemplateCreationResult result = await GenerateAsync(template, "Sample.App", parameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        result.CreationResult!.PrimaryOutputs.Select(output => output.Path).Should().Equal("Sample.App.csproj");
        IPostAction restore = result.CreationResult.PostActions.Should().ContainSingle().Subject;
        restore.ActionId.Should().Be(new Guid("210D431B-A78B-4D2F-B762-4ED3E3EA9025"));
        restore.ContinueOnError.Should().BeFalse();
        restore.ManualInstructions.Should().Contain("dotnet restore");
        using var restoreFiles = JsonDocument.Parse(restore.Args["files"]);
        restoreFiles.RootElement.EnumerateArray().Select(file => file.GetString()).Should().Equal("*.csproj");
        result.CreationEffects.Should().BeAssignableTo<ICreationEffects2>().Which.FileChanges
            .Should().Contain(change => change.SourceRelativePath.EndsWith("FunctionsProject.csproj", StringComparison.Ordinal)
                && change.TargetRelativePath.EndsWith("Sample.App.csproj", StringComparison.Ordinal));
        string output = result.OutputBaseDirectory!;
        var project = XDocument.Load(Path.Combine(output, "Sample.App.csproj"));
        project.Root!.Element("PropertyGroup")!.Element("TargetFramework")!.Value.Should().Be("net10.0");
        string[] references = [.. project.Descendants("PackageReference").Select(item => item.Attribute("Include")!.Value)];
        references.Should().Contain("Microsoft.Azure.Functions.Worker");
        references.Should().NotContain("Microsoft.Azure.Functions.Worker.Sdk");
        references.Contains("Microsoft.Azure.Functions.Worker.Extensions.Http.AspNetCore").Should().Be(!noHttp);
        references.Contains("Microsoft.Azure.Functions.Worker.OpenTelemetry").Should().Be(!noTelemetry);
        references.Contains("Azure.Monitor.OpenTelemetry.Exporter").Should().Be(!noTelemetry);
        project.Descendants("FrameworkReference").Should().BeEmpty();
        File.Exists(Path.Combine(output, "HelloWorld.cs")).Should().Be(!noHttp);

        string program = File.ReadAllText(Path.Combine(output, "Program.cs"));
        program.Contains("ConfigureFunctionsWebApplication").Should().Be(!noHttp);
        program.Contains("UseFunctionsWorkerDefaults").Should().Be(!noTelemetry);
        program.Contains("UseAzureMonitorExporter").Should().Be(!noTelemetry);
        program.Contains("APPLICATIONINSIGHTS_CONNECTION_STRING").Should().Be(!noTelemetry);
        if (!noHttp)
        {
            File.ReadAllText(Path.Combine(output, "HelloWorld.cs")).Should().ContainAll("namespace Sample.App;", "Hello, world!");
        }

        using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("version").GetString().Should().Be("2.0");
        host.RootElement.TryGetProperty("telemetryMode", out JsonElement mode).Should().Be(!noTelemetry);
        if (!noTelemetry)
        {
            mode.GetString().Should().Be("OpenTelemetry");
        }

        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "local.settings.json")));
        JsonElement values = settings.RootElement.GetProperty("Values");
        values.GetProperty("AzureWebJobsStorage").GetString().Should().Be("UseDevelopmentStorage=true");
        values.TryGetProperty("FUNCTIONS_WORKER_RUNTIME", out _).Should().BeFalse();
        File.Exists(Path.Combine(output, ".gitignore")).Should().BeFalse();
        Directory.Exists(Path.Combine(output, "local-settings")).Should().BeFalse();
        Directory.Exists(Path.Combine(output, ".template.config")).Should().BeFalse();
        foreach (string file in Directory.EnumerateFiles(output))
        {
            File.ReadAllText(file).Should().NotContainAny("#if", "#endif", "FunctionsProject", "NoHttp", "NoTelemetry");
        }
    }

    [Theory]
    [InlineData("csharp", "HelloWorld.cs", CSharp)]
    [InlineData("fsharp", "HelloWorld.fs", FSharp)]
    public async Task Project_DefaultExclusions_OmitBuildAndUserFiles(string languageDirectory, string functionFile, string language)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "content", "templates", languageDirectory, "project");
        string packageRoot = Path.Combine(_host.Root, "templates");
        string projectRoot = Path.Combine(packageRoot, "project");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(projectRoot, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        string[] excludedFiles =
        [
            Path.Combine("bin", "artifact.dll"),
            Path.Combine("obj", "generated.txt"),
            "settings.user",
            "packages.lock.json",
        ];
        foreach (string relativePath in excludedFiles)
        {
            string path = Path.Combine(projectRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "excluded");
        }

        await using var host = new TemplateTestHost(packageRoot);
        ITemplateInfo template = await host.GetTemplateAsync("func-proj", language, TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await host.InstantiateAsync(
            template, "Sample.App", new Dictionary<string, string?> { ["NoHttp"] = "true" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        foreach (string relativePath in excludedFiles)
        {
            File.Exists(Path.Combine(result.OutputBaseDirectory!, relativePath)).Should().BeFalse();
        }

        Directory.Exists(Path.Combine(result.OutputBaseDirectory!, ".template.config")).Should().BeFalse();
        File.Exists(Path.Combine(result.OutputBaseDirectory!, functionFile)).Should().BeFalse();
    }

    [Theory]
    [InlineData("4-cs1", "_4_cs1")]
    [InlineData("Contoso.4-App", "Contoso._4_App")]
    public async Task CSharpProject_Name_SanitizesRootNamespaceWithoutRenamingProject(string name, string expectedNamespace)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project", CSharp);

        ITemplateCreationResult result = await GenerateAsync(template, name, []);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        result.CreationResult!.PrimaryOutputs.Select(output => output.Path).Should().Equal($"{name}.csproj");
        string output = result.OutputBaseDirectory!;
        var project = XDocument.Load(Path.Combine(output, $"{name}.csproj"));
        project.Descendants("RootNamespace").Single().Value.Should().Be(expectedNamespace);
        File.ReadAllText(Path.Combine(output, "HelloWorld.cs")).Should().Contain($"namespace {expectedNamespace};");
    }

    [Theory]
    [InlineData("net11.0", CreationResultStatus.Success)]
    [InlineData("net9.0", CreationResultStatus.InvalidParamValues)]
    public async Task Project_Framework_ValidatesAndSubstitutesChoice(string framework, CreationResultStatus expectedStatus)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project");

        ITemplateCreationResult result = await GenerateAsync(template, "FrameworkApp", new() { ["Framework"] = framework });

        result.Status.Should().Be(expectedStatus, result.ErrorMessage);
        if (expectedStatus == CreationResultStatus.Success)
        {
            var project = XDocument.Load(Path.Combine(result.OutputBaseDirectory!, "FrameworkApp.csproj"));
            project.Descendants("TargetFramework").Single().Value.Should().Be(framework);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FSharpProject_Options_GenerateConsistentStandaloneProject(bool noHttp, bool noTelemetry)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project", FSharp);
        Dictionary<string, string?> parameters = [];
        if (noHttp)
        {
            parameters["NoHttp"] = "true";
        }

        if (noTelemetry)
        {
            parameters["NoTelemetry"] = "true";
        }

        ITemplateCreationResult result = await GenerateAsync(template, "Sample.App", parameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        result.CreationResult!.PrimaryOutputs.Select(output => output.Path).Should().Equal("Sample.App.fsproj");
        IPostAction restore = result.CreationResult.PostActions.Should().ContainSingle().Subject;
        restore.ActionId.Should().Be(new Guid("210D431B-A78B-4D2F-B762-4ED3E3EA9025"));
        restore.ContinueOnError.Should().BeFalse();
        restore.ManualInstructions.Should().Contain("dotnet restore");
        using var restoreFiles = JsonDocument.Parse(restore.Args["files"]);
        restoreFiles.RootElement.EnumerateArray().Select(file => file.GetString()).Should().Equal("*.fsproj");

        string output = result.OutputBaseDirectory!;
        var project = XDocument.Load(Path.Combine(output, "Sample.App.fsproj"));
        project.Root!.Attribute("Sdk")!.Value.Should().Be("Microsoft.NET.Sdk");
        project.Descendants("TargetFramework").Single().Value.Should().Be("net10.0");
        project.Descendants("OutputType").Single().Value.Should().Be("Exe");
        project.Descendants("AzureFunctionsVersion").Single().Value.Should().Be("v4");
        string[] compileFiles = [.. project.Descendants("Compile").Select(item => item.Attribute("Include")!.Value)];
        compileFiles.Should().Equal(noHttp ? ["Program.fs"] : ["HelloWorld.fs", "Program.fs"]);
        string[] references = [.. project.Descendants("PackageReference").Select(item => item.Attribute("Include")!.Value)];
        references.Should().Contain("Microsoft.Azure.Functions.Worker").And.Contain("Microsoft.Azure.Functions.Worker.Sdk");
        references.Contains("Microsoft.Azure.Functions.Worker.Extensions.Http.AspNetCore").Should().Be(!noHttp);
        references.Contains("Microsoft.Azure.Functions.Worker.OpenTelemetry").Should().Be(!noTelemetry);
        references.Contains("Azure.Monitor.OpenTelemetry.Exporter").Should().Be(!noTelemetry);
        project.Descendants("FrameworkReference").Should().BeEmpty();
        File.Exists(Path.Combine(output, "HelloWorld.fs")).Should().Be(!noHttp);
        if (!noHttp)
        {
            File.ReadAllText(Path.Combine(output, "HelloWorld.fs")).Should()
                .ContainAll("namespace ``Sample``.``App``", "[<Function(\"HelloWorld\")>]", "HttpTrigger(", "Hello, world!");
        }

        string program = File.ReadAllText(Path.Combine(output, "Program.fs"));
        program.Should().Contain("module ``Sample``.``App``.Program");
        program.Contains("ConfigureFunctionsWebApplication").Should().Be(!noHttp);
        program.Contains("UseFunctionsWorkerDefaults").Should().Be(!noTelemetry);
        program.Contains("UseAzureMonitorExporter").Should().Be(!noTelemetry);
        program.Contains("APPLICATIONINSIGHTS_CONNECTION_STRING").Should().Be(!noTelemetry);

        using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("version").GetString().Should().Be("2.0");
        host.RootElement.TryGetProperty("telemetryMode", out JsonElement mode).Should().Be(!noTelemetry);
        if (!noTelemetry)
        {
            mode.GetString().Should().Be("OpenTelemetry");
        }

        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "local.settings.json")));
        JsonElement values = settings.RootElement.GetProperty("Values");
        values.GetProperty("AzureWebJobsStorage").GetString().Should().Be("UseDevelopmentStorage=true");
        values.TryGetProperty("FUNCTIONS_WORKER_RUNTIME", out _).Should().BeFalse();
        Directory.Exists(Path.Combine(output, ".template.config")).Should().BeFalse();
        foreach (string file in Directory.EnumerateFiles(output))
        {
            File.ReadAllText(file).Should().NotContainAny("#if", "#endif", "FunctionsProject", "TemplateNamespace", "NoHttp", "NoTelemetry");
        }
    }

    [Theory]
    [InlineData("type", "``type``")]
    [InlineData("Sample.type", "``Sample``.``type``")]
    [InlineData("123.my-app", "``_123``.``my_app``")]
    [InlineData("Sample..type", "``Sample``.``type``")]
    public async Task FSharpProject_Name_ProducesValidNamespaceSegments(string name, string expectedNamespace)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project", FSharp);

        ITemplateCreationResult result = await GenerateAsync(template, name, []);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        File.ReadAllText(Path.Combine(output, "HelloWorld.fs")).Should().Contain($"namespace {expectedNamespace}");
        File.ReadAllText(Path.Combine(output, "Program.fs")).Should().Contain($"module {expectedNamespace}.Program");
        File.Exists(Path.Combine(output, $"{name}.fsproj")).Should().BeTrue();
    }

    [Theory]
    [InlineData("net10.0", CreationResultStatus.Success)]
    [InlineData("NET10.0", CreationResultStatus.Success)]
    [InlineData("net11.0", CreationResultStatus.InvalidParamValues)]
    [InlineData("net9.0", CreationResultStatus.InvalidParamValues)]
    public async Task FSharpProject_Framework_ValidatesSupportedChoice(string framework, CreationResultStatus expectedStatus)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project", FSharp);

        ITemplateCreationResult result = await GenerateAsync(template, "FrameworkApp", new() { ["Framework"] = framework });

        result.Status.Should().Be(expectedStatus, result.ErrorMessage);
        if (expectedStatus == CreationResultStatus.Success)
        {
            var project = XDocument.Load(Path.Combine(result.OutputBaseDirectory!, "FrameworkApp.fsproj"));
            project.Descendants("TargetFramework").Single().Value.Should().Be("net10.0");
        }
    }

    [Theory(Explicit = true)]
    [Trait("Category", "Integration")]
    [InlineData("Sample.App", "net10.0")]
    [InlineData("Sample.App", "net11.0")]
    [InlineData("4-cs1", "net10.0")]
    public async Task CSharpProject_Publish_WithHttp_IncludesAspNetCoreFramework(string name, string framework)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project", CSharp);
        ITemplateCreationResult result = await GenerateAsync(template, name, new() { ["Framework"] = framework });
        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);

        string output = result.OutputBaseDirectory!;
        await PublishAsync(output, $"{name}.csproj");

        string publishOutput = Path.Combine(output, "bin", "Release", framework, "publish");
        AssertAspNetCoreFramework(publishOutput, name);
    }

    [Theory(Explicit = true)]
    [Trait("Category", "Integration")]
    [InlineData("Sample.App", "Sample.App", false, false)]
    [InlineData("Sample.App", "Sample.App", true, false)]
    [InlineData("Sample.App", "Sample.App", false, true)]
    [InlineData("Sample.App", "Sample.App", true, true)]
    [InlineData("type", "type", false, false)]
    [InlineData("Sample.type", "Sample.type", false, false)]
    [InlineData("123.my-app", "_123.my_app", false, true)]
    [InlineData("Sample..type", "Sample.type", false, true)]
    public async Task FSharpProject_Publish_GeneratesFunctionMetadata(
        string name, string expectedNamespace, bool noHttp, bool noTelemetry)
    {
        ITemplateInfo template = await GetTemplateAsync("func-proj", "project", FSharp);
        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, name,
            new Dictionary<string, string?>
            {
                ["NoHttp"] = noHttp ? "true" : "false",
                ["NoTelemetry"] = noTelemetry ? "true" : "false",
            },
            cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);

        string output = result.OutputBaseDirectory!;
        await PublishAsync(output, $"{name}.fsproj");

        string buildOutput = Path.Combine(output, "bin", "Release", "net10.0");
        File.Exists(Path.Combine(buildOutput, "host.json")).Should().BeTrue();
        File.Exists(Path.Combine(buildOutput, "local.settings.json")).Should().BeTrue();
        string publishOutput = Path.Combine(buildOutput, "publish");
        File.Exists(Path.Combine(publishOutput, "host.json")).Should().BeTrue();
        File.Exists(Path.Combine(publishOutput, "local.settings.json")).Should().BeFalse();
        using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(publishOutput, "functions.metadata")));
        JsonElement[] functions = [.. metadata.RootElement.EnumerateArray()];
        if (noHttp)
        {
            functions.Should().BeEmpty();
        }
        else
        {
            AssertAspNetCoreFramework(publishOutput, name);
            JsonElement function = functions.Should().ContainSingle().Subject;
            function.GetProperty("name").GetString().Should().Be("HelloWorld");
            function.GetProperty("entryPoint").GetString().Should().Be($"{expectedNamespace}.HelloWorld.Run");
            JsonElement trigger = function.GetProperty("bindings").EnumerateArray()
                .Single(binding => binding.GetProperty("type").GetString() == "httpTrigger");
            trigger.GetProperty("authLevel").GetString().Should().Be("Function");
            trigger.GetProperty("methods").EnumerateArray().Select(method => method.GetString()).Should().Equal("get", "post");
        }
    }

    [Theory]
    [InlineData("httptrigger")]
    [InlineData("timertrigger")]
    [InlineData("queuetrigger")]
    [InlineData("eventgridtrigger")]
    [InlineData("eventgridblobtrigger")]
    [InlineData("servicebusqueuetrigger")]
    [InlineData("servicebustopictrigger")]
    [InlineData("eventhubtrigger")]
    [InlineData("cosmosdbtrigger")]
    public async Task Item_Discovery_ExposesDistinctLanguageVariants(string shortName)
    {
        ITemplateInfo csharp = await GetTemplateAsync(shortName, "item", CSharp);
        ITemplateInfo fsharp = await GetTemplateAsync(shortName, "item", FSharp);

        fsharp.Identity.Should().NotBe(csharp.Identity);
        fsharp.GroupIdentity.Should().NotBeNullOrWhiteSpace().And.Be(csharp.GroupIdentity);
    }

    [Theory]
    [InlineData("httptrigger", "Microsoft.Azure.Functions.Worker.Extensions.Http.AspNetCore",
        "[<HttpTrigger(AuthorizationLevel.Function, \"get\", \"post\")>] _request: HttpRequest")]
    [InlineData("timertrigger", "Microsoft.Azure.Functions.Worker.Extensions.Timer", "[<TimerTrigger(\"0 */5 * * * *\")>] timer: TimerInfo")]
    [InlineData("queuetrigger", "Microsoft.Azure.Functions.Worker.Extensions.Storage.Queues",
        "[<QueueTrigger(\"myqueue-items\", Connection = \"AzureWebJobsStorage\")>] message: QueueMessage")]
    [InlineData("eventgridtrigger", "Microsoft.Azure.Functions.Worker.Extensions.EventGrid", "[<EventGridTrigger>] cloudEvent: CloudEvent")]
    [InlineData("eventgridblobtrigger", "Microsoft.Azure.Functions.Worker.Extensions.Storage.Blobs",
        "[<BlobTrigger(\"samples-workitems/{name}\", Source = BlobTriggerSource.EventGrid, Connection = \"AzureWebJobsStorage\")>] stream: Stream")]
    [InlineData("servicebusqueuetrigger", "Microsoft.Azure.Functions.Worker.Extensions.ServiceBus", null)]
    [InlineData("servicebustopictrigger", "Microsoft.Azure.Functions.Worker.Extensions.ServiceBus", null)]
    [InlineData("eventhubtrigger", "Microsoft.Azure.Functions.Worker.Extensions.EventHubs", null)]
    [InlineData("cosmosdbtrigger", "Microsoft.Azure.Functions.Worker.Extensions.CosmosDB", null)]
    public async Task FSharpItem_Generation_ReplacesNameAndNamespaceAndDeclaresPackageAction(string shortName, string package, string? trigger)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, "item", FSharp);

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", new() { ["namespace"] = "Example.Functions" });

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        result.CreationResult!.PrimaryOutputs.Select(output => output.Path).Should().Equal("MyFunction.fs");
        string source = File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "MyFunction.fs"));
        source.Should().ContainAll("namespace ``Example``.``Functions``", "type ``MyFunction``", "[<Function(\"MyFunction\")>]");
        if (trigger is not null)
        {
            source.Should().Contain(trigger);
        }

        source.Should().NotContainAny(
            "TemplateNamespace", "HttpFunction", "TimerFunction", "QueueFunction", "EventGridFunction", "EventGridBlobFunction", "ConnectionValue",
            "QueueNameValue", "PathValue");
        if (shortName == "httptrigger")
        {
            source.Should().ContainAll("HttpRequest", "IActionResult", "Hello, world!");
        }
        else if (shortName == "timertrigger")
        {
            source.Should().ContainAll("[<TimerTrigger(\"0 */5 * * * *\")>]", "ILogger<``MyFunction``>", "{NextOccurrence}");
        }

        source.Should().NotContainAny("ConnectionValue", "NameValue", "ServiceBusQueueFunction", "ServiceBusTopicFunction", "EventHubFunction", "CosmosDBFunction");
        IPostAction[] actions = [.. result.CreationResult.PostActions];
        actions.Should().HaveCount(2);
        IPostAction packageAction = actions.Single(action => action.ActionId == new Guid("B17581D1-C5C9-4489-8F0A-004BE667B814"));
        packageAction.Args["referenceType"].Should().Be("package");
        packageAction.Args["reference"].Should().Be(package);
        packageAction.Args["projectFileExtensions"].Should().Be(".fsproj");
        packageAction.Args["version"].Should().NotBeNullOrWhiteSpace();
        packageAction.ManualInstructions.Should().Contain(package).And.Contain(packageAction.Args["version"]).And.NotContain("Compile");
        packageAction.ContinueOnError.Should().BeFalse();
        IPostAction instructionAction = actions.Single(action => action.ActionId == new Guid("AC1156F7-BB77-4DB8-B28F-24EEBCCA1E5C"));
        instructionAction.ManualInstructions.Should().Contain("<Compile Include=\"MyFunction.fs\" />")
            .And.Contain("before the file with the entry point (Program.fs)")
            .And.NotContain(package);
        if (shortName == "eventgridblobtrigger")
        {
            actions.Should().Equal(instructionAction, packageAction);
            instructionAction.ManualInstructions.Should().Contain("Microsoft.Azure.Functions.Worker.BlobStorageExtensionStartup().Configure(builder)")
                .And.Contain("immediately below let builder = FunctionsApplication.CreateBuilder(args), with the same indentation");
        }
    }

    [Theory]
    [InlineData("httptrigger", null, "``Company``.``Function``")]
    [InlineData("timertrigger", null, "``Company``.``Function``")]
    [InlineData("httptrigger", "Sample.type", "``Sample``.``type``")]
    [InlineData("timertrigger", "Sample.type", "``Sample``.``type``")]
    [InlineData("httptrigger", "123.my-app", "``_123``.``my_app``")]
    [InlineData("timertrigger", "123.my-app", "``_123``.``my_app``")]
    [InlineData("httptrigger", "Sample..type", "``Sample``.``type``")]
    [InlineData("timertrigger", "Sample..type", "``Sample``.``type``")]
    [InlineData("queuetrigger", "123.my-app", "``_123``.``my_app``")]
    [InlineData("eventgridtrigger", "123.my-app", "``_123``.``my_app``")]
    [InlineData("eventgridblobtrigger", "123.my-app", "``_123``.``my_app``")]
    [InlineData("servicebusqueuetrigger", "Sample.type", "``Sample``.``type``")]
    [InlineData("servicebustopictrigger", "Sample.type", "``Sample``.``type``")]
    [InlineData("eventhubtrigger", "123.my-app", "``_123``.``my_app``")]
    [InlineData("cosmosdbtrigger", "Sample..type", "``Sample``.``type``")]
    public async Task FSharpItem_Namespace_EscapesSegments(string shortName, string? namespaceValue, string expectedNamespace)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, "item", FSharp);
        Dictionary<string, string?> parameters = [];
        if (namespaceValue is not null)
        {
            parameters["namespace"] = namespaceValue;
        }

        ITemplateCreationResult result = await GenerateAsync(template, "type", parameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "type.fs"));
        source.Should().ContainAll($"namespace {expectedNamespace}", "type ``type``", "[<Function(\"type\")>]");
    }

    [Theory]
    [InlineData(null, "Function")]
    [InlineData("anonymous", "Anonymous")]
    [InlineData("function", "Function")]
    [InlineData("admin", "Admin")]
    [InlineData("AnOnYmOuS", "Anonymous")]
    [InlineData("invalid", null)]
    [InlineData(" ", null)]
    public async Task FSharpHttpTrigger_AuthorizationLevel_ValidatesAndSubstitutesChoice(string? authLevel, string? expected)
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger", "item", FSharp);
        Dictionary<string, string?> parameters = [];
        if (authLevel is not null)
        {
            parameters["AuthorizationLevel"] = authLevel;
        }

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", parameters);

        if (expected is null)
        {
            result.Status.Should().Be(CreationResultStatus.InvalidParamValues);
            File.Exists(Path.Combine(_host.OutputDirectory, "MyFunction.fs")).Should().BeFalse();
        }
        else
        {
            result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
            File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "MyFunction.fs"))
                .Should().Contain($"[<HttpTrigger(AuthorizationLevel.{expected}, \"get\", \"post\")>]");
        }
    }

    [Theory(Explicit = true)]
    [Trait("Category", "Integration")]
    [InlineData("Sample.type", "Sample.type", false)]
    [InlineData("123.my-app", "_123.my_app", false)]
    [InlineData("Sample.type", "Sample.type", true)]
    public async Task FSharpItems_Publish_GeneratesTriggerMetadata(string namespaceValue, string expectedNamespace, bool noHttp)
    {
        ITemplateInfo projectTemplate = await GetTemplateAsync("func-proj", "project", FSharp);
        ITemplateCreationResult projectResult = await GenerateAsync(projectTemplate, "Sample.App", new() { ["NoTelemetry"] = "true", ["NoHttp"] = noHttp ? "true" : "false" });
        projectResult.Status.Should().Be(CreationResultStatus.Success, projectResult.ErrorMessage);
        string output = projectResult.OutputBaseDirectory!;
        string projectPath = Path.Combine(output, "Sample.App.fsproj");
        var project = XDocument.Load(projectPath);
        foreach ((string shortName, string name) in new[]
        {
            ("httptrigger", "type"), ("timertrigger", "MyTimer"), ("queuetrigger", "MyQueue"), ("eventgridtrigger", "MyEventGrid"),
            ("eventgridblobtrigger", "MyBlob"),
            ("servicebusqueuetrigger", "MyServiceBusQueue"), ("servicebustopictrigger", "MyTopic"), ("eventhubtrigger", "MyEvents"),
            ("cosmosdbtrigger", "MyCosmos"),
        })
        {
            if (noHttp && shortName == "httptrigger")
            {
                continue;
            }

            ITemplateInfo itemTemplate = await GetTemplateAsync(shortName, "item", FSharp);
            Dictionary<string, string?> parameters = new() { ["namespace"] = namespaceValue };
            if (shortName == "httptrigger")
            {
                parameters["AuthorizationLevel"] = "Anonymous";
            }

            ITemplateCreationResult itemResult = await GenerateAsync(itemTemplate, name, parameters);
            itemResult.Status.Should().Be(CreationResultStatus.Success, itemResult.ErrorMessage);
            IPostAction action = itemResult.CreationResult!.PostActions.Single(
                action => action.ActionId == new Guid("B17581D1-C5C9-4489-8F0A-004BE667B814"));
            project.Descendants("Compile").Single(item => item.Attribute("Include")!.Value == "Program.fs")
                .AddBeforeSelf(new XElement("Compile", new XAttribute("Include", $"{name}.fs")));
            if (!project.Descendants("PackageReference").Any(item => item.Attribute("Include")!.Value == action.Args["reference"]))
            {
                project.Root!.Add(new XElement("ItemGroup", new XElement(
                    "PackageReference", new XAttribute("Include", action.Args["reference"]), new XAttribute("Version", action.Args["version"]))));
            }
        }

        project.Save(projectPath);
        string programPath = Path.Combine(output, "Program.fs");
        string createBuilder = "let builder = FunctionsApplication.CreateBuilder(args)";
        string program = File.ReadAllText(programPath);
        program.Should().Contain(createBuilder);
        File.WriteAllText(programPath, program.Replace(createBuilder, createBuilder + "\n    Microsoft.Azure.Functions.Worker.BlobStorageExtensionStartup().Configure(builder)"));

        await PublishAsync(output, "Sample.App.fsproj");

        string publishOutput = Path.Combine(output, "bin", "Release", "net10.0", "publish");
        using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(publishOutput, "functions.metadata")));
        JsonElement[] functions = [.. metadata.RootElement.EnumerateArray()];
        if (!noHttp)
        {
            JsonElement http = functions.Single(function => function.GetProperty("name").GetString() == "type");
            http.GetProperty("entryPoint").GetString().Should().Be($"{expectedNamespace}.type.Run");
            JsonElement httpTrigger = http.GetProperty("bindings").EnumerateArray()
                .Single(binding => binding.GetProperty("type").GetString() == "httpTrigger");
            httpTrigger.GetProperty("authLevel").GetString().Should().Be("Anonymous");
            httpTrigger.GetProperty("methods").EnumerateArray().Select(method => method.GetString()).Should().Equal("get", "post");
        }
        JsonElement timer = functions.Single(function => function.GetProperty("name").GetString() == "MyTimer");
        timer.GetProperty("entryPoint").GetString().Should().Be($"{expectedNamespace}.MyTimer.Run");
        JsonElement timerTrigger = timer.GetProperty("bindings").EnumerateArray()
            .Single(binding => binding.GetProperty("type").GetString() == "timerTrigger");
        timerTrigger.GetProperty("schedule").GetString().Should().Be("0 */5 * * * *");
        foreach ((string name, string triggerType, string? property, string? expected) in new (string, string, string?, string?)[]
        {
            ("MyQueue", "queueTrigger", null, null),
            ("MyEventGrid", "eventGridTrigger", null, null),
            ("MyBlob", "blobTrigger", null, null),
            ("MyServiceBusQueue", "serviceBusTrigger", "queueName", "myqueue"),
            ("MyTopic", "serviceBusTrigger", "topicName", "mytopic"),
            ("MyEvents", "eventHubTrigger", "eventHubName", "samples-workitems"),
            ("MyCosmos", "cosmosDBTrigger", "databaseName", "databaseName"),
        })
        {
            JsonElement function = functions.Single(function => function.GetProperty("name").GetString() == name);
            function.GetProperty("entryPoint").GetString().Should().Be($"{expectedNamespace}.{name}.Run");
            JsonElement trigger = function.GetProperty("bindings").EnumerateArray()
                .Single(binding => binding.GetProperty("type").GetString() == triggerType);
            if (property is not null)
            {
                trigger.GetProperty(property).GetString().Should().Be(expected);
            }
        }
    }

    [Theory]
    [InlineData("servicebusqueuetrigger", "[<ServiceBusTrigger(\"myqueue\", Connection = \"ServiceBusConnection\")>] message: ServiceBusReceivedMessage", "[<ServiceBusTrigger(\"custom-queue\", Connection = \"CustomConnection\")>]", "ServiceBusConnection", "__fullyQualifiedNamespace")]
    [InlineData("servicebustopictrigger", "[<ServiceBusTrigger(\"mytopic\", \"mysubscription\", Connection = \"ServiceBusConnection\")>] message: ServiceBusReceivedMessage", "[<ServiceBusTrigger(\"custom-topic\", \"custom-subscription\", Connection = \"CustomConnection\")>]", "ServiceBusConnection", "__fullyQualifiedNamespace")]
    [InlineData("eventhubtrigger", "[<EventHubTrigger(\"samples-workitems\", Connection = \"EventHubConnection\")>] events: EventData[]", "[<EventHubTrigger(\"custom-hub\", Connection = \"CustomConnection\")>]", "EventHubConnection", "__fullyQualifiedNamespace")]
    [InlineData("cosmosdbtrigger", "[<CosmosDBTrigger(\"databaseName\", \"containerName\", Connection = \"CosmosDBConnection\", LeaseContainerName = \"leases\", CreateLeaseContainerIfNotExists = true)>] documents: IReadOnlyList<``DefaultFunctionDocument``>", "[<CosmosDBTrigger(\"custom-database\", \"custom-container\", Connection = \"CustomConnection\",", "CosmosDBConnection", "__accountEndpoint")]
    public async Task FSharpItem_BindingParameters_GenerateDefaultAndCustomBindings(string shortName, string defaultBinding, string customBinding, string defaultConnection, string identitySuffix)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, "item", FSharp);
        ITemplateCreationResult defaultResult = await GenerateAsync(template, "DefaultFunction", []);
        defaultResult.Status.Should().Be(CreationResultStatus.Success, defaultResult.ErrorMessage);
        File.ReadAllText(Path.Combine(defaultResult.OutputBaseDirectory!, "DefaultFunction.fs")).Should().Contain(defaultBinding);
        ConnectionInstructions(defaultResult).Should().ContainAll($"set {defaultConnection}{identitySuffix} to ", $"or {defaultConnection} to a connection string").And.NotContain("ConnectionValue");
        Dictionary<string, string?> parameters = new()
        {
            ["Connection"] = "CustomConnection",
            ["QueueName"] = "custom-queue",
            ["TopicName"] = "custom-topic",
            ["SubscriptionName"] = "custom-subscription",
            ["EventHubName"] = "custom-hub",
            ["DatabaseName"] = "custom-database",
            ["ContainerName"] = "custom-container",
        };
        Dictionary<string, string?> bindingParameters = [];
        foreach (KeyValuePair<string, string?> parameter in parameters)
        {
            if (template.ParameterDefinitions.ContainsKey(parameter.Key))
            {
                bindingParameters.Add(parameter.Key, parameter.Value);
            }
        }

        ITemplateCreationResult result = await GenerateAsync(template, "CustomFunction", bindingParameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "CustomFunction.fs")).Should().Contain(customBinding);
        ConnectionInstructions(result).Should().ContainAll($"set CustomConnection{identitySuffix} to ", "or CustomConnection to a connection string").And.NotContain(defaultConnection);
        template.HostConfigPlace.Should().EndWith("func.host.json");
    }

    private static string ConnectionInstructions(ITemplateCreationResult result) => result.CreationResult!.PostActions.Single(action => action.ActionId == new Guid("AC1156F7-BB77-4DB8-B28F-24EEBCCA1E5C")).ManualInstructions!;

    [Theory]
    [InlineData("httptrigger", "Microsoft.Azure.Functions.Worker.Extensions.Http.AspNetCore",
        "[HttpTrigger(AuthorizationLevel.Function, \"get\", \"post\")] HttpRequest request")]
    [InlineData("timertrigger", "Microsoft.Azure.Functions.Worker.Extensions.Timer", "[TimerTrigger(\"0 */5 * * * *\")]")]
    [InlineData("blobtrigger", "Microsoft.Azure.Functions.Worker.Extensions.Storage.Blobs",
        "[BlobTrigger(\"samples-workitems/{name}\", Connection = \"AzureWebJobsStorage\")] Stream stream")]
    [InlineData("eventgridblobtrigger", "Microsoft.Azure.Functions.Worker.Extensions.Storage.Blobs",
        "[BlobTrigger(\"samples-workitems/{name}\", Source = BlobTriggerSource.EventGrid, Connection = \"AzureWebJobsStorage\")] Stream stream")]
    [InlineData("queuetrigger", "Microsoft.Azure.Functions.Worker.Extensions.Storage.Queues",
        "[QueueTrigger(\"myqueue-items\", Connection = \"AzureWebJobsStorage\")] QueueMessage message")]
    [InlineData("eventgridtrigger", "Microsoft.Azure.Functions.Worker.Extensions.EventGrid", "[EventGridTrigger] CloudEvent cloudEvent")]
    [InlineData("eventhubtrigger", "Microsoft.Azure.Functions.Worker.Extensions.EventHubs",
        "[EventHubTrigger(\"samples-workitems\", Connection = \"EventHubConnection\")] EventData[] events")]
    [InlineData("servicebusqueuetrigger", "Microsoft.Azure.Functions.Worker.Extensions.ServiceBus",
        "[ServiceBusTrigger(\"myqueue\", Connection = \"ServiceBusConnection\")] ServiceBusReceivedMessage message")]
    [InlineData("servicebustopictrigger", "Microsoft.Azure.Functions.Worker.Extensions.ServiceBus",
        "[ServiceBusTrigger(\"mytopic\", \"mysubscription\", Connection = \"ServiceBusConnection\")] ServiceBusReceivedMessage message")]
    [InlineData("cosmosdbtrigger", "Microsoft.Azure.Functions.Worker.Extensions.CosmosDB",
        "databaseName: \"databaseName\",\n            containerName: \"containerName\",\n            Connection = \"CosmosDBConnection\",")]
    public async Task Item_Generation_ReplacesNameAndNamespaceAndDeclaresPackageAction(string shortName, string package, string trigger)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, "item");

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", new() { ["namespace"] = "Example.Functions" });

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "MyFunction.cs")).ReplaceLineEndings("\n");
        source.Should().ContainAll("namespace Example.Functions;", "public sealed class MyFunction", "[Function(nameof(MyFunction))]", trigger);
        source.Should().NotContainAny("FunctionNamespace", "ConnectionValue", "PathValue", "NameValue");

        IPostAction action = result.CreationResult!.PostActions.Should().ContainSingle().Subject;
        action.ActionId.Should().Be(new Guid("B17581D1-C5C9-4489-8F0A-004BE667B814"));
        action.Args["referenceType"].Should().Be("package");
        action.Args["reference"].Should().Be(package);
        action.Args["projectFileExtensions"].Should().Be(".csproj");
        action.Args["version"].Should().NotBeNullOrWhiteSpace();
        action.ManualInstructions.Should().Contain(package);
        action.ContinueOnError.Should().BeFalse();
    }

    [Theory]
    [InlineData(null, "Function")]
    [InlineData("anonymous", "Anonymous")]
    [InlineData("function", "Function")]
    [InlineData("admin", "Admin")]
    [InlineData("AnOnYmOuS", "Anonymous")]
    public async Task HttpTrigger_AuthorizationLevel_GeneratesSelectedLevel(string? authLevel, string expected)
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger", "item");
        Dictionary<string, string?> parameters = new() { ["namespace"] = "Example.Functions" };
        if (authLevel is not null)
        {
            parameters["AuthorizationLevel"] = authLevel;
        }

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", parameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "MyFunction.cs"));
        source.Should().ContainAll(
            "using Microsoft.Azure.Functions.Worker;",
            "namespace Example.Functions;",
            "public sealed class MyFunction",
            "[Function(nameof(MyFunction))]",
            $"[HttpTrigger(AuthorizationLevel.{expected}, \"get\", \"post\")]");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("invalid")]
    [InlineData("System")]
    public async Task HttpTrigger_AuthorizationLevel_RejectsUnsupportedLevel(string? authLevel)
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger", "item");

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", new() { ["AuthorizationLevel"] = authLevel });

        result.Status.Should().Be(CreationResultStatus.InvalidParamValues);
        File.Exists(Path.Combine(_host.OutputDirectory, "MyFunction.cs")).Should().BeFalse();
    }

    [Theory]
    [InlineData(CSharp, "csharp")]
    [InlineData(FSharp, "fsharp")]
    public async Task HttpTrigger_AuthorizationLevel_DeclaresHostAliases(string language, string languageDirectory)
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger", "item", language);

        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(
            AppContext.BaseDirectory, "content", "templates", languageDirectory, "httptrigger", ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        JsonElement symbol = host.RootElement.GetProperty("symbolInfo").GetProperty("AuthorizationLevel");
        symbol.GetProperty("longName").GetString().Should().Be("auth-level");
        symbol.GetProperty("shortName").GetString().Should().Be("a");
    }

    [Theory]
    [InlineData("blobtrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("blobtrigger", "Path", "path", "[BlobTrigger(\"MySetting/{name}\"")]
    [InlineData("eventgridblobtrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("eventgridblobtrigger", "Path", "path", "[BlobTrigger(\"MySetting/{name}\"")]
    [InlineData("queuetrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("queuetrigger", "QueueName", "queue-name", "[QueueTrigger(\"MySetting\"")]
    [InlineData("eventhubtrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("eventhubtrigger", "EventHubName", "event-hub-name", "[EventHubTrigger(\"MySetting\"")]
    [InlineData("servicebusqueuetrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("servicebusqueuetrigger", "QueueName", "queue-name", "[ServiceBusTrigger(\"MySetting\"")]
    [InlineData("servicebustopictrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("servicebustopictrigger", "TopicName", "topic-name", "[ServiceBusTrigger(\"MySetting\", \"mysubscription\"")]
    [InlineData("servicebustopictrigger", "SubscriptionName", "subscription-name", "[ServiceBusTrigger(\"mytopic\", \"MySetting\"")]
    [InlineData("cosmosdbtrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("cosmosdbtrigger", "DatabaseName", "database-name", "databaseName: \"MySetting\"")]
    [InlineData("cosmosdbtrigger", "ContainerName", "container-name", "containerName: \"MySetting\"")]
    public async Task Item_BindingParameter_SubstitutesValueAndDeclaresHostAlias(string shortName, string symbol, string longName, string expected)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, "item");

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", new() { [symbol] = "MySetting" });

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "MyFunction.cs")).Should().Contain(expected);
        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "content", "templates", "csharp", shortName, ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        host.RootElement.GetProperty("symbolInfo").GetProperty(symbol).GetProperty("longName").GetString().Should().Be(longName);
    }

    [Theory]
    [InlineData("queuetrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("queuetrigger", "QueueName", "queue-name", "[<QueueTrigger(\"MySetting\"")]
    [InlineData("eventgridblobtrigger", "Connection", "connection", "Connection = \"MySetting\"")]
    [InlineData("eventgridblobtrigger", "Path", "path", "[<BlobTrigger(\"MySetting/{name}\"")]
    public async Task FSharpItem_BindingParameter_SubstitutesValueAndDeclaresHostAlias(string shortName, string symbol, string longName, string expected)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName, "item", FSharp);

        ITemplateCreationResult result = await GenerateAsync(template, "MyFunction", new() { [symbol] = "MySetting" });

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "MyFunction.fs")).Should().Contain(expected);
        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "content", "templates", "fsharp", shortName, ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        host.RootElement.GetProperty("symbolInfo").GetProperty(symbol).GetProperty("longName").GetString().Should().Be(longName);
    }

    private Task PublishAsync(string output, string projectFile)
        => RunDotnetAsync(output, "publish", projectFile, "--configuration", "Release", "--nologo", "-warnaserror");

    private async Task<string> RunDotnetAsync(string workingDirectory, params string[] arguments)
    {
        ProcessStartInfo startInfo = new("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("The dotnet SDK could not be started.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> standardError = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        string output = await standardOutput;
        process.ExitCode.Should().Be(0, output + await standardError);
        return output;
    }

    private void AssertAspNetCoreFramework(string publishOutput, string name)
    {
        using var runtimeConfig = JsonDocument.Parse(File.ReadAllText(Path.Combine(publishOutput, $"{name}.runtimeconfig.json")));
        runtimeConfig.RootElement.GetProperty("runtimeOptions").GetProperty("frameworks").EnumerateArray()
            .Should().Contain(framework => framework.GetProperty("name").GetString() == "Microsoft.AspNetCore.App");
    }

    private async Task<ITemplateInfo> GetTemplateAsync(string shortName, string type, string language = CSharp)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, language);
        template.TagsCollection["type"].Should().Be(type);
        template.TagsCollection["language"].Should().Be(language);
        template.TagsCollection["stack"].Should().Be("dotnet");
        return template;
    }

    private Task<ITemplateCreationResult> GenerateAsync(ITemplateInfo template, string name, Dictionary<string, string?> parameters)
        => _host.InstantiateAsync(template, name, parameters);
}
