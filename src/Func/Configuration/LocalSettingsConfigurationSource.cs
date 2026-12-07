// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Configuration;

internal sealed class LocalSettingsConfigurationSource(
    IDirectory projectDirectory,
    ILocalSettingsProvider localSettingsProvider) : IConfigurationSource
{
    private readonly IDirectory _projectDirectory = projectDirectory
        ?? throw new ArgumentNullException(nameof(projectDirectory));
    private readonly ILocalSettingsProvider _localSettingsProvider = localSettingsProvider ?? throw new ArgumentNullException(nameof(localSettingsProvider));

    public IConfigurationProvider Build(IConfigurationBuilder builder)
        => new LocalSettingsConfigurationProvider(_projectDirectory, _localSettingsProvider);
}
