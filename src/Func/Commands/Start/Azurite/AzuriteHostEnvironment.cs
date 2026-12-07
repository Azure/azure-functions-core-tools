// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Commands.Start.Azurite;

/// <inheritdoc cref="IAzuriteHostEnvironment" />
internal sealed class AzuriteHostEnvironment(IFileSystem fileSystem) : IAzuriteHostEnvironment
{
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public bool ExecutableExists(string candidatePath) => _fileSystem.GetFile(candidatePath).Exists;

    public string? GetPathVariable() => Environment.GetEnvironmentVariable("PATH");
}
