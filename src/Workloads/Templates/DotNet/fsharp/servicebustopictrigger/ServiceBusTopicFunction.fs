namespace TemplateNamespace

open Azure.Messaging.ServiceBus
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``ServiceBusTopicFunction``(logger: ILogger<``ServiceBusTopicFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("ServiceBusTopicFunction")>]
    member _.Run([<ServiceBusTrigger("TopicNameValue", "SubscriptionNameValue", Connection = "ConnectionValue")>] message: ServiceBusReceivedMessage) =
        logger.LogInformation("Received message {MessageId}: {Body}", message.MessageId, message.Body)
