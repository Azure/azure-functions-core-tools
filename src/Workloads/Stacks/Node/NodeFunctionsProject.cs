// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Node.js Functions project. Before the host runs, restores
/// <c>node_modules</c> (when missing) and runs the project's <c>build</c>
/// script (when defined) so the host can launch compiled output.
/// </summary>
internal sealed class NodeFunctionsProject(
    IDirectory workingDirectory,
    NodeProjectStack stack,
    LanguageDescriptor language,
    INpmCliRunner npmCli)
    : FunctionsProject
{
    private const string PackageJsonFileName = "package.json";
    private const string NodeModulesFolderName = "node_modules";

    private readonly INpmCliRunner _npmCli = npmCli ?? throw new ArgumentNullException(nameof(npmCli));

    public override IDirectory WorkingDirectory { get; }
        = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));

    public override IProjectStack Stack { get; } = stack ?? throw new ArgumentNullException(nameof(stack));

    public override bool SupportsExtensionBundles => true;

    public override FunctionsWorkerReference WorkerReference { get; }
        = FunctionsWorkerReference.FromWorkload("node", stack.Descriptor.WorkerRuntime);

    public override LanguageDescriptor Language { get; }
        = language ?? throw new ArgumentNullException(nameof(language));

    public override async Task PrepareForHostRunAsync(
        FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        string root = WorkingDirectory.FullName;
        IFile packageJson = WorkingDirectory.GetFile(PackageJsonFileName);
        if (!packageJson.Exists)
        {
            // Lone .js/.ts entry point with no package.json: nothing to install or build.
            return;
        }

        if (!WorkingDirectory.GetDirectory(NodeModulesFolderName).Exists)
        {
            if (context.Offline)
            {
                throw new GracefulException(
                    "Node.js dependencies are not installed. Run 'npm install' before using --offline, or remove --offline.",
                    isUserError: true);
            }

            await RunAsync(root, ["install"], "npm install", context.Reporter, cancellationToken);
        }

        // --no-build skips compilation only; npm install above is restore, not build.
        if (!context.SkipBuild && HasBuildScript(packageJson))
        {
            await RunAsync(root, ["run", "build"], "npm run build", context.Reporter, cancellationToken);
        }
    }

    internal static bool HasBuildScript(IFile packageJson)
    {
        try
        {
            using Stream stream = packageJson.Open(new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
            });
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("scripts", out JsonElement scripts)
                || scripts.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return scripts.TryGetProperty("build", out JsonElement build)
                && build.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(build.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task RunAsync(
        string root,
        IReadOnlyList<string> args,
        string display,
        IFunctionsReporter reporter,
        CancellationToken cancellationToken)
    {
        reporter.ReportStatus($"Running {display}");

        int exitCode;
        try
        {
            exitCode = await _npmCli.RunStreamingAsync(
                args,
                root,
                line => reporter.WriteLog(line, FunctionsReportSeverity.Info),
                line => reporter.WriteLog(line, FunctionsReportSeverity.Error),
                cancellationToken);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new GracefulException($"Could not start '{display}': {ex.Message}", ex, isUserError: true);
        }

        if (exitCode != 0)
        {
            // Output has already been streamed live through the callbacks above, so the message points the
            // user there instead of repeating it.
            throw new GracefulException(
                $"'{display}' failed (exit {exitCode}).",
                isUserError: true);
        }
    }

}
