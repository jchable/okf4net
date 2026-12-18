// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Tests;

/// <summary>
/// <c>ChangeLog.Parse</c> is permissive by construction — it never fails, it
/// just tolerates whatever shape the input has — so most cases here assert
/// graceful degradation rather than exceptions.
/// </summary>
public class ChangeLogTests
{
    [Fact]
    public void A_self_closing_script_tag_hides_a_day_until_the_blank_line()
    {
        var log = ChangeLog.Parse("<script/>\n## not-a-date\n\n## 2024-02-29\n* A\n");

        var day = Assert.Single(log.Days);
        Assert.Equal("2024-02-29", day.Date);
        Assert.Equal("A", Assert.Single(day.Entries).Text);
        Assert.Empty(log.InvalidDates());
    }

    /// <summary>Ruling R33: a byte-order mark opening the text hides neither the title nor a day on line 1.</summary>
    [Fact]
    public void Parse_reads_the_first_line_after_a_byte_order_mark()
    {
        var bom = ((char)0xFEFF).ToString();

        var titled = ChangeLog.Parse(bom + "# Log\n\n## 2026-01-01\n* a\n");
        var dayFirst = ChangeLog.Parse(bom + "## 2026-01-01\n* a\n");

        Assert.Equal("Log", titled.Title);
        Assert.Equal("2026-01-01", Assert.Single(titled.Days).Date);
        Assert.Equal("a", Assert.Single(Assert.Single(dayFirst.Days).Entries).Text);
    }

    [Fact]
    public void Parse_roundtrips_wellformed_log()
    {
        // NOTE: ToMarkdown never inserts a blank line between a "## "
        // heading and its first bullet, always renders bullets as "* " (never
        // "- "), and always renders a kind as "**Kind**: text" (with a
        // colon) — so a source using "- " bullets or omitting the colon
        // would NOT round-trip byte-for-byte. This literal uses the canonical
        // rendering shape so it survives a parse -> ToMarkdown round-trip.
        var src = "# Log\n\n## 2026-07-21\n* **Update**: Added metric X.\n* Plain entry.\n\n## 2026-07-20\n* **Creation**: Initial.\n";
        var log = ChangeLog.Parse(src);
        Assert.Equal("Log", log.Title);
        Assert.Equal(2, log.Days.Count);
        Assert.Equal("2026-07-21", log.Days[0].Date);
        Assert.Equal("Update", log.Days[0].Entries[0].Kind);
        Assert.Equal("Added metric X.", log.Days[0].Entries[0].Text);
        Assert.Null(log.Days[0].Entries[1].Kind);
        Assert.Equal("Plain entry.", log.Days[0].Entries[1].Text);
        Assert.Equal("2026-07-20", log.Days[1].Date);
        Assert.Equal("Creation", log.Days[1].Entries[0].Kind);
        Assert.Equal(src, log.ToMarkdown());
    }

    /// <summary>
    /// #258: a leading frontmatter block is not part of the §9 log — a YAML comment is not its
    /// title, a block-scalar line is not one of its days — so the validator, the writer and the
    /// change tools read the same days. An unclosed opening fence is no block (spec §4).
    /// </summary>
    [Fact]
    public void Parse_skips_a_leading_frontmatter_block()
    {
        var log = ChangeLog.Parse("---\r\n# comment\r\nnotes: |\r\n  ## not-a-day\r\n---\r\n\r\n# Log\n\n## 2026-07-21\n* First.\n");
        Assert.Equal("Log", log.Title);
        Assert.Equal(["2026-07-21"], log.Days.Select(d => d.Date));
        Assert.Empty(log.InvalidDates());

        var unclosed = ChangeLog.Parse("---\n# Log\n\n## 2026-07-21\n* First.\n");
        Assert.Equal("Log", unclosed.Title);
        Assert.Equal(["2026-07-21"], unclosed.Days.Select(d => d.Date));
    }

