// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace Azure.Functions.Cli.Console;

/// <summary>
/// Removes URL user information, queries, and fragments from diagnostics, replacing unparseable URLs entirely.
/// </summary>
internal static partial class DiagnosticUrlRedactor
{
    [GeneratedRegex("""[a-zA-Z][a-zA-Z0-9+.-]*://[^\s"<>]+""")]
    private static partial Regex UrlPattern();

    public static string RedactText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return UrlPattern().Replace(value, match =>
        {
            string candidate = match.Value;
            int end = candidate.Length;
            while (end > 0 && candidate[end - 1] is '.' or ',' or ';' or ':' or ')' or ']' or '}')
            {
                end--;
            }

            if (end > 0 && candidate[end - 1] == '\'' && match.Index > 0 && value[match.Index - 1] == '\'')
            {
                end--;
            }

            string url = candidate[..end];
            int queryOrFragment = url.IndexOfAny(['?', '#']);
            if (queryOrFragment >= 0)
            {
                url = url[..queryOrFragment];
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                return "[unparseable URL]" + candidate[end..];
            }

            UriBuilder builder = new(uri)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Query = string.Empty,
                Fragment = string.Empty,
            };
            return builder.Uri.GetLeftPart(UriPartial.Path) + candidate[end..];
        });
    }

    /// <summary>
    /// Returns the exception unchanged, or a replacement carrying the redacted full exception chain.
    /// </summary>
    public static Exception RedactException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string details = exception.ToString();
        string redacted = RedactText(details);
        return redacted == details ? exception : new RedactedException(redacted);
    }

    private sealed class RedactedException(string message) : Exception(message);
}
