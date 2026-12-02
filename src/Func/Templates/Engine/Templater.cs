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
    /// Finds applicable templates of the given type for the resolved project. References match by exact identity before
    /// short name. If an item name is unknown, returns available alternatives.
    /// A host file error excludes that template, not its peers.
    /// </summary>
    /// <exception cref="InvalidOperationException">The caller did not supply a project stack and language.</exception>
    /// <exception cref="JsonException">Engine discovery could not parse template metadata.</exception>
    /// <exception cref="IOException">The engine could not read the template hive or a package.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the hive or a package was denied.</exception>
    public async Task<TemplateSelection> SelectTemplatesAsync(string type, string? reference, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Context.Project is not { Stack: { } stack, Language: { } language })
        {
            throw new InvalidOperationException("Template selection requires a resolved project stack and language.");
        }

        Task<IReadOnlyList<ITemplateMatchInfo>> FindAsync(params Func<ITemplateInfo, MatchInfo?>[] filters) =>
            _packageManager.GetTemplatesAsync(WellKnownSearchFilters.MatchesAllCriteria,
                [WellKnownSearchFilters.TypeFilter(type), WellKnownSearchFilters.LanguageFilter(language), .. filters], cancellationToken);

        IReadOnlyList<ITemplateMatchInfo> languageMatches = await FindAsync();
        IReadOnlyList<ITemplateMatchInfo> matches = languageMatches;
        if (!string.IsNullOrEmpty(reference))
        {
            MatchInfo IdentityFilter(ITemplateInfo info) => new(nameof(info.Identity), reference,
                string.Equals(info.Identity, reference, StringComparison.OrdinalIgnoreCase) ? MatchKind.Exact : MatchKind.Mismatch);
            MatchInfo ShortNameFilter(ITemplateInfo info) => new(MatchInfo.BuiltIn.ShortName, reference,
                info.ShortNameList.Contains(reference, StringComparer.OrdinalIgnoreCase) ? MatchKind.Exact : MatchKind.Mismatch);

            matches = await FindAsync(IdentityFilter);
            if (matches.Count == 0)
            {
                matches = await FindAsync(ShortNameFilter);
            }
        }

        bool unknownItem = type == "item" && matches.Count == 0 && !string.IsNullOrEmpty(reference);
        var candidates = (unknownItem ? languageMatches : matches).ToDictionary(match => match.Info.Identity);
        using TemplateConstraintManager manager = new(_settings);
        List<(FuncTemplateInfo, ITemplateMatchInfo)> available = [];
        List<ExcludedTemplate> excluded = [];
        IEnumerable<ITemplateInfo> templates = candidates.Values.Select(match => match.Info);
        foreach ((ITemplateInfo info, IReadOnlyList<TemplateConstraintResult> results) in await manager.EvaluateConstraintsAsync(templates, cancellationToken))
        {
            ITemplateMatchInfo match = candidates[info.Identity];
            (string Message, bool HasGuidance)[] failures = [.. DescribeExclusions(info, stack, results)];
            if (failures.Length != 0)
            {
                string reason = string.Join(" ", failures.Select(failure => failure.Message));
                excluded.Add(new(match, $"Template '{info.Identity}': {reason}", NeedsAuthorGuidance: failures.Any(failure => !failure.HasGuidance)));
                continue;
            }

            if (ReadCandidate(match, excluded) is { } template)
            {
                available.Add((template, match));
            }
        }

        // A named healthy item still warns about broken host files in the same language, without evaluating unrelated constraints.
        if (type == "item" && !string.IsNullOrEmpty(reference) && !unknownItem)
        {
            foreach (ITemplateMatchInfo other in languageMatches.Where(other => !candidates.ContainsKey(other.Info.Identity)))
            {
                ReadCandidate(other, excluded);
            }
        }

        return new(new TemplateResolutionResult(available), excluded, languageMatches.Count != 0, unknownItem);
    }

    private FuncTemplateInfo? ReadCandidate(ITemplateMatchInfo match, List<ExcludedTemplate> excluded)
    {
        try
        {
            return FuncTemplateInfo.Create(match.Info, _settings);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            excluded.Add(new(match, ex.Message, HostFileError: true));
            return null;
        }
    }

    private static IEnumerable<(string Message, bool HasGuidance)> DescribeExclusions(ITemplateInfo info, string stack, IReadOnlyList<TemplateConstraintResult> results)
    {
        const string report = "Report this to the template author.";
        foreach (TemplateConstraintResult result in results.Where(result => result.EvaluationStatus != TemplateConstraintResult.Status.Allowed))
        {
            string message = $"{result.ConstraintType} ({result.EvaluationStatus}): {result.LocalizedErrorMessage}";
            string? guidance = result.CallToAction;
            if (string.IsNullOrWhiteSpace(guidance) && result.EvaluationStatus == TemplateConstraintResult.Status.NotEvaluated)
            {
                guidance = report;
            }

            yield return string.IsNullOrWhiteSpace(guidance) ? (message, false) : ($"{message} {guidance}", true);
        }

        if (!info.Constraints.Any(constraint => constraint.Type == "func-stack"))
        {
            if (!info.TagsCollection.TryGetValue("stack", out string? declared) || string.IsNullOrWhiteSpace(declared))
            {
                yield return ($"No stack is declared through tags.stack or a func-stack constraint. {report}", true);
            }
            else if (!string.Equals(declared, stack, StringComparison.OrdinalIgnoreCase))
            {
                yield return ($"The template requires a '{declared}' project; this project uses '{stack}'.", false);
            }
        }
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

internal sealed record TemplateSelection(TemplateResolutionResult Available, IReadOnlyList<ExcludedTemplate> Excluded,
    bool HasLanguageTemplates, bool UnknownItem);

internal sealed record ExcludedTemplate(ITemplateMatchInfo Match, string Reason, bool HostFileError = false, bool NeedsAuthorGuidance = false)
{
    public bool MatchesReference => Match.MatchDisposition.Any(info => info.Kind == MatchKind.Exact
        && (info.Name == nameof(ITemplateInfo.Identity) || info.Name == MatchInfo.BuiltIn.ShortName));
}
