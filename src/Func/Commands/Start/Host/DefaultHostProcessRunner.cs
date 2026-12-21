// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Net;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Hosting.Events;
using Microsoft.Extensions.Logging;

namespace Azure.Functions.Cli.Commands.Start.Host;

internal sealed class DefaultHostProcessRunner(
    HostProcessStartInfoFactory startInfoFactory,
    IHostPortAvailability portAvailability,
    IHostProcessFactory processFactory,
    IHostProcessOutputParser outputParser,
    ILogger<DefaultHostProcessRunner> logger,
    TimeProvider? timeProvider = null) : IHostProcessRunner
{
    private static readonly TimeSpan _shutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly HostProcessStartInfoFactory _startInfoFactory = startInfoFactory
        ?? throw new ArgumentNullException(nameof(startInfoFactory));
    private readonly IHostPortAvailability _portAvailability = portAvailability
        ?? throw new ArgumentNullException(nameof(portAvailability));
    private readonly IHostProcessFactory _processFactory = processFactory
        ?? throw new ArgumentNullException(nameof(processFactory));
    private readonly IHostProcessOutputParser _outputParser = outputParser
        ?? throw new ArgumentNullException(nameof(outputParser));
    private readonly ILogger _logger = logger
        ?? throw new ArgumentNullException(nameof(logger));
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<IHostEventStream> StartAsync(HostProcessStartContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        HostProcessLaunchInfo launchInfo = _startInfoFactory.Create(context);
        if (launchInfo.Port != 0 && !_portAvailability.IsAvailable(IPAddress.Parse(launchInfo.ListenUri.DnsSafeHost), launchInfo.Port))
        {
            throw new GracefulException(
                $"Port {launchInfo.Port} is unavailable. Close the process using that port, or specify another port using --port [-p].",
                isUserError: true);
        }

        string executablePath = launchInfo.StartInfo.FileName;
        IHostProcess process = _processFactory.Create(launchInfo.StartInfo);
        bool started = false;
        try
        {
            process.Start();
            started = true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw CreateStartFailure(executablePath, ex);
        }
        finally
        {
            if (!started)
            {
                await process.DisposeAsync();
            }
        }

        return new HostProcessEventStream(process, _outputParser, launchInfo, _shutdownTimeout, _timeProvider, context.OutputInterceptor, _logger);
    }

    private static GracefulException CreateStartFailure(string executablePath, Exception exception)
    {
        string message = $"Failed to start host process '{executablePath}': {exception.Message}";
        if (OperatingSystem.IsWindows() && executablePath.Length >= WindowsHostExecutableJunctions.MaxPath)
        {
            message += " Set FUNC_CLI_WORKLOADS_HOME to a short, writable folder, reinstall the workloads there, and try again.";
        }

        return new GracefulException(message, isUserError: true, verboseMessage: exception.ToString());
    }
}
