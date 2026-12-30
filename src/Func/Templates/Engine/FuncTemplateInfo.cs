// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Abstractions.Parameters;
using Microsoft.TemplateEngine.Edge.Template;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Wraps template engine metadata and the parsed CLI host configuration.
/// </summary>
/// <param name="template">The underlying template engine metadata.</param>
/// <param name="hostData">The parsed <c>func.host.json</c> configuration.</param>
/// <param name="settings">The engine environment that discovered the template, used to instantiate it.</param>
internal sealed class FuncTemplateInfo(ITemplateInfo template,
    FuncTemplateHostData hostData, IEngineEnvironmentSettings? settings = null)
    : ITemplateInfo
{
    private readonly IEngineEnvironmentSettings? _settings = settings;
    private readonly Lazy<IReadOnlyList<TemplateConstraintInfo>> _constraints =
        new(() => CreateConstraints(template.Constraints, template.TagsCollection));

    public ITemplateInfo Template { get; } = template ?? throw new ArgumentNullException(nameof(template));

    public FuncTemplateHostData HostData { get; } = hostData ?? throw new ArgumentNullException(nameof(hostData));

    public string? Author => Template.Author;

    public string? Description => Template.Description;

    public IReadOnlyList<string> Classifications => Template.Classifications;

    public string? DefaultName => Template.DefaultName;

    public string Identity => Template.Identity;

    public string? GroupIdentity => Template.GroupIdentity;

    public int Precedence => Template.Precedence;

    public string Name => Template.Name;

    public TemplateType Type => GetTemplateType(Template);

    public IReadOnlyDictionary<string, string> TagsCollection => Template.TagsCollection;

    public IParameterDefinitionSet ParameterDefinitions => Template.ParameterDefinitions;

    public string? ThirdPartyNotices => Template.ThirdPartyNotices;

    public IReadOnlyDictionary<string, IBaselineInfo> BaselineInfo => Template.BaselineInfo;

    public IReadOnlyList<string> ShortNameList => Template.ShortNameList;

    public IReadOnlyList<Guid> PostActions => Template.PostActions;

    public IReadOnlyList<TemplateConstraintInfo> Constraints => _constraints.Value;

    private static IReadOnlyList<TemplateConstraintInfo> CreateConstraints(
        IReadOnlyList<TemplateConstraintInfo> constraints, IReadOnlyDictionary<string, string> tags)
    {
        if (constraints.Any(constraint => string.Equals(constraint.Type, "func-stack", StringComparison.Ordinal))
            || !tags.TryGetValue("stack", out string? stack)
            || string.IsNullOrWhiteSpace(stack))
        {
            return constraints;
        }

        // We only add the "func-stack" constraint if it is not already present and the "stack" tag is defined.
        // We add it to assert the required stack is installed.
        return [.. constraints, new("func-stack", $$"""{"name":"{{JsonEncodedText.Encode(stack.Trim())}}"}""")];
    }

    public bool PreferDefaultName => Template.PreferDefaultName;

    public Guid GeneratorId => Template.GeneratorId;

    public string MountPointUri => Template.MountPointUri;

    public string ConfigPlace => Template.ConfigPlace;

    public string? LocaleConfigPlace => Template.LocaleConfigPlace;

    public string? HostConfigPlace => Template.HostConfigPlace;

    // Keep obsolete engine members available so this wrapper remains substitutable for ITemplateInfo.
#pragma warning disable CS0618
    public string ShortName => Template.ShortName;

    public IReadOnlyDictionary<string, ICacheTag> Tags => Template.Tags;

    public IReadOnlyDictionary<string, ICacheParameter> CacheParameters => Template.CacheParameters;

    public IReadOnlyList<ITemplateParameter> Parameters => Template.Parameters;

    public bool HasScriptRunningPostActions
    {
        get => Template.HasScriptRunningPostActions;
        set => Template.HasScriptRunningPostActions = value;
    }
#pragma warning restore CS0618

    /// <summary>
    /// Classifies a template from its engine metadata without loading its host configuration.
    /// </summary>
    internal static TemplateType GetTemplateType(ITemplateInfo template)
    {
        ArgumentNullException.ThrowIfNull(template);
        string? type = template.TagsCollection.GetValueOrDefault("type");
        if (string.Equals(type, "item", StringComparison.OrdinalIgnoreCase))
        {
            return TemplateType.Item;
        }

        return string.Equals(type, "project", StringComparison.OrdinalIgnoreCase) ? TemplateType.Project : TemplateType.Unknown;
    }

    /// <summary>
    /// Loads the selected CLI host configuration and wraps the template metadata.
    /// </summary>
    /// <exception cref="JsonException">The host configuration contains invalid metadata.</exception>
    /// <exception cref="FileNotFoundException">The declared host configuration file is missing.</exception>
    /// <exception cref="IOException">The template source cannot be mounted or the host configuration cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the host configuration is denied.</exception>
    public static FuncTemplateInfo Create(ITemplateInfo template, IEngineEnvironmentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(settings);

        return new(template, settings.ReadHostData(template), settings);
    }

    /// <summary>
    /// Instantiates this template into <paramref name="outputPath"/> through the template engine,
    /// which owns parameter conversion, defaults, validation, collision detection, and file creation.
    /// </summary>
    /// <param name="name">The requested output name, or <c>null</c> to use the output folder name.</param>
    /// <param name="outputPath">The directory the template creates content in.</param>
    /// <param name="parameters">Raw template parameter values keyed by parameter name.</param>
    /// <param name="force">Whether the engine may overwrite existing files.</param>
    /// <param name="dryRun">Whether to compute the creation effects without writing files.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="InvalidOperationException">
    /// The template was not discovered through a template engine environment.
    /// </exception>
    public async Task<ITemplateCreationResult> InstantiateAsync(string? name, string outputPath,
        IReadOnlyDictionary<string, string> parameters, bool force, bool dryRun,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(parameters);
        if (_settings is null)
        {
            throw new InvalidOperationException(
                $"Template '{Identity}' cannot be instantiated without a template engine environment.");
        }

        string fallbackName = Path.GetFileName(Path.TrimEndingDirectorySeparator(outputPath));
        var inputParameters = parameters.ToDictionary(pair => pair.Key, pair => (string?)pair.Value);
        TemplateCreator creator = new(_settings);
        return await creator.InstantiateAsync(
            Template,
            name,
            fallbackName,
            outputPath,
            inputParameters,
            forceCreation: force,
            dryRun: dryRun,
            cancellationToken: cancellationToken);
    }

    internal async Task<(ITemplateCreationResult Result, FunctionNameEvaluation? Name)> InstantiateItemAsync(
        string name, string outputPath, IReadOnlyDictionary<string, string> parameters, bool dryRun, CancellationToken cancellationToken)
    {
        using FuncTemplateEngineHost.FunctionNameCapture? capture = (_settings?.Host as FuncTemplateEngineHost)?.CaptureFunctionName();
        ITemplateCreationResult result = await InstantiateAsync(name, outputPath, parameters, force: false, dryRun, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!dryRun && result.Status == CreationResultStatus.Success)
        {
            capture?.Notice?.Invoke();
        }

        return (result, capture?.Evaluation);
    }
}
