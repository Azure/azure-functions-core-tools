using Azure.Messaging;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class EventGridFunction(ILogger<EventGridFunction> logger)
{
    private readonly ILogger<EventGridFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    // Local endpoint: http://localhost:{port}/runtime/webhooks/EventGrid?functionName=EventGridFunction
    // 7071 is the `func start` default port; when running from Visual Studio the port is assigned
    // per project in Properties/launchSettings.json (--port <n>), so substitute that port instead.
    [Function(nameof(EventGridFunction))]
    public void Run([EventGridTrigger] CloudEvent cloudEvent)
    {
        _logger.LogInformation("Received event {Type} for subject {Subject}.", cloudEvent.Type, cloudEvent.Subject);
    }
}
