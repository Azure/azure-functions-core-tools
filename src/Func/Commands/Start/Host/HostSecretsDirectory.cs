// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <inheritdoc />
internal sealed class HostSecretsDirectory(CliConfigurationPathsOptions paths, IFileSystem fileSystem) : IHostSecretsDirectory
{
    /// <summary>
    /// The environment variable the host workload reads its secrets path from.
    /// </summary>
    public const string EnvironmentVariable = "FUNC_CLI_SECRETS_PATH";

    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly CliConfigurationPathsOptions _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public string EnsureCreated(string projectPath)
    {
        IDirectory appDirectory = _fileSystem.GetDirectory(Path.Combine(_paths.Home, "host", "secrets", GetAppKey(projectPath)));
        if (OperatingSystem.IsWindows())
        {
            // The CLI home inherits the user profile's ACL, which already excludes other standard users.
            appDirectory.Create();
        }
        else
        {
            EnsureUserOnly(appDirectory.Parent!);
            EnsureUserOnly(appDirectory);
        }

        return appDirectory.FullName;
    }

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

    [UnsupportedOSPlatform("windows")]
    private static void EnsureUserOnly(IDirectory directory)
    {
        directory.Create(UserOnly);

        // Create keeps an existing directory's mode, so tighten folders left with broader permissions.
        if ((directory.UnixFileMode & ~UserOnly) != 0)
        {
            directory.UnixFileMode = UserOnly;
        }
    }
}
