// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Python;

internal class PythonProjectStack(StackDescriptor descriptor) : IProjectStack
{
    private static readonly IReadOnlyDictionary<string, string> _v2Attributes =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["programmingModel"] = "v2" });

    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } = [new("python", "Python", "py")];

    public ValueTask<IEnumerable<KeyValuePair<string, string>>> ReadProjectAttributesAsync(
        DirectoryInfo projectDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return new(HasV2EntryPoint(projectDirectory, cancellationToken) ? _v2Attributes : ReadOnlyDictionary<string, string>.Empty);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A missing entry point or project directory cannot establish the programming model.
            return new(ReadOnlyDictionary<string, string>.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProjectAttributeResolutionException(
                $"Couldn't read Python project attributes in '{projectDirectory.FullName}': {ex.Message}", ex);
        }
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
