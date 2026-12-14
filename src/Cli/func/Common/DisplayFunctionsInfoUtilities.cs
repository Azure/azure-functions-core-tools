// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Extensions;
using Colors.Net;
using Microsoft.Azure.WebJobs.Extensions.Http;
using Microsoft.Azure.WebJobs.Script;
using Microsoft.Azure.WebJobs.Script.Description;
using static Azure.Functions.Cli.Common.OutputTheme;
using static Colors.Net.StringStaticMethods;

namespace Azure.Functions.Cli
{
    public static class DisplayFunctionsInfoUtilities
    {
        internal static void DisplayFunctionsInfo(ICollection<FunctionDescriptor> functions, HttpOptions httpOptions, Uri baseUri)
        {
            var allValidFunctions = functions.Where(f => !f.Metadata.IsDisabled());
            if (allValidFunctions.Any())
            {
                ColoredConsole
                    .WriteLine()
                    .WriteLine(DarkYellow("Functions:"))
                    .WriteLine();
            }

            DisplayHttpFunctions(functions, httpOptions, baseUri);
            DisplayNonHttpFunctionsInfo(functions);
            DisplayDisabledFunctions(functions);
        }

        private static void DisplayHttpFunctions(ICollection<FunctionDescriptor> functions, HttpOptions httpOptions, Uri baseUri)
        {
            var httpFunctions = functions.Where(f => f.Metadata.IsHttpFunction() && !f.Metadata.IsDisabled());
            foreach (var function in httpFunctions)
            {
                var binding = function.Metadata.Bindings.FirstOrDefault(b => b.Type != null && b.Type.Equals("httpTrigger", StringComparison.OrdinalIgnoreCase));
                var httpRoute = binding?.Raw?.GetValue("route", StringComparison.OrdinalIgnoreCase)?.ToString();
                httpRoute = httpRoute ?? function.Name;

                string[] methods = null;
                var methodsRaw = binding?.Raw?.GetValue("methods", StringComparison.OrdinalIgnoreCase)?.ToString();
                if (string.IsNullOrEmpty(methodsRaw) == false)
                {
                    methods = methodsRaw.Split(',');
                }

                string hostRoutePrefix = httpOptions.RoutePrefix ?? "api/";
                hostRoutePrefix = string.IsNullOrEmpty(hostRoutePrefix) || hostRoutePrefix.EndsWith("/")
                    ? hostRoutePrefix
                    : $"{hostRoutePrefix}/";

                var functionMethods = methods != null ? $"{CleanAndFormatHttpMethods(string.Join(",", methods))}" : null;
                var url = $"{baseUri.ToString().Replace("0.0.0.0", "localhost")}{hostRoutePrefix}{httpRoute}";
                var line = AccessibleOutput.Enabled
                    ? methods != null
                        ? AccessibleOutput.Row(("Name", function.Name), ("Trigger", "httpTrigger"), ("Methods", functionMethods), ("URL", url))
                        : AccessibleOutput.Row(("Name", function.Name), ("Trigger", "httpTrigger"), ("URL", url))
                    : $"\t{HttpFunctionNameColor($"{function.Name}:")} {HttpFunctionUrlColor(functionMethods)} {HttpFunctionUrlColor(url)}";
                ColoredConsole.WriteLine(line).WriteLine();
            }
        }

        private static string CleanAndFormatHttpMethods(string httpMethods)
        {
            return httpMethods.Replace(Environment.NewLine, string.Empty).Replace(" ", string.Empty)
                .Replace("\"", string.Empty).ToUpperInvariant();
        }

        private static void DisplayNonHttpFunctionsInfo(ICollection<FunctionDescriptor> functions)
        {
            var nonHttpFunctions = functions.Where(f => !f.Metadata.IsHttpFunction() && !f.Metadata.IsDisabled());
            foreach (var function in nonHttpFunctions)
            {
                var trigger = function.Metadata.Bindings.FirstOrDefault(b => b.Type != null && b.Type.EndsWith("Trigger", ignoreCase: true, null));
                var line = AccessibleOutput.Enabled
                    ? AccessibleOutput.Row(("Name", function.Name), ("Trigger", trigger?.Type ?? "Unknown"))
                    : $"\t{Yellow($"{function.Name}:")} {trigger?.Type}";
                ColoredConsole.WriteLine(line).WriteLine();
            }
        }

        private static void DisplayDisabledFunctions(ICollection<FunctionDescriptor> functions)
        {
            foreach (var function in functions.Where(f => f.Metadata.IsDisabled()))
            {
                ColoredConsole.WriteLine(WarningColor($"Function {function.Name} is disabled."));
            }
        }
    }
}
