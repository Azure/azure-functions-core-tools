namespace TemplateNamespace

open System.Collections.Generic
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``CosmosDBFunctionDocument`` = { Id: string }

type ``CosmosDBFunction``(logger: ILogger<``CosmosDBFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("CosmosDBFunction")>]
    member _.Run([<CosmosDBTrigger("DatabaseNameValue", "ContainerNameValue", Connection = "ConnectionValue", LeaseContainerName = "leases", CreateLeaseContainerIfNotExists = true)>] documents: IReadOnlyList<``CosmosDBFunctionDocument``>) =
        for document in documents do
            logger.LogInformation("Document {Id} changed.", document.Id)
