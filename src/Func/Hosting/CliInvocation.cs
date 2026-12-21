// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Azure.Functions.Cli.Hosting;

/// <summary>
/// Owns the services, parsed command, and workload usage lease selected for one CLI invocation.
/// </summary>
/// <remarks>
/// The built-in command tree classifies the arguments. Workloads are activated under a shared usage lease only when the
/// selected command needs them; the built-in host is disposed first, so at most one host is alive at a time.
/// </remarks>
internal sealed class CliInvocation : IDisposable
{
    private readonly IDisposable? _workloadUsage;

    private CliInvocation(IHost host, FuncRootCommand rootCommand, ParseResult parseResult, IDisposable? workloadUsage)
    {
        Host = host;
        RootCommand = rootCommand;
        ParseResult = parseResult;
        _workloadUsage = workloadUsage;
    }

    public IHost Host { get; }

    public FuncRootCommand RootCommand { get; }

    public ParseResult ParseResult { get; }

    /// <summary>
    /// Parses <paramref name="arguments"/> with the built-in command tree and activates workloads if the selected command
    /// needs them.
    /// </summary>
    /// <param name="onBuiltInParse">Receives the built-in parse before workload admission, so a failure there can honor
    /// the command's output contract.</param>
    /// <exception cref="GracefulException">Workload admission failed, or workload activation changed the selected command
    /// to one that must run without workloads.</exception>
    public static async Task<CliInvocation> CreateAsync(IInteractionService interaction, ConsoleInterruptCoordinator? interrupts,
        WorkloadPathsOptions paths, string[] arguments, Action<FuncRootCommand, ParseResult> onBuiltInParse, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(onBuiltInParse);

        ParserConfiguration configuration = Parser.CreateInvocationConfiguration();
        IHost? host = CliHostFactory.BuildWithoutWorkloadActivation(CreateBuilder(interaction, interrupts, paths));
        IDisposable? workloadUsage = null;
        bool transferred = false;
        try
        {
            FuncRootCommand rootCommand = Parser.CreateCommand(host.Services);
            ParseResult parseResult = Parser.Parse(rootCommand, arguments, configuration);
            onBuiltInParse(rootCommand, parseResult);

            WorkloadRequirement requirement = Parser.GetWorkloadRequirement(parseResult);
            if (requirement == WorkloadRequirement.None || (requirement == WorkloadRequirement.IfInstalled
                && (await host.Services.GetRequiredService<IWorkloadStore>().GetWorkloadsAsync(cancellationToken)).Count == 0))
            {
                transferred = true;
                return new(host, rootCommand, parseResult, workloadUsage: null);
            }

            host.Dispose();
            host = null;
            workloadUsage = AcquireWorkloadUsage(new WorkloadUsageLock(paths));
            host = await CliHostFactory.CreateHostAsync(CreateBuilder(interaction, interrupts, paths), cancellationToken);
            rootCommand = Parser.CreateCommand(host.Services);
            parseResult = Parser.Parse(rootCommand, arguments, configuration);
            if (parseResult.Errors.Count == 0 && Parser.GetWorkloadRequirement(parseResult) == WorkloadRequirement.None)
            {
                throw new CommandParsingException(
                    "The command changed after workloads were loaded. Check the arguments and any response files, then try again.");
            }

            transferred = true;
            return new(host, rootCommand, parseResult, workloadUsage);
        }
        finally
        {
            if (!transferred)
            {
                host?.Dispose();
                workloadUsage?.Dispose();
            }
        }
    }

    public void Dispose()
    {
        Host.Dispose();
        _workloadUsage?.Dispose();
    }

    private static HostApplicationBuilder CreateBuilder(IInteractionService interaction, ConsoleInterruptCoordinator? interrupts,
        WorkloadPathsOptions paths)
    {
        HostApplicationBuilder builder = CliHostFactory.CreateBuilder(interaction, interrupts);
        builder.Services.AddSingleton(paths);
        return builder;
    }

    private static IDisposable AcquireWorkloadUsage(WorkloadUsageLock usageLock)
    {
        try
        {
            return usageLock.Acquire(exclusive: false);
        }
        catch (WorkloadBusyException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Could not open the workload usage lock: {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Could not open the workload usage lock: {ex.Message}", ex, isUserError: true);
        }
    }
}
