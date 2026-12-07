// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Updates one or all managed template packages using their recorded feeds.
/// </summary>
internal sealed class TemplatesUpdateCommand : FuncCliCommand
{
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;
    private readonly IFileSystem _fileSystem;

    private Argument<string?> PackageArgument { get; } = new("package-id")
    {
        Arity = ArgumentArity.ZeroOrOne,
        Description = "Installed template package ID to update. Omit to update all managed template packages.",
    };

    public TemplatesUpdateCommand(
        ITemplaterFactory templaterFactory, IInteractionService interaction, IFileSystem fileSystem)
        : base("update", "Update one or all managed template packages from their recorded feeds.")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        Arguments.Add(PackageArgument);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool anyResults = false;
        bool anyFailed = false;
        try
        {
            using Templater templater = _templaterFactory.Create(new TemplateEngineContext(
                CommandDirectory.FromCurrentDirectory(_fileSystem)));
            await foreach (TemplatePackageUpdateResult result in templater.UpdatePackagesAsync(parseResult.GetValue(PackageArgument), cancellationToken))
            {
                anyResults = true;
                if (result.ErrorMessage is not null)
                {
                    anyFailed = true;
                    _interaction.WriteError($"Update failed for template package '{result.PackageId}': {result.ErrorMessage}");
                }
                else if (result.UpdatedVersion is null && result.Repaired)
                {
                    _interaction.WriteSuccess($"Repaired template package '{result.PackageId}' {result.PreviousVersion}; it is up to date.");
                }
                else if (result.UpdatedVersion is null)
                {
                    _interaction.WriteHint($"Template package '{result.PackageId}' {result.PreviousVersion} is up to date.");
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
            _interaction.WriteHint("No managed template packages installed. Run 'func templates install <package-id>' to install one.");
        }

        return anyFailed ? 1 : 0;
    }
}
