// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;

namespace OKF4net;

/// <summary>What a <c>log.md</c> without a frontmatter block opens with, as <see cref="ChangeLog.OpensWithUnreadableBlock"/> classifies it.</summary>
internal enum LogOpening
{
    /// <summary>Nothing a re-render of the log would delete.</summary>
    None,

    /// <summary>A fenced region, closed, that holds a line the log cannot take, or a lone CR.</summary>
    UnreadableBlock,

    /// <summary>An opening fence never closed, followed before the first day by a line the log cannot take, or a lone CR (ruling R33).</summary>
    UnclosedBlock,
}

/// <summary>A single log bullet. Kind is the leading bold marker (`Update`, `Creation`, …), if present.</summary>
public sealed record LogEntry(string? Kind, string Text);

/// <summary>All entries recorded under a single date heading.</summary>
public sealed record LogDay(string Date, IReadOnlyList<LogEntry> Entries);

/// <summary>
/// Parsing and building `log.md` update histories (§9).
///
/// A log is a flat list of date-grouped entries, newest first:
/// <code>
/// # Directory Update Log
///
/// ## 2026-05-22
/// * **Update**: Added a new table reference.
/// * **Creation**: Established the playbook.
/// </code>
///
/// Date headings use ISO-8601 <c>YYYY-MM-DD</c>. The leading bold word
/// (<c>**Update**</c>, <c>**Creation**</c>, …) is a convention, not a
/// requirement.
/// </summary>
public sealed class ChangeLog
{
    /// <summary>The top-level `# ` heading text, if any.</summary>
    public string? Title { get; }

    /// <summary>Date-grouped entries, in document order (the convention is newest-first).</summary>
    public IReadOnlyList<LogDay> Days { get; }

    /// <summary>
    /// Creates a change log directly from a title and a pre-built day list —
    /// e.g. for a caller that programmatically inserts or appends entries
    /// into the <see cref="Days"/> obtained from an earlier <see cref="Parse"/>
    /// call, then wants to re-render via <see cref="ToMarkdown"/>. Defensively
    /// copies <paramref name="days"/>, mirroring <see cref="Parse"/>'s own
    /// immutable-snapshot behaviour (and <see cref="OKF4net.Yaml.YamlSequence"/>'s
    /// constructor). A thin data constructor with no validation beyond what
    /// the type system already enforces, matching <see cref="OkfDocument"/>'s
    /// two-argument constructor.
    /// </summary>
    /// <param name="title">The top-level <c>#</c> heading text, or <c>null</c> for none.</param>
    /// <param name="days">Date-grouped entries, in the order they should render (the convention is newest-first).</param>
    public ChangeLog(string? title, IReadOnlyList<LogDay> days)
    {
        Title = title;
        Days = [.. days];
    }

    /// <summary>
    /// Parses `log.md` text. Never fails — malformed or partial input
    /// degrades gracefully. A leading frontmatter block is not part of the §9
    /// log and is skipped (#258): none of its lines is taken for the title, a
    /// day or an entry. It is one only when the loader would read it as one —
    /// a <c>---</c> fence at column 0 on the first line, closed by the next
    /// such fence, around a non-empty YAML mapping; a <c>---</c> thematic
    /// break around log content is read as the log it is. <see cref="ToMarkdown"/>
    /// renders the log only, never that block.
    /// </summary>
    public static ChangeLog Parse(string text) => ParseFrom(text, FrontmatterBlockLength(text, out _));

    /// <summary><see cref="Parse(string)"/> over <paramref name="text"/> past its first <paramref name="start"/> characters — the frontmatter block <see cref="FrontmatterBlockLength"/> measured.</summary>
    internal static ChangeLog ParseFrom(string text, int start)
    {
        string? title = null;
        var days = new List<LogDay>();
        string? currentDate = null;
        List<LogEntry>? currentEntries = null;

        // A byte-order mark opening the text is the file's encoding mark, not part of its first
        // line: kept, it hid a title or a day there, which a re-render then lost (ruling R33).
        if (start == 0 && text.StartsWith(ByteOrderMark))
        {
            start = 1;
        }

        foreach (var line in LfLines.Split(text[start..]))
        {
            var t = line.TrimEnd().TrimStart();
            if (t.StartsWith("## ", StringComparison.Ordinal))
            {
                if (currentDate != null)
                {
                    days.Add(new LogDay(currentDate, currentEntries!));
                }

                currentDate = t.Substring(3).Trim();
                currentEntries = new List<LogEntry>();
            }
            else if (t.StartsWith("# ", StringComparison.Ordinal))
            {
                if (title == null && currentDate == null)
                {
                    title = t.Substring(2).Trim();
                }
            }
            else
            {
                var body = BulletBody(t);
                if (body != null && currentDate != null)
                {
                    currentEntries!.Add(ParseEntry(body));
                }
            }
        }

        if (currentDate != null)
        {
            days.Add(new LogDay(currentDate, currentEntries!));
        }

        return new ChangeLog(title, days);
    }

