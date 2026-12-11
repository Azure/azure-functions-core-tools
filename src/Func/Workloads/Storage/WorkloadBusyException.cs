// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Thrown when another CLI process keeps the workload registry locked longer than the CLI waits for it, or changes a
/// workload while this process is starting to use it.
/// </summary>
/// <remarks>
/// Derives from <see cref="InvalidOperationException"/> because the operation isn't valid while another process is
/// changing workloads; commands translate it into a user-facing error.
/// </remarks>
internal sealed class WorkloadBusyException : InvalidOperationException
{
    public WorkloadBusyException(string message)
        : base(message)
    {
    }

    public WorkloadBusyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
