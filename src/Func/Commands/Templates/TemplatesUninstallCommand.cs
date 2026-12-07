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
/// Uninstalls a managed NuGet identity, not a template name.
/// </summary>
internal sealed class TemplatesUninstallCommand : FuncCliCommand
{
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;
    private readonly IFileSystem _fileSystem;

    private Argument<string> PackageArgument { get; } = new("package-id") { Description = "Template package ID to uninstall." };

    public TemplatesUninstallCommand(
        ITemplaterFactory templaterFactory, IInteractionService interaction, IFileSystem fileSystem)
        : base("uninstall", "Uninstall a managed template package.")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        Arguments.Add(PackageArgument);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string packageId = parseResult.GetValue(PackageArgument)!;
        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(
            CommandDirectory.FromCurrentDirectory(_fileSystem)));
        try
        {
            await templater.UninstallPackageAsync(packageId, cancellationToken);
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

        _interaction.WriteSuccess($"Uninstalled template package '{packageId}'.");
        return 0;
    }
}
