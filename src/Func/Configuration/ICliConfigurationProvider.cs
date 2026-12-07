// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Configuration;

/// <summary>
/// Provides scoped CLI configuration roots.
/// </summary>
internal interface ICliConfigurationProvider
{
    public IConfiguration GetUserConfiguration();

    public IConfiguration GetProjectConfiguration(IDirectory projectDirectory);

    public IConfiguration GetEffectiveConfiguration(IDirectory projectDirectory);
}
