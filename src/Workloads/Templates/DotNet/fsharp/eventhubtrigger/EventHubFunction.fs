namespace TemplateNamespace

open Azure.Messaging.EventHubs
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``EventHubFunction``(logger: ILogger<``EventHubFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("EventHubFunction")>]
    member _.Run([<EventHubTrigger("EventHubNameValue", Connection = "ConnectionValue")>] events: EventData[]) =
        for event in events do
            logger.LogInformation("Received event {MessageId}: {Body}", event.MessageId, event.EventBody)
