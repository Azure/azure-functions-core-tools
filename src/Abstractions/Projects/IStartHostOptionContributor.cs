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
    /// Shared options must agree on type, short name and default. To read a built-in option,
    /// declare its primary name and type without specifying a default or adding an alias.
    /// </remarks>
    public IReadOnlyList<FuncCommandOption> Options { get; }

    /// <summary>
    /// Translates this contributor's options into project preparation and host run adjustments.
    /// Return <see cref="StartHostConfiguration.Empty"/> when no adjustments are needed.
    /// </summary>
    /// <param name="options">Values for this invocation only. Do not retain this reader.</param>
    public StartHostConfiguration Configure(IFuncCommandOptionValues options);
}
