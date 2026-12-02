// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using Microsoft.TemplateEngine.Abstractions.TemplateFiltering;
using Microsoft.TemplateEngine.Edge;
using Microsoft.TemplateEngine.Edge.Settings;
using Microsoft.TemplateEngine.Utils;
using NuGet.Versioning;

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
        => ListTemplatesAsync("project", language, [], cancellationToken);

    /// <summary>
    /// Lists item templates for <paramref name="language"/> using the engine's package-manager filters, keeping
    /// the engine's match details for each candidate.
    /// </summary>
    public Task<TemplateResolutionResult> ListItemTemplatesAsync(string language, CancellationToken cancellationToken = default)
        => ListTemplatesAsync("item", language, [], cancellationToken);

    /// <summary>
    /// Matches an exact item identity first, falling back to exact short names in the same language.
    /// </summary>
    public async Task<TemplateResolutionResult> MatchItemTemplatesAsync(
        string language, string reference, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        TemplateResolutionResult matches = await ListTemplatesAsync("item", language, [IdentityFilter], cancellationToken);
        return matches.Templates.Count != 0
            ? matches
            : await ListTemplatesAsync("item", language, [ShortNameFilter], cancellationToken);

        MatchInfo IdentityFilter(ITemplateInfo template) => new(nameof(ITemplateInfo.Identity), reference,
            string.Equals(template.Identity, reference, StringComparison.OrdinalIgnoreCase)
                ? MatchKind.Exact : MatchKind.Mismatch);

        MatchInfo ShortNameFilter(ITemplateInfo template) => new(MatchInfo.BuiltIn.ShortName, reference,
            template.ShortNameList.Contains(reference, StringComparer.OrdinalIgnoreCase)
                ? MatchKind.Exact : MatchKind.Mismatch);
    }

    private async Task<TemplateResolutionResult> ListTemplatesAsync(string type, string language,
        Func<ITemplateInfo, MatchInfo?>[] filters, CancellationToken cancellationToken)
    {
        IReadOnlyList<ITemplateMatchInfo> matches = await FindCandidatesAsync(type, language, filters, cancellationToken);
        return new TemplateResolutionResult(
            [.. matches.Select(match => (FuncTemplateInfo.Create(match.Info, _settings), match))]);
    }

    private Task<IReadOnlyList<ITemplateMatchInfo>> FindCandidatesAsync(string type, string language,
        Func<ITemplateInfo, MatchInfo?>[] filters, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        return _packageManager.GetTemplatesAsync(WellKnownSearchFilters.MatchesAllCriteria,
            [WellKnownSearchFilters.TypeFilter(type), WellKnownSearchFilters.LanguageFilter(language), .. filters], cancellationToken);
    }

    public Task<ProjectTemplateSelection> FindApplicableItemsAsync(CancellationToken cancellationToken)
        => FindApplicableTemplatesAsync("item", null, cancellationToken);

    public Task<ProjectTemplateSelection> FindApplicableDefaultsAsync(string shortName, CancellationToken cancellationToken)
        => FindApplicableTemplatesAsync("project", shortName, cancellationToken);

    private async Task<ProjectTemplateSelection> FindApplicableTemplatesAsync(string type, string? shortName, CancellationToken cancellationToken)
    {
        if (Context.Project is not { Stack: { } stack, Language: { } language })
        {
            throw new InvalidOperationException("Template selection requires a resolved project stack and language.");
        }

        IReadOnlyList<ITemplateMatchInfo> matches = await FindCandidatesAsync(type, language, [], cancellationToken);
        IEnumerable<ITemplateInfo> candidates = matches.Select(match => match.Info)
            .Where(info => shortName is null || info.ShortNameList.Contains(shortName, StringComparer.OrdinalIgnoreCase));
        using TemplateConstraintManager manager = new(_settings);
        List<FuncTemplateInfo> available = [];
        List<ExcludedTemplate> excluded = [];
        foreach ((ITemplateInfo info, IReadOnlyList<TemplateConstraintResult> results) in await manager.EvaluateConstraintsAsync(candidates, cancellationToken))
        {
            string[] failures = [.. DescribeExclusions(info, stack, results)];
            if (failures.Length != 0)
            {
                excluded.Add(new(info, $"Template '{info.Identity}': {string.Join(" ", failures)}"));
                continue;
            }

            try
            {
                available.Add(FuncTemplateInfo.Create(info, _settings));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                excluded.Add(new(info, ex.Message, BrokenHost: true));
            }
        }

        return new(available, excluded, [.. matches.Select(match => match.Info.Identity)]);
    }

    private static IEnumerable<string> DescribeExclusions(ITemplateInfo info, string stack, IReadOnlyList<TemplateConstraintResult> results)
    {
        const string report = "Report this to the template author.";
        foreach (TemplateConstraintResult result in results.Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed))
        {
            string message = $"{result.ConstraintType} ({result.EvaluationStatus}): {result.LocalizedErrorMessage}";
            if (!string.IsNullOrWhiteSpace(result.CallToAction))
            {
                message += $" {result.CallToAction}";
            }

            yield return result.EvaluationStatus == TemplateConstraintResult.Status.NotEvaluated && result.CallToAction != report
                ? $"{message} {report}" : message;
        }

        if (!info.Constraints.Any(constraint => constraint.Type == "func-stack"))
        {
            if (!info.TagsCollection.TryGetValue("stack", out string? declared) || string.IsNullOrWhiteSpace(declared))
            {
                yield return $"No stack is declared through tags.stack or a func-stack constraint. {report}";
            }
            else if (!string.Equals(declared, stack, StringComparison.OrdinalIgnoreCase))
            {
                yield return $"The template requires a '{declared}' project; this project uses '{stack}'.";
            }
        }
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

    internal Task<IReadOnlyList<IManagedTemplatePackage>> GetManagedPackagesAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _packageManager.GetManagedTemplatePackagesAsync(true, cancellationToken);
    }

    /// <summary>
    /// Installs a resolved NuGet template package, replacing any other installed version and recording its feed.
    /// </summary>
    /// <remarks>
    /// The engine removes the previous version before downloading the new one, so a failed replacement leaves neither.
    /// </remarks>
    /// <exception cref="TemplatePackageException">Installation failed.</exception>
    /// <exception cref="IOException">Access to the template hive failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the template hive was denied.</exception>
    public async Task<TemplatePackageInstallResult> InstallPackageAsync(
        TemplatePackageReference package, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(package);

        TemplateNuGetPackage? previous = await FindPackageAsync(package.Id, cancellationToken);
        if (previous is not null && NuGetVersion.Parse(previous.Version!) == package.Version)
        {
            if (previous.Exists)
            {
                return TemplatePackageInstallResult.AlreadyInstalled;
            }

            UninstallResult removed = (await previous.ManagedProvider.UninstallAsync([previous], cancellationToken)).Single();
            if (!removed.Success)
            {
                throw new TemplatePackageException($"Could not repair '{package.Id}'. {removed.ErrorMessage}");
            }
        }

        InstallRequest request = new(previous?.Identifier ?? package.Id, package.Version.ToNormalizedString(),
            details: new Dictionary<string, string> { [TemplateNuGetPackage.SourceKey] = package.Source });
        IManagedTemplatePackageProvider provider = _packageManager.GetBuiltInManagedProvider(InstallationScope.Global);
        InstallResult result = (await provider.InstallAsync([request], cancellationToken)).Single();
        if (!result.Success)
        {
            throw new TemplatePackageException(
                $"Could not install '{package.Id}'. {result.ErrorMessage} Any previous version may have been removed; retry installation.");
        }

        return TemplatePackageInstallResult.Installed;
    }

    /// <summary>
    /// Removes an installed NuGet template package without contacting a feed.
    /// </summary>
    /// <exception cref="TemplatePackageException">The package is not installed or removal failed.</exception>
    /// <exception cref="IOException">Access to the template hive failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the template hive was denied.</exception>
    public async Task UninstallPackageAsync(string packageId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        TemplateCatalog.ValidatePackageId(packageId);

        TemplateNuGetPackage package = await FindPackageAsync(packageId, cancellationToken)
            ?? throw new TemplatePackageException(
                $"Template package '{packageId}' is not installed. Supply its NuGet package ID, not a template name.");
        UninstallResult result = (await package.ManagedProvider.UninstallAsync([package], cancellationToken)).Single();
        if (!result.Success)
        {
            throw new TemplatePackageException($"Could not uninstall '{packageId}'. {result.ErrorMessage}");
        }
    }

    private async Task<TemplateNuGetPackage?> FindPackageAsync(string packageId, CancellationToken cancellationToken)
        => (await GetManagedPackagesAsync(cancellationToken)).OfType<TemplateNuGetPackage>()
            .SingleOrDefault(package => string.Equals(package.Identifier, packageId, StringComparison.OrdinalIgnoreCase));
}

internal sealed record ProjectTemplateSelection(IReadOnlyList<FuncTemplateInfo> Available, IReadOnlyList<ExcludedTemplate> Excluded,
    IReadOnlyList<string> DiscoveredIdentities);

internal sealed record ExcludedTemplate(ITemplateInfo Template, string Reason, bool BrokenHost = false);
