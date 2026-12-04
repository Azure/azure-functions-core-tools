using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class ServiceBusTopicFunction(ILogger<ServiceBusTopicFunction> logger)
{
    private readonly ILogger<ServiceBusTopicFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [Function(nameof(ServiceBusTopicFunction))]
    public void Run([ServiceBusTrigger("TopicNameValue", "SubscriptionNameValue", Connection = "ConnectionValue")] ServiceBusReceivedMessage message)
    {
        _logger.LogInformation("Received message {MessageId}: {Body}", message.MessageId, message.Body);
    }
}
