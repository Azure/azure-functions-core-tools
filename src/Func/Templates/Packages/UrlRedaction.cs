// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Removes user information, query strings, and fragments from URLs embedded in diagnostic text.
/// </summary>
internal static partial class UrlRedaction
{
    [GeneratedRegex("""[a-zA-Z][a-zA-Z0-9+.-]*://[^\s"'<>]+""")]
    private static partial Regex UrlPattern();

    public static string RedactUrls(string value)
        => UrlPattern().Replace(value, match =>
        {
            string candidate = match.Value;
            int end = candidate.Length;
            while (end > 0 && candidate[end - 1] is '.' or ',' or ';' or ':' or ')' or ']' or '}')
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
                return "[unparseable URL]";
            }

            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Query = string.Empty,
                Fragment = string.Empty,
            };
            return builder.Uri.GetLeftPart(UriPartial.Path) + (queryOrFragment < 0 ? candidate[end..] : string.Empty);
        });

    /// <summary>
    /// Returns the exception unchanged, or a replacement carrying the redacted <see cref="Exception.ToString"/> of the
    /// whole inner chain when any URL in it needed redaction.
    /// </summary>
    public static Exception RedactException(Exception exception)
    {
        string details = exception.ToString();
        string redacted = RedactUrls(details);
        return redacted == details ? exception : new RedactedException(redacted);
    }

    private sealed class RedactedException(string message) : Exception(message);
}
