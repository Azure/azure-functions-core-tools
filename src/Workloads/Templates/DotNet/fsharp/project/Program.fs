module TemplateNamespace.Program

#if (!NoTelemetry)
open System
open Azure.Monitor.OpenTelemetry.Exporter
#endif
open Microsoft.Azure.Functions.Worker.Builder
#if (!NoTelemetry)
open Microsoft.Azure.Functions.Worker.OpenTelemetry
open Microsoft.Extensions.DependencyInjection
#endif
open Microsoft.Extensions.Hosting

[<EntryPoint>]
let main args =
    let builder = FunctionsApplication.CreateBuilder(args)

#if (!NoHttp)
    builder.ConfigureFunctionsWebApplication() |> ignore

#endif
#if (!NoTelemetry)
    let telemetry = builder.Services.AddOpenTelemetry().UseFunctionsWorkerDefaults()

    if not (String.IsNullOrWhiteSpace(builder.Configuration.["APPLICATIONINSIGHTS_CONNECTION_STRING"])) then
        telemetry.UseAzureMonitorExporter() |> ignore

#endif
    builder.Build().Run()
    0
