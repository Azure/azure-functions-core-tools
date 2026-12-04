// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.TestHelpers.Templates;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Workloads.Templates.Go.Tests;

public sealed class GoTemplateTests : IAsyncLifetime
{
    private readonly TemplateTestHost _host = new(Path.Combine(AppContext.BaseDirectory, "content", "templates"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData("func-go", "project", "Azure.Functions.Cli.Go.Project")]
    [InlineData("httptrigger", "item", "Azure.Functions.Cli.Go.HttpTrigger")]
    [InlineData("timertrigger", "item", "Azure.Functions.Cli.Go.TimerTrigger")]
    [InlineData("blobtrigger", "item", "Azure.Functions.Cli.Go.BlobTrigger")]
    [InlineData("eventgridblobtrigger", "item", "Azure.Functions.Cli.Go.EventGridBlobTrigger")]
    [InlineData("queuetrigger", "item", "Azure.Functions.Cli.Go.QueueTrigger")]
    [InlineData("eventgridtrigger", "item", "Azure.Functions.Cli.Go.EventGridTrigger")]
    [InlineData("eventhubtrigger", "item", "Azure.Functions.Cli.Go.EventHubTrigger")]
    [InlineData("servicebusqueuetrigger", "item", "Azure.Functions.Cli.Go.ServiceBusQueueTrigger")]
    [InlineData("servicebustopictrigger", "item", "Azure.Functions.Cli.Go.ServiceBusTopicTrigger")]
    [InlineData("cosmosdbtrigger", "item", "Azure.Functions.Cli.Go.CosmosDBTrigger")]
    public async Task Templates_AreDiscoveredFromWorkload(string shortName, string type, string identity)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName);

