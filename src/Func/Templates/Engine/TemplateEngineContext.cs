// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.IO;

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
        CommandDirectory commandDirectory,
        TemplateEngineProjectContext? project = null,
        TemplateEngineBundleContext? bundle = null)
    {
        ArgumentNullException.ThrowIfNull(commandDirectory);
        CommandDirectory = commandDirectory;
        Project = project;
        Bundle = bundle;
    }

    public TemplateEngineContext(
        IDirectory commandDirectory,
        TemplateEngineProjectContext? project = null,
        TemplateEngineBundleContext? bundle = null)
        : this(new CommandDirectory(commandDirectory, wasExplicit: false), project, bundle)
    {
    }

    public CommandDirectory CommandDirectory { get; }

    public TemplateEngineProjectContext? Project { get; }

    public TemplateEngineBundleContext? Bundle { get; }
}

/// <summary>
/// Resolved Functions project the command targets.
/// </summary>
internal sealed record TemplateEngineProjectContext
{
    public TemplateEngineProjectContext(IDirectory rootDirectory, string? stack, string? language = null,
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

    public IDirectory RootDirectory { get; }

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
            && EqualityComparer<IDirectory>.Default.Equals(RootDirectory, other.RootDirectory)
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