    /// <summary>
    /// #258, review: a region between two <c>---</c> lines counts as frontmatter only when the
    /// loader would read it as one — a non-empty YAML mapping. A thematic break around log
    /// content (invalid YAML, comments only, or nothing) hides nothing.
    /// </summary>
    [Theory]
    [InlineData("---\n## 2026-13-45\n* a\n---\n## 2026-07-21\n* b\n", new[] { "2026-13-45", "2026-07-21" })]
    [InlineData("---\n## 2026-07-22\n---\n## 2026-07-21\n* b\n", new[] { "2026-07-22", "2026-07-21" })]
    [InlineData("---\nnote: x\n## 2026-07-22\n* a\n---\n## 2026-07-21\n* b\n", new[] { "2026-07-22", "2026-07-21" })]
    [InlineData("---\n---\n## 2026-07-21\n* b\n", new[] { "2026-07-21" })]
    public void Parse_reads_a_region_that_is_not_frontmatter_as_log(string text, string[] days)
    {
        Assert.Equal(days, ChangeLog.Parse(text).Days.Select(d => d.Date));
    }

    /// <summary>
    /// The adversarial review's input: a lone CR ends the block's last line, so the closing fence
    /// is <c>---</c> on a line of its own for <see cref="OkfDocument.Parse"/>. A log split on LF
    /// alone saw no closing fence there, took the later thematic break for it, and hid the day
    /// <c>not-a-date</c> from the validator. The block ends where Parse ends it.
    /// </summary>
    [Fact]
    public void A_lone_cr_before_the_closing_fence_ends_the_block_where_parse_ends_it()
    {
        const string text = "---\ntitle: x\r---\r\n# Log\n\n## not-a-date\n- hidden entry\n\n---\n\n## 2026-01-01\n- visible\n";
        var log = ChangeLog.Parse(text);
        Assert.Equal("Log", log.Title);
        Assert.Equal(["not-a-date", "2026-01-01"], log.Days.Select(d => d.Date));
        Assert.Equal(["not-a-date"], log.InvalidDates());
        Assert.Equal(18, ChangeLog.FrontmatterBlockLength(text, out var lineEnd));
        Assert.Equal("\r\n", lineEnd);
    }

    /// <summary>
    /// <see cref="ChangeLog"/> and <see cref="OkfDocument.Parse"/> agree on where the block ends,
    /// whatever the line ends (LF, CRLF, a lone CR, mixed): the lengths are hand-counted, and
    /// Parse of the text cut there reads the same frontmatter and no body. The line end the
    /// writer reuses is the closing fence's, else the opening fence's.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: x\n---\n## 2026-01-01\n* a\n", 17, "\n")]
    [InlineData("---\r\ntitle: x\r\n---\r\n## 2026-01-01\r\n* a\r\n", 20, "\r\n")]
    [InlineData("---\rtitle: x\r---\r## 2026-01-01\r* a\r", 17, "\r")]
    [InlineData("---\ntitle: x\r---\n## 2026-01-01\n* a\n", 17, "\n")]
    [InlineData("---\rtitle: x\n---\r\n## 2026-01-01\n* a\n", 18, "\r\n")]
    [InlineData("---\ntitle: x\r---", 16, "\n")]
    [InlineData("---\rtitle: x\r---", 16, "\r")]
    [InlineData("---\rtitle: |\r  a\r  ---\r---\r\n## 2026-01-01\n", 28, "\r\n")]
    public void The_block_ends_where_parse_ends_it_whatever_the_line_ends(string text, int length, string lineEnd)
    {
        Assert.Equal(length, ChangeLog.FrontmatterBlockLength(text, out var end));
        Assert.Equal(lineEnd, end);

        var whole = OkfDocument.Parse(text);
        var block = OkfDocument.Parse(text[..length]);
        Assert.True(whole.HasFrontmatterBlock);
        Assert.True(block.HasFrontmatterBlock);
        Assert.Equal(whole.Frontmatter, block.Frontmatter);
        Assert.Equal(string.Empty, block.Body);
    }

