// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Workloads.Storage;

/// <summary>
/// Names the directories under a workload package directory.
/// </summary>
/// <remarks>
/// An install directory is the package version, or the version followed by <c>_</c> and a unique id when the version
/// directory is still referenced. NuGet versions can't contain <c>_</c> or start with <c>.</c>, so install, staging,
/// and trash names never collide. Generated ids are short because every character lengthens payload paths, and
/// Windows tools such as Python fail beyond 260 characters unless long paths are enabled.
/// </remarks>
internal static class WorkloadInstallDirectory
{
    internal const string StagingPrefix = ".staging-";
    internal const string TrashPrefix = ".trash-";

    // Marks a version directory the registry stopped referencing while another process still used it.
    internal const string RetireMarkerPrefix = ".retire-";

    internal const int UniqueIdLength = 8;

    private const int TrashIdLength = 32;

    public static string CreateUniqueName(string version) => version + "_" + CreateUniqueId();

    public static string CreateStagingName() => StagingPrefix + CreateUniqueId();

    public static string CreateTrashName() => TrashPrefix + Guid.NewGuid().ToString("N");

    /// <summary>
    /// Returns whether <paramref name="name"/> has the exact shape of a generated staging name.
    /// </summary>
    public static bool IsStagingName(string name)
        => name.StartsWith(StagingPrefix, StringComparison.Ordinal) && IsHexId(name.AsSpan(StagingPrefix.Length), UniqueIdLength);

    /// <summary>
    /// Returns whether <paramref name="name"/> has the exact shape of a generated trash name.
    /// </summary>
    public static bool IsTrashName(string name)
        => name.StartsWith(TrashPrefix, StringComparison.Ordinal) && IsHexId(name.AsSpan(TrashPrefix.Length), TrashIdLength);

    /// <summary>
    /// Returns whether <paramref name="name"/> is a valid install directory for <paramref name="version"/>.
    /// </summary>
    public static bool IsValidFor(string version, string name)
        => string.Equals(name, version, StringComparison.Ordinal)
            || (name.Length == version.Length + 1 + UniqueIdLength
                && name.StartsWith(version + "_", StringComparison.Ordinal)
                && IsHexId(name.AsSpan(version.Length + 1), UniqueIdLength));

    /// <summary>
    /// Returns whether <paramref name="name"/> has the shape of any install directory.
    /// </summary>
    public static bool IsInstallDirectoryName(string name)
    {
        int separator = name.IndexOf('_', StringComparison.Ordinal);
        string version = separator < 0 ? name : name[..separator];
        return NuGetVersion.TryParse(version, out _) && IsValidFor(version, name);
    }

    /// <summary>
    /// Returns whether <paramref name="name"/> is a version followed by a unique id, the shape of names this CLI generates.
    /// </summary>
    public static bool IsUniqueInstallDirectoryName(string name) => name.Contains('_', StringComparison.Ordinal) && IsInstallDirectoryName(name);

    private static string CreateUniqueId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(UniqueIdLength / 2));

    private static bool IsHexId(ReadOnlySpan<char> value, int length)
        => value.Length == length && !value.ContainsAnyExcept("0123456789abcdef");
}
