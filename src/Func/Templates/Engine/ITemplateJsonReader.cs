// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.TemplateEngine.Abstractions;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Reads a template's raw <c>template.json</c> and its additional configuration files from its mounted source.
/// </summary>
internal interface ITemplateJsonReader : IIdentifiedComponent
{
    /// <summary>
    /// Parses the raw <c>template.json</c> of <paramref name="template"/>, before the engine normalizes it.
    /// </summary>
    /// <param name="settings">The engine environment that mounts the template source.</param>
    /// <param name="template">The template to read.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parsed document, which the caller disposes.</returns>
    /// <exception cref="IOException">The template source can't be mounted or read.</exception>
    /// <exception cref="FileNotFoundException">The template's <c>template.json</c> is missing.</exception>
    /// <exception cref="JsonException">The <c>template.json</c> isn't valid JSON.</exception>
    public Task<JsonDocument> ReadAsync(IEngineEnvironmentSettings settings, ITemplateInfo template, CancellationToken cancellationToken);

    /// <summary>
    /// Parses one raw file named in the template's <c>additionalConfigFiles</c>, which sits beside its <c>template.json</c>.
    /// </summary>
    /// <param name="settings">The engine environment that mounts the template source.</param>
    /// <param name="template">The template that lists the file.</param>
    /// <param name="fileName">The file name, without a folder.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The parsed document, which the caller disposes.</returns>
    /// <exception cref="IOException">The template source can't be mounted or read.</exception>
    /// <exception cref="FileNotFoundException">The file is missing.</exception>
    /// <exception cref="JsonException">The file isn't valid JSON.</exception>
    public Task<JsonDocument> ReadAdditionalConfigAsync(
        IEngineEnvironmentSettings settings, ITemplateInfo template, string fileName, CancellationToken cancellationToken);
}
