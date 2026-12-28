// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Commands.Start.Host;

internal sealed class HostProcessStartInfoFactory(IFileSystem fileSystem)
{
    public const int DefaultPort = 7071;
    public const string ExecutableBaseName = "Azure.Functions.Cli.Workloads.Host";
    public const string ScriptRootEnvironmentVariable = "AzureWebJobsScriptRoot";
    public const string AzureFunctionsEnvironmentVariable = "AZURE_FUNCTIONS_ENVIRONMENT";
    public const string WebsiteHostnameEnvironmentVariable = "WEBSITE_HOSTNAME";
    public const string AspNetCoreSuppressStatusMessagesEnvironmentVariable = "ASPNETCORE_SUPPRESSSTATUSMESSAGES";
    public const string HostingLifetimeLogLevelEnvironmentVariable = "Logging__LogLevel__Microsoft.Hosting.Lifetime";
    internal const string HttpsCapabilityFileName = "host-https-v1.txt";

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public HostProcessLaunchInfo Create(HostProcessStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string executablePath = ResolveExecutablePath(context.HostWorkload.ContentRoot);
        if (!_fileSystem.FileExists(executablePath))
        {
            throw new GracefulException(
                $"Host workload executable was not found at '{executablePath}'. Run '{Constants.CliName} workload install host --force' to repair the install.",
                isUserError: true);
        }

        int port = ResolvePort(context.Options.Port);
        IPAddress address = ResolveAddress(context.Options.Address);
        var endpoint = new IPEndPoint(address, port);
        StartHttpsOptions? https = context.Options.Https;
        if (https is not null && !_fileSystem.FileExists(Path.Combine(context.HostWorkload.ContentRoot, HttpsCapabilityFileName)))
        {
            throw new GracefulException(
                $"Host workload {context.HostWorkload.PackageVersion} does not support --https. "
                + $"Install a newer host with '{Constants.CliName} workload update host' or select a compatible version.",
                isUserError: true);
        }

        string scheme = https is null ? Uri.UriSchemeHttp : Uri.UriSchemeHttps;
        string listenUriText = string.Create(
            CultureInfo.InvariantCulture,
            $"{scheme}://{endpoint}");
        var listenUri = new Uri(listenUriText);
        bool useLocalhost = address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback)
            || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
        Uri localBaseUri = https is null
            ? new UriBuilder(listenUri) { Host = useLocalhost ? "localhost" : address.ToString() }.Uri
            : listenUri;

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = context.HostRunContext.StartupDirectory.FullName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        if (context.Options.EnableAuth)
        {
            startInfo.ArgumentList.Add("--enable-auth");
        }

        if (https is null)
        {
            startInfo.ArgumentList.Add("--urls");
            startInfo.ArgumentList.Add(listenUriText);
        }
        else
        {
            startInfo.ArgumentList.Add("--https-endpoint");
            startInfo.ArgumentList.Add(endpoint.ToString());
            startInfo.ArgumentList.Add("--https-cert");
            startInfo.ArgumentList.Add(https.CertificatePath);
            if (https.PasswordFilePath is { } passwordFile)
            {
                startInfo.ArgumentList.Add("--https-password-file");
                startInfo.ArgumentList.Add(passwordFile);
            }
        }

        foreach (KeyValuePair<string, string> pair in context.HostRunContext.EnvironmentVariables)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        // Set last, and drop any deferred copy the host would otherwise apply over it, so project
        // settings, workloads and the inherited environment can't redirect where keys are stored.
        startInfo.Environment.Remove(StartHostConfiguration.DeferredWorkerEnvironmentPrefix + HostSecretsDirectory.EnvironmentVariable);
        startInfo.Environment[HostSecretsDirectory.EnvironmentVariable] = context.SecretsPath;
        startInfo.Environment[ScriptRootEnvironmentVariable] = context.HostRunContext.StartupDirectory.FullName;
        startInfo.Environment[AzureFunctionsEnvironmentVariable] = "Development";
        if (port == 0)
        {
            // The actual authority is unknown until the host binds.
            startInfo.Environment.Remove(WebsiteHostnameEnvironmentVariable);
        }
        else
        {
            startInfo.Environment[WebsiteHostnameEnvironmentVariable] = localBaseUri.Authority;
        }
        startInfo.Environment.TryAdd(AspNetCoreSuppressStatusMessagesEnvironmentVariable, "true");
        startInfo.Environment[HostingLifetimeLogLevelEnvironmentVariable] = "None";

        return new HostProcessLaunchInfo(startInfo, port, listenUri,
            localBaseUri, context.HostWorkload.PackageVersion);
    }

    internal static string ResolveExecutablePath(string contentRoot)
    {
        string executableName = OperatingSystem.IsWindows()
            ? $"{ExecutableBaseName}.exe"
            : ExecutableBaseName;

        return Path.Combine(contentRoot, executableName);
    }

    private static int ResolvePort(int? port)
    {
        int resolved = port ?? DefaultPort;
        if (resolved is < 0 or > 65535)
        {
            throw new GracefulException("--port must be between 0 and 65535. Use 0 to let the OS assign an available port.", isUserError: true);
        }

        return resolved;
    }

    private static IPAddress ResolveAddress(string? address)
    {
        if (address is null)
        {
            return IPAddress.Loopback;
        }

        if (!IPAddress.TryParse(address, out IPAddress? parsed))
        {
            throw new GracefulException(
                $"Invalid --address or Host.LocalHttpAddress value '{address}'. Specify an IP address such as 127.0.0.1 or 0.0.0.0.",
                isUserError: true);
        }

        return parsed;
    }
}
