// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;

namespace Azure.Functions.Cli.Workloads.Python;

/// <summary>
/// Tokenizes TOML statements without interpreting unrelated settings or validating the manifest.
/// </summary>
internal sealed class PythonTomlStatements(TextReader reader)
{
    // TODO: Explore using a TOML parser package instead of the custom manifest parsing.
    private readonly TextReader _reader = reader ?? throw new ArgumentNullException(nameof(reader));

    internal IEnumerable<IReadOnlyList<Token>> Read()
    {
        List<Token> tokens = [];
        int depth = 0;
        while (_reader.ReadLine() is { } line)
        {
            int position = 0;
            while (position < line.Length)
            {
                char character = line[position];
                if (character == '#')
                {
                    break;
                }

                if (IsWhitespace(character))
                {
                    position++;
                    continue;
                }

                if (character is '"' or '\'')
                {
                    tokens.Add(new('s', ReadString(ref line, ref position)));
                    continue;
                }

                if (IsPunctuation(character))
                {
                    depth += character switch
                    {
                        '[' or '{' => 1,
                        ']' or '}' => -1,
                        _ => 0,
                    };
                    tokens.Add(new(character));
                    position++;
                    continue;
                }

                int start = position++;
                while (position < line.Length && !IsWhitespace(line[position]) && !IsPunctuation(line[position])
                    && line[position] is not ('#' or '"' or '\''))
                {
                    position++;
                }

                tokens.Add(new('b', line[start..position]));
            }

            if (depth <= 0 && tokens.Count > 0)
            {
                yield return tokens;
                tokens = [];
                depth = 0;
            }
        }
    }

    private string ReadString(ref string line, ref int position)
    {
        char quote = line[position];
        bool multiline = CountQuotes(line, position, quote) >= 3;
        position += multiline ? 3 : 1;
        if (multiline && position == line.Length)
        {
            // TOML drops the first line break after an opening multiline delimiter.
            line = _reader.ReadLine() ?? string.Empty;
            position = 0;
        }

        StringBuilder value = new();
        while (true)
        {
            if (position == line.Length)
            {
                if (!multiline || _reader.ReadLine() is not { } nextLine)
                {
                    return value.ToString();
                }

                value.Append('\n');
                line = nextLine;
                position = 0;
                continue;
            }

            char character = line[position++];
            if (character == quote)
            {
                if (!multiline)
                {
                    return value.ToString();
                }

                int count = 1 + CountQuotes(line, position, quote);
                position += count - 1;
                if (count >= 3)
                {
                    // Closing runs of four or five quotes include one or two literal quotes.
                    value.Append(quote, count - 3);
                    return value.ToString();
                }

                value.Append(quote, count);
                continue;
            }

            if (quote == '"' && character == '\\')
            {
                if (multiline && line.AsSpan(position).Trim(" \t").IsEmpty)
                {
                    do
                    {
                        if (_reader.ReadLine() is not { } continuation)
                        {
                            position = line.Length;
                            return value.ToString();
                        }

                        line = continuation;
                        position = 0;
                        while (position < line.Length && IsWhitespace(line[position]))
                        {
                            position++;
                        }
                    }
                    while (position == line.Length);
                }
                else if (position < line.Length)
                {
                    AppendEscape(value, line, ref position);
                }

                continue;
            }

            value.Append(character);
        }
    }

    private static void AppendEscape(StringBuilder value, string line, ref int position)
    {
        char escape = line[position++];
        int digits = escape switch { 'u' => 4, 'U' => 8, _ => 0 };
        if (digits > 0 && line.Length - position >= digits
            && int.TryParse(line.AsSpan(position, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int scalar)
            && Rune.TryCreate(scalar, out Rune rune))
        {
            value.Append(rune.ToString());
            position += digits;
            return;
        }

        value.Append(escape switch
        {
            'b' => '\b',
            't' => '\t',
            'n' => '\n',
            'f' => '\f',
            'r' => '\r',
            _ => escape,
        });
    }

    private static int CountQuotes(string line, int start, char quote)
    {
        int end = start;
        while (end < line.Length && line[end] == quote)
        {
            end++;
        }

        return end - start;
    }

    private static bool IsWhitespace(char value) => value is ' ' or '\t';

    private static bool IsPunctuation(char value) => value is '[' or ']' or '{' or '}' or '.' or '=' or ',';

    internal readonly record struct Token(char Kind, string Value = "");
}
