// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;

namespace Azure.Functions.Cli.Configuration;

/// <summary>
/// Loads <c>.func/config.json</c> into general configuration without <c>stack.attributes</c>.
/// </summary>
internal sealed class ProjectConfigurationJsonSource : JsonConfigurationSource
{
    public override IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        EnsureDefaults(builder);
        return new ProjectConfigurationJsonProvider(this);
    }
}
