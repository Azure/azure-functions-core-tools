using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class ServiceBusQueueFunction(ILogger<ServiceBusQueueFunction> logger)
{
    private readonly ILogger<ServiceBusQueueFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [Function(nameof(ServiceBusQueueFunction))]
    public void Run([ServiceBusTrigger("QueueNameValue", Connection = "ConnectionValue")] ServiceBusReceivedMessage message)
    {
        _logger.LogInformation("Received message {MessageId}: {Body}", message.MessageId, message.Body);
    }
}
