// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Azure.Functions.Cli.Abstractions.Common;

namespace Azure.Functions.Cli.Telemetry;

internal class TelemetryDirectoryProvider
{
    public bool TryGetRoot(
        [NotNullWhen(true)] out string? funcHome,
        [NotNullWhen(true)] out string? telemetryRoot)
    {
        funcHome = GetFuncHomePath();
        telemetryRoot = null;
        if (string.IsNullOrWhiteSpace(funcHome) || !Path.IsPathFullyQualified(funcHome))
        {
            funcHome = null;
            return false;
        }

        telemetryRoot = Path.Combine(funcHome, "telemetry");
        return true;
    }

    public bool TryCreateRoot([NotNullWhen(true)] out string? telemetryRoot)
    {
        telemetryRoot = null;
        if (!TryGetRoot(out string? funcHome, out string? candidate))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(funcHome);
            if (IsReparsePoint(funcHome))
            {
                return false;
            }

            CreatePrivateDirectory(candidate);
            telemetryRoot = candidate;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    protected virtual string GetFuncHomePath() => FuncHomeResolver.Resolve();

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void CreatePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (IsReparsePoint(path))
        {
            throw new IOException($"Telemetry directory '{path}' cannot be a reparse point.");
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
