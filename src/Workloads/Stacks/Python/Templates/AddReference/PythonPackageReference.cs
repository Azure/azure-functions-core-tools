// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Azure.Functions.Cli.Workloads.Python.Templates.AddReference;

internal sealed partial class PythonPackageReference(string name, string specifier)
{
    private const string DistributionName = @"[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?";

    internal string Name { get; } = name;

    internal string Specifier { get; } = specifier;

    internal string NormalizedName { get; } = NormalizeName(name);

    internal string Declaration => Name + Specifier;

    internal static string NormalizeName(string name) => NameSeparators().Replace(name.ToLowerInvariant(), "-");

    internal static bool TryCreate(string name, string? version, [NotNullWhen(true)] out PythonPackageReference? reference)
    {
        reference = null;
        if (HasControlCharacters(name) || !PackageName().IsMatch(TrimHorizontal(name))
            || (version is not null && HasControlCharacters(version)))
        {
            return false;
        }

        string versionText = TrimHorizontal(version ?? string.Empty);
        string? specifier;
        if (versionText.Length == 0)
        {
            specifier = string.Empty;
        }
        else if (PublicVersion().IsMatch(versionText))
        {
            specifier = "==" + versionText;
        }
        else if (!TryNormalizeSpecifier(versionText, existing: false, out specifier))
        {
            return false;
        }

        reference = new(TrimHorizontal(name), specifier);
        return true;
    }

    /// <summary>
    /// Determines whether the requested package is already declared without changing its constraint or source.
    /// </summary>
    /// <exception cref="PythonDependencyManifestException">A declaration cannot be identified safely or conflicts with the request.</exception>
    internal bool IsAlreadyDeclared(IEnumerable<string> requirements)
    {
        bool found = false;
        foreach (string requirement in requirements)
        {
            Match match = NamedRequirement().Match(TrimHorizontal(requirement));
            if (!match.Success || HasControlCharacters(requirement))
            {
                throw new PythonDependencyManifestException("An existing dependency is not a named package declaration.");
            }

            string tail = TrimHorizontal(match.Groups["tail"].Value);
            bool direct = tail.StartsWith('@');
            int marker = direct
                ? (DirectReferenceMarker().Match(tail) is { Success: true } matchMarker ? matchMarker.Index : -1)
                : tail.IndexOf(';');
            string declaration = TrimHorizontal(marker >= 0 ? tail[..marker] : tail);
            if ((direct && !DirectReference().IsMatch(declaration)) || (marker >= 0 && tail.EndsWith(';')))
            {
                throw new PythonDependencyManifestException("An existing dependency has a malformed source or condition. Correct it or add the reference manually.");
            }

            string existing = direct ? string.Empty : ParseExistingSpecifier(declaration);
            if (!string.Equals(NormalizedName, NormalizeName(match.Groups["name"].Value), StringComparison.Ordinal))
            {
                continue;
            }

            if (found || direct || marker >= 0 || (Specifier.Length > 0 && !string.Equals(Specifier, existing, StringComparison.Ordinal)))
            {
                throw Conflict();
            }

            found = true;
        }

        return found;
    }

    private static string ParseExistingSpecifier(string specification)
    {
        if (specification.Length >= 2 && specification[0] == '(' && specification[^1] == ')')
        {
            specification = TrimHorizontal(specification[1..^1]);
        }

        if (specification.Length == 0)
        {
            return string.Empty;
        }

        if (!TryNormalizeSpecifier(specification, existing: true, out string? normalized))
        {
            throw new PythonDependencyManifestException("An existing dependency has a malformed version constraint. Correct it or add the reference manually.");
        }

        return normalized;
    }

    private static bool TryNormalizeSpecifier(string text, bool existing, [NotNullWhen(true)] out string? specifier)
    {
        specifier = null;
        if (existing && text.EndsWith(','))
        {
            text = text[..^1];
        }

        List<string> clauses = [];
        foreach (string rawClause in text.Split(','))
        {
            string trimmed = TrimHorizontal(rawClause);
            if (existing && ArbitraryEquality().IsMatch(trimmed))
            {
                clauses.Add("===" + trimmed[3..].TrimStart(' ', '\t'));
                continue;
            }

            Match clause = VersionClause().Match(trimmed);
            if (!clause.Success)
            {
                return false;
            }

            string op = clause.Groups["operator"].Value;
            string version = clause.Groups["version"].Value;
            Match publicVersion = PublicVersion().Match(version);
            bool validPublicVersion = publicVersion.Success && (op != "~=" || publicVersion.Groups["release"].Value.Contains('.'));
            if (!validPublicVersion && !(existing && (op is "==" or "!=") && IsLocalOrWildcard(version)))
            {
                return false;
            }

            clauses.Add(op + version);
        }

        specifier = string.Join(',', clauses);
        return true;
    }

    private static bool IsLocalOrWildcard(string version)
    {
        int local = version.IndexOf('+');
        return local < 0
            ? WildcardVersion().IsMatch(version)
            : PublicVersion().IsMatch(version[..local]) && LocalVersionLabel().IsMatch(version[(local + 1)..]);
    }

    private static string TrimHorizontal(string value) => value.Trim(' ', '\t');

    private static bool HasControlCharacters(string value) => value.Any(c => c != '\t' && char.IsControl(c));

    private PythonDependencyManifestException Conflict()
        => new($"'{Name}' is already declared with a different version, condition or source, or is declared more than once.");

    [GeneratedRegex(@"[-_.]+")]
    private static partial Regex NameSeparators();

    [GeneratedRegex(@"\A" + DistributionName + @"\z")]
    private static partial Regex PackageName();

    [GeneratedRegex(
        @"\A(?<name>" + DistributionName + @")[ \t]*(?:\[[ \t]*(?:" + DistributionName + @"(?:[ \t]*,[ \t]*"
        + DistributionName + @")*[ \t]*)?\][ \t]*)?(?<tail>[<>=!~(@;][^\r\n]*)?\z")]
    private static partial Regex NamedRequirement();

    [GeneratedRegex(@"\A@[ \t]*\S+\z")]
    private static partial Regex DirectReference();

    // A semicolon inside a URL belongs to the URL unless separated by whitespace.
    [GeneratedRegex(@"[ \t]+;")]
    private static partial Regex DirectReferenceMarker();

    [GeneratedRegex(@"\A===[ \t]*[^\s;),]*\z")]
    private static partial Regex ArbitraryEquality();

    [GeneratedRegex(@"\A(?<operator>==|!=|~=|>=|<=|>|<)[ \t]*(?<version>[^ \t]+)\z")]
    private static partial Regex VersionClause();

    [GeneratedRegex(@"\A[vV]?(?:[0-9]+!)?[0-9]+(?:\.[0-9]+)*\.\*\z")]
    private static partial Regex WildcardVersion();

    [GeneratedRegex(@"\A[A-Za-z0-9]+(?:[-_.][A-Za-z0-9]+)*\z")]
    private static partial Regex LocalVersionLabel();

    [GeneratedRegex(
        """
        \A v? (?: [0-9]+ ! )?
        (?<release> [0-9]+ (?: \. [0-9]+ )* )
        (?: [-_.]? (?: alpha | beta | preview | pre | rc | a | b | c ) [-_.]? [0-9]* )?
        (?: - [0-9]+ | [-_.]? (?: post | rev | r ) [-_.]? [0-9]* )?
        (?: [-_.]? dev [-_.]? [0-9]* )? \z
        """,
        RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex PublicVersion();
}
