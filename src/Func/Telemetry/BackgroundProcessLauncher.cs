// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Abstractions.Common;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Telemetry;

internal class BackgroundProcessLauncher : IBackgroundProcessLauncher
{
    public void Start(string executablePath, string? entryAssemblyPath, string funcHomeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(funcHomeDirectory);

        ProcessStartInfo startInfo = new()
        {
            FileName = executablePath,
            WorkingDirectory = funcHomeDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            StartDetached = true,
        };
        if (entryAssemblyPath is not null)
        {
            startInfo.ArgumentList.Add(entryAssemblyPath);
        }

        startInfo.ArgumentList.Add(TelemetryUploadCommand.CommandName);
        startInfo.Environment[Constants.FuncHomeEnvironmentVariable] = funcHomeDirectory;

        using SafeFileHandle nullHandle = File.OpenNullHandle();
        startInfo.InheritedHandles = [];
        startInfo.StandardInputHandle = nullHandle;
        startInfo.StandardOutputHandle = nullHandle;
        startInfo.StandardErrorHandle = nullHandle;
        Start(startInfo);
    }

    protected virtual void Start(ProcessStartInfo startInfo) => Process.StartAndForget(startInfo);
}
