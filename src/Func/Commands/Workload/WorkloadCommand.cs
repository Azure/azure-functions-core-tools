// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands.Workload;

/// <summary>
/// Parent <c>azfunc workload</c> command. Subcommands manage workload installation,
/// inspection, and updates.
///
/// Parent-only: relies on <see cref="FuncCliCommand.ExecuteAsync"/>'s default
/// implementation to render help when invoked without a subcommand.
/// </summary>
internal sealed class WorkloadCommand : FuncCliCommand, IBuiltInCommand
{
    public WorkloadCommand(
        WorkloadListCommand listCommand,
        WorkloadInstallCommand installCommand,
        WorkloadUninstallCommand uninstallCommand,
        WorkloadUpdateCommand updateCommand,
        WorkloadSearchCommand searchCommand,
        WorkloadPruneCommand pruneCommand)
        : base(
            "workload",
            "Manage Azure Functions CLI workloads. "
            + "Each subcommand acts on a single workload package (install, uninstall, list, update, search, prune). "
            + $"For setting up a full dev environment for a stack, see '{Constants.CliName} setup'.")
    {
        ArgumentNullException.ThrowIfNull(listCommand);
        ArgumentNullException.ThrowIfNull(installCommand);
        ArgumentNullException.ThrowIfNull(uninstallCommand);
        ArgumentNullException.ThrowIfNull(updateCommand);
        ArgumentNullException.ThrowIfNull(searchCommand);
        ArgumentNullException.ThrowIfNull(pruneCommand);

        Subcommands.Add(listCommand);
        Subcommands.Add(installCommand);
        Subcommands.Add(uninstallCommand);
        Subcommands.Add(updateCommand);
        Subcommands.Add(searchCommand);
        Subcommands.Add(pruneCommand);
    }
}
