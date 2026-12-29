// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Workloads;

/// <summary>
/// The package ID namespace reserved for first-party workloads.
/// </summary>
internal static class FirstPartyWorkloadPackage
{
    internal const string PackageIdPrefix = "Azure.Functions.Cli.Workloads.";

    public static bool IsFirstParty(string packageId)
        => packageId.StartsWith(PackageIdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Narrows multiple candidates to first-party packages so a third-party package can't make a name ambiguous.
    /// Returns the input unchanged when it has at most one item or no first-party items.
    /// </summary>
    public static IReadOnlyList<T> PreferFirstParty<T>(IReadOnlyList<T> candidates, Func<T, string> packageId)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(packageId);
        if (candidates.Count <= 1)
        {
            return candidates;
        }

        T[] firstParty = [.. candidates.Where(c => IsFirstParty(packageId(c)))];
        return firstParty.Length == 0 ? candidates : firstParty;
    }
}