    /// <summary>
    /// The length of the frontmatter block <paramref name="text"/> opens with — its
    /// opening fence through its closing fence and that fence's own line end, if it has
    /// one — or 0 when it opens with none.
    ///
    /// <para>The block is found by the recogniser <see cref="OkfDocument.Parse"/> uses
    /// (<see cref="FrontmatterEnvelope.Find"/>: fences that are exactly <c>---</c>, on lines
    /// ended by LF, CRLF or a lone CR), so the two always agree on where it ends; a log
    /// split on LF alone would pass over a fence after a lone CR and close the block at a
    /// later thematic break, hiding the days between. The region between the fences counts as a
    /// frontmatter only when <see cref="OkfDocument.Parse"/> reads it as a non-empty
    /// YAML mapping — what the loader reads as a concept's frontmatter. Anything else is
    /// log content and gives 0: an opening fence never closed, and a region that is not
    /// valid YAML 1.2, is not a mapping, or holds no key (empty, or
    /// comments only). That is what keeps a log opening with a <c>---</c> thematic break
    /// (§9's own spec uses them) from having the days inside it hidden from the
    /// validator, <c>okf_changes_since</c> and the writer. A region that does parse as a
    /// mapping is a frontmatter even if a markdown reader would have seen a break
    /// there: the loader reads it the same way.</para>
    ///
    /// <para>The block is kept, or skipped, as the exact characters it is: it is parsed
    /// only to decide whether it is one, never re-emitted.</para>
    /// </summary>
    /// <param name="text">The whole <c>log.md</c> text.</param>
    /// <param name="lineEnd">The closing fence's line end (<c>"\n"</c>, <c>"\r\n"</c> or <c>"\r"</c>), or the opening fence's when the closing one ends the text; <c>"\n"</c> when there is no block.</param>
    internal static int FrontmatterBlockLength(string text, out string lineEnd)
    {
        lineEnd = "\n";
        if (FrontmatterEnvelope.Find(text, out var envelope, out _) != FrontmatterEnvelopeKind.Found)
        {
            return 0;
        }

        var end = envelope.BodyStart;
        if (!OkfDocument.TryParse(text[..end], out var doc, out _) || !doc.HasFrontmatterBlock || doc.Frontmatter.IsEmpty)
        {
            return 0;
        }

        lineEnd = envelope.CloseTerminator.Length > 0 ? envelope.CloseTerminator : envelope.OpenTerminator;
        return end;
    }

    /// <summary>
    /// What <paramref name="text"/>, which opens with no frontmatter block
    /// (<see cref="FrontmatterBlockLength"/> gave 0), opens with instead when a re-rendering of
    /// the log would delete some of it: a frontmatter its author meant, which the reader does
    /// not take for one. The opening is the first non-blank line when it is <c>---</c> or only
    /// looks like it (<see cref="OkfDocument.FindFenceLikeLine"/>, the predicate <c>okf fmt</c>
    /// and index regeneration share: blank lines before it, a byte-order mark, indentation,
    /// blanks or a comment after it). Then
    /// <list type="bullet">
    /// <item>a later line that is <c>---</c> once trailing spaces or tabs are removed, the
    /// first such line, closes the region, which is <see cref="LogOpening.UnreadableBlock"/>
    /// when it holds a line the log cannot take (<see cref="IsLogRegion"/>, ruling R25: only
    /// what a re-render keeps, or drops anywhere in a log, is allowed, so any other line, a
    /// YAML key above all, refuses rather than be deleted), or when the fences and the region
    /// hold a lone CR (<see cref="Parse"/> splits on LF only, so the re-render would drop the
    /// lines a lone CR joins);</item>
    /// <item>with no such line, the opening fence is never closed, and the text is
    /// <see cref="LogOpening.UnclosedBlock"/> (ruling R33) when the lines between it and the
    /// first day <see cref="Parse"/> reads (or the end of the text) fail the same test, or a
    /// lone CR comes before that day: the re-render keeps nothing before the first day but
    /// the title.</item>
    /// </list>
    /// <see cref="LogOpening.None"/> otherwise. <see cref="BundleConceptWriter.AppendLog"/>
    /// refuses such a log rather than delete those lines; <see cref="Parse"/> and the validator
    /// read it as they did.
    /// </summary>
    internal static LogOpening OpensWithUnreadableBlock(string text)
    {
        if (OkfDocument.FindFenceLikeLine(text) is not { } opening)
        {
            return LogOpening.None;
        }

        var regionStart = opening.Line.TerminatorEnd;
        for (var start = regionStart; start < text.Length;)
        {
            var line = TextLines.Next(text, start);
            if (OkfDocument.IsFenceLine(text[line.Start..line.ContentEnd].TrimEnd(' ', '\t')))
            {
                // Parse splits the log on LF only: a lone CR in the fences or the region would
                // join lines the re-render then drops, so the block is not taken for the log.
                return HasLoneCr(text, line.TerminatorEnd) || !IsLogRegion(text[regionStart..line.Start])
                    ? LogOpening.UnreadableBlock
                    : LogOpening.None;
            }

            start = line.TerminatorEnd;
        }

        // Never closed: the text is the log, read from its start, and the re-render keeps nothing
        // before the first day but the title. The lines before that day must be ones it may drop.
        var firstDay = Math.Max(regionStart, FirstDayStart(text));
        return HasLoneCr(text, firstDay) || !IsLogRegion(text[regionStart..firstDay])
            ? LogOpening.UnclosedBlock
            : LogOpening.None;
    }

