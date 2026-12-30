// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Azure.WebJobs.Script;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class CliScriptJobHostOptionsSetup(IOptions<CliFunctionSelectionOptions> selection) : IPostConfigureOptions<ScriptJobHostOptions>
{
    private readonly IOptions<CliFunctionSelectionOptions> _selection = selection ?? throw new ArgumentNullException(nameof(selection));

    public void PostConfigure(string? name, ScriptJobHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        string[] functions = _selection.Value.Functions;
        if (functions.Length > 0)
        {
            // Replace the bound list rather than merging indexed entries with a longer host.json array.
            options.Functions = functions;
        }
    }
}
