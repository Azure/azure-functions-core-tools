namespace TemplateNamespace

open Azure.Messaging
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``EventGridFunction``(logger: ILogger<``EventGridFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    // Local endpoint: http://localhost:{port}/runtime/webhooks/EventGrid?functionName=EventGridFunction
    // 7071 is the `azfunc start` default port; the actual port can differ depending on your
    // configuration or start method, so substitute the port your app is running on.
    [<Function("EventGridFunction")>]
    member _.Run([<EventGridTrigger>] cloudEvent: CloudEvent) =
        logger.LogInformation("Received event {Type} for subject {Subject}.", cloudEvent.Type, cloudEvent.Subject)
