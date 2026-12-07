// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Azure.Functions.Cli.IO;
using Microsoft.Extensions.Configuration;

namespace Azure.Functions.Cli.Configuration;

internal sealed class LocalSettingsConfigurationProvider(
    IDirectory projectDirectory,
    ILocalSettingsProvider localSettingsProvider) : ConfigurationProvider
{
    private readonly IDirectory _projectDirectory = projectDirectory
        ?? throw new ArgumentNullException(nameof(projectDirectory));
    private readonly ILocalSettingsProvider _localSettingsProvider = localSettingsProvider ?? throw new ArgumentNullException(nameof(localSettingsProvider));

    public override void Load()
    {
        LocalSettingsSnapshot localSettings = _localSettingsProvider.Get(_projectDirectory);
        Dictionary<string, string?> data = [with(StringComparer.OrdinalIgnoreCase)];

        if (localSettings.Host?.LocalHttpPort is { } port)
        {
            data[$"{HostStartupOptions.SectionName}:{nameof(HostStartupOptions.Port)}"] = port.ToString(CultureInfo.InvariantCulture);
        }

        if (localSettings.Host?.LocalHttpAddress is { } address)
        {
            data[$"{HostStartupOptions.SectionName}:{nameof(HostStartupOptions.Address)}"] = address;
        }

        if (localSettings.Host?.Cors is { Length: > 0 } cors)
        {
            data[$"{HostStartupOptions.SectionName}:{nameof(HostStartupOptions.Cors)}"] = cors;
        }

        if (localSettings.Host?.CorsCredentials is { } corsCredentials)
        {
            data[$"{HostStartupOptions.SectionName}:{nameof(HostStartupOptions.CorsCredentials)}"] =
                corsCredentials.ToString(CultureInfo.InvariantCulture);
        }

        Data = data;
    }
}
