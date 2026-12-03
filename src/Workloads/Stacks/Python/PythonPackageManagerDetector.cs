// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using static Azure.Functions.Cli.Workloads.Python.PythonTomlStatements;

namespace Azure.Functions.Cli.Workloads.Python;

/// <summary>
/// The package manager that drives dependency installation for a Python project.
/// </summary>
internal enum PythonPackageManager
{
    Pip,
    Uv,
}

/// <summary>
/// Classifies a Python project as uv- or pip-managed from files at the project root.
/// </summary>
internal sealed class PythonPackageManagerDetector(Func<string, TextReader> openManifest)
{
    internal const string UvLockFileName = "uv.lock";
    internal const string PoetryLockFileName = "poetry.lock";
    internal const string PyProjectFileName = "pyproject.toml";
    internal const string RequirementsFileName = "requirements.txt";

    private readonly Func<string, TextReader> _openManifest = openManifest ?? throw new ArgumentNullException(nameof(openManifest));

    internal PythonPackageManagerDetector()
        : this(File.OpenText)
    {
    }

    /// <summary>
    /// Rules, in order: <c>managed = false</c> in <c>[tool.uv]</c> → pip; <c>uv.lock</c> → uv;
    /// <c>poetry.lock</c> → pip; a <c>[tool.uv]</c> or <c>[tool.uv.*]</c> table other than
    /// <c>[tool.uv.pip]</c> → uv; otherwise pip.
    /// </summary>
    /// <exception cref="PythonManifestReadException">An existing manifest could not be read.</exception>
    public PythonPackageManager Detect(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectRoot);
        return Classify(projectRoot, ReadManifest(projectRoot));
    }

    internal bool IsUvProjectManifest(string projectRoot)
        => ReadManifest(projectRoot) is { } manifest && Classify(projectRoot, manifest) == PythonPackageManager.Uv;

    /// <summary>
    /// Determines the package manager and whether uv would use a parent workspace for the app.
    /// </summary>
    /// <exception cref="PythonManifestReadException">A project or required ancestor manifest could not be read.</exception>
    internal (PythonPackageManager Manager, string? WorkspaceRoot) Inspect(DirectoryInfo projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        ManifestSettings? project = ReadManifest(projectDirectory.FullName);
        return (Classify(projectDirectory.FullName, project), FindWorkspaceRoot(projectDirectory, project));
    }

    private static PythonPackageManager Classify(string projectRoot, ManifestSettings? project)
    {
        // `managed = false` opts out of uv's project locking and syncing; `uv sync` rejects such projects.
        if (project?.IsUnmanaged == true)
        {
            return PythonPackageManager.Pip;
        }

        if (File.Exists(Path.Combine(projectRoot, UvLockFileName)))
        {
            return PythonPackageManager.Uv;
        }

        if (File.Exists(Path.Combine(projectRoot, PoetryLockFileName)))
        {
            return PythonPackageManager.Pip;
        }

        return project?.HasUvProjectTable == true ? PythonPackageManager.Uv : PythonPackageManager.Pip;
    }

    private string? FindWorkspaceRoot(DirectoryInfo projectDirectory, ManifestSettings? project)
    {
        if (project is not { HasProject: true, IsWorkspaceUnmanaged: false, HasWorkspace: false })
        {
            return null;
        }

        for (DirectoryInfo? ancestor = projectDirectory.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            ManifestSettings? manifest = ReadManifest(ancestor.FullName);
            if (manifest is null)
            {
                continue;
            }

            // uv stops at the nearest parent manifest, even if it is not a workspace or does not include the app.
            return manifest.HasWorkspace
                && manifest.Members.Any(pattern => UvWorkspaceGlob.Matches(ancestor.FullName, projectDirectory.FullName, pattern, isExclusion: false))
                && !manifest.Exclusions.Any(pattern => UvWorkspaceGlob.Matches(ancestor.FullName, projectDirectory.FullName, pattern, isExclusion: true))
                    ? ancestor.FullName
                    : null;
        }

        return null;
    }

    private ManifestSettings? ReadManifest(string directory)
    {
        string path = Path.Combine(directory, PyProjectFileName);
        try
        {
            TextReader reader;
            try
            {
                reader = _openManifest(path);
            }
            catch (FileNotFoundException)
            {
                // Only absence at open time may select the lockfile/default rules.
                return null;
            }

            using (reader)
            {
                return ScanManifest(new PythonTomlStatements(reader).Read());
            }
        }
        catch (IOException ex)
        {
            throw new PythonManifestReadException(path, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new PythonManifestReadException(path, ex);
        }
    }

    private static ManifestSettings ScanManifest(IEnumerable<IReadOnlyList<Token>> statements)
    {
        ManifestSettings settings = new();
        string[] table = [];
        bool isArrayTable = false;
        foreach (IReadOnlyList<Token> tokens in statements)
        {
            if (tokens[0].Kind == '[')
            {
                isArrayTable = tokens.Count > 1 && tokens[1].Kind == '[';
                int delimiterSize = isArrayTable ? 2 : 1;
                table = ReadKey(tokens, delimiterSize, tokens.Count - delimiterSize);
                settings.HasProject |= !isArrayTable && table is ["project"];
                settings.HasWorkspace |= !isArrayTable && table is ["tool", "uv", "workspace"];
                // [tool.uv.pip] configures `uv pip`, not `uv sync`, `uv lock`, or `uv run`.
                settings.HasUvProjectTable |= table is ["tool", "uv"] or ["tool", "uv", not "pip", ..];
                continue;
            }

            if (!isArrayTable)
            {
                ReadSetting(settings, table, tokens, 0, tokens.Count, canClassifyPackageManager: true);
            }
        }

        return settings;
    }

    private static void ReadSetting(
        ManifestSettings settings, string[] table, IReadOnlyList<Token> tokens, int start, int end, bool canClassifyPackageManager)
    {
        int equals = start;
        while (equals < end && tokens[equals].Kind != '=')
        {
            equals++;
        }

        string[] key = ReadKey(tokens, start, equals);
        int valueStart = equals + 1;
        if (key.Length == 0 || valueStart >= end)
        {
            return;
        }

        string[] fullKey = [.. table, .. key];
        if (fullKey is ["tool", "uv", "managed"] && end == valueStart + 1
            && tokens[valueStart] is { Kind: 'b', Value: "false" })
        {
            settings.IsWorkspaceUnmanaged = true;
            // The package-manager classifier still only recognizes managed=false directly under [tool.uv].
            settings.IsUnmanaged |= canClassifyPackageManager && table is ["tool", "uv"] && key is ["managed"];
        }
        else if (fullKey is ["tool", "uv", "workspace", "members" or "exclude"]
            && ReadStringArray(tokens, valueStart, end) is { } patterns)
        {
            settings.HasWorkspace = true;
            if (fullKey[^1] == "members")
            {
                settings.Members = patterns;
            }
            else
            {
                settings.Exclusions = patterns;
            }
        }
        else if (tokens[valueStart].Kind == '{' && tokens[end - 1].Kind == '}')
        {
            settings.HasProject |= fullKey is ["project"];
            settings.HasWorkspace |= fullKey is ["tool", "uv", "workspace"];
            if (fullKey is ["tool"] or ["tool", "uv"] or ["tool", "uv", "workspace"])
            {
                ReadInlineSettings(settings, fullKey, tokens, valueStart + 1, end - 1);
            }
        }
    }

    private static void ReadInlineSettings(ManifestSettings settings, string[] table, IReadOnlyList<Token> tokens, int start, int end)
    {
        // Only descend into inline tables on the workspace path, not unrelated TOML values.
        int depth = 0;
        int assignmentStart = start;
        for (int i = start; i < end; i++)
        {
            switch (tokens[i].Kind)
            {
                case '[' or '{':
                    depth++;
                    break;
                case ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    ReadSetting(settings, table, tokens, assignmentStart, i, canClassifyPackageManager: false);
                    assignmentStart = i + 1;
                    break;
            }
        }

        ReadSetting(settings, table, tokens, assignmentStart, end, canClassifyPackageManager: false);
    }

    private static string[] ReadKey(IReadOnlyList<Token> tokens, int start, int end)
    {
        int length = end - start;
        if (length <= 0 || length % 2 == 0)
        {
            return [];
        }

        string[] parts = new string[(length / 2) + 1];
        for (int i = start; i < end; i += 2)
        {
            if (tokens[i].Kind is not ('b' or 's') || (i + 1 < end && tokens[i + 1].Kind != '.'))
            {
                return [];
            }

            parts[(i - start) / 2] = tokens[i].Value;
        }

        return parts;
    }

    private static List<string>? ReadStringArray(IReadOnlyList<Token> tokens, int start, int end)
    {
        if (start >= end - 1 || tokens[start].Kind != '[' || tokens[end - 1].Kind != ']')
        {
            return null;
        }

        List<string> values = [];
        for (int i = start + 1; i < end - 1; i += 2)
        {
            if (tokens[i].Kind != 's' || (i + 1 < end - 1 && tokens[i + 1].Kind != ','))
            {
                return null;
            }

            values.Add(tokens[i].Value);
        }

        return values;
    }

    private sealed class ManifestSettings
    {
        public bool HasUvProjectTable { get; set; }

        public bool HasProject { get; set; }

        public bool IsUnmanaged { get; set; }

        public bool IsWorkspaceUnmanaged { get; set; }

        public bool HasWorkspace { get; set; }

        public IReadOnlyList<string> Members { get; set; } = [];

        public IReadOnlyList<string> Exclusions { get; set; } = [];
    }
}
