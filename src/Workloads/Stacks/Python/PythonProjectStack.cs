// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Python;

internal class PythonProjectStack(StackDescriptor descriptor, PythonPackageManagerDetector detector) : IProjectStack
{
    private readonly PythonPackageManagerDetector _detector = detector ?? throw new ArgumentNullException(nameof(detector));

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [new("python", "Python", "py")];

    async ValueTask<IEnumerable<KeyValuePair<string, string>>> IProjectStack.ReadProjectAttributesAsync(
        DirectoryInfo projectDirectory, CancellationToken cancellationToken)
    {
        try
        {
            return (await GetProjectAttributesAsync(projectDirectory, cancellationToken)).ToEnumerable();
        }
        catch (PythonManifestReadException ex)
        {
            throw new ProjectAttributeResolutionException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Detects the current Python project attributes without supplying creation defaults.
    /// </summary>
    /// <exception cref="PythonManifestReadException">A project or required ancestor manifest could not be read.</exception>
    internal virtual ValueTask<PythonProjectAttributes> GetProjectAttributesAsync(
        DirectoryInfo projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        (PythonPackageManager? manager, bool workspaceMember) = _detector.Inspect(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        return new(new PythonProjectAttributes(manager, workspaceMember));
    }

    public ValueTask<string?> GetInitTemplateAsync(ProjectInitContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportedLanguages.Contains(context.Language))
        {
            throw new ArgumentException("The selected language is not supported by this stack.", nameof(context));
        }

        return context.Operation switch
        {
            ProjectInitOperation.Create => new("Azure.Functions.Cli.Python.Project.Python"),
            ProjectInitOperation.Adopt => new((string?)null),
            _ => throw new ArgumentException("The init operation is not supported.", nameof(context)),
        };
    }
}
