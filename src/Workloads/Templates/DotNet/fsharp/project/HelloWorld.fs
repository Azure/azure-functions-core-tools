namespace TemplateNamespace

open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Mvc
open Microsoft.Azure.Functions.Worker

type HelloWorld() =
    [<Function("HelloWorld")>]
    member _.Run([<HttpTrigger(AuthorizationLevel.Function, "get", "post")>] _request: HttpRequest) : IActionResult =
        OkObjectResult("Hello, world!") :> IActionResult
