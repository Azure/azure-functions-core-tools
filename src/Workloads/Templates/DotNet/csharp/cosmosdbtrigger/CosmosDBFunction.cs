using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class CosmosDBFunction(ILogger<CosmosDBFunction> logger)
{
    private readonly ILogger<CosmosDBFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [Function(nameof(CosmosDBFunction))]
    public void Run(
        [CosmosDBTrigger(
            databaseName: "DatabaseNameValue",
            containerName: "ContainerNameValue",
            Connection = "ConnectionValue",
            LeaseContainerName = "leases",
            CreateLeaseContainerIfNotExists = true)] IReadOnlyList<Document> documents)
    {
        foreach (Document document in documents)
        {
            _logger.LogInformation("Document {Id} changed.", document.Id);
        }
    }

    public sealed record Document(string Id);
}
