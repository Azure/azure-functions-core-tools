using Azure.Messaging;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class EventGridFunction(ILogger<EventGridFunction> logger)
{
    private readonly ILogger<EventGridFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    // Local endpoint: http://localhost:7071/runtime/webhooks/EventGrid?functionName=EventGridFunction
    [Function(nameof(EventGridFunction))]
    public void Run([EventGridTrigger] CloudEvent cloudEvent)
    {
        _logger.LogInformation("Received event {Type} for subject {Subject}.", cloudEvent.Type, cloudEvent.Subject);
    }
}
