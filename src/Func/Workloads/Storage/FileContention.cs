// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Recognizes failures to open a file because another handle holds an incompatible share mode or lock.
/// </summary>
internal static class FileContention
{
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const int WindowsLockViolation = unchecked((int)0x80070021);
    private const int LinuxWouldBlock = 11;
    private const int MacOSWouldBlock = 35;

    public static bool IsHeldByAnotherHandle(IOException exception)
    {
        if (OperatingSystem.IsWindows())
        {
            return exception.HResult is WindowsSharingViolation or WindowsLockViolation;
        }

        // On Unix .NET emulates share modes with flock, and the HResult is the raw errno from the failed call.
        return exception.HResult == (OperatingSystem.IsMacOS() ? MacOSWouldBlock : LinuxWouldBlock);
    }
}
