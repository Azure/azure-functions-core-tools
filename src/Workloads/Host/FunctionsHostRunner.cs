// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Host.Logging;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Azure.WebJobs.Script;
using Microsoft.Azure.WebJobs.Script.WebHost;
using Microsoft.Azure.WebJobs.Script.WebHost.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class FunctionsHostRunner(IHostSecretsDirectoryInitializer secretsDirectoryInitializer) : IFunctionsHostRunner
{
    // Contract with the CLI (see HostSecretsDirectory.EnvironmentVariable).
    internal const string SecretsPathEnvironmentVariable = "FUNC_CLI_SECRETS_PATH";
    private const string SecretStorageTypeEnvironmentVariable = "AzureWebJobsSecretStorageType";

    private readonly IHostSecretsDirectoryInitializer _secretsDirectoryInitializer = secretsDirectoryInitializer
        ?? throw new ArgumentNullException(nameof(secretsDirectoryInitializer));

    public async Task RunAsync(string[] args, bool enableAuth, CancellationToken cancellationToken)
    {
        ScriptApplicationHostOptions hostOptions = CreateHostOptions(Environment.CurrentDirectory, Environment.GetEnvironmentVariable(SecretsPathEnvironmentVariable));
        using ConfigurationManager cliConfiguration = new();
        cliConfiguration.AddCommandLine(args);

        using IWebHost host = WebHost.CreateDefaultBuilder(args)
            .UseSetting(WebHostDefaults.ApplicationKey, typeof(FunctionsHostStartup).Assembly.GetName().Name)
            .ConfigureAppConfiguration(configBuilder =>
            {
                configBuilder.AddEnvironmentVariables();
            })
            .ConfigureLogging((context, loggingBuilder) =>
            {
                loggingBuilder.ClearProviders();
                loggingBuilder.AddHostStructuredLogging();
                RawHostLogCaptureProvider.AddIfEnabled(loggingBuilder, context.Configuration);
            })
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<IStartup>(new FunctionsHostStartup(context.Configuration, enableAuth, hostOptions, cliConfiguration));
                services.AddSingleton<IDiagnosticEventRepository, DiagnosticEventNullRepository>();
                services.AddSingleton<IConfigureBuilder<ILoggingBuilder>, HostStructuredScriptLoggingBuilder>();
                services.AddSingleton<BoundHostAddressReader>();
                services.AddSingleton<HostListeningEventEmitter>();
            })
            .Build();

        ISecretManagerProvider secretManagerProvider = host.Services.GetRequiredService<ISecretManagerProvider>();
        _secretsDirectoryInitializer.EnsureCreatedIfRequired(
            hostOptions.SecretsPath,
            secretManagerProvider.SecretsEnabled,
            Environment.GetEnvironmentVariable(SecretStorageTypeEnvironmentVariable));

        RegisterStartupEmission(host.Services);
        await host.RunAsync(cancellationToken);
    }

    private static void RegisterStartupEmission(IServiceProvider services)
    {
        IHostApplicationLifetime lifetime = services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Register(static state =>
        {
            var services = (IServiceProvider)state!;
            services.GetRequiredService<HostListeningEventEmitter>().EmitSnapshot();
            HostFunctionMetadataEmitter.EmitSnapshot(services);
        }, services);
    }

    /// <summary>
    /// Creates the host options, storing secrets in the CLI-provided <paramref name="secretsPath"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="secretsPath"/> is missing or not an absolute path.</exception>
    internal static ScriptApplicationHostOptions CreateHostOptions(string scriptPath, string? secretsPath)
    {
        // Fail rather than fall back to a shared folder: the host is only launched by func, so a missing
        // path means an incompatible or tampered launch, and temp would mix keys across apps and users.
        if (string.IsNullOrWhiteSpace(secretsPath) || !Path.IsPathFullyQualified(secretsPath))
        {
            throw new InvalidOperationException(
                $"{SecretsPathEnvironmentVariable} must be set to an absolute path. Start the Functions host with 'azfunc run'.");
        }

        return new()
        {
            IsSelfHost = true,
            ScriptPath = scriptPath,
            LogPath = Path.Combine(Path.GetTempPath(), "LogFiles", "Application", "Functions"),
            SecretsPath = Path.GetFullPath(secretsPath),
        };
    }
}
