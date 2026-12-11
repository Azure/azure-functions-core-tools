// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Describes a workload post action without exposing the underlying template engine.
/// </summary>
public sealed record PostAction
{
    /// <summary>
    /// Initializes a workload post action.
    /// </summary>
    /// <param name="actionId">The post-action identifier.</param>
    /// <param name="args">The action arguments.</param>
    /// <param name="description">The template author's description, if provided.</param>
    /// <param name="manualInstructions">The fallback instructions, if provided.</param>
    /// <param name="continueOnError">Whether execution continues after failure.</param>
    /// <exception cref="ArgumentNullException">The arguments are null.</exception>
    public PostAction(
        Guid actionId,
        IReadOnlyDictionary<string, string> args,
        string? description = null,
        string? manualInstructions = null,
        bool continueOnError = false)
    {
        ActionId = actionId;
        Args = args ?? throw new ArgumentNullException(nameof(args));
        Description = description;
        ManualInstructions = manualInstructions;
        ContinueOnError = continueOnError;
    }

    /// <summary>
    /// Gets the action ID matched to the processor.
    /// </summary>
    public Guid ActionId { get; }

    /// <summary>
    /// Gets the action's arguments.
    /// </summary>
    public IReadOnlyDictionary<string, string> Args { get; }

    /// <summary>
    /// Gets the template author's description of the action.
    /// </summary>
    public string? Description { get; }

    /// <summary>
    /// Gets the fallback instructions displayed when processing fails.
    /// </summary>
    public string? ManualInstructions { get; }

    /// <summary>
    /// Gets whether the template allows the dispatcher to continue after this action fails.
    /// </summary>
    public bool ContinueOnError { get; }
}
