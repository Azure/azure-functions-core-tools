// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Supplies the defaults <c>func init</c> uses for a new project; an <see cref="IProjectStack"/> implements it when it has any.
/// </summary>
public interface INewProjectDefaults
{
    /// <summary>
    /// Gets the attributes written to <c>.func/config.json</c> before a new project's files are created.
    /// </summary>
    public IReadOnlyDictionary<string, string> Attributes { get; }
}
