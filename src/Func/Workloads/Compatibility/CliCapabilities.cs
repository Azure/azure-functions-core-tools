// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// CLI capabilities that workloads can list in <c>requiredCapabilities</c>.
/// </summary>
/// <remarks>
/// Add an identifier here in the same change that adds the contract a workload may depend on, and never remove one
/// while the contract ships. A new version segment (for example <c>.v2</c>), not a changed meaning, marks an
/// incompatible revision.
/// </remarks>
internal static class CliCapabilities
{
    /// <summary>
    /// Capabilities this CLI build provides.
    /// </summary>
    public static IReadOnlyCollection<string> Supported { get; } = [];
}
