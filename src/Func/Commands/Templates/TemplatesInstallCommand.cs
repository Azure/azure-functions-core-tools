// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Installs one remote template package into the func hive.
/// </summary>
internal sealed class TemplatesInstallCommand : FuncCliCommand
{
    private readonly TemplateCatalog _catalog;
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;

    public Argument<string> PackageArgument { get; } = new("package-id") { Description = "Remote NuGet package ID to install." };

    public Option<string?> VersionOption { get; } = new("--version") { Description = "Exact SemVer version, including prerelease versions." };

    public Option<string?> SourceOption { get; } = new("--source")
    {
        Description = "Single HTTP(S) V3 NuGet feed. Default: FUNC_CLI_TEMPLATES_SOURCE, then nuget.org. NuGet.Config is not read.",
    };

    public Option<bool> PrereleaseOption { get; } = new("--prerelease") { Description = "Resolve the latest version including prereleases." };

    public TemplatesInstallCommand(TemplateCatalog catalog, ITemplaterFactory templaterFactory, IInteractionService interaction)
        : base("install", "Install a FuncTemplate package (latest stable by default).")
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        Arguments.Add(PackageArgument);
        Options.Add(VersionOption);
        Options.Add(SourceOption);
        Options.Add(PrereleaseOption);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        TemplatePackageReference package;
        try
        {
            package = await _catalog.ResolvePackageAsync(parseResult.GetValue(PackageArgument)!, parseResult.GetValue(VersionOption),
                parseResult.GetValue(SourceOption), parseResult.GetValue(PrereleaseOption), cancellationToken);
        }
        catch (Exception ex) when (ex is TemplatePackageException or ArgumentException)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }

        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(WorkingDirectory.FromCwd()));
        TemplatePackageInstallResult result;
        try
        {
            result = await templater.InstallPackageAsync(package, cancellationToken);
        }
        catch (TemplatePackageException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Cannot access the template hive. Check filesystem access and retry. {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Template hive access was denied. Check permissions and retry. {ex.Message}", ex, isUserError: true);
        }

        string version = package.Version.ToNormalizedString();
        _interaction.WriteSuccess(result == TemplatePackageInstallResult.Installed
            ? $"Installed template package '{package.Id}' {version}."
            : $"Template package '{package.Id}' {version} is already installed.");
        return 0;
    }
}
