// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.Configuration;

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <inheritdoc />
internal sealed class HostSecretsDirectory(CliConfigurationPathsOptions paths) : IHostSecretsDirectory
{
    /// <summary>
    /// The environment variable the host workload reads its secrets path from.
    /// </summary>
    public const string EnvironmentVariable = "FUNC_CLI_SECRETS_PATH";

    private readonly CliConfigurationPathsOptions _paths = paths ?? throw new ArgumentNullException(nameof(paths));

    public string GetPath(string projectPath)
        => Path.Combine(_paths.Home, "host", "secrets", GetAppKey(projectPath));

    internal static string GetAppKey(string projectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);

        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath));
        if (OperatingSystem.IsWindows())
        {
            normalized = normalized.ToLowerInvariant();
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}