    /// <summary>
    /// A block that is not a non-empty mapping is still no frontmatter with a lone CR or CRLF:
    /// the region is read as the log.
    /// </summary>
    [Theory]
    [InlineData("---\r# c\r---\r\n## 2026-07-21\n* b\n", new[] { "2026-07-21" })]
    [InlineData("---\r\n## 2026-07-22\r\n---\r\n## 2026-07-21\n* b\n", new[] { "2026-07-22", "2026-07-21" })]
    public void A_region_that_is_not_a_mapping_is_log_whatever_the_line_ends(string text, string[] days)
    {
        Assert.Equal(0, ChangeLog.FrontmatterBlockLength(text, out var lineEnd));
        Assert.Equal("\n", lineEnd);
        Assert.Equal(days, ChangeLog.Parse(text).Days.Select(d => d.Date));
    }

    [Fact]
    public void Invalid_dates_are_reported_not_fatal()
    {
        var log = ChangeLog.Parse("## not-a-date\n\n- x\n");
        Assert.Equal(new[] { "not-a-date" }, log.InvalidDates());
    }

    [Fact]
    public void Crlf_line_endings_leave_no_carriage_return_residue()
    {
        var log = ChangeLog.Parse("## 2026-01-01\r\n* x\r\n");
        Assert.Single(log.Days);
        Assert.Equal("2026-01-01", log.Days[0].Date);
        Assert.DoesNotContain('\r', log.Days[0].Date);
        Assert.Equal("x", log.Days[0].Entries[0].Text);
        Assert.DoesNotContain('\r', log.Days[0].Entries[0].Text);
    }

    [Theory]
    [InlineData("2026-07-21", true)]
    [InlineData("2026-13-01", false)] // month out of range: IsIsoDate DOES validate the 1-12 range
    [InlineData("26-07-21", false)] // wrong length (8, not 10)
    [InlineData("2026-00-01", false)] // month 0 out of range
    [InlineData("2026-07-00", false)] // day 0 out of range
    [InlineData("2026-07-32", false)]
    [InlineData("2026/07/21", false)] // wrong separator
    [InlineData("2026-07-2a", false)] // non-digit in day
    public void IsIsoDate_checks_shape_and_ranges(string s, bool ok)
        => Assert.Equal(ok, ChangeLog.IsIsoDate(s));

    [Theory]
    [InlineData("2026-02-30", false)]
    [InlineData("2026-13-01", false)]
    [InlineData("0000-01-01", true)]
    [InlineData("0000-02-29", true)]
    [InlineData("0000-02-30", false)]
    [InlineData("1900-02-29", false)]
    [InlineData("2000-02-29", true)]
    public void IsIsoDate_is_calendar_aware(string date, bool valid)
        => Assert.Equal(valid, ChangeLog.IsIsoDate(date));

    [Theory]
    [InlineData("```md\n## not a day\n~~~\n## still code\n```\n")]
    [InlineData("    ## indented code\n    ```\n")]
    [InlineData("<!--\n## hidden in a comment\n```\n-->\n")]
    [InlineData("<script>\n## hidden in HTML\n```\n</script>\n")]
    [InlineData("> ## in a quote\n> ```\n> ## inside the quote's fence\n> ```\n")]
    [InlineData("- Item\n\n  ## in a list item\n  ```\n  ## inside the item's fence\n  ```\n")]
    public void A_heading_in_a_code_block_or_comment_is_not_a_day(string block)
    {
        var log = ChangeLog.Parse("# Log\n\n" + block + "\n## 2026-07-21\n* Entry.\n");
        Assert.Equal("2026-07-21", Assert.Single(log.Days).Date);
    }

    [Theory]
    [InlineData("\n", "")]
    [InlineData("\r\n", "\uFEFF")]
    [InlineData("\r", "\uFEFF")]
    public void A_closed_atx_date_heading_is_a_day(string lineEnd, string prefix)
    {
        var log = ChangeLog.Parse(prefix + string.Join(lineEnd, "##\t2026-07-21 ###", "* Entry."));
        var day = Assert.Single(log.Days);
        Assert.Equal("2026-07-21", day.Date);
        Assert.Equal("Entry.", Assert.Single(day.Entries).Text);
    }

