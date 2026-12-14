// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Build.Framework;

namespace Azure.Functions.Cli.Workloads.Sdk.Tasks;

public sealed class WriteWorkloadJson : Microsoft.Build.Utilities.Task
{
    private const string PackageManifestV2Schema = "https://aka.ms/func-workloads/package/v2/schema.json";

    [Required]
    public string OutputPath { get; set; } = string.Empty;

    [Required]
    public string Schema { get; set; } = string.Empty;

    [Required]
    public string Kind { get; set; } = string.Empty;

    [Required]
    public string PackageId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string StackIdentifier { get; set; } = string.Empty;

    public string WorkerRuntime { get; set; } = string.Empty;

    public string RuntimeIdentifier { get; set; } = string.Empty;

    public string EntryPointAssemblyPath { get; set; } = string.Empty;

    public string EntryPointType { get; set; } = string.Empty;

    public string TemplateRoot { get; set; } = string.Empty;

    /// <summary>
    /// Lowest CLI version that can use the package. Setting it, or any <see cref="RequiredCapabilities"/>, writes the v2 schema.
    /// </summary>
    public string MinCliVersion { get; set; } = string.Empty;

    /// <summary>
    /// CLI capabilities the workload needs, written to <c>requiredCapabilities</c>.
    /// </summary>
    public ITaskItem[] RequiredCapabilities { get; set; } = [];

    [Required]
    public ITaskItem[] InnerPackages { get; set; } = [];

