// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>What <see cref="FrontmatterEnvelope.Find"/> found at the start of a text.</summary>
internal enum FrontmatterEnvelopeKind
{
    /// <summary>The first line is not a fence: the text has no frontmatter block.</summary>
    None,

    /// <summary>An opening and a closing fence: the block between them is the frontmatter.</summary>
    Found,

    /// <summary>An opening fence and no closing one.</summary>
    Unterminated,
}

/// <summary>
/// Where the frontmatter block of a text lies (design §6.3, OKF v0.3 §4). A fence is a line
/// that is exactly <c>---</c> (<see cref="OkfDocument.IsFenceLine"/>); a line ends at LF,
/// CRLF or a lone CR (<see cref="TextLines"/>), and its terminator is not part of it. The
/// first line must be a fence; the block closes at the next fence. Everything between the two
/// is YAML, read on the original text, line breaks included: a <c>---</c> line followed by
/// spaces or tabs, an indented <c>---</c>, a <c>...</c> are the reader's to judge, not
/// fences.
/// </summary>
/// <param name="BlockStart">The offset just after the opening fence's terminator: the first character of the block.</param>
/// <param name="BlockEnd">The offset where the closing fence line starts: the block ends with the last line break before it.</param>
/// <param name="BodyStart">The offset just after the closing fence's terminator (the end of the text when it has none).</param>
/// <param name="OpenTerminator">The opening fence's line break: <c>"\n"</c>, <c>"\r\n"</c> or <c>"\r"</c>.</param>
/// <param name="CloseTerminator">The closing fence's line break, or the empty string when the fence ends the text.</param>
internal readonly record struct FrontmatterEnvelope(int BlockStart, int BlockEnd, int BodyStart, string OpenTerminator, string CloseTerminator)
{
    private const string Fence = "---";

    /// <summary>
    /// Finds the frontmatter block <paramref name="text"/> opens with. Reads lines only up to
    /// the closing fence.
    /// </summary>
    /// <param name="text">The whole file.</param>
    /// <param name="envelope">The block's offsets when <see cref="FrontmatterEnvelopeKind.Found"/>, else the default.</param>
    /// <param name="blankFenceLine">
    /// The 1-based file line of the first line after line 1, and inside the block (before the
    /// closing fence, or anywhere after the opening one when it is unterminated), that is
    /// <c>---</c> followed only by spaces or tabs: a line an author likely meant as the
    /// closing fence. 0 when there is none, or when no block opens.
    /// </param>
    internal static FrontmatterEnvelopeKind Find(string text, out FrontmatterEnvelope envelope, out int blankFenceLine)
    {
        envelope = default;
        blankFenceLine = 0;
        if (text.Length == 0)
        {
            return FrontmatterEnvelopeKind.None;
        }

        var open = TextLines.Next(text, 0);
        if (!IsFence(text, open, out _))
        {
            return FrontmatterEnvelopeKind.None;
        }

        return FindAfterOpeningLine(text, open, out envelope, out blankFenceLine);
    }

    /// <summary>Finds the closing fence after a line the caller has identified as the opening fence.</summary>
    internal static FrontmatterEnvelopeKind FindAfterOpeningLine(string text, LineSpan open, out FrontmatterEnvelope envelope, out int blankFenceLine)
    {
        envelope = default;
        blankFenceLine = 0;
        var openTerminator = text[open.ContentEnd..open.TerminatorEnd];
        var next = open.TerminatorEnd;
        var line = 1;
        while (next < text.Length)
        {
            var span = TextLines.Next(text, next);
            next = span.TerminatorEnd;
            line++;
            if (IsFence(text, span, out var blankAfter))
            {
                envelope = new FrontmatterEnvelope(open.TerminatorEnd, span.Start, next, openTerminator, text[span.ContentEnd..next]);
                return FrontmatterEnvelopeKind.Found;
            }

            if (blankAfter && blankFenceLine == 0)
            {
                blankFenceLine = line;
            }
        }

        return FrontmatterEnvelopeKind.Unterminated;
    }

    /// <summary>
    /// Whether the line <paramref name="span"/> is a fence (<see cref="OkfDocument.IsFenceLine"/>,
    /// asked only of a line that starts with <c>---</c>, so no other line is copied); when it is
    /// not, <paramref name="blankAfter"/> tells whether it is <c>---</c> followed by one or more
    /// spaces or tabs only.
    /// </summary>
    private static bool IsFence(string text, LineSpan span, out bool blankAfter)
    {
        blankAfter = false;
        var length = span.ContentEnd - span.Start;
        if (length < Fence.Length || string.CompareOrdinal(text, span.Start, Fence, 0, Fence.Length) != 0)
        {
            return false;
        }

        if (OkfDocument.IsFenceLine(text.Substring(span.Start, length)))
        {
            return true;
        }

        blankAfter = text.AsSpan(span.Start + Fence.Length, length - Fence.Length).IndexOfAnyExcept(' ', '\t') < 0;
        return false;
    }
}
