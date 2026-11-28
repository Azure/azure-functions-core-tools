// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.ObjectModel;
using System.Diagnostics;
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
internal class NodeFunctionsProject : FunctionsProject
{
    private const string PackageJsonFileName = "package.json";
    private const string NodeModulesFolderName = "node_modules";

    private readonly WorkingDirectory _workingDirectory;
    private readonly FunctionsWorkerReference _workerReference;

    public NodeFunctionsProject(WorkingDirectory workingDirectory, NodeProjectStack stack, LanguageDescriptor language)
    {
        _workingDirectory = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));
        Language = language ?? throw new ArgumentNullException(nameof(language));
        Stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _workerReference = FunctionsWorkerReference.FromWorkload("node", stack.Descriptor.WorkerRuntime);
    }

    // Internal seam so tests can stub npm invocations without spawning real
    // processes. Args is forwarded as a single argv list to keep tests
    // simple to assert against (e.g. ["install"], ["run", "build"]). stdout and
    // stderr lines are streamed to the callbacks as the process produces them.
    internal Func<string, IReadOnlyList<string>, Action<string>, Action<string>, CancellationToken, Task<int>> RunNpm { get; set; } = DefaultRunNpm;

    public override WorkingDirectory WorkingDirectory => _workingDirectory;

    public override IProjectStack Stack { get; }

    public override bool SupportsExtensionBundles => true;

    public override FunctionsWorkerReference WorkerReference => _workerReference;

    public override LanguageDescriptor Language { get; }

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

            bool found = false;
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

                if (version.ValueKind != JsonValueKind.String || !IsV4Version(version.GetString()!))
                {
                    return ReadOnlyDictionary<string, string>.Empty;
                }

                found = true;
            }

            return found ? NodeProjectStack.V4Attributes : ReadOnlyDictionary<string, string>.Empty;
        }
        catch (JsonException ex)
        {
            string path = Path.Combine(_workingDirectory.Info.FullName, PackageJsonFileName);
            throw new InvalidDataException($"Cannot detect programmingModel from '{path}'. Fix the invalid package.json: {ex.Message}", ex);
        }
    }

    internal virtual async Task<string?> ReadPackageJsonAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(Path.Combine(_workingDirectory.Info.FullName, PackageJsonFileName), cancellationToken);
        }
        catch (FileNotFoundException)
        {
            // A project can have JavaScript files without declaring its programming model.
            return null;
        }
    }

    private static bool IsV4Version(string specification)
    {
        if (specification.StartsWith('^') || specification.StartsWith('~'))
        {
            specification = specification[1..];
        }

        return specification is "4" or "4.x" or "4.*"
            || (Version.TryParse(specification, out Version? version)
                && version.Major == 4 && version.Revision == -1
                && string.Equals(version.ToString(), specification, StringComparison.Ordinal));
    }

    public override async Task PrepareForHostRunAsync(FunctionsProjectHostRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        string root = _workingDirectory.Info.FullName;
        string packageJsonPath = Path.Combine(root, PackageJsonFileName);
        if (!File.Exists(packageJsonPath))
        {
            // Lone .js/.ts entry point with no package.json: nothing to install or build.
            return;
        }

        if (!Directory.Exists(Path.Combine(root, NodeModulesFolderName)))
        {
            await RunAsync(root, ["install"], "npm install", context.Reporter, cancellationToken).ConfigureAwait(false);
        }

        // --no-build skips compilation only; npm install above is restore, not build.
        if (!context.SkipBuild && HasBuildScript(packageJsonPath))
        {
            await RunAsync(root, ["run", "build"], "npm run build", context.Reporter, cancellationToken).ConfigureAwait(false);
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

    private async Task RunAsync(string root, IReadOnlyList<string> args, string display, IFunctionsReporter reporter, CancellationToken cancellationToken)
    {
        reporter.ReportStatus($"Running {display}");

        // Stream stdout as informational and stderr as error output as the process produces it, so the
        // build/restore progress shows up live under the spinner instead of appearing all at once on exit.
        int exitCode = await RunNpm(
            root,
            args,
            line => reporter.WriteLog(line, FunctionsReportSeverity.Info),
            line => reporter.WriteLog(line, FunctionsReportSeverity.Error),
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            // Output has already been streamed live through the callbacks above, so the message points the
            // user there instead of repeating it.
            throw new GracefulException(
                $"'{display}' failed (exit {exitCode}).",
                isUserError: true);
        }
    }

    private static async Task<int> DefaultRunNpm(
        string workingDirectory,
        IReadOnlyList<string> args,
        Action<string> onOutputLine,
        Action<string> onErrorLine,
        CancellationToken cancellationToken)
    {
        try
        {
            // Windows resolves `npm` via the `npm.cmd` shim, which only works
            // when launched through the shell. Direct Process.Start of "npm"
            // fails on Windows otherwise.
            bool isWindows = OperatingSystem.IsWindows();
            var psi = new ProcessStartInfo
            {
                FileName = isWindows ? "cmd.exe" : "npm",
                WorkingDirectory = workingDirectory,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            if (isWindows)
            {
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add("npm");
            }

            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            return await RunProcessStreamingAsync(psi, onOutputLine, onErrorLine, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            onErrorLine(ex.Message);
            return -1;
        }
    }

    // Streams each line of stdout and stderr to the supplied callbacks as the process produces them, waits
    // for exit, and returns the exit code. Mirrors the live-streaming process core used by the .NET stack.
    private static async Task<int> RunProcessStreamingAsync(
        ProcessStartInfo startInfo,
        Action<string> onOutputLine,
        Action<string> onErrorLine,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };

        // stdout and stderr are delivered on separate thread-pool threads, so each stream gets its own
        // completion signal; each line callback is invoked only from its own stream's thread.
        TaskCompletionSource stdoutComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource stderrComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stdoutComplete.TrySetResult();
            }
            else
            {
                onOutputLine(e.Data);
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stderrComplete.TrySetResult();
            }
            else
            {
                onErrorLine(e.Data);
            }
        };

        if (!process.Start())
        {
            onErrorLine("Failed to start 'npm' process.");
            return -1;
        }

        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            // WaitForExitAsync does not guarantee the async stream readers have drained, so wait for the
            // trailing (null Data) sentinel on both streams to ensure every line has been delivered.
            await stdoutComplete.Task.ConfigureAwait(false);
            await stderrComplete.Task.ConfigureAwait(false);

            return process.ExitCode;
        }
        finally
        {
            KillProcess(process);
        }
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Best effort: don't mask the original outcome if the process has already exited.
        }
    }
}
