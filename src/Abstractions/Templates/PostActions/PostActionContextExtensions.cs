// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Templates.PostActions;

/// <summary>
/// Extension methods for <see cref="PostActionContext" />.
/// </summary>
public static class PostActionContextExtensions
{
    extension(PostActionContext context)
    {
        /// <summary>
        /// Resolves configured source-file patterns to generated target files.
        /// </summary>
        /// <param name="argumentName">The argument containing source patterns.</param>
        /// <param name="matchCriteria">An optional predicate applied to generated target files.</param>
        /// <returns>Matching files, or an empty list when the argument or source paths are unavailable.</returns>
        /// <exception cref="ArgumentNullException">The context or <paramref name="argumentName"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="argumentName"/> is empty or whitespace.</exception>
        /// <exception cref="InvalidOperationException">A matched path resolves outside the output directory.</exception>
        public IReadOnlyList<IFile> GetConfiguredFiles(string argumentName, Func<IFile, bool>? matchCriteria = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentException.ThrowIfNullOrWhiteSpace(argumentName);
            if (!context.Action.Args.TryGetValue(argumentName, out string? files)
                || string.IsNullOrWhiteSpace(files))
            {
                return [];
            }

            List<IFile> results = [];
            IDirectory outputDirectory = context.Outputs.OutputDirectory;
            foreach (string pattern in ParsePaths(files))
            {
                IFile[] targets = [.. context.Outputs.FileChanges.MatchSourcePattern(pattern)
                    .Select(change => GetFileWithin(outputDirectory, change.TargetRelativePath))];
                foreach (IFile target in targets)
                {
                    if (matchCriteria is null || matchCriteria(target))
                    {
                        results.Add(target);
                    }
                }
            }

            return results;
        }

        /// <summary>
        /// Resolves configured source-file patterns to generated target files.
        /// </summary>
        /// <param name="argumentName">The argument containing source patterns.</param>
        /// <param name="files">Matching files, or an empty list when no files are available.</param>
        /// <param name="matchCriteria">An optional predicate applied to generated target files.</param>
        /// <returns>True when the argument is present and nonblank, even if no files match; otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">The context or <paramref name="argumentName"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="argumentName"/> is empty or whitespace.</exception>
        /// <exception cref="InvalidOperationException">A matched path resolves outside the output directory.</exception>
        public bool TryGetConfiguredFiles(string argumentName, out IReadOnlyList<IFile> files, Func<IFile, bool>? matchCriteria = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentException.ThrowIfNullOrWhiteSpace(argumentName);
            if (!context.Action.Args.TryGetValue(argumentName, out string? value) || string.IsNullOrWhiteSpace(value))
            {
                files = [];
                return false;
            }

            files = context.GetConfiguredFiles(argumentName, matchCriteria);
            return true;
        }

        /// <summary>
        /// Resolves the named argument's paths against the output directory without matching them to generated files.
        /// </summary>
        /// <param name="argumentName">The argument containing paths.</param>
        /// <returns>Absolute paths in argument order, or an empty list when the argument is absent or blank.</returns>
        /// <exception cref="ArgumentNullException">The context or <paramref name="argumentName"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="argumentName"/> is empty or whitespace.</exception>
        public IReadOnlyList<string> GetConfiguredPaths(string argumentName)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentException.ThrowIfNullOrWhiteSpace(argumentName);
            if (!context.Action.Args.TryGetValue(argumentName, out string? files) || string.IsNullOrWhiteSpace(files))
            {
                return [];
            }

            string outputDirectory = context.Outputs.OutputDirectory.FullName;
            return [.. ParsePaths(files, treatEmptyJsonArrayAsEmpty: true)
                .Select(path => Path.GetFullPath(path, outputDirectory))];
        }
    }

    private static IFile GetFileWithin(IDirectory directory, string relativePath)
    {
        IFile file = directory.GetFile(relativePath);
        if (!file.IsWithin(directory))
        {
            throw new InvalidOperationException(
                $"Path '{relativePath}' resolves outside directory '{directory.FullName}'.");
        }

        return file;
    }

    private static string[] ParsePaths(string files, bool treatEmptyJsonArrayAsEmpty = false)
    {
        JsonNode? value;
        try
        {
            value = JsonNode.Parse(files, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException)
        {
            // Non-JSON values are semicolon-separated paths or patterns.
            return files.Split(';', StringSplitOptions.RemoveEmptyEntries);
        }

        if (value is JsonValue && value.GetValueKind() == JsonValueKind.String)
        {
            return value.GetValue<string>().Split(';', StringSplitOptions.RemoveEmptyEntries);
        }

        if (value is JsonArray array)
        {
            string[] paths = [.. array.Where(item => item?.GetValueKind() == JsonValueKind.String)
                .Select(item => item!.GetValue<string>())];
            if (array.Count == 0 && treatEmptyJsonArrayAsEmpty)
            {
                return [];
            }

            if (paths.Length > 0)
            {
                return paths;
            }
        }

        return files.Split(';', StringSplitOptions.RemoveEmptyEntries);
    }
}
