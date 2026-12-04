// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;

namespace Azure.Functions.Cli.Telemetry;

internal class TelemetryDirectoryProvider
{
    public bool TryCreateRoot([NotNullWhen(true)] out string? telemetryRoot)
    {
        telemetryRoot = null;
        string userProfile = GetUserProfilePath();
        if (string.IsNullOrWhiteSpace(userProfile) || !Path.IsPathFullyQualified(userProfile))
        {
            return false;
        }

        string functionsDirectory = Path.Combine(userProfile, ".azure-functions");
        string candidate = Path.Combine(functionsDirectory, "telemetry");

        try
        {
            Directory.CreateDirectory(candidate);
            if (IsReparsePoint(functionsDirectory) || IsReparsePoint(candidate))
            {
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    candidate,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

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

    protected virtual string GetUserProfilePath() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
