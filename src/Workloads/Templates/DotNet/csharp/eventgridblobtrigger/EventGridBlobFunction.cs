using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class EventGridBlobFunction(ILogger<EventGridBlobFunction> logger)
{
    private readonly ILogger<EventGridBlobFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [Function(nameof(EventGridBlobFunction))]
    public async Task Run(
        [BlobTrigger("PathValue/{name}", Source = BlobTriggerSource.EventGrid, Connection = "ConnectionValue")] Stream stream,
        string name,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream);
        string content = await reader.ReadToEndAsync(cancellationToken);
        _logger.LogInformation("Processed blob {Name} ({Length} characters).", name, content.Length);
    }
}