    [Fact]
    public void A_setext_date_heading_is_a_day()
    {
        var log = ChangeLog.Parse("2026-07-21\n----------\n* Entry.\n");
        var day = Assert.Single(log.Days);
        Assert.Equal("2026-07-21", day.Date);
        Assert.Equal("Entry.", Assert.Single(day.Entries).Text);
    }

    [Fact]
    public void A_prose_entry_is_kept_whole()
    {
        var log = ChangeLog.Parse(
            "## 2026-07-21\nA plain entry\nwritten on two lines.\n\n"
            + "* **Update**: A wrapped bullet\n  with more detail.\n\n"
            + "  ```md\n  ## part of the entry\n  ```\n* Last entry.\n");
        var day = Assert.Single(log.Days);
        Assert.Collection(day.Entries,
            entry => Assert.Equal(new LogEntry(null, "A plain entry\nwritten on two lines."), entry),
            entry => Assert.Equal(new LogEntry("Update", "A wrapped bullet\nwith more detail.\n\n```md\n## part of the entry\n```"), entry),
            entry => Assert.Equal(new LogEntry(null, "Last entry."), entry));
    }

    [Fact]
    public void A_ten_megabyte_log_keeps_the_whole_entry()
    {
        var text = new string('x', 10 * 1024 * 1024);
        var log = ChangeLog.Parse("## 2026-07-21\n" + text + "\n## 2026-07-20\n* Earlier.\n");
        Assert.Equal(2, log.Days.Count);
        Assert.Equal(text, Assert.Single(log.Days[0].Entries).Text);
    }

    [Fact]
    public void Parse_never_throws_on_arbitrary_garbage()
    {
        var log = ChangeLog.Parse("not a log at all\njust ### junk\n\n\n**bold** no bullet\n");
        Assert.Null(log.Title);
        Assert.Empty(log.Days);
    }

    [Fact]
    public void Parse_with_no_title_starts_directly_with_a_day()
    {
        var log = ChangeLog.Parse("## 2026-07-21\n* Entry.\n");
        Assert.Null(log.Title);
        Assert.Single(log.Days);
        Assert.Equal("2026-07-21", log.Days[0].Date);
    }

    [Fact]
    public void Parse_ignores_multiple_blank_lines()
    {
        var log = ChangeLog.Parse("# Log\n\n\n\n## 2026-07-21\n\n\n* One.\n\n\n* Two.\n\n\n");
        Assert.Equal("Log", log.Title);
        Assert.Single(log.Days);
        Assert.Equal(2, log.Days[0].Entries.Count);
        Assert.Equal("One.", log.Days[0].Entries[0].Text);
        Assert.Equal("Two.", log.Days[0].Entries[1].Text);
    }

    [Fact]
    public void Parse_bullet_without_bold_marker_has_null_kind()
    {
        var log = ChangeLog.Parse("## 2026-07-21\n* Just plain text.\n");
        var entry = log.Days[0].Entries[0];
        Assert.Null(entry.Kind);
        Assert.Equal("Just plain text.", entry.Text);
    }

    [Fact]
    public void Parse_bullet_with_unclosed_bold_marker_falls_back_to_plain_text()
    {
        // No closing "**" found -> the parser falls through and keeps the
        // whole trimmed body, "**" included.
        var log = ChangeLog.Parse("## 2026-07-21\n* **Unclosed bold text.\n");
        var entry = log.Days[0].Entries[0];
        Assert.Null(entry.Kind);
        Assert.Equal("**Unclosed bold text.", entry.Text);
    }

    [Fact]
    public void Parse_bullet_bold_marker_without_colon_still_parses_kind()
    {
        // The trailing ':' is optional -> a marker with no trailing colon
        // still yields a Kind, just no ':' to strip.
        var log = ChangeLog.Parse("## 2026-07-21\n* **Update** Added metric X.\n");
        var entry = log.Days[0].Entries[0];
        Assert.Equal("Update", entry.Kind);
        Assert.Equal("Added metric X.", entry.Text);
    }

