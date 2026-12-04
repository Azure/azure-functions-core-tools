using Azure.Messaging.EventHubs;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class EventHubFunction(ILogger<EventHubFunction> logger)
{
    private readonly ILogger<EventHubFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [Function(nameof(EventHubFunction))]
    public void Run([EventHubTrigger("EventHubNameValue", Connection = "ConnectionValue")] EventData[] events)
    {
        foreach (EventData @event in events)
        {
            _logger.LogInformation("Received event {MessageId}: {Body}", @event.MessageId, @event.EventBody);
        }
    }
}
