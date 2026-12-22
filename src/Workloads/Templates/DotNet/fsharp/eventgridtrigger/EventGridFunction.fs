namespace TemplateNamespace

open Azure.Messaging
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``EventGridFunction``(logger: ILogger<``EventGridFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    // Local endpoint: http://localhost:{port}/runtime/webhooks/EventGrid?functionName=EventGridFunction
    // 7071 is the `func start` default port; when running from Visual Studio the port is assigned
    // per project in Properties/launchSettings.json (--port <n>), so substitute that port instead.
    [<Function("EventGridFunction")>]
    member _.Run([<EventGridTrigger>] cloudEvent: CloudEvent) =
        logger.LogInformation("Received event {Type} for subject {Subject}.", cloudEvent.Type, cloudEvent.Subject)
