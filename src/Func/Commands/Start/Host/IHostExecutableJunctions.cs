// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <summary>
/// Provides short launch paths for host executables whose installed path is too long for Windows to start.
/// </summary>
internal interface IHostExecutableJunctions
{
    /// <summary>
    /// Returns a launch path through a junction shared by every run of the same host directory.
    /// </summary>
    /// <returns>A lease that keeps the junction from being removed or retargeted, and removes it on disposal if no other run uses it.</returns>
    /// <exception cref="IOException">The junction could not be created or used.</exception>
    [SupportedOSPlatform("windows")]
    public IDisposable Acquire(string executablePath, out string launchPath);

    /// <summary>
    /// Removes junctions that no run is using, including entries left behind by interrupted runs.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public void PruneUnused();
}
