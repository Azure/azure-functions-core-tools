// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Install;

/// <summary>
/// Thrown when another CLI process keeps a workload package locked longer than the CLI waits for it.
/// </summary>
/// <remarks>
/// Derives from <see cref="InvalidOperationException"/> because the operation isn't valid while another
/// process is changing the same package; commands translate it into a user-facing error.
/// </remarks>
internal sealed class WorkloadBusyException : InvalidOperationException
{
    public WorkloadBusyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
