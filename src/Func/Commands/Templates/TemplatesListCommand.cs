// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Lists user-installed template packages independently of a Functions project.
/// </summary>
internal sealed class TemplatesListCommand : FuncCliCommand
{
    private readonly ITemplaterFactory _templaterFactory;
    private readonly IInteractionService _interaction;

    public Option<string?> FormatOption { get; } = new("--format")
    {
        Description = "Output format: plain or json. Defaults to plain.",
    };

    public TemplatesListCommand(ITemplaterFactory templaterFactory, IInteractionService interaction)
        : base("list", "List user-installed template packages (excluding workload templates).")
    {
        _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        Options.Add(FormatOption);
    }

    internal static bool ShouldSuppressAdvisories(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        if (parseResult.CommandResult.Command is not TemplatesListCommand list)
        {
            return false;
        }

        OptionResult? format = parseResult.GetResult(list.FormatOption);
        // Avoid changing parser errors or preempting help/version actions for malformed options.
        return format is not null && !format.Errors.Any() && format.Tokens.Count == 1
            && string.Equals(format.GetValueOrDefault<string?>(), "json", StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string? format = parseResult.GetValue(FormatOption);
        bool json = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase);
        if (format is not null
            && !string.Equals(format, "plain", StringComparison.OrdinalIgnoreCase)
            && !json)
        {
            throw new GracefulException($"--format must be one of: plain, json. Got '{format}'.", isUserError: true);
        }

        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(WorkingDirectory.FromCwd()));
        IReadOnlyList<TemplatePackageInfo> packages;
        try
        {
            packages = await templater.ListPackagesAsync(cancellationToken);
        }
        catch (IOException ex)
        {
            throw new GracefulException($"Cannot access local template storage. Check filesystem access and retry. {ex.Message}", ex, isUserError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new GracefulException($"Access to local template storage was denied. Check permissions and retry. {ex.Message}", ex, isUserError: true);
        }

        if (json)
        {
            _interaction.WriteJson(packages);
        }
        else if (packages.Count == 0)
        {
            _interaction.WriteHint("No user-installed template packages. Run 'func templates install <package-id>' to install one.");
        }
        else
        {
            _interaction.WriteTable(["Package ID", "Version", "Source"],
                packages.Select(package => new[] { package.PackageId, package.Version, package.Source }));
        }

        return 0;
    }
}
