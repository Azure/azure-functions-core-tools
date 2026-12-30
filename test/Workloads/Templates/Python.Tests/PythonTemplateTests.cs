// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.Python.Tests;

public sealed class PythonTemplateTests : IAsyncLifetime
{
    private readonly TemplateTestHost _host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData("func-proj", "project", "Azure.Functions.Cli.Python.Project.Python")]
    [InlineData("python", "project", "Azure.Functions.Cli.Python.Project.Python")]
    [InlineData("httptrigger", "item", "Azure.Functions.Cli.Python.HttpTrigger.Python")]
    [InlineData("timertrigger", "item", "Azure.Functions.Cli.Python.TimerTrigger.Python")]
    [InlineData("blobtrigger", "item", "Azure.Functions.Cli.Python.BlobTrigger.Python")]
    [InlineData("eventgridblobtrigger", "item", "Azure.Functions.Cli.Python.EventGridBlobTrigger.Python")]
    [InlineData("queuetrigger", "item", "Azure.Functions.Cli.Python.QueueTrigger.Python")]
    [InlineData("eventgridtrigger", "item", "Azure.Functions.Cli.Python.EventGridTrigger.Python")]
    [InlineData("eventhubtrigger", "item", "Azure.Functions.Cli.Python.EventHubTrigger.Python")]
    [InlineData("servicebusqueuetrigger", "item", "Azure.Functions.Cli.Python.ServiceBusQueueTrigger.Python")]
    [InlineData("servicebustopictrigger", "item", "Azure.Functions.Cli.Python.ServiceBusTopicTrigger.Python")]
    [InlineData("cosmosdbtrigger", "item", "Azure.Functions.Cli.Python.CosmosDBTrigger.Python")]
    public async Task Templates_AreDiscoveredFromWorkload(string shortName, string type, string identity)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        template.Identity.Should().Be(identity);
        template.TagsCollection["type"].Should().Be(type);
        template.TagsCollection["language"].Should().Be("Python");
        template.TagsCollection["stack"].Should().Be("python");
    }

    [Fact]
    public async Task Project_GeneratesUsableProjectWithoutTemplateMetadata()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path).Should().Equal("function_app.py");
        File.ReadAllText(Path.Combine(output, "function_app.py")).Should().Contain("app.register_functions(module.bp)");
        File.Exists(Path.Combine(output, "requirements.txt")).Should().BeFalse();
        File.ReadAllText(Path.Combine(output, "pyproject.toml")).Should().Contain("azure-functions");
        File.ReadAllText(Path.Combine(output, ".python-version")).Trim().Should().Be("3.15");
        result.CreationResult.PostActions.Should().ContainSingle();
        string[] ignoredFiles = File.ReadAllLines(Path.Combine(output, ".funcignore"));
        ignoredFiles.Should().Contain([".git*", "local.settings.json", ".venv/", "venv/"]);
        File.Exists(Path.Combine(output, "funcignore.txt")).Should().BeFalse();
        File.Exists(Path.Combine(output, ".gitignore")).Should().BeFalse();
        File.Exists(Path.Combine(output, "functions", "__init__.py")).Should().BeTrue();
        using var host = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("version").GetString().Should().Be("2.0");
        host.RootElement.GetProperty("extensionBundle").GetProperty("id").GetString().Should().Be("Microsoft.Azure.Functions.ExtensionBundle");
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "local.settings.json")));
        JsonElement values = settings.RootElement.GetProperty("Values");
        values.TryGetProperty("FUNCTIONS_WORKER_RUNTIME", out _).Should().BeFalse();
        values.GetProperty("AzureWebJobsStorage").GetString().Should().Be("UseDevelopmentStorage=true");
        AssertCleanOutput(output);
    }

    [Theory]
    [InlineData("uv", "3.15")]
    [InlineData("pip", "3.13")]
    public async Task Project_PackageManager_ProducesOnlySelectedManifest(string manager, string version)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult result = await _host.InstantiateAsync(template, "Sample Project",
            new Dictionary<string, string?>
            {
                ["PackageManager"] = manager,
                ["PythonVersion"] = version,
            }, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        File.Exists(Path.Combine(output, "requirements.txt")).Should().Be(manager == "pip");
        File.Exists(Path.Combine(output, "pyproject.toml")).Should().Be(manager == "uv");
        File.Exists(Path.Combine(output, ".python-version")).Should().Be(manager == "uv");
        if (manager == "uv")
        {
            File.ReadAllText(Path.Combine(output, ".python-version")).Trim().Should().Be(version);
            File.ReadAllText(Path.Combine(output, "pyproject.toml"))
                .Should().ContainAll("name = \"sample-project\"", "azure-functions", "[tool.uv]");
            result.CreationResult!.PostActions.Should().ContainSingle();
            IPostAction action = result.CreationResult.PostActions.Single();
            action.ActionId.Should().Be(new Guid("210D431B-A78B-4D2F-B762-4ED3E3EA9025"));
            action.Args["files"].Should().Contain("pyproject.toml");
            action.ManualInstructions.Should().Contain("uv sync");
        }
        else
        {
            result.CreationResult!.PostActions.Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData("My App", "my-app")]
    [InlineData("__My-App.__", "my-app")]
    [InlineData("...", "function-app")]
    public async Task Project_Uv_DerivesValidPackageName(string name, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, name,
            new Dictionary<string, string?> { ["PackageManager"] = "uv" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "pyproject.toml")).Should().Contain($"name = \"{expected}\"");
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, ".python-version")).Trim().Should().Be("3.15");
        AssertCleanOutput(result.OutputBaseDirectory!);
    }

    [Fact]
    public async Task Project_InvalidPackageManager_IsRejected()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult result = await _host.InstantiateAsync(template, "SampleProject",
            new Dictionary<string, string?> { ["PackageManager"] = "invalid" },
            cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(CreationResultStatus.InvalidParamValues);
    }

    [Fact]
    public async Task Project_DefaultExclusions_OmitBuildAndUserFiles()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "content", "templates", "project");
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
        ITemplateInfo template = await host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await host.InstantiateAsync(
            template, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        foreach (string relativePath in excludedFiles)
        {
            File.Exists(Path.Combine(result.OutputBaseDirectory!, relativePath)).Should().BeFalse();
        }

        Directory.Exists(Path.Combine(result.OutputBaseDirectory!, ".template.config")).Should().BeFalse();
    }

    [Theory]
    [InlineData("anonymous", "ANONYMOUS")]
    [InlineData("function", "FUNCTION")]
    [InlineData("admin", "ADMIN")]
    public async Task HttpTrigger_AuthorizationLevel_GeneratesNamedBlueprint(string authorization, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "OrderApi", new Dictionary<string, string?> { ["AuthorizationLevel"] = authorization },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_OrderApi.py");
        string source = File.ReadAllText(Path.Combine(output, "functions", "function_OrderApi.py"));
        source.Should().ContainAll("name=\"OrderApi\"", "route=\"OrderApi\"", $"func.AuthLevel.{expected}");
        AssertCleanOutput(output);
    }

    [Fact]
    public async Task HttpTrigger_InvalidAuthorizationLevel_IsRejected()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "Example", new Dictionary<string, string?> { ["AuthorizationLevel"] = "invalid" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.InvalidParamValues);
    }

    [Theory]
    [InlineData("httptrigger", "http_trigger")]
    [InlineData("timertrigger", "timer_trigger")]
    [InlineData("blobtrigger", "BlobTrigger")]
    [InlineData("eventgridblobtrigger", "event_grid_blob_trigger")]
    [InlineData("queuetrigger", "queue_trigger")]
    [InlineData("eventgridtrigger", "EventGridTrigger")]
    [InlineData("eventhubtrigger", "eventhub_trigger")]
    [InlineData("servicebusqueuetrigger", "servicebus_trigger")]
    [InlineData("servicebustopictrigger", "servicebus_topic_trigger")]
    [InlineData("cosmosdbtrigger", "cosmosdb_trigger")]
    public async Task Item_NormalizesNameWithoutReplacingTemplateDefault(string shortName, string defaultName)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "Name-Probe", cancellationToken: TestContext.Current.CancellationToken);

        template.DefaultName.Should().Be(defaultName);
        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_Name_Probe.py");
        File.ReadAllText(Path.Combine(output, "functions", "function_Name_Probe.py")).Should().Contain("name=\"Name_Probe\"");
        result.CreationResult.PostActions.Should().BeEmpty();
        AssertCleanOutput(output);
    }

    [Theory]
    [InlineData("HttpFn", "HttpFn")]
    [InlineData("class", "class")]
    [InlineData("Keep__Underscores", "Keep__Underscores")]
    [InlineData("my-fn", "my_fn")]
    [InlineData("my.func/v2", "my_func_v2")]
    [InlineData("1_\u00C5ngstr\u00F6m - caf\u00E9_", "Angstrom_cafe")]
    [InlineData("Gr\u00F6\u00DFe\U0001F680fn", "Grosse_fn")]
    public async Task HttpTrigger_Name_UsesSameNameForFunctionAndRoute(string name, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, name, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "functions", $"function_{expected}.py"))
            .Should().ContainAll($"name=\"{expected}\"", $"route=\"{expected}\"");
        result.CreationResult!.PostActions.Should().BeEmpty();
    }

    [Theory]
    [InlineData("a")]
    [InlineData("123")]
    [InlineData("\U0001F680")]
    [InlineData("host")]
    [InlineData("Host")]
    public async Task HttpTrigger_UnrecoverableName_DoesNotProduceOutput(string name)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, name, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.CreateFailed);
        result.ErrorMessage.Should().Contain("cannot be used as a function name");
        Directory.EnumerateFiles(_host.OutputDirectory, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task HttpTrigger_LongName_TruncatesBeforeRemovingTrailingUnderscore()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);
        string expected = new('A', 127);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, $"{expected}-Suffix",
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "functions", $"function_{expected}.py"))
            .Should().ContainAll($"name=\"{expected}\"", $"route=\"{expected}\"");
    }

    [Theory]
    [InlineData("EventGridFn", "EventGridFn")]
    [InlineData("Event-Grid", "Event_Grid")]
    public async Task EventGridTrigger_LocalEndpointComment_UsesFunctionName(string name, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync("eventgridtrigger", cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, name, cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string path = Path.Combine(result.OutputBaseDirectory!, "functions", $"function_{expected}.py");
        string source = File.ReadAllText(path).ReplaceLineEndings("\n");
        source.Should().ContainAll($"/runtime/webhooks/EventGrid?functionName={expected}\n", $"name=\"{expected}\"");
        source.Should().NotContain("functionName=function_");
    }

    [Fact]
    public async Task HttpTrigger_AuthorizationLevel_DeclaresHostAliases()
    {
        ITemplateInfo template = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);

        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "content", "templates", "httptrigger", ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        JsonElement symbol = host.RootElement.GetProperty("symbolInfo").GetProperty("AuthorizationLevel");
        symbol.GetProperty("longName").GetString().Should().Be("auth-level");
        symbol.GetProperty("shortName").GetString().Should().Be("a");
    }

    [Theory]
    [InlineData("blobtrigger",
        "@bp.blob_trigger(arg_name=\"blob\", path=\"samples-workitems/{name}\", connection=\"AzureWebJobsStorage\")")]
    [InlineData("eventgridblobtrigger",
        "@bp.blob_trigger(arg_name=\"blob\", path=\"samples-workitems/{name}\", source=\"EventGrid\", connection=\"AzureWebJobsStorage\")")]
    [InlineData("queuetrigger",
        "@bp.queue_trigger(arg_name=\"message\", queue_name=\"myqueue-items\", connection=\"AzureWebJobsStorage\")")]
    [InlineData("eventgridtrigger", "@bp.event_grid_trigger(arg_name=\"event\")")]
    [InlineData("eventhubtrigger",
        "@bp.event_hub_message_trigger(arg_name=\"event\", event_hub_name=\"samples-workitems\", connection=\"EventHubConnection\")")]
    [InlineData("servicebusqueuetrigger",
        "@bp.service_bus_queue_trigger(arg_name=\"message\", queue_name=\"myqueue\", connection=\"ServiceBusConnection\")")]
    [InlineData("servicebustopictrigger",
        "topic_name=\"mytopic\",\n    subscription_name=\"mysubscription\",\n    connection=\"ServiceBusConnection\",")]
    [InlineData("cosmosdbtrigger",
        "connection=\"CosmosDBConnection\",\n    database_name=\"databaseName\",\n    container_name=\"containerName\",\n    lease_container_name=\"leases\",")]
    public async Task Item_Generation_SubstitutesNameAndDefaultBindingSettings(string shortName, string trigger)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(template, "OrderEvents", cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_OrderEvents.py");
        result.CreationResult.PostActions.Should().BeEmpty();
        string source = File.ReadAllText(Path.Combine(output, "functions", "function_OrderEvents.py")).ReplaceLineEndings("\n");
        source.Should().ContainAll("bp = func.Blueprint()", "name=\"OrderEvents\"", trigger);
        source.Should().NotContainAny("ConnectionValue", "PathValue", "NameValue");
        AssertCleanOutput(output);
    }

    [Theory]
    [InlineData("blobtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("blobtrigger", "Path", "path", "path=\"MySetting/{name}\"")]
    [InlineData("eventgridblobtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("eventgridblobtrigger", "Path", "path", "path=\"MySetting/{name}\"")]
    [InlineData("queuetrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("queuetrigger", "QueueName", "queue-name", "queue_name=\"MySetting\"")]
    [InlineData("eventhubtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("eventhubtrigger", "EventHubName", "event-hub-name", "event_hub_name=\"MySetting\"")]
    [InlineData("servicebusqueuetrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("servicebusqueuetrigger", "QueueName", "queue-name", "queue_name=\"MySetting\"")]
    [InlineData("servicebustopictrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("servicebustopictrigger", "TopicName", "topic-name", "topic_name=\"MySetting\"")]
    [InlineData("servicebustopictrigger", "SubscriptionName", "subscription-name", "subscription_name=\"MySetting\"")]
    [InlineData("cosmosdbtrigger", "Connection", "connection", "connection=\"MySetting\"")]
    [InlineData("cosmosdbtrigger", "DatabaseName", "database-name", "database_name=\"MySetting\"")]
    [InlineData("cosmosdbtrigger", "ContainerName", "container-name", "container_name=\"MySetting\"")]
    public async Task Item_BindingParameter_SubstitutesValueAndDeclaresHostAlias(string shortName, string symbol, string longName, string expected)
    {
        ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

        ITemplateCreationResult result = await _host.InstantiateAsync(
            template, "Example", new Dictionary<string, string?> { [symbol] = "MySetting" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        File.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "functions", "function_Example.py")).Should().Contain(expected);
        template.HostConfigPlace.Should().EndWith("func.host.json");
        string hostPath = Path.Combine(AppContext.BaseDirectory, "content", "templates", shortName, ".template.config", "func.host.json");
        using var host = JsonDocument.Parse(File.ReadAllText(hostPath));
        host.RootElement.GetProperty("symbolInfo").GetProperty(symbol).GetProperty("longName").GetString().Should().Be(longName);
    }

    [Fact]
    public async Task Items_CoexistInGeneratedProjectWithoutReplacingApplication()
    {
        ITemplateInfo project = await _host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateInfo http = await _host.GetTemplateAsync("httptrigger", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateInfo timer = await _host.GetTemplateAsync("timertrigger", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult projectResult = await _host.InstantiateAsync(
            project, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);
        projectResult.Status.Should().Be(CreationResultStatus.Success, projectResult.ErrorMessage);
        string output = projectResult.OutputBaseDirectory!;
        string app = File.ReadAllText(Path.Combine(output, "function_app.py"));

        ITemplateCreationResult httpResult = await _host.InstantiateAsync(
            http, "GetOrders", outputDirectory: output, cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult timerResult = await _host.InstantiateAsync(
            timer, "Cleanup", outputDirectory: output, cancellationToken: TestContext.Current.CancellationToken);

        httpResult.Status.Should().Be(CreationResultStatus.Success, httpResult.ErrorMessage);
        timerResult.Status.Should().Be(CreationResultStatus.Success, timerResult.ErrorMessage);
        timerResult.CreationResult!.PrimaryOutputs.Select(path => path.Path.Replace('\\', '/')).Should().Equal("functions/function_Cleanup.py");
        File.ReadAllText(Path.Combine(output, "function_app.py")).Should().Be(app);
        File.ReadAllText(Path.Combine(output, "functions", "function_GetOrders.py"))
            .Should().ContainAll("name=\"GetOrders\"", "func.AuthLevel.FUNCTION");
        File.ReadAllText(Path.Combine(output, "functions", "function_Cleanup.py"))
            .Should().ContainAll("name=\"Cleanup\"", "schedule=\"0 */5 * * * *\"", "func.Blueprint()");
        AssertCleanOutput(output);
    }

    [Fact]
    public async Task TriggerItems_AreAddedAsSeparateBlueprintModules()
    {
        string[] shortNames =
        [
            "blobtrigger", "eventgridblobtrigger", "queuetrigger", "eventgridtrigger",
            "eventhubtrigger", "servicebusqueuetrigger", "servicebustopictrigger", "cosmosdbtrigger",
        ];
        ITemplateInfo project = await _host.GetTemplateAsync("func-proj", cancellationToken: TestContext.Current.CancellationToken);
        ITemplateCreationResult projectResult = await _host.InstantiateAsync(
            project, "SampleProject", cancellationToken: TestContext.Current.CancellationToken);
        projectResult.Status.Should().Be(CreationResultStatus.Success, projectResult.ErrorMessage);
        string output = projectResult.OutputBaseDirectory!;
        string app = File.ReadAllText(Path.Combine(output, "function_app.py"));

        foreach (string shortName in shortNames)
        {
            ITemplateInfo template = await _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);
            ITemplateCreationResult result = await _host.InstantiateAsync(
                template, shortName, outputDirectory: output, cancellationToken: TestContext.Current.CancellationToken);
            result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        }

        File.ReadAllText(Path.Combine(output, "function_app.py")).Should().Be(app);
        foreach (string shortName in shortNames)
        {
            File.ReadAllText(Path.Combine(output, "functions", $"function_{shortName}.py"))
                .Should().ContainAll($"name=\"{shortName}\"", "func.Blueprint()");
        }

        AssertCleanOutput(output);
    }

    private static void AssertCleanOutput(string output)
    {
        Directory.GetDirectories(output, ".template.config", SearchOption.AllDirectories).Should().BeEmpty();
        foreach (string file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            File.ReadAllText(file).Should().NotContainAny("FunctionName", "RuntimeName", "Placeholder");
        }
    }
}
