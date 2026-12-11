// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;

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

    /// <summary>
    /// Reads project attributes for a template run from the existing project files in the directory.
    /// </summary>
    /// <remarks>
    /// Implementations must not infer values from CLI options, defaults, or the selected language, must not modify
    /// the directory, and must omit any attribute they cannot determine from the files. The CLI does not persist the
    /// values and reads them again for each template run.
    /// </remarks>
    /// <param name="projectDirectory">The target directory, which may not exist when creating a project.</param>
    /// <param name="cancellationToken">A token to cancel detection.</param>
    /// <exception cref="ArgumentNullException">The project directory is null.</exception>
    /// <exception cref="ProjectAttributeResolutionException">
    /// The project's current state prevents detection. The CLI shows the message to the user and stops the template run.
    /// </exception>
    public ValueTask<IEnumerable<KeyValuePair<string, string>>> ReadProjectAttributesAsync(
        IDirectory projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        return new([]);
    }
}
