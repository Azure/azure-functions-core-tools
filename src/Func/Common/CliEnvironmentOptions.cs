// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Common;

/// <summary>
/// Runtime environment options for the CLI process. Bind at startup and
/// inject via <see cref="Microsoft.Extensions.Options.IOptions{TOptions}"/>.
/// </summary>
internal sealed class CliEnvironmentOptions
{
    /// <summary>
    /// Base directory containing the running application. Defaults to
    /// <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    public string BaseDirectory { get; set; } = AppContext.BaseDirectory;

    /// <summary>
    /// Full path of the running executable. Defaults to
    /// <see cref="Environment.ProcessPath"/>.
    /// </summary>
    public string ProcessPath { get; set; } = Environment.ProcessPath ?? string.Empty;

    /// <summary>
    /// Arguments needed to invoke the current application through its process host.
    /// </summary>
    public string[] ProcessHostArguments { get; set; } =
        GetProcessHostArguments(Environment.ProcessPath ?? string.Empty, Environment.GetCommandLineArgs());

    internal static string[] GetProcessHostArguments(string processPath, string[] commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        if (commandLine.Length == 0 || string.IsNullOrEmpty(processPath))
        {
            return [];
        }

        string fullProcessPath = Path.GetFullPath(processPath);
        string entryPoint = Path.GetFullPath(commandLine[0]);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(fullProcessPath, entryPoint, comparison) ? [] : [commandLine[0]];
    }
}
