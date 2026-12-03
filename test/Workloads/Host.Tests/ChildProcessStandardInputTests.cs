// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Workloads.Host.Interop;
using Azure.Functions.Cli.Workloads.Host.Startup;
using Microsoft.Win32.SafeHandles;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public sealed class ChildProcessStandardInputTests
{
    [Fact]
    public void RedirectToNull_KeepsHandleOpenUntilOriginalInputIsRestored()
    {
        INativeHandleApi nativeHandleApi = Substitute.For<INativeHandleApi>();
        using SafeFileHandle nullInput = new((nint)0x20, ownsHandle: false);
        nativeHandleApi.GetStandardInputHandle().Returns((nint)0x10);
        nativeHandleApi.OpenNullInput().Returns(nullInput);
        nativeHandleApi.When(api => api.SetStandardInputHandle((nint)0x10))
            .Do(_ => nullInput.IsClosed.Should().BeFalse());
        ChildProcessStandardInput input = new(nativeHandleApi);

        input.RedirectToNull();
        input.RedirectToNull();

        nativeHandleApi.Received(1).SetStandardInputHandle((nint)0x20);
        nullInput.IsClosed.Should().BeFalse();
        input.Dispose();
        input.Dispose();
        nativeHandleApi.Received(1).SetStandardInputHandle((nint)0x10);
        nullInput.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void RedirectToNull_WhenReplacementFails_DisposesNullHandleAndPropagatesError()
    {
        INativeHandleApi nativeHandleApi = Substitute.For<INativeHandleApi>();
        using SafeFileHandle nullInput = new((nint)0x20, ownsHandle: false);
        nativeHandleApi.OpenNullInput().Returns(nullInput);
        nativeHandleApi.When(api => api.SetStandardInputHandle((nint)0x20)).Throw(new Win32Exception(6));
        using ChildProcessStandardInput input = new(nativeHandleApi);

        input.Invoking(value => value.RedirectToNull()).Should().ThrowExactly<Win32Exception>();

        nullInput.IsClosed.Should().BeTrue();
    }

    [Fact]
    public void Dispose_WhenRestoreFails_DisposesNullHandleAndPropagatesError()
    {
        INativeHandleApi nativeHandleApi = Substitute.For<INativeHandleApi>();
        using SafeFileHandle nullInput = new((nint)0x20, ownsHandle: false);
        nativeHandleApi.GetStandardInputHandle().Returns((nint)0x10);
        nativeHandleApi.OpenNullInput().Returns(nullInput);
        nativeHandleApi.When(api => api.SetStandardInputHandle((nint)0x10)).Throw(new Win32Exception(6));
        ChildProcessStandardInput input = new(nativeHandleApi);
        input.RedirectToNull();

        input.Invoking(value => value.Dispose()).Should().ThrowExactly<Win32Exception>();

        nullInput.IsClosed.Should().BeTrue();
    }
}
