// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Commands.Start.Host;

/// <summary>
/// Resolves the per-app folder, under the CLI home, where the Functions host stores file-based secrets.
/// </summary>
internal interface IHostSecretsDirectory
{
    /// <summary>
    /// Gets the secrets folder path for the project at <paramref name="projectPath"/>, without creating it.
    /// </summary>
    /// <param name="projectPath">The project's root directory.</param>
    /// <returns>The full path of the project's secrets folder.</returns>
    public string GetPath(string projectPath);
}
