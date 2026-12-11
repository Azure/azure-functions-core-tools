// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Configuration;

namespace Azure.Functions.Cli.Templates;

/// <summary>
/// Provides configuration, reporting, and host defaults for workload template operations.
/// </summary>
/// <param name="configuration">The template environment configuration.</param>
/// <param name="reporter">The output sink, or null to discard reports.</param>
/// <exception cref="ArgumentNullException">The configuration is null.</exception>
public abstract class TemplateContext(IConfiguration configuration, IFunctionsReporter? reporter = null)
{
    /// <summary>
    /// Gets the template environment configuration, independent of host parameter defaults.
    /// </summary>
    public IConfiguration Configuration { get; } = configuration ?? throw new ArgumentNullException(nameof(configuration));

    /// <summary>
    /// Gets the sink for status and subprocess output.
    /// </summary>
    public IFunctionsReporter Reporter { get; } = reporter ?? NullFunctionsReporter.Instance;

    /// <summary>
    /// Tries to get a host parameter default. Contexts without a host return false.
    /// </summary>
    /// <param name="name">The host parameter name.</param>
    /// <param name="value">The value supplied by the host, if available.</param>
    /// <returns>Whether the host provides a default for the parameter.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    public virtual bool TryGetHostParamDefault(string name, out string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        value = null;
        return false;
    }
}
