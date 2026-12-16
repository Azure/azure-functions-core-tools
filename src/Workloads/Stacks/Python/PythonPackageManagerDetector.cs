// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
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
internal sealed class PythonPackageManagerDetector(Func<IFile, TextReader> openManifest)
{
    internal const string UvLockFileName = "uv.lock";
    internal const string PoetryLockFileName = "poetry.lock";
    internal const string PyProjectFileName = "pyproject.toml";
    internal const string RequirementsFileName = "requirements.txt";

    private readonly Func<IFile, TextReader> _openManifest = openManifest ?? throw new ArgumentNullException(nameof(openManifest));

    internal PythonPackageManagerDetector()
        : this(static file => new StreamReader(file.OpenRead()))
    {
    }

    /// <summary>
    /// Determines the package manager, when project files establish one, and whether the app belongs to a parent uv workspace.
    /// </summary>
    /// <exception cref="PythonManifestReadException">A project or required ancestor manifest could not be read.</exception>
    /// <exception cref="ProjectAttributeResolutionException">Conflicting lockfiles do not identify a package manager.</exception>
    internal (PythonPackageManager? Manager, bool WorkspaceMember) Inspect(IDirectory projectDirectory, Action<IFile>? beforeOpen = null)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        ManifestSettings? project = ReadManifest(projectDirectory.GetFile(PyProjectFileName), beforeOpen);
        return (Classify(projectDirectory, project), IsWorkspaceMember(projectDirectory, project, beforeOpen));
    }

    private static PythonPackageManager? Classify(IDirectory projectDirectory, ManifestSettings? project)
    {
        bool hasUvLock = projectDirectory.GetFile(UvLockFileName).Exists;
        bool hasPoetryLock = projectDirectory.GetFile(PoetryLockFileName).Exists;

        // `managed = false` opts out of uv's project locking and syncing; `uv sync` rejects such projects.
        if (project?.IsUnmanaged == true)
        {
            return PythonPackageManager.Pip;
        }

        if (project?.HasUvProjectTable == true)
        {
            return PythonPackageManager.Uv;
        }

        if (project is not { HasProject: true } && projectDirectory.GetFile(RequirementsFileName).Exists)
        {
            return PythonPackageManager.Pip;
        }

        if (hasUvLock && hasPoetryLock)
        {
            throw new ProjectAttributeResolutionException(
                $"The Python project contains both {UvLockFileName} and {PoetryLockFileName}. "
                    + $"Remove the lockfile for the package manager you are not using, then retry.");
        }

        if (hasUvLock)
        {
            return PythonPackageManager.Uv;
        }

        if (hasPoetryLock)
        {
            return PythonPackageManager.Pip;
        }

        return project is not null || projectDirectory.GetFile(RequirementsFileName).Exists ? PythonPackageManager.Pip : null;
    }

    private bool IsWorkspaceMember(IDirectory projectDirectory, ManifestSettings? project, Action<IFile>? beforeOpen)
    {
        if (project is not { HasProject: true, IsWorkspaceUnmanaged: false, HasWorkspace: false })
        {
            return false;
        }

        for (IDirectory? ancestor = projectDirectory.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            ManifestSettings? manifest = ReadManifest(ancestor.GetFile(PyProjectFileName), beforeOpen);
            if (manifest is null)
            {
                continue;
            }

            // uv stops at the nearest parent manifest, even if it is not a workspace or does not include the app.
            return manifest.HasWorkspace
                && manifest.Members.Any(pattern => UvWorkspaceGlob.Matches(ancestor.FullName, projectDirectory.FullName, pattern, isExclusion: false))
                && !manifest.Exclusions.Any(pattern => UvWorkspaceGlob.Matches(ancestor.FullName, projectDirectory.FullName, pattern, isExclusion: true));
        }

        return false;
    }

    private ManifestSettings? ReadManifest(IFile manifest, Action<IFile>? beforeOpen)
    {
        try
        {
            TextReader reader;
            try
            {
                if (beforeOpen is not null && manifest.Exists)
                {
                    beforeOpen(manifest);
                }

                reader = _openManifest(manifest);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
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
            throw new PythonManifestReadException(manifest.FullName, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new PythonManifestReadException(manifest.FullName, ex);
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
                settings.HasUvProjectTable |= !isArrayTable
                    && (table is ["tool", "uv"] or ["tool", "uv", not ("pip" or "index"), ..]);
                continue;
            }

            if (!isArrayTable)
            {
                ReadSetting(settings, table, tokens, 0, tokens.Count);
            }
        }

        return settings;
    }

    private static void ReadSetting(ManifestSettings settings, string[] table, IReadOnlyList<Token> tokens, int start, int end)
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
        settings.HasProject |= fullKey is ["project", _, ..];
        settings.HasUvProjectTable |= IsUvProjectSetting(fullKey);
        if (fullKey is ["tool", "uv", "managed"] && end == valueStart + 1
            && tokens[valueStart] is { Kind: 'b', Value: "false" })
        {
            settings.IsWorkspaceUnmanaged = true;
            settings.IsUnmanaged = true;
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

    private static bool IsUvProjectSetting(string[] fullKey)
        => fullKey is ["tool", "uv", not ("pip" or "index"), ..];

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
                    ReadSetting(settings, table, tokens, assignmentStart, i);
                    assignmentStart = i + 1;
                    break;
            }
        }

        ReadSetting(settings, table, tokens, assignmentStart, end);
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
