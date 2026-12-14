// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Decides whether this CLI meets a package's <c>minCliVersion</c> and <c>requiredCapabilities</c>.
/// Reads only manifest metadata; never loads workload code.
/// </summary>
internal sealed class WorkloadCompatibilityChecker
{
    private readonly ICliVersionProvider _cliVersion;
    private readonly HashSet<string> _capabilities;
    private readonly NuGetVersion? _parsedCliVersion;

    public WorkloadCompatibilityChecker(ICliVersionProvider cliVersion)
        : this(cliVersion, CliCapabilities.Supported)
    {
    }

    public WorkloadCompatibilityChecker(ICliVersionProvider cliVersion, IEnumerable<string> supportedCapabilities)
    {
        _cliVersion = cliVersion ?? throw new ArgumentNullException(nameof(cliVersion));
        ArgumentNullException.ThrowIfNull(supportedCapabilities);
        _capabilities = new HashSet<string>(supportedCapabilities, StringComparer.Ordinal);

        // Builds without a SemVer version (for example "unknown") can't be compared; they refuse any package that sets a minimum.
        _ = NuGetVersion.TryParse(_cliVersion.Version, out _parsedCliVersion);
    }

    /// <summary>
    /// Version of the running CLI, as shown to users.
    /// </summary>
    public string CliVersion => _cliVersion.Version;

    /// <summary>
    /// Returns why this CLI cannot use the package, or <see langword="null"/> when it can.
    /// A <c>kind: workload</c> manifest without <c>minCliVersion</c> is never usable, in any manifest format;
    /// other manifests that declare no requirements are always compatible.
    /// </summary>
    public string? GetIncompatibilityReason(WorkloadMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        // Code that loads into the CLI must say which CLI it needs; content, meta and pointer packages may.
        if (metadata.Kind == WorkloadKind.Workload && metadata.MinCliVersion is null)
        {
            return WorkloadCompatibilityMessages.MissingMinimumReason;
        }

        List<string> reasons = [];
        if (metadata.MinCliVersion is { } minimum && NuGetVersion.TryParse(minimum, out NuGetVersion? minimumVersion))
        {
            if (_parsedCliVersion is null)
            {
                // Without its own version the CLI can't prove it meets the minimum, so it refuses rather than guesses.
                reasons.Add($"requires Azure Functions CLI {minimumVersion.ToNormalizedString()} or later (this CLI can't establish its version: running '{CliVersion}')");
            }
            else if (_parsedCliVersion < minimumVersion)
            {
                reasons.Add($"requires Azure Functions CLI {minimumVersion.ToNormalizedString()} or later (running {CliVersion})");
            }
        }

        string[] missing = [.. (metadata.RequiredCapabilities ?? []).Where(c => !_capabilities.Contains(c))];
        if (missing.Length > 0)
        {
            string noun = missing.Length == 1 ? "capability" : "capabilities";
            reasons.Add($"requires CLI {noun} {string.Join(", ", missing.Select(c => $"'{c}'"))}, which Azure Functions CLI {CliVersion} does not provide");
        }

        return reasons.Count == 0 ? null : string.Join("; ", reasons);
    }

    /// <summary>
    /// Throws when this CLI cannot use the package.
    /// </summary>
    /// <exception cref="IncompatibleWorkloadException">The package requires a newer CLI or a capability this CLI lacks, or it loads
    /// into the CLI without declaring <c>minCliVersion</c>.</exception>
    public void EnsureCompatible(string packageId, string packageVersion, WorkloadMetadata metadata)
    {
        if (GetIncompatibilityReason(metadata) is { } reason)
        {
            throw new IncompatibleWorkloadException(packageId, packageVersion, reason);
        }
    }
}
