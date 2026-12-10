namespace TemplateNamespace

open System.IO
open System.Threading
open System.Threading.Tasks
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``EventGridBlobFunction``(logger: ILogger<``EventGridBlobFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("EventGridBlobFunction")>]
    member _.Run
        (
            [<BlobTrigger("PathValue/{name}", Source = BlobTriggerSource.EventGrid, Connection = "ConnectionValue")>] stream: Stream,
            name: string,
            cancellationToken: CancellationToken
        ) : Task =
        task {
            use reader = new StreamReader(stream)
            let! content = reader.ReadToEndAsync(cancellationToken)
            logger.LogInformation("Processed blob {Name} ({Length} characters).", name, content.Length)
        }
        :> Task