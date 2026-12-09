namespace TemplateNamespace

open Azure.Messaging.ServiceBus
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``ServiceBusQueueFunction``(logger: ILogger<``ServiceBusQueueFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("ServiceBusQueueFunction")>]
    member _.Run([<ServiceBusTrigger("QueueNameValue", Connection = "ConnectionValue")>] message: ServiceBusReceivedMessage) =
        logger.LogInformation("Received message {MessageId}: {Body}", message.MessageId, message.Body)
