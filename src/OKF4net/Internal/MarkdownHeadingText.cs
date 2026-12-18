// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OKF4net.Internal;

/// <summary>Projects inline tokens identified by the link scanner to a heading's readable text.</summary>
internal sealed class MarkdownHeadingText(string raw)
{
    private static readonly Regex EscapeOrEntity = new(
        """\G(?:\\[!-/:-@\[-`{-~]|&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});)""",
        RegexOptions.CultureInvariant);

    private static readonly Regex Autolink = new(
        """\G<(?:[A-Za-z][A-Za-z0-9.+-]{1,31}:[^<>\x00-\x20]*|[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*)>""",
        RegexOptions.CultureInvariant);

    private readonly char[] text = raw.ToCharArray();
    private readonly Dictionary<int, string> replacements = [];
    private readonly List<Delimiter> delimiters = [];

    private sealed class Delimiter(int index, int length, char marker, bool canOpen, bool canClose)
    {
        internal int Start { get; set; } = index;
        internal int Length { get; set; } = length;
        internal int Remainder { get; } = length % 3;
        internal bool CanOpen { get; } = canOpen;
        internal bool CanClose { get; } = canClose;
        internal int Group { get; } = (marker == '*' ? 0 : 6) + (canClose ? 3 : 0) + length % 3;
        internal int MarkerGroup => Group / 6 * 6;
        internal Delimiter? PreviousInGroup { get; set; }
    }

    internal void Hide(int start, int end) => Array.Clear(text, start, end - start);

    internal void Replace(int start, int end, string value)
    {
        Hide(start, end);
        replacements.Add(start, value);
    }

    internal int AddDelimiter(int start)
    {
        var marker = raw[start];
        var end = start + 1;
        while (end < raw.Length && raw[end] == marker)
        {
            end++;
        }

        Rune.DecodeLastFromUtf16(raw.AsSpan(0, start), out var before, out _);
        Rune.DecodeFromUtf16(raw.AsSpan(end), out var after, out _);
        var beforeWhitespace = start == 0 || IsCommonMarkWhitespace(before);
        var afterWhitespace = end == raw.Length || IsCommonMarkWhitespace(after);
        var beforePunctuation = Rune.IsPunctuation(before) || Rune.IsSymbol(before);
        var afterPunctuation = Rune.IsPunctuation(after) || Rune.IsSymbol(after);
        var left = !afterWhitespace && (!afterPunctuation || beforeWhitespace || beforePunctuation);
        var right = !beforeWhitespace && (!beforePunctuation || afterWhitespace || afterPunctuation);
        delimiters.Add(new Delimiter(start, end - start, marker,
            left && (marker == '*' || !right || beforePunctuation),
            right && (marker == '*' || !left || afterPunctuation)));
        return end;
    }

    private static bool IsCommonMarkWhitespace(Rune value) =>
        value.Value is ' ' or '\t' or '\n' or '\f' or '\r'
        || Rune.GetUnicodeCategory(value) == UnicodeCategory.SpaceSeparator;

    /// <summary>Resolve emphasis within a link label, or within the remaining heading at the end of the scan.</summary>
    internal void EndEmphasis(int after)
    {
        var start = delimiters.Count;
        while (start > 0 && delimiters[start - 1].Start > after)
        {
            start--;
        }

        if (start == delimiters.Count)
        {
            return;
        }

        // Keep the nearest opener for each of the 12 combinations affecting a match.
        // A closer can find its nearest eligible opener without rescanning the stack.
        var nearest = new Delimiter?[12];
        var stack = new List<Delimiter>();

        void Pop()
        {
            var top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            nearest[top.Group] = top.PreviousInGroup;
        }

        for (var index = start; index < delimiters.Count; index++)
        {
            var closer = delimiters[index];
            while (closer.CanClose && closer.Length > 0)
            {
                Delimiter? opener = null;
                for (var group = closer.MarkerGroup; group < closer.MarkerGroup + 6; group++)
                {
                    if (nearest[group] is { } candidate
                        && !((candidate.CanClose || closer.CanOpen) && closer.Remainder != 0
                            && (candidate.Remainder + closer.Remainder) % 3 == 0)
                        && (opener is null || candidate.Start > opener.Start))
                    {
                        opener = candidate;
                    }
                }

                if (opener is null)
                {
                    break;
                }

                while (stack[^1] != opener)
                {
                    Pop();
                }

                var used = opener.Length >= 2 && closer.Length >= 2 ? 2 : 1;
                opener.Length -= used;
                Hide(opener.Start + opener.Length, opener.Start + opener.Length + used);
                Hide(closer.Start, closer.Start + used);
                closer.Start += used;
                closer.Length -= used;
                if (opener.Length == 0)
                {
                    Pop();
                }
            }

            if (closer.CanOpen && closer.Length > 0)
            {
                closer.PreviousInGroup = nearest[closer.Group];
                nearest[closer.Group] = closer;
                stack.Add(closer);
            }
        }

        delimiters.RemoveRange(start, delimiters.Count - start);
    }

    internal int ReadEntity(int start)
    {
        var match = EscapeOrEntity.Match(raw, start);
        if (!match.Success)
        {
            return start + 1;
        }

        Replace(start, start + match.Length, Decode(match.Value));
        return start + match.Length;
    }

    internal int ReadAutolink(int start)
    {
        var match = Autolink.Match(raw, start);
        if (!match.Success)
        {
            return start;
        }

        Hide(start, start + 1);
        Hide(start + match.Length - 1, start + match.Length);
        return start + match.Length;
    }

    internal string GetText()
    {
        EndEmphasis(-1);
        var visible = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\0')
            {
                visible.Append(text[i]);
            }
            else if (replacements.TryGetValue(i, out var value))
            {
                visible.Append(value);
            }
        }

        return string.Join(' ', visible.ToString().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    internal static string Unescape(string value)
    {
        if (value.AsSpan().IndexOfAny('&', '\\') < 0)
        {
            return value;
        }

        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length;)
        {
            if (value[i] is ('&' or '\\') && EscapeOrEntity.Match(value, i) is { Success: true } match)
            {
                result.Append(Decode(match.Value));
                i += match.Length;
            }
            else
            {
                result.Append(value[i++]);
            }
        }

        return result.ToString();
    }

    private static string Decode(string token)
    {
        if (token[0] == '\\')
        {
            return token[1..];
        }

        if (token[1] == '#')
        {
            var hex = token[2] is 'x' or 'X';
            var value = int.Parse(token.AsSpan(hex ? 3 : 2, token.Length - (hex ? 4 : 3)),
                hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture);
            return value != 0 && Rune.TryCreate(value, out var rune) ? rune.ToString() : "\uFFFD";
        }

        return HtmlNamedCharacterReferences.Decode(token);
    }
}
