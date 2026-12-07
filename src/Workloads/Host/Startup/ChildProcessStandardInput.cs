// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Host.Interop;
using Microsoft.Win32.SafeHandles;

namespace Azure.Functions.Cli.Workloads.Host.Startup;

/// <summary>
/// Gives child processes NUL stdin while the host monitors its original input pipe.
/// </summary>
internal sealed class ChildProcessStandardInput(INativeHandleApi nativeHandleApi) : IDisposable
{
    private readonly INativeHandleApi _nativeHandleApi = nativeHandleApi ?? throw new ArgumentNullException(nameof(nativeHandleApi));
    private SafeFileHandle? _nullInput;
    private nint _originalInput;

    public void RedirectToNull()
    {
        if (_nullInput is not null)
        {
            return;
        }

        nint originalInput = _nativeHandleApi.GetStandardInputHandle();
        SafeFileHandle nullInput = _nativeHandleApi.OpenNullInput();
        try
        {
            _nativeHandleApi.SetStandardInputHandle(nullInput.DangerousGetHandle());
        }
        catch
        {
            nullInput.Dispose();
            throw;
        }

        _originalInput = originalInput;
        _nullInput = nullInput;
    }

    public void Dispose()
    {
        if (_nullInput is null)
        {
            return;
        }

        try
        {
            _nativeHandleApi.SetStandardInputHandle(_originalInput);
        }
        finally
        {
            _nullInput.Dispose();
            _nullInput = null;
        }
    }
}
