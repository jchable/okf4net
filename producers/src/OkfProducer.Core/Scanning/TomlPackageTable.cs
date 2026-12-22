// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace OkfProducer.Core.Scanning;

/// <summary>Reads string metadata from one TOML table. Other values are scanned only for statement boundaries.</summary>
internal sealed class TomlPackageTable(string text)
{
    private int _offset;
    private bool AtEnd => _offset == text.Length;
    private char Current => AtEnd ? '\0' : text[_offset];

    internal static Dictionary<string, string>? Read(string text, string table)
    {
        try
        {
            return new TomlPackageTable(text).ReadTable(table);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private Dictionary<string, string> ReadTable(string table)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var inTable = false;
        var seenTable = false;
        SkipTrivia();
        while (!AtEnd)
        {
            if (Take('['))
            {
                var arrayTable = Take('[');
                inTable = ReadKey() == table;
                Expect(']');
                if (arrayTable)
                {
                    Expect(']');
                }

                if (inTable && (seenTable || arrayTable))
                {
                    throw new FormatException();
                }

                seenTable |= inTable;
            }
            else
            {
                var key = ReadKey();
                Expect('=');
                SkipHorizontalSpace();
                var value = ReadValue();
                if (inTable)
                {
                    if (!keys.Add(key))
                    {
                        throw new FormatException();
                    }

                    if (value is not null && key is "name" or "description" or "version")
                    {
                        metadata.Add(key, value);
                    }
                }
            }

            SkipHorizontalSpace();
            if (!AtEnd && Current is not ('#' or '\r' or '\n'))
            {
                throw new FormatException();
            }

            SkipTrivia();
        }

        return metadata;
    }

    private string ReadKey()
    {
        var key = new StringBuilder();
        do
        {
            SkipHorizontalSpace();
            if (Current is '"' or '\'')
            {
                var part = ReadString(allowMultiline: false);
                if (part.Any(char.IsControl))
                {
                    throw new FormatException();
                }

                key.Append(part);
            }
            else
            {
                var start = _offset;
                while (char.IsAsciiLetterOrDigit(Current) || Current is '-' or '_')
                {
                    _offset++;
                }

                if (start == _offset)
                {
                    throw new FormatException();
                }

                key.Append(text.AsSpan(start, _offset - start));
            }

            SkipHorizontalSpace();
            if (!Take('.'))
            {
                return key.ToString();
            }

            // A quoted key containing a dot remains distinct from a dotted key.
            key.Append('\0');
        }
        while (true);
    }

    private string? ReadValue()
    {
        if (Current is '"' or '\'')
        {
            return ReadString(allowMultiline: true);
        }

        if (Current is '[' or '{')
        {
            SkipCollection();
            return null;
        }

        var start = _offset;
        while (!AtEnd && Current is not ('\r' or '\n' or '#'))
        {
            if (Current is '[' or ']' or '{' or '}' or '"' or '\'')
            {
                throw new FormatException();
            }

            _offset++;
        }

        if (_offset == start)
        {
            throw new FormatException();
        }

        return null;
    }

    private void SkipCollection()
    {
        // A fixed stack bounds nesting even when the file is entirely opening brackets.
        Span<char> closing = stackalloc char[32];
        var depth = 0;
        do
        {
            switch (Current)
            {
                case '[' or '{' when depth < closing.Length:
                    closing[depth++] = Current == '[' ? ']' : '}';
                    _offset++;
                    break;
                case ']' or '}' when depth > 0 && Current == closing[depth - 1]:
                    depth--;
                    _offset++;
                    break;
                case '\'' or '"':
                    ReadString(allowMultiline: true);
                    break;
                case '#':
                    SkipComment();
                    break;
                case '[' or '{' or ']' or '}' or '\0':
                    throw new FormatException();
                default:
                    _offset++;
                    break;
            }
        }
        while (depth != 0);
    }

    private string ReadString(bool allowMultiline)
    {
        var quote = text[_offset++];
        var multiline = allowMultiline && AtRepeatedQuote(quote, 2);
        if (multiline)
        {
            _offset += 2;
            if (Take('\r'))
            {
                Expect('\n');
            }
            else
            {
                Take('\n');
            }
        }

        var value = new StringBuilder();
        while (!AtEnd)
        {
            if (Current == quote && (!multiline || AtRepeatedQuote(quote, 3)))
            {
                _offset += multiline ? 3 : 1;
                if (multiline)
                {
                    // Four or five quotes at the end include one or two in the string itself.
                    for (var extra = 0; extra < 2 && Take(quote); extra++)
                    {
                        value.Append(quote);
                    }
                }

                return value.ToString();
            }

            var c = text[_offset++];
            if ((c < ' ' && c != '\t' && !(multiline && c is '\n' or '\r')) || c == '\u007f')
            {
                throw new FormatException();
            }

            if (c == '\\' && quote == '"')
            {
                ReadEscape(value, multiline);
            }
            else
            {
                value.Append(c);
            }
        }

        throw new FormatException();
    }

    private void ReadEscape(StringBuilder value, bool multiline)
    {
        if (multiline && Current is ' ' or '\t' or '\r' or '\n')
        {
            SkipHorizontalSpace();
            if (Take('\r'))
            {
                Expect('\n');
            }
            else
            {
                Expect('\n');
            }

            while (Current is ' ' or '\t' or '\r' or '\n')
            {
                _offset++;
            }

            return;
        }

        var escape = Current;
        if (AtEnd)
        {
            throw new FormatException();
        }

        _offset++;
        if (escape is 'u' or 'U')
        {
            var length = escape == 'u' ? 4 : 8;
            if (text.Length - _offset < length
                || !int.TryParse(text.AsSpan(_offset, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var scalar)
                || !Rune.TryCreate(scalar, out var rune))
            {
                throw new FormatException();
            }

            _offset += length;
            value.Append(rune.ToString());
            return;
        }

        value.Append(escape switch
        {
            '"' or '\\' => escape,
            'b' => '\b',
            't' => '\t',
            'n' => '\n',
            'f' => '\f',
            'r' => '\r',
            _ => throw new FormatException(),
        });
    }

    private bool AtRepeatedQuote(char quote, int count) =>
        text.Length - _offset >= count && text.AsSpan(_offset, count).IndexOfAnyExcept(quote) < 0;

    private bool Take(char c)
    {
        if (Current != c)
        {
            return false;
        }

        _offset++;
        return true;
    }

    private void Expect(char c)
    {
        if (!Take(c))
        {
            throw new FormatException();
        }
    }

    private void SkipHorizontalSpace()
    {
        while (Current is ' ' or '\t')
        {
            _offset++;
        }
    }

    private void SkipTrivia()
    {
        while (Current is ' ' or '\t' or '\r' or '\n' or '#')
        {
            if (Current == '#')
            {
                SkipComment();
            }
            else
            {
                _offset++;
            }
        }
    }

    private void SkipComment()
    {
        while (!AtEnd && Current is not ('\r' or '\n'))
        {
            _offset++;
        }
    }
}
