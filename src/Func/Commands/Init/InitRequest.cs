// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Commands.Init;

/// <summary>
/// The values <c>func init</c> parsed before routing to a flow.
/// </summary>
/// <param name="WorkingDirectory">The project directory.</param>
/// <param name="TemplateName">The requested project template short name, if any.</param>
/// <param name="ProjectName">The requested project name, if any.</param>
/// <param name="RequestedStack">The requested stack, if any.</param>
/// <param name="Language">The requested language as given, if any; resolved against the stack's languages.</param>
/// <param name="Force">Whether the directory may be re-initialized.</param>
/// <param name="AllowScripts">The script consent policy, or null to use the dispatcher's console-dependent default.</param>
/// <param name="ReservedOptions">Options owned by <c>func init</c> that a template may not redefine.</param>
/// <param name="UnmatchedTokens">
/// Tokens not consumed by built-in options or the template name, bound against the selected template.
/// </param>
internal sealed record InitRequest(
    CommandDirectory WorkingDirectory,
    string? TemplateName,
    string? ProjectName,
    string? RequestedStack,
    string? Language,
    bool Force,
    AllowRunScripts? AllowScripts,
    IReadOnlyList<Option> ReservedOptions,
    IReadOnlyList<string> UnmatchedTokens);
