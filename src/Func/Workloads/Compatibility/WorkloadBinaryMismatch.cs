// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Reflection;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Recognizes the runtime errors raised when workload code was compiled against CLI contracts that this CLI doesn't have.
/// </summary>
internal static class WorkloadBinaryMismatch
{
    /// <summary>
    /// Returns the missing-member or type-load exception in <paramref name="exception"/>'s inner chain, if any.
    /// </summary>
    public static Exception? Find(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is MissingMemberException or TypeLoadException or ReflectionTypeLoadException)
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the detail printed for <paramref name="mismatch"/>: its message, or, when the runtime gives none (a single-file
    /// CLI has no text for type-load failures), the type that couldn't be loaded, else the exception's type name.
    /// </summary>
    public static string Describe(Exception mismatch)
    {
        ArgumentNullException.ThrowIfNull(mismatch);
        if (!string.IsNullOrWhiteSpace(mismatch.Message))
        {
            return mismatch.Message;
        }

        return mismatch is TypeLoadException { TypeName.Length: > 0 } typeLoad ? $"Could not load type '{typeLoad.TypeName}'" : mismatch.GetType().Name;
    }

    /// <summary>
    /// Returns the first workload named by <paramref name="identifyWorkload"/> for an assembly on the exception's stack.
    /// </summary>
    /// <remarks>
    /// The runtime raises these errors when it compiles the calling method, so the workload frame is the caller of the
    /// missing member and appears on the stack even when the CLI invoked the workload.
    /// </remarks>
    public static WorkloadReference? FindWorkload(Exception mismatch, Func<Assembly, WorkloadReference?> identifyWorkload)
    {
        ArgumentNullException.ThrowIfNull(mismatch);
        ArgumentNullException.ThrowIfNull(identifyWorkload);

        foreach (StackFrame frame in new StackTrace(mismatch, fNeedFileInfo: false).GetFrames())
        {
            if (frame.GetMethod()?.DeclaringType?.Assembly is { } assembly && identifyWorkload(assembly) is { } workload)
            {
                return workload;
            }
        }

        return null;
    }
}
