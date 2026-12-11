// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Common;

/// <summary>
/// Represents a user-friendly exception that should be displayed without a stack trace.
/// </summary>
public class GracefulException : Exception
{
    public GracefulException(string message, bool isUserError)
        : this(message, null, isUserError)
    {
    }

    public GracefulException(string message, bool isUserError, string? verboseMessage)
        : this(message, null, isUserError, verboseMessage)
    {
    }

    public GracefulException(string message, Exception? innerException = null, bool isUserError = false, string? verboseMessage = null)
        : base(message, innerException)
    {
        IsUserError = isUserError;
        VerboseMessage = verboseMessage;
    }

    public bool IsUserError { get; }

    public string? VerboseMessage { get; }
}

/// <summary>
/// Thrown when a command or file is not found.
/// </summary>
public class CommandUnknownException(string commandName) : GracefulException($"Unknown command: '{commandName}'", isUserError: true)
{
    public string CommandName { get; } = commandName;
}

/// <summary>
/// Thrown when command arguments fail to parse.
/// </summary>
public class CommandParsingException(string message) : GracefulException(message, isUserError: true)
{
}
