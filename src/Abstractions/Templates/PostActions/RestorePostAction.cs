// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Processes the standard restore post action using a workload-specific restore operation.
/// </summary>
public abstract class RestorePostAction : IPostActionProcessor
{
    /// <inheritdoc />
    public Guid Id => new("210D431B-A78B-4D2F-B762-4ED3E3EA9025");

    /// <inheritdoc />
    public abstract bool CanProcess(PostActionSelectionContext context);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">A restore target resolves outside the generated output directory.</exception>
    public async Task<bool> ProcessAsync(PostActionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        IDirectory outputDirectory = context.Outputs.OutputDirectory;
        bool hasConfiguredFiles = context.TryGetConfiguredFiles("files", out IReadOnlyList<IFile> targets);
        if (!hasConfiguredFiles && !TryFindTargets(context, out targets))
        {
            return false;
        }

        if (hasConfiguredFiles && targets.Count == 0)
        {
            context.Reporter.WriteLog(
                "No generated files matched the configured 'files' patterns.", FunctionsReportSeverity.Error);
            return false;
        }

        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<string> seenTargets = [with(pathComparer)];
        List<IFile> validatedTargets = [];
        foreach (IFile target in targets)
        {
            if (!target.IsWithin(outputDirectory))
            {
                throw new InvalidOperationException(
                    $"Path '{target.FullName}' resolves outside directory '{outputDirectory.FullName}'.");
            }

            if (seenTargets.Add(target.FullName))
            {
                validatedTargets.Add(target);
            }
        }

        bool allSucceeded = true;
        foreach (IFile target in validatedTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.Reporter.ReportStatus($"Restoring dependencies for '{outputDirectory.GetRelativePath(target)}'.");
            bool succeeded = await RestoreAsync(context, target, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!succeeded)
            {
                allSucceeded = false;
            }
        }

        return allSucceeded;
    }

    /// <summary>
    /// Finds restore targets when the <c>files</c> argument is absent or blank.
    /// </summary>
    /// <param name="context">The post-action context.</param>
    /// <param name="targets">The target files, which must be within the output directory.</param>
    /// <returns>False when discovery failed and the error was reported; otherwise, true.</returns>
    protected virtual bool TryFindTargets(PostActionContext context, out IReadOnlyList<IFile> targets)
    {
        ArgumentNullException.ThrowIfNull(context);
        targets = context.Outputs.PrimaryOutputs;
        return true;
    }

    /// <summary>
    /// Restores one generated target.
    /// </summary>
    /// <param name="context">The post-action context.</param>
    /// <param name="target">The generated file to restore.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True when the restore succeeds; otherwise, false.</returns>
    protected abstract Task<bool> RestoreAsync(PostActionContext context, IFile target, CancellationToken cancellationToken);
}