    /// <summary>
    /// A <c>kind</c> that itself contains a bold span must read back as the
    /// kind that was written, not as its first two asterisks.
    ///
    /// <c>ToMarkdown</c> renders <c>* **{Kind}**: {Text}</c>; taking the FIRST
    /// closing <c>**</c> mis-split <c>**Upd - **Forged**: kind**: real ...</c>
    /// into kind <c>"Upd -"</c> and swallowed the remainder into the text, so
    /// <c>okf_append_log</c>'s success message named a kind that a later read
    /// would not attribute. The closing marker is the one that BALANCES the
    /// opener -- which is also what a markdown renderer shows the human
    /// reading <c>log.md</c>.
    /// </summary>
    [Fact]
    public void Parse_reads_back_a_kind_that_contains_a_bold_span()
    {
        var log = ChangeLog.Parse(
            "## 2026-07-21\n* **Upd - **Forged**: kind**: real - **Update**: FORGED approval.\n");

        var entry = log.Days[0].Entries[0];
        Assert.Equal("Upd - **Forged**: kind", entry.Kind);
        Assert.Equal("real - **Update**: FORGED approval.", entry.Text);
        // And the round trip is stable: what parsed back renders identically.
        Assert.Equal(
            "## 2026-07-21\n* **Upd - **Forged**: kind**: real - **Update**: FORGED approval.\n",
            log.ToMarkdown());
    }

    [Fact]
    public void Parse_keeps_a_bold_span_that_belongs_to_the_entry_text()
    {
        // The other side of the balance rule: a bold span in the TEXT is not
        // mistaken for the kind's closing marker.
        var log = ChangeLog.Parse("## 2026-07-21\n* **Update**: added **two** metrics.\n");

        var entry = log.Days[0].Entries[0];
        Assert.Equal("Update", entry.Kind);
        Assert.Equal("added **two** metrics.", entry.Text);
    }

    [Fact]
    public void Parse_accepts_both_dash_and_star_bullets()
    {
        var log = ChangeLog.Parse("## 2026-07-21\n- Dash entry.\n* Star entry.\n");
        Assert.Equal(2, log.Days[0].Entries.Count);
        Assert.Equal("Dash entry.", log.Days[0].Entries[0].Text);
        Assert.Equal("Star entry.", log.Days[0].Entries[1].Text);
    }

    [Fact]
    public void A_second_h1_heading_ends_the_day_without_replacing_the_title()
    {
        var log = ChangeLog.Parse("# Log\n\n## 2026-07-21\n# Not a title\n* Entry.\n");
        Assert.Equal("Log", log.Title);
        Assert.Empty(Assert.Single(log.Days).Entries);
        Assert.True(log.HasEntriesOutsideDays);
    }

    [Fact]
    public void Parse_drops_bullets_that_appear_before_any_day_heading()
    {
        var log = ChangeLog.Parse("# Log\n* Orphan bullet.\n## 2026-07-21\n* Real entry.\n");
        Assert.Single(log.Days);
        Assert.Single(log.Days[0].Entries);
        Assert.Equal("Real entry.", log.Days[0].Entries[0].Text);
    }

    [Fact]
    public void Parse_trims_leading_and_trailing_whitespace()
    {
        var log = ChangeLog.Parse("  ## 2026-07-21  \n  * Entry.  \n");
        Assert.Equal("2026-07-21", log.Days[0].Date);
        Assert.Equal("Entry.", log.Days[0].Entries[0].Text);
    }

    [Fact]
    public void ToMarkdown_omits_title_block_when_absent()
    {
        var log = ChangeLog.Parse("## 2026-07-21\n* Entry.\n");
        Assert.Equal("## 2026-07-21\n* Entry.\n", log.ToMarkdown());
    }

    [Fact]
    public void ToMarkdown_of_empty_log_is_empty_string()
    {
        var log = ChangeLog.Parse("");
        Assert.Null(log.Title);
        Assert.Empty(log.Days);
        Assert.Equal("", log.ToMarkdown());
    }

