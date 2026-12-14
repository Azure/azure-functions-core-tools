// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Edge.Template;
using EnginePostAction = Microsoft.TemplateEngine.Abstractions.IPostAction;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// A post action to process and the template creation that produced it.
/// </summary>
internal sealed record EnginePostActionContext
{
    /// <summary>
    /// Initializes the engine context for a post action.
    /// </summary>
    /// <param name="environment">The template engine environment.</param>
    /// <param name="action">The action to process.</param>
    /// <param name="creationResult">The template creation result.</param>
    /// <param name="template">The template that produced the action.</param>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException">The creation result is missing effects, created outputs, or an output directory.</exception>
    public EnginePostActionContext(
        IEngineEnvironmentSettings environment,
        EnginePostAction action,
        ITemplateCreationResult creationResult,
        ITemplateInfo template)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(creationResult);
        ArgumentNullException.ThrowIfNull(template);
        if (creationResult.CreationEffects is null)
        {
            throw new ArgumentException("Creation effects are required.", nameof(creationResult));
        }

        if (creationResult.CreationResult is null)
        {
            throw new ArgumentException("A creation result is required.", nameof(creationResult));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(creationResult.OutputBaseDirectory, nameof(creationResult));

        Environment = environment;
        Action = action;
        CreationResult = creationResult;
        Template = template;
    }

    /// <summary>
    /// Gets the template engine environment.
    /// </summary>
    public IEngineEnvironmentSettings Environment { get; }

    /// <summary>
    /// Gets the action to process.
    /// </summary>
    public EnginePostAction Action { get; }

    /// <summary>
    /// Gets the template creation result.
    /// </summary>
    public ITemplateCreationResult CreationResult { get; }

    /// <summary>
    /// Gets the template that produced the action.
    /// </summary>
    public ITemplateInfo Template { get; }
}
