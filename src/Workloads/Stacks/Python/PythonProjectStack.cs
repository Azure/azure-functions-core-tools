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
    /// <exception cref="ProjectAttributeResolutionException">Programming-model evidence could not be read.</exception>
    internal virtual ValueTask<PythonProjectAttributes> GetProjectAttributesAsync(
        DirectoryInfo projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        (PythonPackageManager? manager, bool workspaceMember) = _detector.Inspect(projectDirectory);
        bool hasV2ProgrammingModel;
        try
        {
            hasV2ProgrammingModel = HasV2EntryPoint(projectDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A missing entry point or project directory cannot establish the programming model.
            hasV2ProgrammingModel = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectAttributeResolutionException(
                $"Couldn't read Python project attributes in '{projectDirectory.FullName}': {ex.Message}", ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(new PythonProjectAttributes(manager, workspaceMember, hasV2ProgrammingModel));
    }

    internal virtual bool HasV2EntryPoint(DirectoryInfo directory, CancellationToken cancellationToken)
    {
        string entryPoint = Path.Combine(directory.FullName, "function_app.py");
        if ((File.GetAttributes(entryPoint) & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }

        using FileStream stream = File.OpenRead(entryPoint);
        if (HasLegacyFunction(directory))
        {
            return false;
        }

        foreach (DirectoryInfo child in directory.EnumerateDirectories())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((child.Attributes & FileAttributes.ReparsePoint) == 0 && HasLegacyFunction(child))
            {
                return false;
            }
        }

        return true;
    }

    private bool HasLegacyFunction(DirectoryInfo directory)
    {
        try
        {
            // File.Exists hides access errors, which must not be mistaken for absent v1 metadata.
            _ = File.GetAttributes(Path.Combine(directory.FullName, "function.json"));
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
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
