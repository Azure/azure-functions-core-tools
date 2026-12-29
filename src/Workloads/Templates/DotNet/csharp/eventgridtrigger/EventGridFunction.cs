using Azure.Messaging;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class EventGridFunction(ILogger<EventGridFunction> logger)
{
    private readonly ILogger<EventGridFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    // Local endpoint: http://localhost:{port}/runtime/webhooks/EventGrid?functionName=EventGridFunction
    // 7071 is the `azfunc start` default port; the actual port can differ depending on your
    // configuration or start method, so substitute the port your app is running on.
    [Function(nameof(EventGridFunction))]
    public void Run([EventGridTrigger] CloudEvent cloudEvent)
    {
        _logger.LogInformation("Received event {Type} for subject {Subject}.", cloudEvent.Type, cloudEvent.Subject);
    }
}
