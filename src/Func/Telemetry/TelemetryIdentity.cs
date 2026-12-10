// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Telemetry;

internal interface ITelemetryInstallation
{
    public string GetOrCreateIdentifier(string telemetryRoot);
}

internal sealed class TelemetryInstallation : ITelemetryInstallation
{
    private const string InstallationFileName = "installation.id";

    public string GetOrCreateIdentifier(string telemetryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        Directory.CreateDirectory(telemetryRoot);
        string path = Path.Combine(telemetryRoot, InstallationFileName);
        string installationId;
        if (File.Exists(path))
        {
            installationId = File.ReadAllText(path).Trim();
        }
        else
        {
            installationId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temporaryPath, installationId, Encoding.ASCII);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                try
                {
                    File.Move(temporaryPath, path);
                }
                catch (IOException) when (File.Exists(path))
                {
                    installationId = File.ReadAllText(path).Trim();
                }
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"azure-functions-cli:{installationId}"));
        return Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }
}

internal interface ITelemetryNoticeStore
{
    public bool IsRecorded(string funcHomeDirectory);

    public Task RecordAsync(string funcHomeDirectory, CancellationToken cancellationToken);
}

internal interface ITelemetryNoticePolicy
{
    public bool ShouldShowNotice();
}

internal sealed class TelemetryNoticePolicy(IProcessEnvironment environment) : ITelemetryNoticePolicy
{
    private readonly IProcessEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));

    public bool ShouldShowNotice() =>
        TelemetryConfiguration.TryGetConnectionString(
            Constants.TelemetryConnectionString,
            _environment.Get(TelemetryConfiguration.OptOutEnvironmentVariable),
            _environment.Get(TelemetryConfiguration.LegacyOptOutEnvironmentVariable),
            _environment.Get(TelemetryConfiguration.DotNetOptOutEnvironmentVariable),
            out _);
}

internal sealed class TelemetryNoticeStore : ITelemetryNoticeStore
{
    public bool IsRecorded(string funcHomeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(funcHomeDirectory);
        return File.Exists(Path.Combine(funcHomeDirectory, TelemetryConfiguration.NoticeMarkerFileName));
    }

    public async Task RecordAsync(string funcHomeDirectory, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(funcHomeDirectory);
        Directory.CreateDirectory(funcHomeDirectory);
        string path = Path.Combine(funcHomeDirectory, TelemetryConfiguration.NoticeMarkerFileName);
        await File.WriteAllTextAsync(path, DateTimeOffset.UtcNow.ToString("O"), cancellationToken);
    }
}
