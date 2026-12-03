// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands;

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Optional capability of an initializer that processes existing projects without scaffolding.
/// </summary>
public interface IProjectAdopter
{
    /// <summary>
    /// The subset of registered init options this workload supports for an existing project.
    /// </summary>
    public IReadOnlyList<Option> AdoptionOptions { get; }

    /// <summary>
    /// Validates adoption or repair and returns additional stack attributes to record, such as a package manager.
    /// Do not write project files. The CLI persists missing facts and never replaces an existing attribute.
    /// </summary>
    public Task<IReadOnlyDictionary<string, string>> AdoptAsync(InitContext context, ParseResult options, CancellationToken cancellationToken);
}
