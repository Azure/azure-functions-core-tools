// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Workloads.Python;

/// <summary>
/// Restores uv-managed Python project templates.
/// </summary>
internal sealed class PythonRestorePostActionProcessor(IUvSyncRunner uv, PythonProjectStack stack, IFileSystem fileSystem) : RestorePostAction
{
    private readonly IUvSyncRunner _uv = uv ?? throw new ArgumentNullException(nameof(uv));
    private readonly PythonProjectStack _stack = stack ?? throw new ArgumentNullException(nameof(stack));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public override bool CanProcess(PostActionSelectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.IsCompatibleWith(_stack);
    }

    protected override async Task<bool> RestoreAsync(
        PostActionContext context, string targetPath, CancellationToken cancellationToken)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string directory = Path.GetDirectoryName(targetPath)!;
        bool isUvManifest = false;
        if (string.Equals(Path.GetFileName(targetPath), PythonPackageManagerDetector.PyProjectFileName, comparison))
        {
            PythonProjectAttributes attributes;
            try
            {
                attributes = await _stack.GetProjectAttributesAsync(_fileSystem.GetDirectory(directory), cancellationToken);
            }
            catch (Exception ex) when (ex is PythonManifestReadException or ProjectAttributeResolutionException)
            {
                context.Reporter.WriteLog(ex.Message, FunctionsReportSeverity.Error);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (attributes.IsUvWorkspaceMember)
            {
                context.Reporter.WriteLog(
                    $"The Functions app '{directory}' is a non-root member of a uv workspace. "
                    + "Workspace-member apps are not supported. Use an independent uv project outside the workspace "
                    + "or explicitly exclude the app in [tool.uv.workspace].",
                    FunctionsReportSeverity.Error);
                return false;
            }

            isUvManifest = _fileSystem.FileExists(targetPath) && attributes.PackageManager == PythonPackageManager.Uv;
        }

        if (!isUvManifest)
        {
            context.Reporter.WriteLog(
                $"Cannot restore '{targetPath}': expected a uv-managed pyproject.toml.", FunctionsReportSeverity.Error);
            return false;
        }

        (int exitCode, bool launched) = await _uv.RunAsync(
            directory,
            line => context.Reporter.WriteLog(line),
            line => context.Reporter.WriteLog(line),
            cancellationToken);
        if (!launched)
        {
            context.Reporter.WriteLog("Could not start uv. Install uv and run 'uv sync'.", FunctionsReportSeverity.Error);
            return false;
        }

        if (exitCode != 0)
        {
            context.Reporter.WriteLog($"'uv sync' failed (exit {exitCode}).", FunctionsReportSeverity.Error);
            return false;
        }

        return true;
    }
}
