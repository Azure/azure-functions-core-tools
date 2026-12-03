// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Configuration;

/// <summary>
/// Reads project identity without discovering workloads; writes only resolved stack and language descriptors.
/// </summary>
internal interface IProjectStackConfiguration
{
    public ProjectStackSettings Read(DirectoryInfo projectDirectory);

    public Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a new config for the stack, language and attributes.
    /// </summary>
    public Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken);

    public Task AddMissingFactsAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken);
}

internal sealed record ProjectStackSettings(bool HasProjectConfig = false, string? StackIdentifier = null, string? Language = null, string? WorkerRuntime = null, bool IsAdoptable = false)
{
    public const string StackSource = "stack.runtime in .func/config.json";
    public const string LanguageSource = "stack.language in .func/config.json";
    public const string WorkerRuntimeSource = "FUNCTIONS_WORKER_RUNTIME in local.settings.json";

    /// <summary>
    /// The attributes saved in <c>.func/config.json</c>; empty when <see cref="AttributesReadError"/> is set.
    /// </summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>
    /// Why the saved attributes are invalid. Only commands that use attributes report it.
    /// </summary>
    public string? AttributesReadError { get; init; }
}

internal sealed class ProjectStackConfigurationException(string message, Exception? innerException = null) : Exception(message, innerException);
