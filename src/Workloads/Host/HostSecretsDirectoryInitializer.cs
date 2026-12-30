// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.Versioning;

namespace Azure.Functions.Cli.Workloads.Host;

internal sealed class HostSecretsDirectoryInitializer : IHostSecretsDirectoryInitializer
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public void EnsureCreatedIfRequired(string secretsPath, bool secretsEnabled, string? storageType)
    {
        if (!RequiresLocalFiles(secretsEnabled, storageType))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(secretsPath);
            return;
        }

        string parentPath = Path.GetDirectoryName(secretsPath)
            ?? throw new ArgumentException("The secrets path must have a parent directory.", nameof(secretsPath));
        RestrictToOwner(parentPath);
        RestrictToOwner(secretsPath);
    }

    internal static bool RequiresLocalFiles(bool secretsEnabled, string? storageType)
        => secretsEnabled
            && !string.Equals(storageType, "kubernetes", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(storageType, "containerapps", StringComparison.OrdinalIgnoreCase);

    [UnsupportedOSPlatform("windows")]
    private static void RestrictToOwner(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath, UserOnly);

        // Remove non-owner bits without granting owner permissions that were not already present.
        UnixFileMode mode = File.GetUnixFileMode(directoryPath);
        UnixFileMode restrictedMode = mode & UserOnly;
        if (mode != restrictedMode)
        {
            File.SetUnixFileMode(directoryPath, restrictedMode);
        }
    }
}
