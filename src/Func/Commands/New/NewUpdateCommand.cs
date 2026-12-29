// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Updates one or all managed template packages using their recorded feeds.
/// </summary>
internal sealed class NewUpdateCommand : FuncCliCommand
{
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;

    private Argument<string?> PackageArgument { get; } = new("package-id")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Installed template package ID to update. Omit to update all managed template packages.",
    };

    private Option<bool> CheckOnlyOption { get; } = new("--check-only", "--dry-run")
    {
        Description = "Check for updates without changing installed packages.",
    };

    public NewUpdateCommand(ITemplaterFactory templaterFactory, IInteractionService interaction)
        : base("update", "Update one or all managed template packages from their recorded feeds.")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        Arguments.Add(PackageArgument);
        Options.Add(CheckOnlyOption);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool checkOnly = parseResult.GetValue(CheckOnlyOption);
        bool anyResults = false;
        bool anyFailed = false;
        try
        {
            string? packageId = parseResult.GetValue(PackageArgument);
            TemplateEngineContext context = new(WorkingDirectory.FromCwd());
            using Templater templater = checkOnly
                ? _templaterFactory.CreateForCheckOnly(context)
                : _templaterFactory.Create(context);
            await foreach (TemplatePackageUpdateResult result in templater.UpdatePackagesAsync(
                packageId, checkOnly, cancellationToken))
            {
                anyResults = true;
                string archiveNote = checkOnly && result.MissingArchive
                    ? $" The local package archive is missing; run '{Constants.CliName} new update' to repair it."
                    : string.Empty;
                if (result.ErrorMessage is not null)
                {
                    anyFailed = true;
                    string operation = checkOnly ? "Update check" : "Update";
                    _interaction.WriteError($"{operation} failed for template package '{result.PackageId}': {result.ErrorMessage}{archiveNote}");
                }
                else if (result.UpdatedVersion is null && result.Repaired)
                {
                    _interaction.WriteSuccess($"Repaired template package '{result.PackageId}' {result.PreviousVersion}; it is up to date.");
                }
                else if (result.UpdatedVersion is null)
                {
                    _interaction.WriteHint(
                        $"Template package '{result.PackageId}' {result.PreviousVersion} is up to date.{archiveNote}");
                }
                else if (checkOnly)
                {
                    _interaction.WriteHint(
                        $"Update available for template package '{result.PackageId}': {result.PreviousVersion} to {result.UpdatedVersion}.{archiveNote}");
                }
                else
                {
                    _interaction.WriteSuccess(
                        $"Updated template package '{result.PackageId}' from {result.PreviousVersion} to {result.UpdatedVersion}.");
                }
            }
        }
        catch (TemplatePackageException ex)
        {
            throw new GracefulException(ex.Message, ex, isUserError: true);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Cannot access local template storage. Check filesystem access and retry. {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Access to local template storage was denied. Check permissions and retry. {ex.Message}", ex, isUserError: true);
        }

        if (!anyResults)
        {
            _interaction.WriteHint($"No managed template packages installed. Run '{Constants.CliName} new install <package-id>' to install one.");
        }

        return anyFailed ? 1 : 0;
    }
}
