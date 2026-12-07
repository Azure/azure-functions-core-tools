// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Binds <c>--output</c> / <c>-o</c> to a working directory without checking or creating it.
/// Defaults to the current directory when omitted.
/// </summary>
internal sealed class OutputOption : Option<CommandDirectory>
{
    private readonly IFileSystem _fileSystem;

    public OutputOption(IFileSystem fileSystem) : base("--output", "-o")
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        Description = "The output directory (defaults to the current directory).";
        Arity = ArgumentArity.ExactlyOne;
        CustomParser = ParseToken;
        DefaultValueFactory = _ => CommandDirectory.FromCurrentDirectory(_fileSystem);
    }

    private CommandDirectory? ParseToken(ArgumentResult result)
    {
        string token = result.Tokens[0].Value;
        if (string.IsNullOrWhiteSpace(token))
        {
            result.AddError("The output directory cannot be empty.");
            return null;
        }

        return CommandDirectory.FromExplicitPath(token, _fileSystem);
    }
}
