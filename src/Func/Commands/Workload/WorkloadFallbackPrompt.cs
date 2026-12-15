// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Commands.Workload;

/// <summary>
/// The question <c>func workload install</c>, <c>func workload update</c> and <c>func setup</c> ask, once per command, before
/// they install older versions because the newest ones need a newer CLI. Callers ask only when a person is at the console;
/// auto-install never asks.
/// </summary>
internal static class WorkloadFallbackPrompt
{
    /// <summary>
    /// Asks whether to install the older versions in <paramref name="fallbacks"/>, listing all of them in one question.
    /// </summary>
    /// <returns><see langword="true"/> when there is nothing to ask, the person answers yes or presses Enter, or the answer
    /// can't be read; <see langword="false"/> only when the person answers no.</returns>
    public static async Task<bool> ConfirmAsync(IInteractionService interaction, IReadOnlyList<WorkloadFallback> fallbacks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(fallbacks);
        if (fallbacks.Count == 0)
        {
            return true;
        }

        try
        {
            return await interaction.ConfirmAsync(WorkloadCompatibilityMessages.OlderVersionPrompt(fallbacks), defaultValue: true, whenInputUnavailable: true, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // An answer that can't be read (input closed or redirected mid-prompt) counts as yes, the same result as no prompt.
            return true;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="fallback"/>'s version is already installed, so there is nothing to
    /// install and nothing to ask; the command shows the note only.
    /// </summary>
    public static bool IsInstalled(IReadOnlyList<WorkloadEntry> installed, WorkloadFallback fallback)
    {
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(fallback);
        var version = NuGetVersion.Parse(fallback.Version);
        return installed.Any(e => Matches(e.PackageId, e.PackageVersion) || (e.LogicalPackage is { } logical && Matches(logical.PackageId, logical.PackageVersion)));

        bool Matches(string packageId, string packageVersion)
            => string.Equals(packageId, fallback.PackageId, StringComparison.OrdinalIgnoreCase)
                && NuGetVersion.TryParse(packageVersion, out NuGetVersion? installedVersion)
                && installedVersion == version;
    }
}
