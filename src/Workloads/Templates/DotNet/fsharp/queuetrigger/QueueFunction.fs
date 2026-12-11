namespace TemplateNamespace

open Azure.Storage.Queues.Models
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``QueueFunction``(logger: ILogger<``QueueFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("QueueFunction")>]
    member _.Run([<QueueTrigger("QueueNameValue", Connection = "ConnectionValue")>] message: QueueMessage) =
        logger.LogInformation("Processed queue message {MessageId}: {MessageText}", message.MessageId, message.MessageText)
