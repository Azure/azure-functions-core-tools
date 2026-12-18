// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <summary>
/// Resolves the per-app folder, under the CLI home, where the Functions host stores file-based secrets.
/// </summary>
internal interface IHostSecretsDirectory
{
    /// <summary>
    /// Creates the secrets folder for the project at <paramref name="projectPath"/>, restricted to the current user on Unix.
    /// </summary>
    /// <param name="projectPath">The project's root directory.</param>
    /// <returns>The full path of the project's secrets folder.</returns>
    /// <exception cref="UnauthorizedAccessException">The folder can't be created or its permissions can't be changed.</exception>
    /// <exception cref="IOException">The folder can't be created.</exception>
    public string EnsureCreated(string projectPath);
}
