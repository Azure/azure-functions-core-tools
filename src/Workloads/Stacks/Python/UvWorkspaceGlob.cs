// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.RegularExpressions;

namespace Azure.Functions.Cli.Workloads.Python;

/// <summary>
/// Tests uv workspace globs against a known app directory without enumerating sibling projects.
/// </summary>
internal static class UvWorkspaceGlob
{
    internal static bool Matches(string workspaceRoot, string projectRoot, string pattern, bool isExclusion)
    {
        if (pattern.Length == 0)
        {
            return false;
        }

        string normalized = Path.GetFullPath(pattern, workspaceRoot);
        string relative = Path.GetRelativePath(workspaceRoot, normalized);
        bool isUnderWorkspace = !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
        string glob = NormalizeSeparators(Path.TrimEndingDirectorySeparator(isUnderWorkspace ? relative : normalized));
        string path = NormalizeSeparators(isUnderWorkspace ? Path.GetRelativePath(workspaceRoot, projectRoot) : projectRoot);
        // uv requires literal separators for member inclusion, but exclusions use the glob crate's default matching.
        string wildcard = isExclusion ? "." : "[^/]";

        StringBuilder expression = new(@"\A");
        for (int i = 0; i < glob.Length; i++)
        {
            switch (glob[i])
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        if ((i > 0 && glob[i - 1] != '/') || (i + 2 < glob.Length && glob[i + 2] != '/'))
                        {
                            return false; // uv only accepts ** as an entire path component.
                        }

                        bool hasFollowingComponent = i + 2 < glob.Length;
                        expression.Append(hasFollowingComponent ? "(?:[^/]+/)*" : ".*");
                        i += hasFollowingComponent ? 2 : 1;
                    }
                    else
                    {
                        expression.Append(wildcard).Append('*');
                    }

                    break;
                case '?':
                    expression.Append(wildcard);
                    break;
                case '[':
                    int start = i + 1;
                    bool inverted = start < glob.Length && glob[start] == '!';
                    if (inverted)
                    {
                        start++;
                    }

                    int end = start < glob.Length ? glob.IndexOf(']', start + 1) : -1;
                    if (end < 0)
                    {
                        return false;
                    }

                    AppendCharacterClass(expression, glob.AsSpan(start, end - start), inverted, isExclusion);
                    i = end;
                    break;
                default:
                    expression.Append(Regex.Escape(glob[i].ToString()));
                    break;
            }
        }

        expression.Append(@"\z");
        return Regex.IsMatch(path, expression.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }

    private static void AppendCharacterClass(StringBuilder expression, ReadOnlySpan<char> characters, bool inverted, bool isExclusion)
    {
        expression.Append(inverted ? "[^" : "[");
        int contentStart = expression.Length;
        for (int i = 0; i < characters.Length; i++)
        {
            if (i + 2 < characters.Length && characters[i + 1] == '-')
            {
                if (characters[i] <= characters[i + 2])
                {
                    AppendClassCharacter(expression, characters[i]);
                    expression.Append('-');
                    AppendClassCharacter(expression, characters[i + 2]);
                }

                i += 2;
            }
            else
            {
                AppendClassCharacter(expression, characters[i]);
            }
        }

        // A reversed range matches nothing, but .NET does not accept an empty character class.
        if (expression.Length == contentStart)
        {
            expression.Append(@"\u0000");
        }

        if (!isExclusion)
        {
            expression.Append("-[/]");
        }

        expression.Append(']');
    }

    private static void AppendClassCharacter(StringBuilder expression, char character)
    {
        expression.Append(character is '\\' or '[' or ']' or '-' or '^' ? '\\' : string.Empty);
        expression.Append(character);
    }

    private static string NormalizeSeparators(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
}
