// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Generic;
using System.IO;
using Azure.Functions.Cli.Helpers;

namespace Azure.Functions.Cli.Common
{
    /// <summary>
    /// Helpers for parsing and stripping the global options that change process-wide
    /// behavior before any action-level argument parser runs.
    ///
    /// Specifically this handles <c>--script-root &lt;PATH&gt;</c> / <c>--prefix &lt;PATH&gt;</c>
    /// (and their <c>--name=value</c> equivalents) which must change the working
    /// directory before command dispatch - matching the v4 behaviour requested in
    /// Azure/azure-functions-core-tools#6101.
    /// </summary>
    internal static class GlobalOptions
    {
        /// <summary>
        /// Canonical names of the global options that take a single path value.
        /// Both forms are recognized:
        ///   --script-root &lt;PATH&gt;        (space form)
        ///   --script-root=&lt;PATH&gt;       (equals form)
        /// </summary>
        internal static readonly IReadOnlyCollection<string> ValueOptionNames = new[] { "--script-root", "--prefix" };

        /// <summary>
        /// Scans <paramref name="args"/> left-to-right and returns the first token
        /// that is either:
        ///   - an exact match (case-insensitive) for one of <see cref="ValueOptionNames"/>,
        ///     with the next arg as its value, OR
        ///   - <c>--script-root=&lt;value&gt;</c> / <c>--prefix=&lt;value&gt;</c>
        ///     (case-insensitive prefix) with the embedded value.
        ///
        /// When the exact-match form is the last token in <paramref name="args"/>
        /// (i.e. it has no following value), the method still returns <c>true</c>
        /// but sets <paramref name="value"/> to <c>null</c> so the caller can
        /// raise a descriptive error.
        /// </summary>
        internal static bool TryGetValue(string[] args, out int index, out string name, out string value)
        {
            if (args == null)
            {
                index = -1;
                name = null;
                value = null;
                return false;
            }

            for (int i = 0; i < args.Length; i++)
            {
                var token = args[i];
                if (string.IsNullOrEmpty(token))
                {
                    continue;
                }

                // Equals form: --script-root=<value> / --prefix=<value>
                foreach (var canonical in ValueOptionNames)
                {
                    if (token.Length > canonical.Length + 1
                        && token[0] == '-'
                        && token.StartsWith(canonical, StringComparison.OrdinalIgnoreCase)
                        && token[canonical.Length] == '=')
                    {
                        index = i;
                        name = canonical;
                        value = token.Substring(canonical.Length + 1);
                        return true;
                    }
                }

                // Space form: --script-root <value> / --prefix <value>
                foreach (var canonical in ValueOptionNames)
                {
                    if (string.Equals(token, canonical, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        name = canonical;
                        value = i + 1 < args.Length ? args[i + 1] : null;
                        return true;
                    }
                }
            }

            index = -1;
            name = null;
            value = null;
            return false;
        }

        /// <summary>
        /// Returns a new array containing every element of <paramref name="args"/>
        /// that is not a global option token and not the value of a recognized
        /// global option. Filters both space-form (token + next arg) and
        /// equals-form (<c>--key=value</c>) tokens. Unknown <c>--key=value</c>
        /// tokens are preserved verbatim - they belong to the action being invoked.
        /// </summary>
        internal static string[] FilterOut(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return System.Array.Empty<string>();
            }

            var keep = new List<string>(args.Length);

            for (int i = 0; i < args.Length; i++)
            {
                var token = args[i];

                // Equals form: only filter when the prefix matches a global option name.
                bool isEqualsFormGlobal = false;
                foreach (var canonical in ValueOptionNames)
                {
                    if (token.Length > canonical.Length + 1
                        && token[0] == '-'
                        && token.StartsWith(canonical, StringComparison.OrdinalIgnoreCase)
                        && token[canonical.Length] == '=')
                    {
                        isEqualsFormGlobal = true;
                        break;
                    }
                }

                if (isEqualsFormGlobal)
                {
                    continue;
                }

                // Space form: drop the token AND the next arg (the value).
                bool isSpaceFormGlobal = false;
                foreach (var canonical in ValueOptionNames)
                {
                    if (string.Equals(token, canonical, StringComparison.OrdinalIgnoreCase))
                    {
                        isSpaceFormGlobal = true;
                        break;
                    }
                }

                if (isSpaceFormGlobal)
                {
                    i++; // skip the value
                    continue;
                }

                keep.Add(token);
            }

            return keep.ToArray();
        }

        /// <summary>
        /// Resolves <paramref name="value"/> against the current working directory
        /// and changes the process working directory to it. Throws
        /// <see cref="CliException"/> with the same wording the original
        /// implementation used when the resolved path does not exist.
        /// </summary>
        internal static void ApplyScriptRoot(string value)
        {
            var path = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, value));
            if (FileSystemHelpers.DirectoryExists(path))
            {
                Environment.CurrentDirectory = path;
            }
            else
            {
                throw new CliException($"\"{path}\" doesn't exist.");
            }
        }
    }
}
