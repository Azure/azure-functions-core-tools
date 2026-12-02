// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Abstractions.TemplateFiltering;
using Microsoft.TemplateEngine.Edge;
using Microsoft.TemplateEngine.Edge.Settings;
using Microsoft.TemplateEngine.Utils;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Command-scoped entry point for discovering templates installed in the func template engine.
/// </summary>
internal sealed class Templater : IDisposable
{
    private readonly EngineEnvironmentSettings _settings;
    private readonly TemplatePackageManager _packageManager;
    private bool _disposed;

    /// <summary>
    /// Initializes a templater for a command-scoped engine environment.
    /// </summary>
    /// <param name="context">The current command context.</param>
    /// <param name="settingsLocation">The engine settings directory.</param>
    /// <param name="components">The components to register with the engine.</param>
    public Templater(
        TemplateEngineContext context, string settingsLocation, IReadOnlyList<ICoreTemplateComponent> components)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsLocation);
        ArgumentNullException.ThrowIfNull(components);

        Context = context;
        _settings = new(new FuncTemplateEngineHost(context, components), settingsLocation: settingsLocation);
        _packageManager = new(_settings);
    }

    public TemplateEngineContext Context { get; }

    internal IEngineEnvironmentSettings Settings
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _settings;
        }
    }

    /// <summary>
    /// Lists the templates installed in the func template engine.
    /// </summary>
    public async Task<TemplateResolutionResult> ListAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IReadOnlyList<ITemplateInfo> templates = await _packageManager.GetTemplatesAsync(cancellationToken);
        return new TemplateResolutionResult(
            [.. templates.Select(template => FuncTemplateInfo.Create(template, _settings))]);
    }

    /// <summary>
    /// Lists project templates for <paramref name="language"/> using the engine's package-manager filters, keeping
    /// the engine's match details for each candidate.
    /// </summary>
    public Task<TemplateResolutionResult> ListProjectTemplatesAsync(string language, CancellationToken cancellationToken = default)
        => ListTemplatesAsync("project", language, cancellationToken);

    /// <summary>
    /// Lists item templates for <paramref name="language"/> using the engine's package-manager filters, keeping
    /// the engine's match details for each candidate.
    /// </summary>
    public Task<TemplateResolutionResult> ListItemTemplatesAsync(string language, CancellationToken cancellationToken = default)
        => ListTemplatesAsync("item", language, cancellationToken);

    /// <summary>
    /// Matches an exact item identity first, falling back to exact short names in the same language.
    /// </summary>
    public async Task<TemplateResolutionResult> MatchItemTemplatesAsync(
        string language, string reference, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        TemplateResolutionResult matches = await ListTemplatesAsync("item", language, cancellationToken, IdentityFilter);
        return matches.Templates.Count != 0
            ? matches
            : await ListTemplatesAsync("item", language, cancellationToken, ShortNameFilter);

        MatchInfo IdentityFilter(ITemplateInfo template) => new(nameof(ITemplateInfo.Identity), reference,
            string.Equals(template.Identity, reference, StringComparison.OrdinalIgnoreCase)
                ? MatchKind.Exact : MatchKind.Mismatch);

        MatchInfo ShortNameFilter(ITemplateInfo template) => new(MatchInfo.BuiltIn.ShortName, reference,
            template.ShortNameList.Contains(reference, StringComparer.OrdinalIgnoreCase)
                ? MatchKind.Exact : MatchKind.Mismatch);
    }

    private async Task<TemplateResolutionResult> ListTemplatesAsync(
        string type, string language, CancellationToken cancellationToken,
        params Func<ITemplateInfo, MatchInfo?>[] filters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        IReadOnlyList<ITemplateMatchInfo> matches = await _packageManager.GetTemplatesAsync(
            WellKnownSearchFilters.MatchesAllCriteria,
            [
                WellKnownSearchFilters.TypeFilter(type),
                WellKnownSearchFilters.LanguageFilter(language),
                .. filters
            ],
            cancellationToken);
        return new TemplateResolutionResult(
            [.. matches.Select(match => (FuncTemplateInfo.Create(match.Info, _settings), match))]);
    }

    /// <summary>
    /// Evaluates the template's constraints with the Template Engine's constraint manager.
    /// </summary>
    public async Task<IReadOnlyList<TemplateConstraintResult>> EvaluateConstraintsAsync(
        FuncTemplateInfo template, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(template);
        using TemplateConstraintManager manager = new(_settings);
        return (await manager.EvaluateConstraintsAsync([template.Template], cancellationToken)).Single().Result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _packageManager.Dispose();
        _settings.Dispose();
    }
}
