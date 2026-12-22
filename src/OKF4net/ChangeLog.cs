// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;

namespace OKF4net;

/// <summary>A log entry. Kind is the optional leading bold marker. Text may span multiple lines and excludes list marker indentation.</summary>
public sealed record LogEntry(string? Kind, string Text);

/// <summary>All entries recorded under a single date heading.</summary>
public sealed record LogDay(string Date, IReadOnlyList<LogEntry> Entries);

/// <summary>
/// Parsing and building `log.md` update histories (OKF v0.3 §9).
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
    /// <summary>The first top-level level-one heading before the first day, if any.</summary>
    public string? Title { get; }

    /// <summary>Date-grouped entries, in document order (the convention is newest-first).</summary>
    public IReadOnlyList<LogDay> Days { get; }

    internal bool HasFrontmatter { get; private init; }

    internal bool HasEntriesOutsideDays { get; private init; }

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
    /// Parses `log.md` text. Top-level level-two Markdown headings open days.
    /// The next top-level heading ends the day. Prose and list entries retain continuation
    /// lines, excluding the list item's structural indentation. A leading YAML mapping is skipped.
    /// Invalid date headings are retained for <see cref="InvalidDates"/>.
    /// </summary>
    public static ChangeLog Parse(string text)
    {
        var source = WithoutBom(text);
        var bodyStart = FrontmatterBlockLength(source, out _, out var hasFrontmatter);
        var body = source[bodyStart..];
        var outline = LinkScanner.ExtractProseOutline(body);
        var days = new List<LogDay>();
        string? title = null;
        string? currentDate = null;
        var entryIndex = 0;
        var ungrouped = false;
        void FinishDay(int nextHeadingLine)
        {
            var entries = new List<LogEntry>();
            while (entryIndex < outline.Entries.Count && outline.Entries[entryIndex].Line < nextHeadingLine)
            {
                var entry = outline.Entries[entryIndex++];
                var prose = body[entry.Start..entry.End].Trim();
                if (prose.Length != 0)
                {
                    if (currentDate is null)
                    {
                        ungrouped = true;
                    }
                    else
                    {
                        entries.Add(ParseEntry(LinkScanner.RemoveListIndentation(prose, entry.ListIndent)));
                    }
                }
            }

            if (currentDate is not null)
            {
                days.Add(new LogDay(currentDate, entries));
            }
        }

        foreach (var heading in outline.Headings)
        {
            if (heading.ContainerDepth != 0)
            {
                continue;
            }

            if (heading.Level == 1 && currentDate is null && days.Count == 0)
            {
                title ??= heading.SourceText;
            }

            FinishDay(heading.Line);
            currentDate = heading.Level == 2 ? heading.SourceText : null;
        }

        FinishDay(int.MaxValue);
        return new ChangeLog(title, days) { HasFrontmatter = hasFrontmatter, HasEntriesOutsideDays = ungrouped };
    }

    private static string WithoutBom(string text) => text.StartsWith(ByteOrderMark) ? text[1..] : text;

    /// <summary>Inserts a single entry into the source log, using the same day headings as <see cref="Parse"/> (OKF v0.3 §9).</summary>
    internal static string InsertEntry(string text, string date, string kind, string entryText)
    {
        var source = WithoutBom(text);
        var bodyStart = FrontmatterBlockLength(source, out _);
        var htmlBlankBoundaries = new List<int>();
        var headings = LinkScanner.ExtractProseOutline(source[bodyStart..], htmlBlankBoundaries).Headings
            .Where(heading => heading.ContainerDepth == 0).ToList();
        var lines = TextLines.SplitSpans(source);
        var bodyLine = bodyStart == source.Length ? lines.Count : lines.FindIndex(line => line.Start == bodyStart);
        var existingDay = headings.FindIndex(heading => heading.Level == 2 && heading.SourceText == date);
        OutlineHeading? nextHeading = null;
        var lineIndex = lines.Count;
        if (existingDay >= 0)
        {
            if (existingDay + 1 < headings.Count)
            {
                nextHeading = headings[existingDay + 1];
                lineIndex = bodyLine + nextHeading.Line - 1;
            }

            // Keep the blank lines separating days (or trailing at EOF) after the entry.
            while (lineIndex > bodyLine + headings[existingDay].Line && IsBlankLine(source, lines[lineIndex - 1]))
            {
                lineIndex--;
            }
        }
        else
        {
            // Compare only calendar dates and retain the original order of all existing sections.
            nextHeading = headings.Find(heading => heading.Level == 2 && IsIsoDate(heading.SourceText)
                && string.CompareOrdinal(heading.SourceText, date) < 0);
            if (nextHeading is not null)
            {
                lineIndex = bodyLine + nextHeading.Line - 1;
            }
        }

        // Match the preceding line's ending, or the file's first ending at the start of the
        // file or after an unterminated last line. An empty or single-line file defaults to LF.
        var preceding = lineIndex > 0 ? lines[lineIndex - 1] : default;
        var lineEnd = preceding.TerminatorEnd > preceding.ContentEnd
            ? source[preceding.ContentEnd..preceding.TerminatorEnd]
            : lines.Count > 0 && lines[0].TerminatorEnd > lines[0].ContentEnd
                ? source[lines[0].ContentEnd..lines[0].TerminatorEnd]
                : "\n";
        var prefix = lineIndex > 0 && preceding.TerminatorEnd == preceding.ContentEnd ? lineEnd : string.Empty;
        // A top-level heading may start with up to three spaces. Give the bullet
        // a wider content indent so that heading cannot become part of the list item.
        var marker = "* ";
        if (nextHeading is not null)
        {
            var headingLine = lines[bodyLine + nextHeading.Line - 1];
            if (source.AsSpan(headingLine.Start, headingLine.ContentEnd - headingLine.Start).StartsWith("  ", StringComparison.Ordinal))
            {
                marker = "*   ";
            }
        }

        var entry = $"{marker}**{kind}**: {entryText}{lineEnd}";
        if (existingDay < 0)
        {
            if (lineIndex > 0 && !IsBlankLine(source, preceding))
            {
                prefix += lineEnd;
            }

            var separator = lineIndex < lines.Count ? lineEnd : string.Empty;
            entry = $"## {date}{lineEnd}{entry}{separator}";
        }
        else
        {
            if (htmlBlankBoundaries.BinarySearch(lineIndex - bodyLine) >= 0)
            {
                // These CommonMark HTML blocks require a blank line before the bullet.
                prefix += lineEnd;
            }

            if (nextHeading is { IsAtx: false } && lineIndex == bodyLine + nextHeading.Line - 1)
            {
                // A setext heading starts with a paragraph line that could continue the bullet.
                entry += lineEnd;
            }
        }

        var offset = lineIndex < lines.Count ? lines[lineIndex].Start : source.Length;
        return text.Insert(text.Length - source.Length + offset, prefix + entry);
    }

    /// <summary>Checks that the candidate adds exactly the requested entry and preserves the parsed history (§9).</summary>
    internal static bool IsEntryAppended(ChangeLog before, ChangeLog after, string date, LogEntry entry)
    {
        var oldIndex = 0;
        var appended = false;
        var newDay = !before.Days.Any(day => day.Date == date);
        foreach (var day in after.Days)
        {
            var entryCount = day.Entries.Count;
            if (!appended && day.Date == date)
            {
                if (entryCount == 0 || day.Entries[^1] != entry)
                {
                    return false;
                }

                appended = true;
                entryCount--;
                if (newDay && entryCount == 0)
                {
                    continue;
                }
            }

            if (oldIndex == before.Days.Count)
            {
                return false;
            }

            var oldDay = before.Days[oldIndex++];
            if (day.Date != oldDay.Date || entryCount != oldDay.Entries.Count
                || !day.Entries.Take(entryCount).SequenceEqual(oldDay.Entries))
            {
                return false;
            }
        }

        return appended && oldIndex == before.Days.Count;
    }

    private static bool IsBlankLine(string source, LineSpan line) =>
        source.AsSpan(line.Start, line.ContentEnd - line.Start).Trim(" \t").IsEmpty;

    /// <summary>
    /// The length of the frontmatter block <paramref name="text"/> opens with — its
    /// opening fence through its closing fence and that fence's own line end, if it has
    /// one — or 0 when it opens with none.
    ///
    /// <para>The block is found by the recogniser <see cref="OkfDocument.Parse"/> uses
    /// (<see cref="FrontmatterEnvelope.Find"/>: fences that are exactly <c>---</c>, on lines
    /// ended by LF, CRLF or a lone CR), so the two always agree on where it ends; a log
    /// split on LF alone would pass over a fence after a lone CR and close the block at a
    /// later thematic break, hiding the days between. The region between the fences counts as
    /// skippable when <see cref="OkfDocument.Parse"/> reads it as a YAML mapping. Keeping the rest
    /// visible as Markdown preserves log history for readers and writers. Validation rejects
    /// any leading envelope with two exact fences under OKF v0.3 §9 and §11.1.</para>
    ///
    /// <para>The block is kept, or skipped, as the exact characters it is: it is parsed
    /// only to decide whether it is one, never re-emitted.</para>
    /// </summary>
    /// <param name="text">The whole <c>log.md</c> text.</param>
    /// <param name="lineEnd">The closing fence's line end (<c>"\n"</c>, <c>"\r\n"</c> or <c>"\r"</c>), or the opening fence's when the closing one ends the text; <c>"\n"</c> when there is no block.</param>
    internal static int FrontmatterBlockLength(string text, out string lineEnd) =>
        FrontmatterBlockLength(text, out lineEnd, out _);

    private static int FrontmatterBlockLength(string text, out string lineEnd, out bool hasEnvelope)
    {
        lineEnd = "\n";
        hasEnvelope = FrontmatterEnvelope.Find(text, out var envelope, out _) == FrontmatterEnvelopeKind.Found;
        if (!hasEnvelope)
        {
            return 0;
        }

        var end = envelope.BodyStart;
        if (!OkfDocument.TryParse(text[..end], out var doc, out _) || !doc.HasFrontmatterBlock)
        {
            return 0;
        }

        lineEnd = envelope.CloseTerminator.Length > 0 ? envelope.CloseTerminator : envelope.OpenTerminator;
        return end;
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
                var content = entry.Kind is null ? entry.Text : $"**{entry.Kind}**: {entry.Text}";
                sb.Append("* ");
                var start = 0;
                while (start < content.Length)
                {
                    var line = TextLines.Next(content, start);
                    sb.Append(content.AsSpan(line.Start, line.TerminatorEnd - line.Start));
                    start = line.TerminatorEnd;
                    if (start < content.Length)
                    {
                        sb.Append("  ");
                    }
                }

                sb.Append('\n');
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
    /// Checks for a valid ISO-8601 calendar date in exactly the `YYYY-MM-DD` form (OKF v0.3 §9).
    /// </summary>
    public static bool IsIsoDate(string s)
    {
        if (!TryReadDateParts(s, out var month, out var day))
        {
            return false;
        }

        var year = int.Parse(s.AsSpan(0, 4), System.Globalization.CultureInfo.InvariantCulture);
        // Gregorian dates repeat every 400 years. Year 400 has year zero's month lengths.
        return day <= DateTime.DaysInMonth(year == 0 ? 400 : year, month);
    }

    // The legacy, public BundleValidator.IsIso8601DateTime predicate checks only shape and ranges.
    internal static bool HasLegacyDateShape(string s) => TryReadDateParts(s, out _, out _);

    private static bool TryReadDateParts(string s, out int month, out int day)
    {
        month = day = 0;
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

        return int.TryParse(s.AsSpan(5, 2), out month) && month is >= 1 and <= 12
            && int.TryParse(s.AsSpan(8, 2), out day) && day is >= 1 and <= 31;
    }

    /// <summary>Parses a bullet body into an optional bold `kind` and the remaining text.</summary>
    private static LogEntry ParseEntry(string body)
    {
        var b = body;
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
