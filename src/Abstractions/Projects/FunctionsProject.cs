// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workers;

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Represents a resolved Azure Functions project.
/// </summary>
public abstract class FunctionsProject
{
    public abstract WorkingDirectory WorkingDirectory { get; }

    public abstract IProjectStack Stack { get; }

    /// <summary>
    /// Gets the detected language, or <c>null</c> if the project does not distinguish it.
    /// </summary>
    public virtual LanguageDescriptor? Language => null;

    public abstract bool SupportsExtensionBundles { get; }

    public abstract FunctionsWorkerReference WorkerReference { get; }

    /// <summary>
    /// Detects only attributes established by existing project files; uncertain facts must be omitted.
    /// </summary>
    /// <exception cref="IOException">Project files cannot be read or contain invalid data.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the project files is denied.</exception>
    public virtual Task<IReadOnlyDictionary<string, string>> DetectAttributesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyDictionary<string, string>>(ReadOnlyDictionary<string, string>.Empty);
    }

    public virtual Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public virtual Task CompleteHostRunAsync(FunctionsProjectHostRunCompletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
