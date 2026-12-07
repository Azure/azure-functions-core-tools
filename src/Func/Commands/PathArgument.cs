// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// The shared <c>[path]</c> argument used by commands that operate on
/// a project directory (such as <c>func start</c>).
/// Binds to <see cref="CommandDirectory"/> so CLI-only display metadata stays
/// separate from the filesystem directory passed to workloads.
///
/// Existence checks and creation are the caller's responsibility via
/// <see cref="CommandDirectory.Exists"/> and its <see cref="CommandDirectory.Directory"/>.
///
/// A token that starts with <c>-</c> is never consumed as the path. It is left
/// unmatched so the owning command decides how to handle it: commands that treat
/// unmatched tokens as errors (the default) report it as unrecognized.
/// </summary>
internal sealed class PathArgument : Argument<CommandDirectory>
{
    private readonly IFileSystem _fileSystem;

    public PathArgument(IFileSystem fileSystem) : base("path")
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        Description = "The project directory to use (defaults to current directory)";
        // Accept the whole run of argument tokens so that tokens left behind after an option-like
        // token are returned in their original order; only the first token is ever used as the path.
        Arity = ArgumentArity.ZeroOrMore;
        CustomParser = ParseToken;
        DefaultValueFactory = _ => CommandDirectory.FromCurrentDirectory(_fileSystem);
        Validators.Add(LeaveOptionLikeTokenUnmatched);
    }

    private CommandDirectory ParseToken(ArgumentResult result)
    {
        string? token = result.Tokens.Count > 0 ? result.Tokens[0].Value : null;
        return string.IsNullOrEmpty(token) || token.StartsWith('-')
            ? CommandDirectory.FromCurrentDirectory(_fileSystem)
            : CommandDirectory.FromExplicitPath(token, _fileSystem);
    }

    private static void LeaveOptionLikeTokenUnmatched(ArgumentResult result)
    {
        if (result.Tokens.Count > 0)
        {
            result.OnlyTake(result.Tokens[0].Value.StartsWith('-') ? 0 : 1);
        }
    }
}
