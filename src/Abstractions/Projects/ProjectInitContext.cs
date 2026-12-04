// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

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

/// <summary>
/// Supplies resolved project facts for template selection by independently shipped workloads.
/// </summary>
/// <param name="Operation">The init operation.</param>
/// <param name="Language">The resolved stack language.</param>
/// <param name="WorkingDirectory">The target project directory.</param>
/// <param name="ProjectName">The requested project name, if supplied.</param>
public sealed record ProjectInitContext(
    ProjectInitOperation Operation, LanguageDescriptor Language, WorkingDirectory WorkingDirectory, string? ProjectName);
