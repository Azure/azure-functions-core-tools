// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Starts the hidden <c>func __upload-telemetry</c> command as a detached background process.
/// </summary>
internal interface IUploaderProcessStarter
{
    /// <summary>
    /// Starts the uploader without waiting for it.
    /// </summary>
    /// <exception cref="System.ComponentModel.Win32Exception">The process could not be started.</exception>
    /// <exception cref="InvalidOperationException">The current executable could not be resolved.</exception>
    /// <exception cref="PlatformNotSupportedException">Detached processes are not supported on this platform.</exception>
    public void Start();
}
