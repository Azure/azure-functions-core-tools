// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Azure.Functions.Cli.Workloads.Host.Logging;
using Microsoft.Extensions.Logging;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class HostShell(IFunctionsHostRunner hostRunner)
{
    public const string EnableAuthArgument = "--enable-auth";

    private readonly IFunctionsHostRunner _hostRunner = hostRunner ?? throw new ArgumentNullException(nameof(hostRunner));

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        try
        {
            (bool enableAuth, string[] hostArgs, HostHttpsOptions? https) = ParseArguments(args);
            await _hostRunner.RunAsync(hostArgs, enableAuth, https, cancellationToken);
            return 0;
        }
        catch (HostHttpsException ex)
        {
            HostStructuredEventWriter.WriteLog("Host.Process", LogLevel.Error, new EventId(0, "HostHttpsError"),
                ex.Message, new Dictionary<string, object?>());
            return 1;
        }
    }

    private static (bool EnableAuth, string[] HostArgs, HostHttpsOptions? Https) ParseArguments(string[] args)
    {
        bool enableAuth = false;
        string? endpoint = null;
        string? certificate = null;
        string? passwordFile = null;
        List<string> hostArgs = [];

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case EnableAuthArgument:
                    enableAuth = true;
                    break;
                case "--https-endpoint":
                    endpoint = ReadValue(args, ref i);
                    break;
                case "--https-cert":
                    certificate = ReadValue(args, ref i);
                    break;
                case "--https-password-file":
                    passwordFile = ReadValue(args, ref i);
                    break;
                default:
                    hostArgs.Add(args[i]);
                    break;
            }
        }

        if (endpoint is null && certificate is null && passwordFile is null)
        {
            return (enableAuth, [.. hostArgs], null);
        }

        if (endpoint is null || !IPEndPoint.TryParse(endpoint, out IPEndPoint? bindEndpoint) || certificate is null
            || !Path.IsPathFullyQualified(certificate)
            || (passwordFile is not null && !Path.IsPathFullyQualified(passwordFile)))
        {
            throw new HostHttpsException("Invalid host HTTPS settings. Start the host with 'azfunc run --https --cert <pfx>'.");
        }

        return (enableAuth, [.. hostArgs], new HostHttpsOptions(bindEndpoint, certificate, passwordFile));
    }

    private static string ReadValue(string[] args, ref int index)
    {
        if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
        {
            throw new HostHttpsException("Missing host HTTPS settings. Start the host with 'azfunc run --https --cert <pfx>'.");
        }

        return args[index];
    }
}
