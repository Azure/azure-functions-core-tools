using Azure.Storage.Queues.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace FunctionNamespace;

public sealed class QueueFunction(ILogger<QueueFunction> logger)
{
    private readonly ILogger<QueueFunction> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    [Function(nameof(QueueFunction))]
    public void Run([QueueTrigger("QueueNameValue", Connection = "ConnectionValue")] QueueMessage message)
    {
        _logger.LogInformation("Processed queue message {MessageId}: {MessageText}", message.MessageId, message.MessageText);
    }
}
