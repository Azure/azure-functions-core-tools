// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Identifies the template types recognized by the CLI.
/// </summary>
internal enum TemplateType
{
    /// <summary>
    /// The template has no type tag or declares an unrecognized type.
    /// </summary>
    Unknown,

    /// <summary>
    /// Creates a function in an existing project.
    /// </summary>
    Item,

    /// <summary>
    /// Creates a Functions project.
    /// </summary>
    Project,
}
