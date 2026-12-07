// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.DotNet;

/// <summary>
/// A .NET Functions project detected from source (has a .csproj/.fsproj).
/// Requires building before host startup.
/// </summary>
internal sealed partial class DotNetSourceProject(
    IDirectory workingDirectory,
    string projectFilePath,
    IDotnetCliRunner dotnetCli,
    DotNetProjectStack stack,
    IFileSystem fileSystem)
    : DotNetProject(workingDirectory, stack)
{
    private readonly IDotnetCliRunner _dotnetCli = dotnetCli ?? throw new ArgumentNullException(nameof(dotnetCli));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public string ProjectFilePath { get; } = projectFilePath ?? throw new ArgumentNullException(nameof(projectFilePath));

    public override LanguageDescriptor Language => Path.GetExtension(ProjectFilePath).Equals(".fsproj", StringComparison.OrdinalIgnoreCase)
        ? DotNetProjectStack.FSharp
        : DotNetProjectStack.CSharp;

    public override async Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        string projectDir = WorkingDirectory.FullName;

        // Both paths run `dotnet build` and read an MSBuild target result as JSON; only the requested
        // target differs. The default build runs the "Build" target (compiles, then reports the actual
        // output even when targets adjust OutputPath/OutDir dynamically); --no-build runs "GetTargetPath"
        // to resolve the existing output without compiling. The output JSON shape is the same, so a single
        // code path handles both.

        string targetName = context.SkipBuild ? "GetTargetPath" : "Build";

        context.Reporter.ReportStatus(context.SkipBuild ? "Resolving .NET build output" : "Running dotnet build");

        context.StartupDirectory = await BuildAndGetOutputDirectoryAsync(
            projectDir, targetName, context.SkipBuild, context.Offline, context.Reporter, cancellationToken);
    }

    private async Task<IDirectory> BuildAndGetOutputDirectoryAsync(
        string projectDir,
        string targetName,
        bool requireAssemblyExists,
        bool offline,
        IFunctionsReporter reporter,
        CancellationToken cancellationToken)
    {
        // Keep structured target results separate from console output so builds can stream diagnostics
        // while output-path lookups remain silent on success.
        IFile resultFile = _fileSystem.TempDirectory.GetFile($"func-dotnet-build-{Guid.NewGuid():N}.json");
        List<string> arguments =
        [
            "build",
            ProjectFilePath,
            $"--getTargetResult:{targetName}",
            $"--getResultOutputFile:{resultFile.FullName}"
        ];

        if (offline)
        {
            arguments.Add("--no-restore");
        }

        object diagnosticGate = new();
        List<string> diagnostics = [];
        HashSet<string> seenDiagnostics = [];
        bool msbuildCrashed = false;

        void WriteBuildLog(string line, FunctionsReportSeverity severity)
        {
            // stdout and stderr callbacks can run concurrently.
            lock (diagnosticGate)
            {
                msbuildCrashed |= line.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase);

                Match match = BuildErrorRegex().Match(line);
                if (match.Success)
                {
                    string code = match.Groups["code"].Value;
                    if (code.Equals("MSB1025", StringComparison.OrdinalIgnoreCase))
                    {
                        msbuildCrashed = true;
                    }
                    else
                    {
                        string diagnostic = line.Trim();
                        if (seenDiagnostics.Add(diagnostic))
                        {
                            diagnostics.Add(diagnostic);
                        }
                    }
                }
            }

            reporter.WriteLog(line, severity);
        }

        try
        {
            try
            {
                if (requireAssemblyExists)
                {
                    await _dotnetCli.RunAsync(arguments, projectDir, cancellationToken);
                }
                else
                {
                    await _dotnetCli.RunStreamingAsync(
                        arguments,
                        projectDir,
                        line => WriteBuildLog(line, FunctionsReportSeverity.Info),
                        line => WriteBuildLog(line, FunctionsReportSeverity.Error),
                        cancellationToken);
                }
            }
            catch (DotnetCliException ex) when (requireAssemblyExists)
            {
                throw new GracefulException(
                    $"Could not resolve .NET build output (exit {ex.ExitCode}).{Environment.NewLine}{ex.StandardError}{ex.StandardOutput}".TrimEnd(),
                    ex,
                    isUserError: true);
            }
            catch (DotnetCliException ex)
            {
                string message;
                lock (diagnosticGate)
                {
                    if (diagnostics.Count > 0)
                    {
                        message = $"'dotnet build' failed: {diagnostics[0]}";
                        if (diagnostics.Count > 1)
                        {
                            message += $" (+{diagnostics.Count - 1} more error(s)). Run 'dotnet build' in the project folder for details.";
                        }
                    }
                    else
                    {
                        message = msbuildCrashed
                            ? $"'dotnet build' failed (exit {ex.ExitCode}): MSBuild crashed before reporting a build result."
                            : $"'dotnet build' failed (exit {ex.ExitCode}).";
                        message += " Run 'dotnet build' in the project folder for details.";
                    }
                }

                if (offline)
                {
                    message += " Restore the project dependencies before running with --offline, or remove --offline.";
                }

                throw new GracefulException(message, ex, isUserError: true);
            }

            string json = resultFile.Exists
                ? await resultFile.ReadAllTextAsync(cancellationToken)
                : string.Empty;

            return ParseTargetResult(json.Trim(), targetName, requireAssemblyExists);
        }
        finally
        {
            TryDeleteFile(resultFile);
        }
    }

    [GeneratedRegex(@"(?:^|:)\s*error\s+(?:(?<code>[A-Za-z]+\d+)\s*)?:\s*(?<message>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BuildErrorRegex();

    internal IDirectory ParseTargetResult(string json, string targetName, bool requireAssemblyExists = false)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new GracefulException(
                $"Could not determine output directory for project '{Path.GetFileName(ProjectFilePath)}'. The '{targetName}' target produced no output.",
                isUserError: true);
        }

        try
        {
            var root = JsonNode.Parse(json);
            JsonArray? items = root?["TargetResults"]?[targetName]?["Items"]?.AsArray();

            if (items is { Count: > 0 })
            {
                JsonNode firstItem = items[0]!;
                string assemblyPath =
                    firstItem["FullPath"]?.GetValue<string>()
                    ?? firstItem["Identity"]?.GetValue<string>()
                    ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(assemblyPath))
                {
                    // With --no-build we only resolve the target path; nothing compiled it. If the
                    // assembly isn't actually present, fail here with an actionable message instead of
                    // letting the host fail later with a more cryptic "worker/app not found" error.
                    if (requireAssemblyExists && !_fileSystem.GetFile(assemblyPath).Exists)
                    {
                        throw new GracefulException(
                            $"Could not find the build output for project '{Path.GetFileName(ProjectFilePath)}' at '{assemblyPath}'. Build the project before running with --no-build, or omit --no-build to build automatically.",
                            isUserError: true);
                    }

                    return _fileSystem.GetDirectory(Path.GetDirectoryName(assemblyPath)!);
                }
            }
        }
        catch (JsonException ex)
        {
            throw new GracefulException(
                $"Could not parse '{targetName}' target result for project '{Path.GetFileName(ProjectFilePath)}'. The output was not valid JSON.",
                ex,
                isUserError: true);
        }

        throw new GracefulException(
            $"Could not determine output directory for project '{Path.GetFileName(ProjectFilePath)}'. The '{targetName}' target result did not contain expected output paths.",
            isUserError: true);
    }

    private static void TryDeleteFile(IFile file)
    {
        try
        {
            file.Delete();
        }
        catch (IOException)
        {
            // Removing a temporary MSBuild result is best effort after the command completes.
        }
        catch (UnauthorizedAccessException)
        {
            // Removing a temporary MSBuild result is best effort after the command completes.
        }
    }
}
