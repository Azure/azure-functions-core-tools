// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Loading;

namespace Azure.Functions.Cli.Console;

/// <summary>
/// Reports exceptions that no command handled. Missing-member and type-load errors raised from workload code are
/// reported as workload compatibility problems instead of unexpected errors.
/// </summary>
internal sealed class UnexpectedErrorReporter(
    IInteractionService interaction,
    ICliVersionProvider? cliVersion = null,
    Func<Assembly, WorkloadReference?>? identifyWorkload = null)
{
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
    private readonly ICliVersionProvider _cliVersion = cliVersion ?? AssemblyCliVersionProvider.Instance;
    private readonly Func<Assembly, WorkloadReference?> _identifyWorkload = identifyWorkload ?? WorkloadLoadContext.FindWorkload;

    /// <summary>Writes the error and returns the one-line message that was reported.</summary>
    public string Report(Exception exception, bool verbose)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Exception? mismatch = WorkloadBinaryMismatch.Find(exception);
        WorkloadReference? workload = mismatch is null ? null : WorkloadBinaryMismatch.FindWorkload(mismatch, _identifyWorkload);
        string message = workload is null
            ? $"An unexpected error occurred: {Describe(exception)}"
            : WorkloadCompatibilityMessages.BinaryMismatch(workload, _cliVersion.Version, WorkloadBinaryMismatch.Describe(mismatch!));
        _interaction.WriteError(message);
        if (mismatch is not null && workload is null)
        {
            _interaction.WriteHint(WorkloadCompatibilityMessages.UnattributedBinaryMismatchHint);
        }

        if (verbose)
        {
            _interaction.WriteError(exception.ToString());
        }

        return message;
    }

    private static string Describe(Exception exception)
        => string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
}
