// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// The bound inputs for creating a project or function from a template.
/// </summary>
/// <param name="Output">The requested output directory.</param>
/// <param name="Template">The template reference, or <see langword="null"/> to select one.</param>
/// <param name="Name">The project or function name.</param>
/// <param name="Stack">The stack to use when creating a project.</param>
/// <param name="Language">The requested language.</param>
/// <param name="AllowScripts">The consent policy for template script post actions.</param>
/// <param name="NonInteractive">Whether prompting is refused.</param>
/// <param name="ReservedOptions">Options of the invoking command that a template may not redefine.</param>
/// <param name="TemplateTokens">Tokens left for the selected template to bind, in command-line order.</param>
internal sealed record TemplateCreationRequest(
    WorkingDirectory Output,
    string? Template,
    string? Name,
    string? Stack,
    string? Language,
    AllowRunScripts? AllowScripts,
    bool NonInteractive,
    IReadOnlyList<Option> ReservedOptions,
    IReadOnlyList<string> TemplateTokens);