    public override bool Execute()
    {
        if (!ValidateInputs())
        {
            return false;
        }

        EntryPointModel? entryPoint = null;
        if (!string.IsNullOrEmpty(EntryPointAssemblyPath) && !string.IsNullOrEmpty(EntryPointType))
        {
            entryPoint = new EntryPointModel
            {
                AssemblyPath = EntryPointAssemblyPath,
                Type = EntryPointType,
            };
        }

        Dictionary<string, string>? packages = null;
        if (string.Equals(Kind, "rid-pointer", StringComparison.Ordinal))
        {
            packages = [with(StringComparer.Ordinal)];
            foreach (ITaskItem package in InnerPackages)
            {
                packages[package.GetMetadata("RuntimeIdentifier")] = package.ItemSpec;
            }
        }

        bool hasRequirements = !string.IsNullOrEmpty(MinCliVersion) || RequiredCapabilities.Length > 0;
        WorkloadJsonModel model = new()
        {
            // Older CLIs ignore unknown properties, so requirements must travel under a schema they reject.
            Schema = hasRequirements ? PackageManifestV2Schema : Schema,
            Kind = Kind,
            DisplayName = string.IsNullOrEmpty(DisplayName) ? null : DisplayName,
            Description = string.IsNullOrEmpty(Description) ? null : Description,
            Stack = string.IsNullOrEmpty(StackIdentifier) ? null : new StackModel
            {
                StackIdentifier = StackIdentifier,
                WorkerRuntime = WorkerRuntime,
                DisplayName = DisplayName,
                Description = string.IsNullOrEmpty(Description) ? null : Description,
            },
            RuntimeIdentifier = string.IsNullOrEmpty(RuntimeIdentifier) ? null : RuntimeIdentifier,
            EntryPoint = entryPoint,
            TemplateRoot = string.IsNullOrEmpty(TemplateRoot) ? null : TemplateRoot,
            Packages = packages,
            MinCliVersion = string.IsNullOrEmpty(MinCliVersion) ? null : MinCliVersion,
            RequiredCapabilities = RequiredCapabilities.Length == 0 ? null : [.. RequiredCapabilities.Select(c => c.ItemSpec)],
        };

        byte[] content = JsonSerializer.SerializeToUtf8Bytes(
            model, WorkloadJsonContext.Default.WorkloadJsonModel);

        string dir = Path.GetDirectoryName(OutputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // Write only when different to preserve timestamps for incremental builds.
        if (File.Exists(OutputPath) && FileContentEquals(OutputPath, content))
        {
            return true;
        }

        File.WriteAllBytes(OutputPath, content);
        return true;
    }

    private bool ValidateInputs()
    {
        bool isPointer = string.Equals(Kind, "rid-pointer", StringComparison.Ordinal);
        bool isRidImplementation = !string.IsNullOrEmpty(RuntimeIdentifier);
        bool hasEntryPoint = !string.IsNullOrEmpty(EntryPointAssemblyPath) || !string.IsNullOrEmpty(EntryPointType);

        if (!string.IsNullOrEmpty(StackIdentifier))
        {
            if (Kind != "workload" && !isPointer)
            {
                Log.LogError($"Workload kind '{Kind}' cannot declare a stack.");
            }

            if (!IsTagValue(StackIdentifier) || !IsTagValue(WorkerRuntime))
            {
                Log.LogError("StackIdentifier and WorkerRuntime must each be a single non-empty NuGet tag value.");
            }

            if (string.IsNullOrWhiteSpace(DisplayName))
            {
                Log.LogError("A stack workload must declare a Title.");
            }
        }
        else if (!string.IsNullOrEmpty(WorkerRuntime))
        {
            Log.LogError("WorkerRuntime requires a StackIdentifier.");
        }

        if (isPointer)
        {
            if (hasEntryPoint)
            {
                Log.LogError("A rid-pointer workload cannot define an entry point.");
            }

            if (isRidImplementation)
            {
                Log.LogError("A rid-pointer workload cannot define a runtime identifier.");
            }

            if (InnerPackages.Length == 0)
            {
                Log.LogError("A rid-pointer workload must define at least one inner package.");
            }
        }
        else if (InnerPackages.Length > 0)
        {
            Log.LogError($"Workload kind '{Kind}' cannot define inner packages.");
        }

        if (isRidImplementation
            && !string.Equals(Kind, "workload", StringComparison.Ordinal)
            && !string.Equals(Kind, "content", StringComparison.Ordinal))
        {
            Log.LogError($"Workload kind '{Kind}' cannot define a runtime identifier.");
        }

        if (isRidImplementation && !IsNormalizedRuntimeIdentifier(RuntimeIdentifier))
        {
            Log.LogError($"Runtime identifier '{RuntimeIdentifier}' must be non-empty and lowercase.");
        }

        if (string.Equals(Kind, "workload", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(EntryPointAssemblyPath) || string.IsNullOrEmpty(EntryPointType))
            {
                Log.LogError("A workload must define both entry-point assembly path and type.");
            }
        }
        else if (hasEntryPoint)
        {
            Log.LogError($"Workload kind '{Kind}' cannot define an entry point.");
        }

        if (!string.IsNullOrEmpty(TemplateRoot) && !string.Equals(Kind, "workload", StringComparison.Ordinal))
        {
            Log.LogError($"Workload kind '{Kind}' cannot define a template root.");
        }

        if (isPointer)
        {
            ValidateInnerPackages();
        }

        ValidateRequirements();
        return !Log.HasLoggedErrors;
    }

    private void ValidateRequirements()
    {
        if (!string.IsNullOrEmpty(MinCliVersion) && !IsSemanticVersion(MinCliVersion))
        {
            Log.LogError($"WorkloadMinCliVersion '{MinCliVersion}' is not a valid version. Use a SemVer 2.0 version with three numeric parts and an optional prerelease label, without build metadata (for example '5.0.0-rc.3').");
        }

        // The CLI refuses a 'kind: workload' package without minCliVersion in any manifest format, so fail here instead of at install.
        if (string.Equals(Kind, "workload", StringComparison.Ordinal) && string.IsNullOrEmpty(MinCliVersion))
        {
            Log.LogError("A workload that loads into the CLI (WorkloadKind 'workload') must set WorkloadMinCliVersion to the lowest Azure Functions CLI version it supports (for example '5.0.0').");
        }

        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (ITaskItem capability in RequiredCapabilities)
        {
            if (!IsCapabilityName(capability.ItemSpec))
            {
                Log.LogError($"WorkloadRequiredCapability '{capability.ItemSpec}' is invalid. Use lowercase letters, digits, '.', and '-', ending in a version segment such as '.v1'.");
            }
            else if (!seen.Add(capability.ItemSpec))
            {
                Log.LogError($"WorkloadRequiredCapability '{capability.ItemSpec}' is listed more than once.");
            }
        }
    }

    // Same rule as the CLI's WorkloadMetadataReader (NuGet SemanticVersion.TryParse without build metadata): exactly three
    // numeric parts without leading zeros, then an optional prerelease label whose numeric identifiers have no leading zeros.
    private static bool IsSemanticVersion(string value)
    {
        if (value.IndexOf('+') >= 0)
        {
            return false;
        }

        int dash = value.IndexOf('-');
        string release = dash < 0 ? value : value.Substring(0, dash);
        string[] parts = release.Split('.');
        return parts.Length == 3
            && parts.All(IsNumericIdentifier)
            && (dash < 0 || IsPrereleaseLabel(value.Substring(dash + 1)));
    }

    private static bool IsPrereleaseLabel(string label)
        => label.Length > 0 && label.Split('.').All(s => s.Length > 0 && s.All(c => IsAsciiLetterOrDigit(c) || c == '-') && (!s.All(IsDigit) || IsNumericIdentifier(s)));

    private static bool IsNumericIdentifier(string value)
        => value.Length > 0 && value.All(IsDigit) && (value.Length == 1 || value[0] != '0');

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    // Keep in sync with src/Func/Workloads/Compatibility/WorkloadCapabilityName.cs; the CLI rejects at install what it rejects.
    private static bool IsCapabilityName(string value)
    {
        if (value.Length == 0 || !IsLowerAlphanumeric(value[0]) || !IsLowerAlphanumeric(value[value.Length - 1]) || !HasVersionSegment(value))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!IsLowerAlphanumeric(c) && (c is not ('.' or '-') || !IsLowerAlphanumeric(value[i - 1])))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLowerAlphanumeric(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');

    private static bool HasVersionSegment(string value)
    {
        int dot = value.LastIndexOf('.');
        return dot > 0 && value.Length > dot + 2 && value[dot + 1] == 'v' && value.Substring(dot + 2).All(c => c >= '0' && c <= '9');
    }

    private static bool IsAsciiLetterOrDigit(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9');

    private void ValidateInnerPackages()
    {
        HashSet<string> runtimeIdentifiers = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (ITaskItem package in InnerPackages)
        {
            string runtimeIdentifier = package.GetMetadata("RuntimeIdentifier");
            if (!IsNormalizedRuntimeIdentifier(runtimeIdentifier))
            {
                Log.LogError($"Inner package '{package.ItemSpec}' has invalid runtime identifier '{runtimeIdentifier}'. Runtime identifiers must be lowercase.");
                continue;
            }

            if (!runtimeIdentifiers.Add(runtimeIdentifier))
            {
                Log.LogError($"Runtime identifier '{runtimeIdentifier}' is defined more than once.");
            }

            string expectedPackageId = $"{PackageId}.{runtimeIdentifier}";
            if (!string.Equals(package.ItemSpec, expectedPackageId, StringComparison.OrdinalIgnoreCase))
            {
                Log.LogError($"Inner package for runtime identifier '{runtimeIdentifier}' must be named '{expectedPackageId}', but was '{package.ItemSpec}'.");
            }
        }
    }

    private static bool IsNormalizedRuntimeIdentifier(string value)
        => !string.IsNullOrWhiteSpace(value)
            && string.Equals(value, value.Trim(), StringComparison.Ordinal)
            && string.Equals(value, value.ToLowerInvariant(), StringComparison.Ordinal);

    private static bool IsTagValue(string value)
        => !string.IsNullOrEmpty(value) && !value.Any(c => char.IsWhiteSpace(c) || c == ',' || c == ';');

    private static bool FileContentEquals(string path, byte[] expected)
    {
        byte[] existing = File.ReadAllBytes(path);
        if (existing.Length != expected.Length)
        {
            return false;
        }

        for (int i = 0; i < existing.Length; i++)
        {
            if (existing[i] != expected[i])
            {
                return false;
            }
        }

        return true;
    }
}

[JsonSerializable(typeof(WorkloadJsonModel))]
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class WorkloadJsonContext : JsonSerializerContext;

internal sealed class WorkloadJsonModel
{
    [JsonPropertyName("$schema")]
    public string Schema { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("stack")]
    public StackModel? Stack { get; set; }

    [JsonPropertyName("runtimeIdentifier")]
    public string? RuntimeIdentifier { get; set; }

    [JsonPropertyName("entryPoint")]
    public EntryPointModel? EntryPoint { get; set; }

    [JsonPropertyName("templateRoot")]
    public string? TemplateRoot { get; set; }

    [JsonPropertyName("packages")]
    public IDictionary<string, string>? Packages { get; set; }

    [JsonPropertyName("minCliVersion")]
    public string? MinCliVersion { get; set; }

    [JsonPropertyName("requiredCapabilities")]
    public IList<string>? RequiredCapabilities { get; set; }
}

internal sealed class EntryPointModel
{
    [JsonPropertyName("assemblyPath")]
    public string AssemblyPath { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;
}

internal sealed class StackModel
{
    [JsonPropertyName("stackIdentifier")]
    public string StackIdentifier { get; set; } = string.Empty;

    [JsonPropertyName("workerRuntime")]
    public string WorkerRuntime { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}
