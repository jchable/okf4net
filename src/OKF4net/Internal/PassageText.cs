// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OKF4net.Internal;

internal static class PassageText
{
    internal const int ElementLimit = 200;
    internal const int SlugLimit = 64;
    internal const string HeaderSeparator = " > ";
    internal const string PrefixTerminator = "\n\n";

    // OKF v0.3 §4.2 uses CommonMark, where a blank line contains only spaces and tabs.
    internal static bool IsBlankLine(ReadOnlySpan<char> line) => line.IndexOfAnyExcept(' ', '\t') < 0;

    /// <summary>Normalizes CRLF and replaces isolated UTF-16 surrogates in a body.</summary>
    internal static string Normalize(string body)
    {
        StringBuilder? normalized = null;
        var unchangedStart = 0;

        for (var i = 0; i < body.Length; i++)
        {
            var length = 1;
            char replacement;
            if (body[i] == '\r' && i + 1 < body.Length && body[i + 1] == '\n')
            {
                length = 2;
                replacement = '\n';
            }
            else if (char.IsSurrogate(body[i]))
            {
                if (char.IsSurrogatePair(body, i))
                {
                    i++;
                    continue;
                }

                replacement = '\uFFFD';
            }
            else
            {
                continue;
            }

            normalized ??= new StringBuilder(body.Length);
            normalized.Append(body, unchangedStart, i - unchangedStart).Append(replacement);
            i += length - 1;
            unchangedStart = i + 1;
        }

        return normalized is null
            ? body
            : normalized.Append(body, unchangedStart, body.Length - unchangedStart).ToString();
    }

    internal static int CountCodePoints(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    internal static string Slug(string rawHeadingContent)
    {
        // Final sigma is determined before the cut, using the rest of the heading as context.
        var lower = UnicodeCaseFold.ToLowercase(rawHeadingContent);
        var slug = new StringBuilder(Math.Min(lower.Length, SlugLimit));
        Span<char> chars = stackalloc char[2];
        var count = 0;
        foreach (var rune in lower.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || rune.Value is '-' or '_')
            {
                slug.Append(chars[..rune.EncodeToUtf16(chars)]);
            }
            else if (rune.Value is ' ' or '\t')
            {
                slug.Append('-');
            }
            else
            {
                continue;
            }

            if (++count == SlugLimit)
            {
                break;
            }
        }

        return count == 0 ? "section" : slug.ToString();
    }

    internal static string TruncateElement(string element) => DisplayText.TruncateCodePoints(element, ElementLimit);

    internal static string FoldHeaderTitle(string titleOrId) => Regex.Replace(titleOrId, @"\s+", " ");

    internal static string Header(string foldedTitle, IReadOnlyList<string> rawHeadings)
    {
        var elements = new string[rawHeadings.Count + 1];
        elements[0] = TruncateElement(foldedTitle);
        for (var i = 0; i < rawHeadings.Count; i++)
        {
            elements[i + 1] = TruncateElement(rawHeadings[i]);
        }

        return string.Join(HeaderSeparator, elements);
    }

    internal static string Prefix(string header) => header + PrefixTerminator;

    internal static string EmbedText(string header, string text) => string.Concat(header, PrefixTerminator, text);

    internal static string EmbedHash(string embedText) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(embedText)));
}
