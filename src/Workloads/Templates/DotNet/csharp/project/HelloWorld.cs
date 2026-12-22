using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace TemplateNamespace;

public sealed class HelloWorld
{
    [Function(nameof(HelloWorld))]
    public IActionResult Run([HttpTrigger(AuthorizationLevel.Function, "get", "post")] HttpRequest request)
    {
        return new OkObjectResult("Hello, world!");
    }
}