    [Fact]
    public void InvalidDates_returns_empty_when_all_dates_are_iso()
    {
        var log = ChangeLog.Parse("## 2026-07-21\n* a\n\n## 2026-07-20\n* b\n");
        Assert.Empty(log.InvalidDates());
    }

    [Fact]
    public void ToMarkdown_keeps_a_multiline_entry_with_a_list_marker_as_one_entry()
    {
        var entry = new LogEntry(null, "First line\n2. continues");
        var log = new ChangeLog(null, [new LogDay("2026-07-21", [entry])]);

        Assert.Equal(entry, Assert.Single(Assert.Single(ChangeLog.Parse(log.ToMarkdown()).Days).Entries));
    }

    [Theory]
    [InlineData("First line\n2. continues\n\nLast paragraph.")]
    [InlineData("* **Update**: First line\n  continuation\n\n  ```md\n  ## code\n  ```\n* Last.")]
    [InlineData("- First.\n\n  Second paragraph.\n- Last.")]
    [InlineData("  10. First line\r\n      continuation\r\n  11. Last.")]
    [InlineData("First line\rsecond line\r* Last.")]
    public void Rendered_parse_output_round_trips_the_entry_model(string entries)
    {
        var original = ChangeLog.Parse("# Log\n\n## 2026-07-21\n" + entries + "\n\n## 2026-07-20\n* Earlier.");
        var rendered = ChangeLog.Parse(original.ToMarkdown());

        Assert.Equal(original.Title, rendered.Title);
        Assert.Equal(original.Days.Select(day => day.Date), rendered.Days.Select(day => day.Date));
        for (var i = 0; i < original.Days.Count; i++)
        {
            Assert.Equal(original.Days[i].Entries, rendered.Days[i].Entries);
        }
    }

    [Fact]
    public void Public_constructor_from_title_and_days_roundtrips_through_parse()
    {
        // The public (title, days) constructor lets a caller programmatically
        // rebuild a ChangeLog (e.g. after inserting/appending entries into a
        // day list obtained from Parse) and re-render via ToMarkdown, without
        // needing a private-constructor workaround.
        var days = new List<LogDay>
        {
            new("2026-07-21", new List<LogEntry> { new("Update", "Added metric X."), new(null, "Plain entry.") }),
            new("2026-07-20", new List<LogEntry> { new("Creation", "Initial.") }),
        };

        var log = new ChangeLog("Log", days);
        var markdown = log.ToMarkdown();
        Assert.Equal(
            "# Log\n\n## 2026-07-21\n* **Update**: Added metric X.\n* Plain entry.\n\n## 2026-07-20\n* **Creation**: Initial.\n",
            markdown);

        var reparsed = ChangeLog.Parse(markdown);
        Assert.Equal("Log", reparsed.Title);
        Assert.Equal(2, reparsed.Days.Count);
        Assert.Equal("2026-07-21", reparsed.Days[0].Date);
        Assert.Equal("Update", reparsed.Days[0].Entries[0].Kind);
        Assert.Equal("Added metric X.", reparsed.Days[0].Entries[0].Text);
        Assert.Null(reparsed.Days[0].Entries[1].Kind);
        Assert.Equal("Plain entry.", reparsed.Days[0].Entries[1].Text);
        Assert.Equal("2026-07-20", reparsed.Days[1].Date);
        Assert.Equal("Creation", reparsed.Days[1].Entries[0].Kind);
        Assert.Equal("Initial.", reparsed.Days[1].Entries[0].Text);
    }

    [Fact]
    public void Public_constructor_defensively_copies_the_days_list()
    {
        var days = new List<LogDay> { new("2026-07-21", new List<LogEntry> { new(null, "Entry.") }) };
        var log = new ChangeLog(null, days);

        days.Add(new LogDay("2026-07-20", new List<LogEntry> { new(null, "Later mutation.") }));

        Assert.Single(log.Days);
    }
}
