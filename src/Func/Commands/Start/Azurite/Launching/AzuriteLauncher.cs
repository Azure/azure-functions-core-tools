// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;
using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Commands.Start.Azurite.Launching;

/// <summary>
/// Launches Azurite in either native or Docker mode. The launcher is pure
/// mechanism: it builds the right argv, starts the process, and wraps it in
/// an <see cref="IAzuriteProcess"/> handle. Readiness probing and orchestration
/// live elsewhere.
/// </summary>
internal sealed class AzuriteLauncher(IOptions<CliEnvironmentOptions> environmentOptions) : IAzuriteLauncher
{
    private static readonly TimeSpan _supervisorStartTimeout = TimeSpan.FromSeconds(10);

    private readonly CliEnvironmentOptions _environment =
        (environmentOptions ?? throw new ArgumentNullException(nameof(environmentOptions))).Value;

    public async Task<IAzuriteProcess> StartAsync(AzuriteLaunchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        (string fileName, IReadOnlyList<string> arguments) = request.Mode switch
        {
            AzuriteLaunchMode.Native => NativeAzuriteCommandBuilder.Build(request),
            AzuriteLaunchMode.Docker => DockerAzuriteCommandBuilder.Build(request),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Mode, "Unsupported launch mode."),
        };

        bool supervised = request.Mode == AzuriteLaunchMode.Native && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
        ProcessStartInfo psi = new()
        {
            FileName = supervised ? _environment.ProcessPath : fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            StartDetached = supervised,
            RedirectStandardInput = supervised,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (supervised)
        {
            foreach (string arg in _environment.ProcessHostArguments)
            {
                psi.ArgumentList.Add(arg);
            }

            psi.ArgumentList.Add(UnixAzuriteSupervisor.InvocationArgument);
            psi.ArgumentList.Add(fileName);
        }

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        Process process = new() { StartInfo = psi };

        try
        {
            if (!process.Start())
            {
                process.Dispose();
                throw new AzuriteLaunchException(
                    request.Mode,
                    fileName,
                    $"Failed to start Azurite via '{fileName}'.");
            }
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            throw new AzuriteLaunchException(
                request.Mode,
                fileName,
                $"Failed to start Azurite via '{fileName}': {ex.Message}",
                ex);
        }
        catch (Exception ex) when (ex is not AzuriteLaunchException)
        {
            process.Dispose();
            throw new AzuriteLaunchException(
                request.Mode,
                fileName,
                $"Failed to start Azurite via '{fileName}': {ex.Message}",
                ex);
        }

        var handle = new AzuriteProcess(process, request.Mode, request.ContainerName, supervised: supervised);
        if (!supervised)
        {
            return handle;
        }

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(_supervisorStartTimeout);
        bool started = false;
        try
        {
            await handle.WaitForSupervisedLaunchAsync(fileName, startup.Token);
            started = true;
            return handle;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AzuriteLaunchException(request.Mode, fileName, "The Azurite supervisor did not report startup in time.", ex);
        }
        finally
        {
            if (!started)
            {
                await handle.DisposeAsync();
            }
        }
    }
}
