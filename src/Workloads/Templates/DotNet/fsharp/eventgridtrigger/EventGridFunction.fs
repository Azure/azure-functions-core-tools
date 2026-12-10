namespace TemplateNamespace

open Azure.Messaging
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``EventGridFunction``(logger: ILogger<``EventGridFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    // Local endpoint: http://localhost:7071/runtime/webhooks/EventGrid?functionName=EventGridFunction
    [<Function("EventGridFunction")>]
    member _.Run([<EventGridTrigger>] cloudEvent: CloudEvent) =
        logger.LogInformation("Received event {Type} for subject {Subject}.", cloudEvent.Type, cloudEvent.Subject)
