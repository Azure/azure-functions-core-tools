// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Workloads.DotNet.Templates;

/// <summary>
/// Adds package and project references to .NET projects after template creation.
/// </summary>
internal sealed class DotNetAddReferencePostActionProcessor : AddReferencePostAction<PostActionReference>
{
    private readonly IDotnetCliRunner _dotnetCli;
    private readonly DotNetProjectStack _stack;
    private readonly IProjectFileLocator _projectFileLocator;

    public DotNetAddReferencePostActionProcessor(
        IDotnetCliRunner dotnetCli, DotNetProjectStack stack, IProjectFileLocator projectFileLocator)
    {
        _dotnetCli = dotnetCli ?? throw new ArgumentNullException(nameof(dotnetCli));
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _projectFileLocator = projectFileLocator ?? throw new ArgumentNullException(nameof(projectFileLocator));
        RegisterReferenceHandlers(("package", AddPackageReferenceAsync), ("project", AddProjectReferenceAsync));
    }

    /// <inheritdoc />
    public override bool CanProcess(PostActionSelectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsCompatibleWith(_stack);
    }

    /// <inheritdoc />
    protected override bool TryFindTargets(PostActionContext context, out IReadOnlyList<IFile> targets)
    {
        ArgumentNullException.ThrowIfNull(context);
        targets = [];
        HashSet<string> extensions = [with(StringComparer.Ordinal)];
        if (context.Action.Args.TryGetValue("projectFileExtensions", out string? projectFileExtensions))
        {
            if (projectFileExtensions.IndexOfAny(['/', '\\', '*']) >= 0)
            {
                context.Reporter.WriteLog(
                    "The add-reference post action is misconfigured: "
                    + "'projectFileExtensions' must contain literal extensions.",
                    FunctionsReportSeverity.Error);
                return false;
            }

            extensions.UnionWith(projectFileExtensions.Split(';', StringSplitOptions.RemoveEmptyEntries));
        }

        IReadOnlyList<IFile> projects = _projectFileLocator.FindProjectFilesAtOrAbove(
            context.Outputs.OutputDirectory, extensions);
        if (projects.Count > 1)
        {
            StringBuilder message = new(
                "Found multiple project files, and the template doesn't say which one to use:");
            foreach (IFile project in projects)
            {
                message.AppendLine().Append('\t').Append(project.FullName);
            }

            context.Reporter.WriteLog(message.ToString(), FunctionsReportSeverity.Error);
            return false;
        }

        targets = projects;
        return true;
    }

    private Task<bool> AddPackageReferenceAsync(
        PostActionContext context,
        IFile target,
        PostActionReference reference,
        CancellationToken cancellationToken)
    {
        string targetName = context.Outputs.OutputDirectory.GetRelativePath(target);
        context.Reporter.ReportStatus(reference.Version is { Length: > 0 } version
            ? $"Adding package reference '{reference.Reference}' version '{version}' to '{targetName}'."
            : $"Adding package reference '{reference.Reference}' to '{targetName}'.");
        List<string> arguments = ["add", target.FullName, "package", reference.Reference];
        if (!string.IsNullOrWhiteSpace(reference.Version))
        {
            arguments.AddRange(["--version", reference.Version]);
        }

        return _dotnetCli.TryRunPostActionAsync(context, arguments, "dotnet add package", cancellationToken);
    }

    private Task<bool> AddProjectReferenceAsync(
        PostActionContext context,
        IFile target,
        PostActionReference reference,
        CancellationToken cancellationToken)
    {
        // Templates reference source paths; follow sourceName renames to the generated project when there is one match.
        string[] renamed = [.. context.Outputs.FileChanges.MatchSourcePattern(reference.Reference)
            .Select(change => change.TargetRelativePath)];
        IFile project = context.Outputs.OutputDirectory.GetFile(renamed.Length == 1 ? renamed[0] : reference.Reference);
        string targetName = context.Outputs.OutputDirectory.GetRelativePath(target);
        context.Reporter.ReportStatus($"Adding project reference '{reference.Reference}' to '{targetName}'.");
        return _dotnetCli.TryRunPostActionAsync(
            context, ["add", target.FullName, "reference", project.FullName], "dotnet add reference", cancellationToken);
    }
}
