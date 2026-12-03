// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Node.js Functions project. Before the host runs, restores
/// <c>node_modules</c> (when missing) and runs the project's <c>build</c>
/// script (when defined) so the host can launch compiled output.
/// </summary>
internal class NodeFunctionsProject(
    WorkingDirectory workingDirectory,
    NodeProjectStack stack,
    LanguageDescriptor language,
    INpmCliRunner npmCli)
    : FunctionsProject
{
    private const string PackageJsonFileName = "package.json";
    private const string NodeModulesFolderName = "node_modules";

    private readonly INpmCliRunner _npmCli = npmCli ?? throw new ArgumentNullException(nameof(npmCli));

    public override WorkingDirectory WorkingDirectory { get; }
        = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));

    public override IProjectStack Stack { get; } = stack ?? throw new ArgumentNullException(nameof(stack));

    public override bool SupportsExtensionBundles => true;

    public override FunctionsWorkerReference WorkerReference { get; }
        = FunctionsWorkerReference.FromWorkload("node", stack.Descriptor.WorkerRuntime);

    public override LanguageDescriptor Language { get; }
        = language ?? throw new ArgumentNullException(nameof(language));

    /// <inheritdoc />
    /// <exception cref="InvalidDataException">
    /// <c>package.json</c> is not valid JSON, is not an object, or has a dependency section that is not an object.
    /// </exception>
    /// <exception cref="IOException"><c>package.json</c> exists but cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to <c>package.json</c> is denied.</exception>
    public override async Task<IReadOnlyDictionary<string, string>> DetectAttributesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? json = await ReadPackageJsonAsync(cancellationToken);
        if (json is null)
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("The package must be a JSON object.");
            }

            int? major = null;
            string[] sections = ["dependencies", "devDependencies"];
            foreach (string section in sections)
            {
                if (!document.RootElement.TryGetProperty(section, out JsonElement dependencies))
                {
                    continue;
                }

                if (dependencies.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException($"'{section}' must be a JSON object.");
                }

                if (!dependencies.TryGetProperty("@azure/functions", out JsonElement version))
                {
                    continue;
                }

                if (version.ValueKind != JsonValueKind.String || GetProgrammingModelMajor(version.GetString()!) is not { } found
                    || (major.HasValue && major != found))
                {
                    return ReadOnlyDictionary<string, string>.Empty;
                }

                major = found;
            }

            return major switch
            {
                3 => NodeProjectStack.V3Attributes,
                4 => NodeProjectStack.V4Attributes,
                _ => ReadOnlyDictionary<string, string>.Empty,
            };
        }
        catch (JsonException ex)
        {
            string path = Path.Combine(WorkingDirectory.Info.FullName, PackageJsonFileName);
            throw new InvalidDataException($"Cannot detect programmingModel from '{path}'. Fix the invalid package.json: {ex.Message}", ex);
        }
    }

    internal virtual async Task<string?> ReadPackageJsonAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(Path.Combine(WorkingDirectory.Info.FullName, PackageJsonFileName), cancellationToken);
        }
        catch (FileNotFoundException)
        {
            // A project can have JavaScript files without declaring its programming model.
            return null;
        }
    }

    private static int? GetProgrammingModelMajor(string specification)
    {
        if (specification.StartsWith('^') || specification.StartsWith('~'))
        {
            specification = specification[1..];
        }

        return specification switch
        {
            "3" or "3.x" or "3.*" => 3,
            "4" or "4.x" or "4.*" => 4,
            _ when Version.TryParse(specification, out Version? version) && version.Major is 3 or 4 && version.Revision == -1
                && string.Equals(version.ToString(), specification, StringComparison.Ordinal) => version.Major,
            _ => null,
        };
    }

    public override async Task PrepareForHostRunAsync(
        FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        string root = WorkingDirectory.Info.FullName;
        string packageJsonPath = Path.Combine(root, PackageJsonFileName);
        if (!File.Exists(packageJsonPath))
        {
            // Lone .js/.ts entry point with no package.json: nothing to install or build.
            return;
        }

        if (!Directory.Exists(Path.Combine(root, NodeModulesFolderName)))
        {
            await RunAsync(root, ["install"], "npm install", context.Reporter, cancellationToken);
        }

        // --no-build skips compilation only; npm install above is restore, not build.
        if (!context.SkipBuild && HasBuildScript(packageJsonPath))
        {
            await RunAsync(root, ["run", "build"], "npm run build", context.Reporter, cancellationToken);
        }
    }

    internal static bool HasBuildScript(string packageJsonPath)
    {
        try
        {
            using FileStream stream = File.OpenRead(packageJsonPath);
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
