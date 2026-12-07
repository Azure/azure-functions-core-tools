// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Workloads.Host.Interop;

/// <summary>
/// Windows implementation of <see cref="INativeHandleApi"/> backed by the kernel32 handle APIs.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class Win32NativeHandleApi : INativeHandleApi
{
    private const uint HandleFlagInherit = 0x1;
    private const int StandardInputHandle = -10;

    public bool TryGetHandleFlags(nint handle, out uint flags) => GetHandleInformation(handle, out flags);

    public bool TryDisableInheritance(nint handle) => SetHandleInformation(handle, HandleFlagInherit, 0);

    public nint GetStandardInputHandle() => GetStdHandle(StandardInputHandle);

    // Non-inheritable on purpose: Process.Start duplicates the standard handles as inheritable
    // for each launch, so NUL reaches workers without leaking into other inheriting children.
    public SafeFileHandle OpenNullInput()
        => File.OpenHandle(@"\\.\NUL", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    public void SetStandardInputHandle(nint handle)
    {
        if (!SetStdHandle(StandardInputHandle, handle))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int standardHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetStdHandle(int standardHandle, nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetHandleInformation(nint hObject, out uint lpdwFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(nint hObject, uint dwMask, uint dwFlags);
}
