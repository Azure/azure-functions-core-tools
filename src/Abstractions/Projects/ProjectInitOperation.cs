// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Identifies the template selection requested by init.
/// This public contract is consumed by independently shipped workloads.
/// </summary>
public enum ProjectInitOperation
{
    /// <summary>
    /// Creates a project, including forced reinitialization.
    /// </summary>
    Create,

    /// <summary>
    /// Adopts an existing project or completes its missing language configuration.
    /// </summary>
    Adopt,
}
