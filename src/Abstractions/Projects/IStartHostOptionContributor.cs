// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Contributes stack-specific options to <c>azfunc run</c> and its <c>start</c> alias.
/// Register at most one contributor per stack in dependency injection.
/// </summary>
public interface IStartHostOptionContributor
{
    /// <summary>
    /// The stack whose projects receive the resulting configuration.
    /// </summary>
    public IProjectStack Stack { get; }

    /// <summary>
    /// Declares the options to include in parsing and help. The CLI reads this list once
    /// per command tree; reuse the same descriptor instances in <see cref="Configure"/>.
    /// </summary>
    /// <remarks>
    /// Declare options without defaults and apply stack-specific defaults in <see cref="Configure"/>.
    /// Shared options must agree on type and short name. To read a built-in <c>run</c> option,
    /// declare its primary name and type without adding an alias. Global option names and aliases are reserved.
    /// </remarks>
    public IReadOnlyList<FuncCommandOption> Options { get; }

    /// <summary>
    /// Translates this contributor's options into project preparation and host run adjustments.
    /// Return <see cref="StartHostConfiguration.Empty"/> when no adjustments are needed.
    /// </summary>
    /// <param name="options">Values for this invocation only. Do not retain this reader.</param>
    public StartHostConfiguration Configure(IFuncCommandOptionValues options);
}
