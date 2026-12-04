// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Describes an installed stack and selects templates without generating project content.
/// This public contract is implemented by independently shipped workload assemblies.
/// </summary>
public interface IProjectStack
{
    public StackDescriptor Descriptor { get; }

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; }

    /// <summary>
    /// Selects the exact installed template identity for an init operation without modifying the project.
    /// </summary>
    /// <returns>The template identity, or null when adoption needs no template. Creation requires an identity.</returns>
    /// <exception cref="ArgumentNullException">The context is null.</exception>
    /// <exception cref="ArgumentException">The context specifies an unsupported language or operation.</exception>
    public ValueTask<string?> GetInitTemplateAsync(ProjectInitContext context, CancellationToken cancellationToken = default);
}
