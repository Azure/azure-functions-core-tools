// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.TemplateEngine.Edge;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Template Engine environment that disables the global-settings file watcher, which can race with installs for the settings lock.
/// </summary>
internal sealed class TemplateEngineEnvironment() : DefaultEnvironment(CreateVariables())
{
    internal const string DisableFileWatcherVariable = "TEMPLATE_ENGINE_DISABLE_FILEWATCHER";

    private static Dictionary<string, string> CreateVariables() =>
        new(FetchEnvironmentVariables(), StringComparer.OrdinalIgnoreCase)
        {
            [DisableFileWatcherVariable] = "1",
        };
}