        template.Identity.Should().Be(identity);
        template.TagsCollection["type"].Should().Be(type);
        template.TagsCollection["language"].Should().Be("Go");
        template.TagsCollection["stack"].Should().Be("go");
    }

    [Theory]
    [InlineData("httptrigger", "sdk.WithAuth(\"function\")")]
    [InlineData("timertrigger", "sdk.WithSchedule(\"0 */5 * * * *\")")]
    public void TriggerSource_ContainsValidDefault(string template, string expectedDefault)
    {
        string path = Path.Combine(_host.TemplatesDirectory, template, "TemplateFunctionFile_function.go");

        _host.FileSystem.ReadAllText(path).Should().Contain(expectedDefault);
    }

    [Theory]
    [InlineData("project", "ModulePath", "module", null)]
    [InlineData("project", "NoHttp", "no-http", null)]
    [InlineData("httptrigger", "AuthLevel", "auth-level", "a")]
    public void TemplateHostMetadata_ExposesOptionAliases(string template, string symbol, string alias, string? shortAlias)
    {
        string path = Path.Combine(_host.TemplatesDirectory, template, ".template.config", "func.host.json");
        using var metadata = JsonDocument.Parse(_host.FileSystem.ReadAllText(path));

        JsonElement symbolInfo = metadata.RootElement.GetProperty("symbolInfo").GetProperty(symbol);
        symbolInfo.GetProperty("longName").GetString().Should().Be(alias);
        if (shortAlias is not null)
        {
            symbolInfo.GetProperty("shortName").GetString().Should().Be(shortAlias);
        }
    }

    [Theory]
    [InlineData(false, null, "sample-app")]
    [InlineData(true, "example.com/team/functions", "example.com/team/functions")]
    public async Task Project_Options_GenerateUsableProject(bool noHttp, string? modulePath, string expectedModule)
    {
        ITemplateInfo template = await GetTemplateAsync("func-go");
        Dictionary<string, string?> parameters = [];
        if (noHttp)
        {
            parameters["NoHttp"] = "true";
        }

        if (modulePath is not null)
        {
            parameters["ModulePath"] = modulePath;
        }

        ITemplateCreationResult result = await GenerateAsync(template, "Sample.App", parameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        _host.FileSystem.FileExists(Path.Combine(_host.TemplatesDirectory, "project", ".template.config", "template.json"))
            .Should().BeTrue();
        Directory.Exists(_host.Root).Should().BeFalse();
        _host.FileSystem.ReadAllText(Path.Combine(output, "go.mod")).Should().ContainAll(
            $"module {expectedModule}", "go 1.25.0", "github.com/azure/azure-functions-golang-worker v1.0.3");
        _host.FileSystem.ReadAllText(Path.Combine(output, "go.sum")).Should().Contain("github.com/azure/azure-functions-golang-worker v1.0.3 h1:");
        _host.FileSystem.ReadAllText(Path.Combine(output, "main.go")).Should().ContainAll("var app = sdk.FunctionApp()", "worker.Start(app)");
        _host.FileSystem.ReadAllText(Path.Combine(output, "README.md")).Should().Contain("Sample.App");
        _host.FileSystem.FileExists(Path.Combine(output, "HelloWorld_function.go")).Should().Be(!noHttp);
        _host.FileSystem.FileExists(Path.Combine(output, ".funcignore")).Should().BeTrue();
        _host.FileSystem.FileExists(Path.Combine(output, ".gitignore")).Should().BeFalse();
        _host.FileSystem.FileExists(Path.Combine(output, "funcignore.txt")).Should().BeFalse();
        string[] expectedFiles = [".funcignore", "go.mod", "go.sum", "host.json", "local.settings.json", "main.go", "README.md"];
        if (!noHttp)
        {
            expectedFiles = [.. expectedFiles, "HelloWorld_function.go"];
        }

        _host.FileSystem.EnumerateFiles(output, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).Should().BeEquivalentTo(expectedFiles);
        _host.FileSystem.EnumerateDirectories(output, "*", SearchOption.TopDirectoryOnly).Should().BeEmpty();
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path).Should().Equal("go.mod");

        using var host = JsonDocument.Parse(_host.FileSystem.ReadAllText(Path.Combine(output, "host.json")));
        host.RootElement.GetProperty("version").GetString().Should().Be("2.0");
        host.RootElement.GetProperty("extensionBundle").GetProperty("version").GetString().Should().Be("[4.*, 5.0.0)");
        using var settings = JsonDocument.Parse(_host.FileSystem.ReadAllText(Path.Combine(output, "local.settings.json")));
        JsonElement values = settings.RootElement.GetProperty("Values");
        values.TryGetProperty("FUNCTIONS_WORKER_RUNTIME", out _).Should().BeFalse();
        values.TryGetProperty("FUNCTIONS_CLI_NATIVE_LANGUAGE", out _).Should().BeFalse();
        values.GetProperty("AzureWebJobsStorage").GetString().Should().Be("UseDevelopmentStorage=true");
        AssertNoTemplateArtifacts(output);
    }

    [Theory]
    [InlineData(null, "function", CreationResultStatus.Success)]
    [InlineData("anonymous", "anonymous", CreationResultStatus.Success)]
    [InlineData("admin", "admin", CreationResultStatus.Success)]
    [InlineData("invalid", null, CreationResultStatus.InvalidParamValues)]
    public async Task HttpTrigger_Options_ValidateAndGenerateFunction(string? authLevel, string? expectedAuth, CreationResultStatus expectedStatus)
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger");
        Dictionary<string, string?> parameters = [];
        if (authLevel is not null)
        {
            parameters["AuthLevel"] = authLevel;
        }

        ITemplateCreationResult result = await GenerateAsync(template, "Get-Orders", parameters);

        result.Status.Should().Be(expectedStatus, result.ErrorMessage);
        if (expectedStatus == CreationResultStatus.Success)
        {
            string source = _host.FileSystem.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "Get_Orders_function.go"));
            source.Should().ContainAll(
                "github.com/azure/azure-functions-golang-worker/sdk",
                "app.HTTP(\"Get_Orders\", handleGet_Orders",
                $"sdk.WithAuth(\"{expectedAuth}\")",
                "http.MethodGet");
            result.CreationResult!.PrimaryOutputs.Select(path => path.Path).Should().Equal("Get_Orders_function.go");
            AssertNoTemplateArtifacts(result.OutputBaseDirectory!);
        }
    }

    [Fact]
    public async Task HttpTrigger_AuthSubstitution_PreservesFunctionName()
    {
        ITemplateInfo template = await GetTemplateAsync("httptrigger");
        Dictionary<string, string?> parameters = new() { ["AuthLevel"] = "anonymous" };

        ITemplateCreationResult result = await GenerateAsync(template, "function", parameters);

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = _host.FileSystem.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "function_function.go"));
        source.Should().ContainAll("app.HTTP(\"function\", handlefunction", "sdk.WithAuth(\"anonymous\")");
    }

    [Fact]
    public async Task TimerTrigger_GeneratesFunctionWithDefaultSchedule()
    {
        ITemplateInfo template = await GetTemplateAsync("timertrigger");

        ITemplateCreationResult result = await GenerateAsync(template, "1-Cleanup");

        template.ParameterDefinitions.ContainsKey("Schedule").Should().BeFalse();
        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = _host.FileSystem.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "Function1_Cleanup_function.go"));
        source.Should().ContainAll(
            "app.Timer(\"Function1_Cleanup\", handleFunction1_Cleanup", "sdk.WithSchedule(\"0 */5 * * * *\")", "bindings.TimerInfo");
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path).Should().Equal("Function1_Cleanup_function.go");
        AssertNoTemplateArtifacts(result.OutputBaseDirectory!);
    }

    [Theory]
    [InlineData("blobtrigger", "Blob", "client *blob.Client",
        "sdk.WithPath(\"samples-workitems/{name}\")", "sdk.WithConnection(\"AzureWebJobsStorage\")")]
    [InlineData("eventgridblobtrigger", "Blob", "client *blob.Client",
        "sdk.WithPath(\"samples-workitems/{name}\")", "sdk.WithConnection(\"AzureWebJobsStorage\")", "sdk.WithSource(\"EventGrid\")")]
    [InlineData("queuetrigger", "Queue", "bindings.QueueMessage",
        "sdk.WithQueueName(\"myqueue-items\")", "sdk.WithConnection(\"AzureWebJobsStorage\")")]
    [InlineData("eventgridtrigger", "EventGrid", "bindings.EventGridEvent")]
    [InlineData("eventhubtrigger", "EventHub", "bindings.EventHubMessage",
        "sdk.WithEventHubName(\"samples-workitems\")", "sdk.WithConnection(\"EventHubConnection\")", "sdk.WithConsumerGroup(\"$Default\")")]
    [InlineData("servicebusqueuetrigger", "ServiceBusQueue", "bindings.ServiceBusMessage",
        "sdk.WithQueueName(\"myqueue\")", "sdk.WithConnection(\"ServiceBusConnection\")")]
    [InlineData("servicebustopictrigger", "ServiceBusTopic", "bindings.ServiceBusMessage",
        "sdk.WithTopicName(\"mytopic\")", "sdk.WithSubscriptionName(\"mysubscription\")", "sdk.WithConnection(\"ServiceBusConnection\")")]
    [InlineData("cosmosdbtrigger", "CosmosDB", "[]bindings.CosmosDocument",
        "sdk.WithDatabase(\"databaseName\")", "sdk.WithContainer(\"containerName\")", "sdk.WithConnection(\"CosmosDBConnection\")")]
    public async Task CoreTrigger_Defaults_GenerateNamedFunction(
        string shortName, string method, string argumentType, params string[] defaults)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName);

        ITemplateCreationResult result = await GenerateAsync(template, "1-Process");

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string output = result.OutputBaseDirectory!;
        string source = _host.FileSystem.ReadAllText(Path.Combine(output, "Function1_Process_function.go"));
        source.Should().ContainAll(
            $"app.{method}(\"Function1_Process\", handleFunction1_Process",
            "func handleFunction1_Process(ctx context.Context, ",
            $"{argumentType}) error",
            "slog.InfoContext(ctx,");
        foreach (string expected in defaults)
        {
            source.Should().Contain(expected);
        }

        if (shortName == "blobtrigger")
        {
            source.Should().NotContain("sdk.WithSource(");
        }

        string[] blobImports = ["\"github.com/azure/azure-functions-golang-worker/triggers/blob\"", "\"github.com/Azure/azure-sdk-for-go/sdk/storage/azblob/blob\""];
        if (method == "Blob")
        {
            source.Should().ContainAll(blobImports);
        }
        else
        {
            source.Should().NotContainAny(blobImports);
        }

        _host.FileSystem.EnumerateFiles(output, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName)
            .Should().Equal("Function1_Process_function.go");
        result.CreationResult!.PrimaryOutputs.Select(path => path.Path).Should().Equal("Function1_Process_function.go");
        result.CreationResult.PostActions.Should().BeEmpty();
        AssertNoTemplateArtifacts(output);
    }

    [Theory]
    [InlineData("blobtrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("blobtrigger", "Path", "path", "sdk.WithPath(\"MySetting/{name}\")")]
    [InlineData("eventgridblobtrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("eventgridblobtrigger", "Path", "path", "sdk.WithPath(\"MySetting/{name}\")")]
    [InlineData("queuetrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("queuetrigger", "QueueName", "queue-name", "sdk.WithQueueName(\"MySetting\")")]
    [InlineData("eventhubtrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("eventhubtrigger", "EventHubName", "event-hub-name", "sdk.WithEventHubName(\"MySetting\")")]
    [InlineData("eventhubtrigger", "ConsumerGroup", "consumer-group", "sdk.WithConsumerGroup(\"MySetting\")")]
    [InlineData("servicebusqueuetrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("servicebusqueuetrigger", "QueueName", "queue-name", "sdk.WithQueueName(\"MySetting\")")]
    [InlineData("servicebustopictrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("servicebustopictrigger", "TopicName", "topic-name", "sdk.WithTopicName(\"MySetting\")")]
    [InlineData("servicebustopictrigger", "SubscriptionName", "subscription-name", "sdk.WithSubscriptionName(\"MySetting\")")]
    [InlineData("cosmosdbtrigger", "Connection", "connection", "sdk.WithConnection(\"MySetting\")")]
    [InlineData("cosmosdbtrigger", "DatabaseName", "database-name", "sdk.WithDatabase(\"MySetting\")")]
    [InlineData("cosmosdbtrigger", "ContainerName", "container-name", "sdk.WithContainer(\"MySetting\")")]
    public async Task CoreTrigger_BindingParameter_SubstitutesValueAndDeclaresHostAlias(
        string shortName, string symbol, string longName, string expected)
    {
        ITemplateInfo template = await GetTemplateAsync(shortName);

        ITemplateCreationResult result = await GenerateAsync(template, "ConnectionValue", new Dictionary<string, string?> { [symbol] = "MySetting" });

        result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
        string source = _host.FileSystem.ReadAllText(Path.Combine(result.OutputBaseDirectory!, "ConnectionValue_function.go"));
        source.Should().ContainAll(expected, "\"ConnectionValue\", handleConnectionValue", "func handleConnectionValue(");
        template.HostConfigPlace.Should().EndWith("func.host.json");
        string path = Path.Combine(_host.TemplatesDirectory, shortName, ".template.config", "func.host.json");
        using var metadata = JsonDocument.Parse(_host.FileSystem.ReadAllText(path));
        metadata.RootElement.GetProperty("symbolInfo").GetProperty(symbol).GetProperty("longName").GetString().Should().Be(longName);
    }

    [Fact]
    public async Task ProjectAndItems_CoexistWithoutOverwritingFunctions()
    {
        ITemplateInfo project = await GetTemplateAsync("func-go");
        ITemplateInfo http = await GetTemplateAsync("httptrigger");
        ITemplateInfo timer = await GetTemplateAsync("timertrigger");
        ITemplateCreationResult projectResult = await GenerateAsync(project, "App");
        projectResult.Status.Should().Be(CreationResultStatus.Success, projectResult.ErrorMessage);
        string output = projectResult.OutputBaseDirectory!;
        string main = _host.FileSystem.ReadAllText(Path.Combine(output, "main.go"));
        string hello = _host.FileSystem.ReadAllText(Path.Combine(output, "HelloWorld_function.go"));
        string goMod = _host.FileSystem.ReadAllText(Path.Combine(output, "go.mod"));
        string goSum = _host.FileSystem.ReadAllText(Path.Combine(output, "go.sum"));

        ITemplateCreationResult first = await GenerateAsync(http, "Orders", outputDirectory: output);
        ITemplateCreationResult second = await GenerateAsync(timer, "Cleanup", outputDirectory: output);
        ITemplateCreationResult third = await GenerateAsync(http, "Health", outputDirectory: output);

        first.Status.Should().Be(CreationResultStatus.Success, first.ErrorMessage);
        second.Status.Should().Be(CreationResultStatus.Success, second.ErrorMessage);
        third.Status.Should().Be(CreationResultStatus.Success, third.ErrorMessage);
        string[] coreTriggers =
        [
            "blobtrigger", "eventgridblobtrigger", "queuetrigger", "eventgridtrigger", "eventhubtrigger",
            "servicebusqueuetrigger", "servicebustopictrigger", "cosmosdbtrigger",
        ];
        foreach (string shortName in coreTriggers)
        {
            ITemplateInfo template = await GetTemplateAsync(shortName);
            ITemplateCreationResult result = await GenerateAsync(template, shortName, outputDirectory: output);

            result.Status.Should().Be(CreationResultStatus.Success, result.ErrorMessage);
            _host.FileSystem.ReadAllText(Path.Combine(output, $"{shortName}_function.go")).Should().Contain($"handle{shortName}");
        }

        _host.FileSystem.ReadAllText(Path.Combine(output, "Orders_function.go")).Should().Contain("app.HTTP(\"Orders\"");
        _host.FileSystem.ReadAllText(Path.Combine(output, "Cleanup_function.go")).Should().Contain("app.Timer(\"Cleanup\"");
        _host.FileSystem.ReadAllText(Path.Combine(output, "Health_function.go")).Should().Contain("app.HTTP(\"Health\"");
        _host.FileSystem.ReadAllText(Path.Combine(output, "main.go")).Should().Be(main);
        _host.FileSystem.ReadAllText(Path.Combine(output, "HelloWorld_function.go")).Should().Be(hello);
        _host.FileSystem.ReadAllText(Path.Combine(output, "go.mod")).Should().Be(goMod);
        _host.FileSystem.ReadAllText(Path.Combine(output, "go.sum")).Should().Be(goSum);
        AssertNoTemplateArtifacts(output);
    }

    private Task<ITemplateInfo> GetTemplateAsync(string shortName)
        => _host.GetTemplateAsync(shortName, cancellationToken: TestContext.Current.CancellationToken);

    private Task<ITemplateCreationResult> GenerateAsync(
        ITemplateInfo template, string name, IReadOnlyDictionary<string, string?>? parameters = null, string? outputDirectory = null)
        => _host.InstantiateAsync(template, name, parameters, outputDirectory, cancellationToken: TestContext.Current.CancellationToken);

    private void AssertNoTemplateArtifacts(string output)
    {
        _host.FileSystem.DirectoryExists(Path.Combine(output, ".template.config")).Should().BeFalse();
        foreach (string file in _host.FileSystem.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            _host.FileSystem.ReadAllText(file).Should().NotContainAny(
                "FunctionsProject", "FunctionsModule", "TemplateFunctionName", "TemplateFunctionFile",
                "ConnectionValue", "PathValue", "QueueNameValue", "EventHubNameValue", "ConsumerGroupValue",
                "TopicNameValue", "SubscriptionNameValue", "DatabaseNameValue", "ContainerNameValue");
        }
    }
}
