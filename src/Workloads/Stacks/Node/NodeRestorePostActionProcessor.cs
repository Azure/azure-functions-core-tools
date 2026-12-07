// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Installs npm dependencies for generated Node projects.
/// </summary>
internal sealed class NodeRestorePostActionProcessor(INpmCliRunner npmCli, NodeProjectStack stack) : RestorePostAction
{
    private readonly INpmCliRunner _npmCli = npmCli ?? throw new ArgumentNullException(nameof(npmCli));
    private readonly NodeProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));

    /// <inheritdoc />
    public override bool CanProcess(PostActionSelectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return string.Equals(context.Stack, _stack.Descriptor.Identifier, StringComparison.OrdinalIgnoreCase)
            && _stack.SupportedLanguages.Any(language => language.IsMatch(context.Language));
    }

    /// <inheritdoc />
    protected override bool TryFindTargets(PostActionContext context, out IReadOnlyList<IFile> targets)
    {
        targets = [.. context.PrimaryOutputs.Select(context.OutputDirectory.GetFile).Where(IsPackageJson)];
        if (targets.Count > 0)
        {
            return true;
        }

        context.Reporter.WriteLog("No package.json was found in the primary outputs.", FunctionsReportSeverity.Error);
        return false;
    }

    /// <inheritdoc />
    protected override async Task<bool> RestoreAsync(
        PostActionContext context, IFile targetFile, CancellationToken cancellationToken)
    {
        if (!IsPackageJson(targetFile))
        {
            context.Reporter.WriteLog(
                $"Cannot run 'npm install': '{targetFile.FullName}' is not a package.json.",
                FunctionsReportSeverity.Error);
            return false;
        }

        int exitCode;
        try
        {
            exitCode = await _npmCli.RunStreamingAsync(
                ["install"],
                targetFile.Directory?.FullName ?? context.OutputDirectory.FullName,
                line => context.Reporter.WriteLog(line),
                line => context.Reporter.WriteLog(line, FunctionsReportSeverity.Error),
                cancellationToken);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            context.Reporter.WriteLog($"Could not start 'npm install': {ex.Message}", FunctionsReportSeverity.Error);
            return false;
        }

        if (exitCode != 0)
        {
            context.Reporter.WriteLog($"'npm install' failed (exit {exitCode}).", FunctionsReportSeverity.Error);
            return false;
        }

        return true;
    }

    private static bool IsPackageJson(IFile file)
        => string.Equals(file.Name, "package.json", StringComparison.Ordinal);
}
