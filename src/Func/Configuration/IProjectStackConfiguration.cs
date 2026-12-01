// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Configuration;

/// <summary>
/// Reads project identity without discovering workloads; writes only resolved stack and language descriptors.
/// </summary>
internal interface IProjectStackConfiguration
{
    public ProjectStackSettings Read(DirectoryInfo projectDirectory);

    /// <summary>
    /// Reads and validates attributes only when a command needs them.
    /// </summary>
    public IReadOnlyDictionary<string, string> ReadAttributes(DirectoryInfo projectDirectory);

    /// <summary>
    /// Opens configuration without attributes for the general configuration provider. The caller owns the stream.
    /// </summary>
    public Stream? OpenConfigurationWithoutAttributes(DirectoryInfo projectDirectory);

    public Task CreateAsync(DirectoryInfo projectDirectory, IProjectStack stack, LanguageDescriptor? language,
        CancellationToken cancellationToken, bool initializationPending = false);

    public Task CreateWithAttributesAsync(DirectoryInfo directory, IProjectStack stack, LanguageDescriptor? language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken,
        bool initializationPending = false);

    /// <summary>
    /// Marks a newly created project complete only after its scaffolding and setup have succeeded.
    /// </summary>
    /// <exception cref="ProjectStackConfigurationException">The config changed or could not be updated.</exception>
    public Task CompleteInitializationAsync(DirectoryInfo directory, IProjectStack stack,
        CancellationToken cancellationToken);

    /// <summary>
    /// Adds detected attributes and an optional missing language without replacing existing values.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if missing facts were added and the configuration was written;
    /// otherwise <see langword="false"/> if no update was needed.
    /// </returns>
    public Task<bool> AddMissingFactsAsync(DirectoryInfo directory, IProjectStack stack, LanguageDescriptor? language,
        IReadOnlyDictionary<string, string> attributes, CancellationToken cancellationToken);

    public Task AddMissingLanguageAsync(DirectoryInfo projectDirectory, IProjectStack stack,
        LanguageDescriptor language, CancellationToken cancellationToken);
}

internal sealed record ProjectStackSettings(bool HasProjectConfig = false, string? StackIdentifier = null,
    string? Language = null, string? WorkerRuntime = null, bool IsAdoptable = false, bool InitializationPending = false)
{
    public const string StackSource = "stack.runtime in .func/config.json";
    public const string LanguageSource = "stack.language in .func/config.json";
    public const string WorkerRuntimeSource = "FUNCTIONS_WORKER_RUNTIME in local.settings.json";
}

internal sealed class ProjectStackConfigurationException(string message, Exception? innerException = null) : Exception(message, innerException);
