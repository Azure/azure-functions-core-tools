// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Azure.Functions.Cli.Abstractions.Common;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class BackgroundProcessLauncher : IBackgroundProcessLauncher
{
    public void Start(string executablePath, string workingDirectory, string funcHomeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(funcHomeDirectory);

        ProcessStartInfo startInfo = new()
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            StartDetached = true,
        };
        startInfo.Environment[Constants.FuncHomeEnvironmentVariable] = funcHomeDirectory;

        Process.StartAndForget(startInfo);
    }
}
