// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;

namespace OKF4net;

/// <summary>A log entry. Kind is the optional leading bold marker, and Text may span multiple lines.</summary>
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
    /// Parses `log.md` text. Top-level level-two Markdown headings delimit days.
    /// Prose paragraphs and list items under a day retain their continuation lines.
    /// A leading YAML frontmatter mapping is skipped, including an empty mapping.
    /// Invalid date headings are retained for <see cref="InvalidDates"/>.
    /// </summary>
    public static ChangeLog Parse(string text)
    {
        var source = WithoutBom(text);
        var bodyStart = FrontmatterBlockLength(source, out _);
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
                var prose = body.AsSpan(entry.Start, entry.End - entry.Start).Trim();
                if (!prose.IsEmpty)
                {
                    if (currentDate is null)
                    {
                        ungrouped = true;
                    }
                    else
                    {
                        entries.Add(ParseEntry(prose.ToString()));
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

            if (IsDayHeading(heading))
            {
                FinishDay(heading.Line);
                currentDate = heading.SourceText;
            }
            else if (heading.Level == 1 && currentDate is null)
            {
                title ??= heading.SourceText;
            }
        }

        FinishDay(int.MaxValue);
        return new ChangeLog(title, days) { HasFrontmatter = bodyStart > 0, HasEntriesOutsideDays = ungrouped };
    }

    private static bool IsDayHeading(OutlineHeading heading) => heading is { ContainerDepth: 0, Level: 2 };

    private static string WithoutBom(string text) => text.StartsWith(ByteOrderMark) ? text[1..] : text;

    /// <summary>Inserts a single entry into the source log, using the same day headings as <see cref="Parse"/> (OKF v0.3 §9).</summary>
    internal static string InsertEntry(string text, string date, string kind, string entryText)
    {
        var source = WithoutBom(text);
        var bodyStart = FrontmatterBlockLength(source, out _);
        var htmlBlankBoundaries = new List<int>();
        var headings = LinkScanner.ExtractProseOutline(source[bodyStart..], htmlBlankBoundaries).Headings.Where(IsDayHeading).ToList();
        var lines = TextLines.SplitSpans(source);
        var bodyLine = bodyStart == source.Length ? lines.Count : lines.FindIndex(line => line.Start == bodyStart);
        var existingDay = headings.FindIndex(heading => heading.SourceText == date);
        var lineIndex = lines.Count;
        if (existingDay >= 0)
        {
            if (existingDay + 1 < headings.Count)
            {
                lineIndex = bodyLine + headings[existingDay + 1].Line - 1;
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
            var older = headings.Find(heading => IsIsoDate(heading.SourceText) && string.CompareOrdinal(heading.SourceText, date) < 0);
            if (older is not null)
            {
                lineIndex = bodyLine + older.Line - 1;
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
        var entry = $"* **{kind}**: {entryText}{lineEnd}";
        if (existingDay < 0)
        {
            if (lineIndex > 0 && !IsBlankLine(source, preceding))
            {
                prefix += lineEnd;
            }

            var separator = lineIndex < lines.Count ? lineEnd : string.Empty;
            entry = $"## {date}{lineEnd}{entry}{separator}";
        }
        else if (htmlBlankBoundaries.BinarySearch(lineIndex - bodyLine) >= 0)
        {
            // These CommonMark HTML blocks require a blank line before the bullet.
            prefix += lineEnd;
        }

        var offset = lineIndex < lines.Count ? lines[lineIndex].Start : source.Length;
        return text.Insert(text.Length - source.Length + offset, prefix + entry);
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
    /// frontmatter when <see cref="OkfDocument.Parse"/> reads it as a YAML mapping. Anything else is
    /// log content and gives 0: an opening fence never closed, and a region that is not
    /// valid YAML 1.2 or is not a mapping. That is what keeps a log opening with a <c>---</c> thematic break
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
    /// Checks for a valid ISO-8601 calendar date in exactly the `YYYY-MM-DD` form (OKF v0.3 §9).
    /// </summary>
    public static bool IsIsoDate(string s) => s.Length == 10 && OkfTimestamp.IsConformant(s);

    // The legacy, public BundleValidator.IsIso8601DateTime predicate checks only shape and ranges.
    internal static bool HasLegacyDateShape(string s)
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
