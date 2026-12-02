// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Immutable snapshot of the command context for a template engine environment.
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
        TemplateEngineBundleContext? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(commandDirectory);
        CommandDirectory = commandDirectory;
        Project = project;
        Bundle = bundle;
    }

    public WorkingDirectory CommandDirectory { get; }

    public TemplateEngineProjectContext? Project { get; }

    public TemplateEngineBundleContext? Bundle { get; }
}

/// <summary>
/// Resolved Functions project the command targets.
/// </summary>
internal sealed record TemplateEngineProjectContext
{
    public TemplateEngineProjectContext(WorkingDirectory rootDirectory, string? stack, string? language = null,
        IReadOnlyDictionary<string, string>? attributes = null, IReadOnlyDictionary<string, string>? templateValues = null)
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
        Attributes = Snapshot(attributes);
        TemplateValues = Snapshot(templateValues);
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

    public IReadOnlyDictionary<string, string> TemplateValues { get; }

    private static IReadOnlyDictionary<string, string> Snapshot(IReadOnlyDictionary<string, string>? values)
        => values is null || values.Count == 0 ? ReadOnlyDictionary<string, string>.Empty
            : new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase));

    public bool Equals(TemplateEngineProjectContext? other)
        => other is not null
            && EqualityComparer<WorkingDirectory>.Default.Equals(RootDirectory, other.RootDirectory)
            && string.Equals(Stack, other.Stack, StringComparison.Ordinal)
            && string.Equals(Language, other.Language, StringComparison.Ordinal)
            && HaveSameValues(Attributes, other.Attributes)
            && HaveSameValues(TemplateValues, other.TemplateValues);

    private static bool HaveSameValues(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
        => left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out string? value)
            && string.Equals(pair.Value, value, StringComparison.Ordinal));

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(RootDirectory);
        hash.Add(Stack, StringComparer.Ordinal);
        hash.Add(Language, StringComparer.Ordinal);
        AddValues(ref hash, Attributes);
        AddValues(ref hash, TemplateValues);
        return hash.ToHashCode();
    }

    private static void AddValues(ref HashCode hash, IReadOnlyDictionary<string, string> values)
    {
        hash.Add(values.Count);
        foreach ((string key, string value) in values.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            hash.Add(key, StringComparer.OrdinalIgnoreCase);
            hash.Add(value, StringComparer.Ordinal);
        }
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
