// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;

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
        GetProcessHostArguments(Environment.GetCommandLineArgs(), GetEntryAssemblyLocation());

    internal static string[] GetProcessHostArguments(string[] commandLine, string? entryAssemblyLocation)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        if (commandLine.Length == 0 || string.IsNullOrEmpty(entryAssemblyLocation))
        {
            return [];
        }

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        // The runtime host supplies the managed assembly path; an apphost preserves its invocation name.
        return string.Equals(commandLine[0], entryAssemblyLocation, comparison) ? [entryAssemblyLocation] : [];
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty bundled assembly location correctly means no host argument.")]
    private static string? GetEntryAssemblyLocation() => Assembly.GetEntryAssembly()?.Location;
}
