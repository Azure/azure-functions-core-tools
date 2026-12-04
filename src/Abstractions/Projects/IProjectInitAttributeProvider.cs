// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Optionally supplies the attributes recorded for a newly created project.
/// Implement this interface on an independently shipped project stack when it supplies attributes.
/// </summary>
public interface IProjectInitAttributeProvider
{
    /// <summary>
    /// Returns attributes before project files or configuration are created.
    /// </summary>
    public ValueTask<IReadOnlyDictionary<string, string>> GetNewProjectAttributesAsync(
        ProjectInitContext context, bool force, CancellationToken cancellationToken = default);
}
