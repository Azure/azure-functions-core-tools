// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Optionally supplies environment-dependent defaults for a stack's project templates.
/// </summary>
public interface ITemplateInitDefaults
{
    /// <summary>
    /// Returns native template parameter names and default values. Explicit values take precedence;
    /// undeclared parameters are ignored. Called once before the template preflight.
    /// </summary>
    public IReadOnlyDictionary<string, string> GetTemplateDefaults(
        string templateIdentity, InitContext context, IReadOnlyDictionary<string, string> explicitParameters);
}
