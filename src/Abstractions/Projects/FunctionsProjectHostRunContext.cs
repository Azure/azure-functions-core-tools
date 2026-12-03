// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Mutable host run state prepared by a Functions project before host startup.
/// </summary>
public sealed class FunctionsProjectHostRunContext
{
    public const string WorkerRuntimeEnvironmentVariable = "FUNCTIONS_WORKER_RUNTIME";

    private DirectoryInfo _startupDirectory;
    private IFunctionsReporter _reporter = NullFunctionsReporter.Instance;

    public FunctionsProjectHostRunContext(
        DirectoryInfo startupDirectory,
        string workerRuntime,
        IDictionary<string, string> environmentVariables,
        bool skipBuild = false,
        bool offline = false)
    {
        ArgumentNullException.ThrowIfNull(startupDirectory);
        ArgumentNullException.ThrowIfNull(environmentVariables);

        _startupDirectory = startupDirectory;
        EnvironmentVariables = environmentVariables;
        WorkerRuntime = workerRuntime;
        SkipBuild = skipBuild;
        Offline = offline;
    }

    public DirectoryInfo StartupDirectory
    {
        get => _startupDirectory;
        set => _startupDirectory = value ?? throw new ArgumentNullException(nameof(value));
    }

    public IDictionary<string, string> EnvironmentVariables { get; }

    public IFunctionsReporter Reporter
    {
        get => _reporter;
        set => _reporter = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// When <c>true</c>, project pre-run hooks should skip optional build steps
    /// (e.g. <c>npm run build</c>, <c>go build</c>) but still perform dependency
    /// installs required for the host to start. Matches the contract of the
    /// <c>func start --no-build</c> flag.
    /// </summary>
    public bool SkipBuild { get; }

    /// <summary>
    /// When <c>true</c>, workload-managed preparation must use local resources or fail with
    /// actionable guidance. User-controlled build scripts and plugins are not sandboxed.
    /// </summary>
    public bool Offline { get; }

    /// <summary>
    /// Workload-defined values for this project's stack, supplied by its start option contributor.
    /// These values are independent of <see cref="SkipBuild"/>.
    /// </summary>
    public FunctionsProjectItems Items { get; init; } = [];

    public string WorkerRuntime
    {
        get
        {
            if (!EnvironmentVariables.TryGetValue(WorkerRuntimeEnvironmentVariable, out string? workerRuntime)
                || string.IsNullOrWhiteSpace(workerRuntime))
            {
                throw new InvalidOperationException($"{WorkerRuntimeEnvironmentVariable} is required.");
            }

            return workerRuntime;
        }

        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            EnvironmentVariables[WorkerRuntimeEnvironmentVariable] = value;
        }
    }
}