    /// <summary>
    /// Where the first line <see cref="Parse"/> reads as a day starts (a line split on LF, which
    /// starts with <c>## </c> once trimmed), or the text's length when there is none.
    /// </summary>
    private static int FirstDayStart(string text)
    {
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            var lineEnd = end < 0 ? text.Length : end;
            if (text.AsSpan(start, lineEnd - start).Trim().StartsWith("## ", StringComparison.Ordinal))
            {
                return start;
            }

            start = lineEnd + 1;
        }

        return text.Length;
    }

    /// <summary>
    /// Ruling R26, 1: whether the frontmatter block <paramref name="text"/> opens with (its first
    /// <paramref name="blockLength"/> characters, <see cref="FrontmatterBlockLength"/>) holds a CR
    /// not followed by LF. The block is found where YAML ends lines, the log is read on LF alone,
    /// so lines around such a CR may belong to neither: <see cref="BundleConceptWriter.AppendLog"/>
    /// refuses rather than lose them.
    /// </summary>
    internal static bool BlockHoldsLoneCr(string text, int blockLength) => HasLoneCr(text, blockLength);

    /// <summary>
    /// Ruling R26, 2: whether the frontmatter block <paramref name="text"/> opens with holds a line
    /// <see cref="Parse"/> would read as a day (split on LF, <c>## </c> and text once trimmed)
    /// while the text after it has an entry (<c>* </c> or <c>- </c> and text once trimmed) before
    /// its first day. Read without the block, that entry belongs to the block's day; the
    /// re-render, which starts after the block, would drop it.
    /// </summary>
    internal static bool BlockDayStrandsEntries(string text, int blockLength)
    {
        if (!LfLines.Split(text[..blockLength]).Any(line => line.Trim().StartsWith("## ", StringComparison.Ordinal)))
        {
            return false;
        }

        foreach (var line in LfLines.Split(text[blockLength..]))
        {
            var t = line.Trim();
            if (t.StartsWith("## ", StringComparison.Ordinal))
            {
                return false;
            }

            if (BulletBody(t) is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the first <paramref name="length"/> characters of <paramref name="text"/> hold a CR not followed by LF.</summary>
    private static bool HasLoneCr(string text, int length)
    {
        for (var i = 0; i < length; i++)
        {
            if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether every line of <paramref name="region"/> (ended by LF, CRLF or a lone CR, as YAML
    /// ends them) is one the log can take (ruling R25): blank (spaces or tabs only); starting with
    /// <c>#</c> at column 0 (a title, a <c>## </c> day, a heading or comment the re-render drops
    /// as it drops it anywhere in the log); or starting with <c>* </c> or <c>- </c> at column 0
    /// after a line starting with <c>## </c> (an entry of that day). An empty region is one. No
    /// YAML is guessed at: an indented line, a key, a bullet before any day, anything else is not.
    /// </summary>
    private static bool IsLogRegion(string region)
    {
        var daySeen = false;
        for (var start = 0; start < region.Length;)
        {
            var line = TextLines.Next(region, start);
            var content = region.AsSpan(line.Start, line.ContentEnd - line.Start);
            start = line.TerminatorEnd;
            if (content.TrimStart(" \t").IsEmpty)
            {
                continue;
            }

            // Trimmed as Parse trims a line: a `## ` with no text after it is no day, a `* ` with
            // no text no entry, and both would be dropped.
            var trimmed = content.Trim();
            if (content[0] == '#')
            {
                daySeen |= trimmed.StartsWith("## ", StringComparison.Ordinal);
                continue;
            }

            if (daySeen && (content[0] is '*' or '-') && BulletBody(trimmed.ToString()) is not null)
            {
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>U+FEFF, which a UTF-8 file may open with.</summary>
    private const char ByteOrderMark = (char)0xFEFF;

    /// <summary>Renders the log back to markdown (the §9 log only: a frontmatter block <see cref="Parse"/> skipped is not part of it).</summary>
    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        if (Title != null)
        {
            sb.Append("# ").Append(Title).Append("\n\n");
        }

        for (var i = 0; i < Days.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            var day = Days[i];
            sb.Append("## ").Append(day.Date).Append('\n');
            foreach (var entry in day.Entries)
            {
                if (entry.Kind != null)
                {
                    sb.Append("* **").Append(entry.Kind).Append("**: ").Append(entry.Text).Append('\n');
                }
                else
                {
                    sb.Append("* ").Append(entry.Text).Append('\n');
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Returns the date headings that are not valid ISO-8601 `YYYY-MM-DD`
    /// (§9 requires this form).
    /// </summary>
    public IReadOnlyList<string> InvalidDates()
        => Days.Select(d => d.Date).Where(d => !IsIsoDate(d)).ToList();

    /// <summary>
    /// Checks that a string is a syntactically valid ISO-8601 calendar date
    /// (`YYYY-MM-DD`). Validates the month (1-12) and day (1-31) ranges but
    /// is NOT calendar-aware (e.g. 2026-02-30 passes).
    /// </summary>
    public static bool IsIsoDate(string s)
    {
        if (s.Length != 10 || s[4] != '-' || s[7] != '-')
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            if (!char.IsAsciiDigit(s[i])) return false;
        }

        for (var i = 5; i < 7; i++)
        {
            if (!char.IsAsciiDigit(s[i])) return false;
        }

        for (var i = 8; i < 10; i++)
        {
            if (!char.IsAsciiDigit(s[i])) return false;
        }

        if (!int.TryParse(s.AsSpan(5, 2), out var month))
        {
            month = 0;
        }

        if (!int.TryParse(s.AsSpan(8, 2), out var day))
        {
            day = 0;
        }

        return month is >= 1 and <= 12 && day is >= 1 and <= 31;
    }

    /// <summary>Returns the text after a `*` or `-` bullet marker, if the line is a bullet.</summary>
    private static string? BulletBody(string line)
    {
        if (line.StartsWith("* ", StringComparison.Ordinal))
        {
            return line.Substring(2);
        }

        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            return line.Substring(2);
        }

        return null;
    }

    /// <summary>Parses a bullet body into an optional bold `kind` and the remaining text.</summary>
    private static LogEntry ParseEntry(string body)
    {
        var b = body.Trim();
        if (b.StartsWith("**", StringComparison.Ordinal))
        {
            var rest = b.Substring(2);
            var end = ClosingBoldMarker(rest);
            if (end >= 0)
            {
                var kind = rest.Substring(0, end).Trim();
                var text = rest.Substring(end + 2).TrimStart();
                if (text.StartsWith(':'))
                {
                    text = text.Substring(1);
                }

                text = text.TrimStart();
                return new LogEntry(kind, text);
            }
        }

        return new LogEntry(null, b);
    }

    /// <summary>
    /// The index, in <paramref name="rest"/> (a bullet body past its opening
    /// <c>**</c>), of the <c>**</c> that CLOSES that opener — or <c>-1</c>
    /// when none does.
    ///
    /// Not simply the first <c>**</c>: a kind may itself contain a bold span,
    /// and <see cref="ToMarkdown"/> renders it verbatim between the delimiters
    /// (<c>* **Upd - **Forged**: kind**: text</c>). Taking the first marker
    /// read that back as kind <c>"Upd -"</c> with the rest swallowed into the
    /// text, so an entry did not survive a round trip through this type's own
    /// renderer. Inner markers are paired off instead, by the one flanking
    /// rule that tells them apart: a <c>**</c> preceded by a non-space
    /// character can close the span it is inside, and one preceded by a space
    /// (or by nothing) can only open a new one. That is the reading a
    /// CommonMark renderer gives the same line, so the parse agrees with what
    /// a human sees in a rendered <c>log.md</c>.
    ///
    /// Deliberately <c>-1</c> for an UNBALANCED body (more openers than
    /// closers, e.g. <c>**Kind **x**</c>): the §9 parser is permissive, so it
    /// then keeps the whole body as plain text — exactly what it already did
    /// for a body with no closing marker at all.
    /// </summary>
    /// <param name="rest">The bullet body with its opening <c>**</c> removed.</param>
    private static int ClosingBoldMarker(string rest)
    {
        var depth = 1;
        var i = 0;
        while ((i = rest.IndexOf("**", i, StringComparison.Ordinal)) >= 0)
        {
            depth += i > 0 && !char.IsWhiteSpace(rest[i - 1]) ? -1 : 1;
            if (depth == 0)
            {
                return i;
            }

            i += 2;
        }

        return -1;
    }
}
