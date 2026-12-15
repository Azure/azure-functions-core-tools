// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Workloads.Compatibility;

/// <summary>
/// Default <see cref="IWorkloadCheckMarker"/>: a one-line text file, <see cref="FileName"/>, in the workload home next to
/// <c>workloads.json</c>. CLIs that predate it ignore the file.
/// </summary>
internal sealed class WorkloadCheckMarker(IWorkloadPaths paths) : IWorkloadCheckMarker
{
    /// <summary>
    /// File name of the marker within <see cref="IWorkloadPaths.Home"/>.
    /// </summary>
    public const string FileName = "workloads.check";

    private string MarkerPath => Path.Combine(paths.Home, FileName);

    /// <inheritdoc />
    public bool Matches(string cliVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cliVersion);
        try
        {
            return string.Equals(File.ReadAllText(MarkerPath).Trim(), cliVersion, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Missing (FileNotFound and DirectoryNotFound are IOExceptions), locked or unreadable: check the workloads again.
            return false;
        }
    }

    /// <inheritdoc />
    public void Write(string cliVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cliVersion);

        // Don't create the workload home just to record that there is nothing in it.
        if (!Directory.Exists(paths.Home))
        {
            return;
        }

        string temporary = $"{MarkerPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, cliVersion);
            File.Move(temporary, MarkerPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only home or a concurrent writer: the next command checks again.
            TryDelete(temporary);
        }
    }

    /// <inheritdoc />
    public void Clear() => TryDelete(MarkerPath);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; a marker that can't be removed is replaced by the next clean check.
        }
    }
}
