// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Re-launches the current func executable as a detached uploader with no window and no inherited stdio.
/// </summary>
internal sealed class UploaderProcessStarter : IUploaderProcessStarter
{
    /// <inheritdoc/>
    public void Start()
    {
        string processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Unable to resolve the current executable path.");
        string[] commandLine = Environment.GetCommandLineArgs();
        string? entryPath = commandLine.Length > 0 ? commandLine[0] : null;

        Process.StartAndForget(CreateStartInfo(processPath, entryPath, Path.GetTempPath()));
    }

    /// <summary>
    /// Builds the start info for the uploader. When func runs under the <c>dotnet</c> host, the entry
    /// assembly is passed through so the same build is launched.
    /// </summary>
    internal static ProcessStartInfo CreateStartInfo(string processPath, string? entryPath, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        ProcessStartInfo startInfo = new(processPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,

            // Own session / no console, so the uploader survives the terminal closing and Ctrl+C
            // in the parent's console doesn't reach it. Stdio goes to the null device.
            StartDetached = true,

            // Inherit only the null standard handles, never e.g. the parent's pipe to `| less`,
            // which would keep the reader waiting until the uploader exits.
            InheritedHandles = [],

            // Avoid pinning the user's working directory (Windows can't delete a directory in use).
            WorkingDirectory = workingDirectory,
        };

        RemoveOpenTelemetryEnvironmentVariables(startInfo.Environment);

        if (IsDotnetHost(processPath) && !string.IsNullOrWhiteSpace(entryPath))
        {
            startInfo.ArgumentList.Add(entryPath);
        }

        startInfo.ArgumentList.Add(TelemetryUploader.CommandName);
        return startInfo;
    }

    internal static void RemoveOpenTelemetryEnvironmentVariables(IDictionary<string, string?> environment)
    {
        foreach (string name in environment.Keys.Where(name => name.StartsWith("OTEL_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            environment.Remove(name);
        }
    }

    private static bool IsDotnetHost(string processPath)
    {
        return string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);
    }
}
