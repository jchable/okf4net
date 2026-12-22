// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>
/// The line splitter of the frontmatter envelope (design §6.3): a line ends at LF, at
/// CRLF, or at a lone CR, the three line breaks of YAML (YAML 1.2.2 §5.4). It is
/// <see cref="LfLines"/> with one more terminator, used wherever a line must be what the
/// YAML reader takes for one: the fences around a frontmatter block
/// (<see cref="FrontmatterEnvelope"/>), the first line of a document without one
/// (<see cref="OkfDocument.DisplacedFirstLineFenceCause"/>), the lines
/// <see cref="FrontmatterEdit"/> edits and the body of a document whose opening fence
/// ends with a lone CR. <see cref="LfLines"/> keeps its own rule for its other uses (every
/// other body of an <see cref="OkfDocument"/>, <c>log.md</c>).
/// </summary>
internal static class TextLines
{
    /// <summary>
    /// Each line of <paramref name="text"/>: its content span and the offset right after its
    /// own terminator, which is <c>text[ContentEnd..TerminatorEnd]</c>: empty (only for the
    /// last line), <c>"\n"</c>, <c>"\r\n"</c> or <c>"\r"</c>. A trailing terminator does not
    /// produce a trailing empty line, and the empty string has no lines.
    /// </summary>
    internal static List<LineSpan> SplitSpans(ReadOnlySpan<char> text)
    {
        var result = new List<LineSpan>();
        var start = 0;
        while (start < text.Length)
        {
            var span = Next(text, start);
            result.Add(span);
            start = span.TerminatorEnd;
        }

        return result;
    }

    /// <summary>
    /// The line of <paramref name="text"/> that starts at <paramref name="start"/>, which is
    /// less than its length: the one place the three terminators are recognised.
    /// </summary>
    internal static LineSpan Next(ReadOnlySpan<char> text, int start)
    {
        var i = text[start..].IndexOfAny('\n', '\r');
        if (i < 0)
        {
            return new LineSpan(start, text.Length, text.Length);
        }

        var contentEnd = start + i;
        var terminatorEnd = text[contentEnd] == '\r' && contentEnd + 1 < text.Length && text[contentEnd + 1] == '\n'
            ? contentEnd + 2
            : contentEnd + 1;
        return new LineSpan(start, contentEnd, terminatorEnd);
    }
}
