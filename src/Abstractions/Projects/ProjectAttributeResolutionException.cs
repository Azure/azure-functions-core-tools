// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Reports an expected failure to detect project attributes, such as unreadable or malformed project files.
/// </summary>
/// <remarks>
/// Workloads throw this from <see cref="IProjectStack.ReadProjectAttributesAsync"/> so the CLI can report the failure
/// without treating other exceptions as user errors.
/// </remarks>
public sealed class ProjectAttributeResolutionException : Exception
{
    public ProjectAttributeResolutionException(string message)
        : base(message)
    {
    }

    public ProjectAttributeResolutionException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
