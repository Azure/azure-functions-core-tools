// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Immutable snapshot of the command context that every template engine operation in one command observes.
/// </summary>
/// <remarks>
/// Commands resolve these values before creating a <see cref="Templater"/>. Template host parameters come only from
/// this snapshot, and a missing project or bundle stays unavailable rather than being inferred.
/// </remarks>
internal sealed record TemplateEngineContext
{
    public TemplateEngineContext(
        WorkingDirectory commandDirectory,
        TemplateEngineProjectContext? project = null,
        TemplateEngineBundleContext? bundle = null,
        bool evaluateInstalledStacks = false)
    {
        ArgumentNullException.ThrowIfNull(commandDirectory);
        CommandDirectory = commandDirectory;
        Project = project;
        Bundle = bundle;
        EvaluateInstalledStacks = evaluateInstalledStacks;
    }

    public WorkingDirectory CommandDirectory { get; }

    public TemplateEngineProjectContext? Project { get; }

    public TemplateEngineBundleContext? Bundle { get; }

    /// <summary>
    /// Gets whether stack constraints check installed stacks instead of project requirements.
    /// </summary>
    public bool EvaluateInstalledStacks { get; }

    /// <summary>
    /// Creates a context suitable for listing templates, with the current working directory as the command directory
    /// and installed stacks evaluated.
    /// </summary>
    /// <returns>A template engine context.</returns>
    public static TemplateEngineContext ForListCommand()
    {
        // 'evaluateInstalledStacks' changes the behavior of our 'func-stack' constraint: instead of evaluating
        // the full constraint, it just assesses whether there is ANY installed stack that satisfies it.
        return new TemplateEngineContext(commandDirectory: WorkingDirectory.FromCwd(), evaluateInstalledStacks: true);
    }
}

/// <summary>
/// Resolved Functions project the command targets.
/// </summary>
internal sealed record TemplateEngineProjectContext
{
    public TemplateEngineProjectContext(WorkingDirectory rootDirectory, string? stack, string? language = null,
        IReadOnlyDictionary<string, string>? attributes = null)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        if (stack is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(stack);
        }

        if (language is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(language);
        }

        RootDirectory = rootDirectory;
        Stack = stack;
        Language = language;
        Attributes = new ReadOnlyDictionary<string, string>(attributes is null
            ? [with(StringComparer.OrdinalIgnoreCase)]
            : new Dictionary<string, string>(attributes, StringComparer.OrdinalIgnoreCase));
    }

    public WorkingDirectory RootDirectory { get; }

    /// <summary>
    /// Project stack, or <c>null</c> when the command did not resolve one.
    /// </summary>
    public string? Stack { get; }

    /// <summary>
    /// Project language, or <c>null</c> when the command did not resolve one.
    /// </summary>
    public string? Language { get; }

    public IReadOnlyDictionary<string, string> Attributes { get; }

    public bool Equals(TemplateEngineProjectContext? other)
        => other is not null
            && EqualityComparer<WorkingDirectory>.Default.Equals(RootDirectory, other.RootDirectory)
            && string.Equals(Stack, other.Stack, StringComparison.Ordinal)
            && string.Equals(Language, other.Language, StringComparison.Ordinal)
            && Attributes.Count == other.Attributes.Count
            && Attributes.All(pair => other.Attributes.TryGetValue(pair.Key, out string? value)
                && string.Equals(pair.Value, value, StringComparison.Ordinal));

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(RootDirectory);
        hash.Add(Stack, StringComparer.Ordinal);
        hash.Add(Language, StringComparer.Ordinal);
        foreach ((string key, string value) in Attributes.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            hash.Add(key, StringComparer.OrdinalIgnoreCase);
            hash.Add(value, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Resolved extension bundle the project targets.
/// </summary>
internal sealed record TemplateEngineBundleContext
{
    public TemplateEngineBundleContext(string id, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        Id = id;
        Version = version;
    }

    public string Id { get; }

    public string Version { get; }
}
