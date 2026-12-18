// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

/// <summary>
/// <see cref="BundleConceptWriter.AppendLog"/> (spec §3, §9; decision B12): <c>log.md</c> is written
/// by the writer, through the provider, conditioned on the version read and retried on a conflict,
/// with the field guards and result strings <c>OkfBundleTools.AppendLog</c> had (that tool now
/// delegates here, and its own tests pin the rest of the behaviour).
/// </summary>
public class BundleConceptWriterLogTests
{
    private static readonly DateTime Noon = new(2026, 7, 22, 12, 0, 0, DateTimeKind.Utc);

    private static BundleKey K(string s) => BundleKey.Parse(s);

    private static string Text(IBundleProvider p, string key)
    {
        using var obj = p.Read(K(key));
        return new StreamReader(obj.Content, Encoding.UTF8).ReadToEnd();
    }

    private static (BundleConceptWriter Writer, List<TimeSpan> Delays) WriterOver(IBundleProvider p)
    {
        var delays = new List<TimeSpan>();
        return (new BundleConceptWriter(p) { Sleep = delays.Add, UtcNow = () => Noon }, delays);
    }

    [Fact]
    public void The_log_is_created_then_extended_through_the_provider_under_the_version_read()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var fired = 0;
        var writer = new BundleConceptWriter(storage, onWriteCommitted: () => fired++) { UtcNow = () => Noon };

        Assert.Equal("Appended a 'Creation' entry under 2026-07-22 in log.md.", writer.AppendLog("Creation", "Bootstrapped."));
        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", writer.AppendLog("Update", "Second."));
        Assert.Equal("Appended a 'Update' entry under 2026-07-23 in log.md.", writer.AppendLog("Update", "Next day.", new DateOnly(2026, 7, 23)));

        Assert.Equal(3, fired);
        Assert.Equal(
            ["read log.md", "enumerate ", "write log.md MustNotExist", "read log.md", "write log.md IfMatch", "read log.md", "write log.md IfMatch"],
            storage.Calls);
        var log = ChangeLog.Parse(Text(storage, "log.md"));
        Assert.Equal(["2026-07-23", "2026-07-22"], log.Days.Select(d => d.Date));
        Assert.Equal(["Bootstrapped.", "Second."], log.Days[1].Entries.Select(e => e.Text));
    }

    /// <summary>
    /// #258: a <c>log.md</c> carrying a frontmatter block (upstream's own <c>acme_retail</c> does)
    /// keeps that block byte for byte, its fences included, after one append and after two; the
    /// log after it is re-rendered through the §9 model as before.
    /// </summary>
    [Fact]
    public void A_log_frontmatter_survives_one_append_and_then_another()
    {
        const string Block = "---\ntype: Log\ntitle: Bundle history # kept\n---\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Block + "\n# Bundle history\n\n## 2026-07-21\n\n- **Creation**: First.\n");
        var (writer, _) = WriterOver(storage);

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", writer.AppendLog("Update", "Second."));
        Assert.Equal(
            Block + "\n# Bundle history\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* **Creation**: First.\n",
            Text(storage, "log.md"));

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", writer.AppendLog("Update", "Third."));
        Assert.Equal(
            Block + "\n# Bundle history\n\n## 2026-07-22\n* **Update**: Second.\n* **Update**: Third.\n\n## 2026-07-21\n* **Creation**: First.\n",
            Text(storage, "log.md"));
    }

    /// <summary>
    /// The block is kept as the bytes it was, not re-emitted: CRLF line ends, a YAML comment that
    /// looks like a <c>#</c> title and a block-scalar line that looks like a <c>##</c> day all
    /// stay where they were, and none of them is read as the log's title or one of its days.
    /// Porting rule (iii): the fences also carried trailing blanks (<c>--- </c>, <c>---\t</c>),
    /// which no longer makes them fences (OKF v0.3 §4, design §6.3); they are exact now, so the
    /// test keeps its question.
    /// </summary>
    [Fact]
    public void A_log_frontmatter_is_kept_verbatim_and_its_lines_are_not_read_as_the_log()
    {
        const string Block = "---\r\n# a YAML comment\r\ntype: Log\r\nnotes: |\r\n  ## not-a-day\r\n---\r\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Block + "## 2026-07-21\n* First.\n");
        var (writer, _) = WriterOver(storage);

        writer.AppendLog("Update", "Second.");

        // The blank line after the block takes the closing fence's own line end.
        Assert.Equal(Block + "\r\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n", Text(storage, "log.md"));
    }

    /// <summary>The refusal of an append to a log whose frontmatter block holds a lone CR.</summary>
    private const string LoneCrBlockRefusal =
        "Error: the frontmatter block log.md opens with has a line break that is a lone CR, so nothing was written; "
        + "use LF or CRLF line breaks in the block, then append again.";

    /// <summary>The refusal of an append to a log whose frontmatter block holds a day line while entries come before the first day after it.</summary>
    private const string DayInBlockRefusal =
        "Error: the frontmatter block log.md opens with has a line that reads as a log day, and entries come before the first day after the block, so nothing was written; "
        + "put those entries under a day heading, or remove the day line from the block, then append again.";

    /// <summary>
    /// Ruling R26, 1: a frontmatter block holding a lone CR (a CR not followed by LF) is found where
    /// <see cref="OkfDocument.Parse"/> finds it, but the log is read on LF alone, so what a lone CR
    /// separates can be split differently on either side of the block, and lines between were lost
    /// (<c>owner: me</c> below). The append is refused, nothing is written: blocks whose fences end
    /// with a lone CR, kept before this ruling, are refused too.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: T\r---\nowner: me\n---\n## 2026-01-01\n* x\n")]
    [InlineData("---\rtype: Log\r---\r\r## 2026-07-21\n* First.\n")]
    [InlineData("---\ntitle: x\r---\r\n# Log\n\n## 2026-07-22\n- hidden entry\n\n---\n\n## 2026-01-01\n- visible\n")]
    public void A_log_frontmatter_holding_a_lone_cr_is_refused_and_left_as_it_was(string log) =>
        AssertRefused(log, LoneCrBlockRefusal);

    /// <summary>
    /// Ruling R26, 2: a frontmatter block holding a line <see cref="ChangeLog.Parse"/> would read as
    /// a day, while the text after the block has an entry before its first day: a reader that did
    /// not take the block for frontmatter put that entry under the block's day; the re-render,
    /// which starts after the block, drops it. The append is refused, nothing is written.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: Log\ntags: !!seq [a]\n## 2026-01-01\n---\n* **Creation**: started\n")]
    [InlineData("---\n## 2026-01-01\ntitle: &a T\n---\n* **Update**: x\n")]
    public void A_log_frontmatter_holding_a_day_line_before_orphan_entries_is_refused(string log) =>
        AssertRefused(log, DayInBlockRefusal);

    /// <summary>
    /// What ruling R26 leaves alone: a frontmatter with a <c>## </c> comment whose following text
    /// starts with a day, or has no entry, and a CRLF frontmatter, still append, the block kept
    /// byte for byte.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: Log\n## 2026-01-01\n---\n\n## 2026-07-21\n* First.\n", "---\ntype: Log\n## 2026-01-01\n---\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    [InlineData("---\ntype: Log\n## 2026-01-01\n---\n# Log\nprose\n", "---\ntype: Log\n## 2026-01-01\n---\n\n# Log\n\n## 2026-07-22\n* **Update**: Second.\n")]
    [InlineData("---\r\ntype: Log\r\n---\r\n\r\n## 2026-07-21\r\n* First.\r\n", "---\r\ntype: Log\r\n---\r\n\r\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    public void A_log_frontmatter_r26_leaves_alone_still_appends(string log, string expected)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", log);

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", WriterOver(storage).Writer.AppendLog("Update", "Second."));

        Assert.Equal(expected, Text(storage, "log.md"));
    }

    private static void AssertRefused(string log, string refusal)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", log);

        Assert.Equal(refusal, WriterOver(storage).Writer.AppendLog("Update", "Second."));

        using (var stored = storage.Read(K("log.md")))
        using (var bytes = new MemoryStream())
        {
            stored.Content.CopyTo(bytes);
            Assert.Equal(Encoding.UTF8.GetBytes(log), bytes.ToArray());
        }

        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    /// <summary>
    /// #258, review: a log opening with a <c>---</c> thematic break is not taken for one with a
    /// frontmatter — the region is no YAML mapping — so today's day inside it is found and
    /// extended, never added a second time.
    /// </summary>
    [Fact]
    public void A_thematic_break_hides_no_day_from_the_append()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", "---\n## 2026-07-22\n* First.\n---\n## 2026-07-21\n* Before.\n");
        WriterOver(storage).Writer.AppendLog("Update", "Second.");
        Assert.Equal("## 2026-07-22\n* First.\n* **Update**: Second.\n\n## 2026-07-21\n* Before.\n", Text(storage, "log.md"));
    }

    /// <summary>The refusal of an append to a log whose opening fence is never closed while the lines before its first day would be lost.</summary>
    private const string UnclosedBlockRefusal =
        "Error: log.md opens with a `---` line that is never closed, and lines between it and the first day would be lost, so nothing was written; "
        + "close the block with a `---` line, or remove those lines, then append again.";

    /// <summary>A byte-order mark and a no-break space, spelled in the data so the source shows them.</summary>
    private static string Decode(string s) =>
        s.Replace("<BOM>", ((char)0xFEFF).ToString(), StringComparison.Ordinal).Replace("<NBSP>", ((char)0xA0).ToString(), StringComparison.Ordinal);

    /// <summary>
    /// Ruling R33: a log whose first non-blank line is or looks like a fence that is never closed
    /// is no block, so the re-render keeps only the title and the days: a line between that fence
    /// and the first day the log reads that is not blank, a <c>#</c> line or an entry of a day (a
    /// key above all), or a lone CR there, would be deleted. The append is refused, nothing written.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: x\n\n## 2026-01-01\n* a\n")]
    [InlineData("--- \ntitle: x\n\n## 2026-07-21\n* First.\n")]
    [InlineData("---\ndescription: |\n  text\n")]
    [InlineData("  ---\n# Log\nowner: me\n## 2026-01-01\n* a\n")]
    [InlineData("<BOM>---\ntitle: x\n")]
    [InlineData("\n---\ntitle: x\n## 2026-01-01\n* a\n")]
    [InlineData("--- # meta\nowner: me\n")]
    [InlineData("---\r# Log\n## 2026-01-01\n* a\n")]
    [InlineData("---\n* orphan\n## 2026-01-01\n* a\n")]
    public void A_log_whose_opening_fence_is_never_closed_is_refused_when_lines_before_its_first_day_would_be_lost(string log) =>
        AssertRefused(Decode(log), UnclosedBlockRefusal);

    /// <summary>
    /// Ruling R33, with the predicate <c>okf fmt</c> and index regeneration share: a block opened
    /// by a first non-blank line that only looks like a fence (after a blank line or a line holding
    /// only a byte-order mark, with a no-break space or a comment after <c>---</c>) is refused like
    /// the others, where its lines used to be deleted.
    /// </summary>
    [Theory]
    [InlineData("\n---\ntitle: T\n---\n# Log\n\n## 2026-07-21\n* First.\n")]
    [InlineData("<BOM>\n---\ntitle: T\n---\n")]
    [InlineData("--- # c\ntitle: T\n---\n")]
    [InlineData("---<NBSP>\ntitle: T\n---\n")]
    public void A_log_whose_first_non_blank_line_only_looks_like_a_fence_is_refused(string log) =>
        AssertRefused(Decode(log), UnreadableBlockRefusal);

    /// <summary>
    /// Ruling R33: a byte-order mark before the first line no longer hides that line from the log
    /// (a <c># </c> title, a day): it is kept. The mark itself is not: <c>log.md</c> is written
    /// without one, as every write of the bundle is.
    /// </summary>
    [Theory]
    [InlineData("<BOM># Log\n\n## 2026-07-21\n* First.\n", "# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    [InlineData("<BOM>## 2026-07-21\n* First.\n", "## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    public void A_byte_order_mark_before_the_title_keeps_the_title(string log, string expected)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Decode(log));

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", WriterOver(storage).Writer.AppendLog("Update", "Second."));

        using var stored = storage.Read(K("log.md"));
        using var bytes = new MemoryStream();
        stored.Content.CopyTo(bytes);
        Assert.Equal(new UTF8Encoding(false).GetBytes(expected), bytes.ToArray());
    }

    /// <summary>The refusal of an append to a log whose leading fenced block cannot be read as frontmatter.</summary>
    private const string UnreadableBlockRefusal =
        "Error: log.md opens with a fenced block that cannot be read as frontmatter, so nothing was written; "
        + "fix the block so that it reads as a YAML mapping, or remove it, then append again.";

    /// <summary>
    /// Final review, I-2: a log opening with a fenced block the YAML 1.2 reader refuses (a
    /// <c>: </c> in a plain value, a duplicate key, a C1 control character, a value that is no
    /// mapping), or whose opening fence only looks like one (blanks after <c>---</c>, an indented
    /// <c>---</c>, a byte-order mark before it), used to be re-rendered from its days alone: the
    /// block's lines were gone and the append reported success. The block holds no day, so it is
    /// no thematic break around the log: the append is refused, nothing is written, and the
    /// message says what to do without quoting the file.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: Change log\ndescription: Note: something\n---\n")]
    [InlineData("---\ntitle: a\ntitle: b\n---\n")]
    [InlineData("---\ntitle: a\u0090b\n---\n")]
    [InlineData("---\njust words\n---\n")]
    [InlineData("--- \ntitle: Change log\n---\n")]
    [InlineData("---  \ntitle: Change log\n---  \n")]
    [InlineData("---\t\r\ntitle: Change log\r\n---\r\n")]
    [InlineData("  ---\ntitle: Change log\n---\n")]
    [InlineData("\uFEFF---\ntitle: Change log\n---\n")]
    public void A_log_opening_with_a_fenced_block_that_cannot_be_read_as_frontmatter_is_refused_and_left_as_it_was(string block)
    {
        var log = block + "\n# Log\n\n## 2026-07-21\n* First.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", log);
        var fired = 0;
        var writer = new BundleConceptWriter(storage, onWriteCommitted: () => fired++) { UtcNow = () => Noon };

        var result = writer.AppendLog("Update", "Second.");

        Assert.Equal(UnreadableBlockRefusal, result);
        using (var stored = storage.Read(K("log.md")))
        using (var bytes = new MemoryStream())
        {
            // The bytes, a leading byte-order mark included (Text drops one).
            stored.Content.CopyTo(bytes);
            Assert.Equal(Encoding.UTF8.GetBytes(log), bytes.ToArray());
        }

        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
        Assert.Equal(0, fired);
    }

    /// <summary>
    /// Rulings R24 and R25 (fail closed): a leading fenced region that does not read as
    /// frontmatter is the log only if every line is blank, starts with <c>#</c> at column 0, or
    /// is a <c>* </c> / <c>- </c> entry after a <c>## </c> day. Any other line (a key, indented or
    /// not, a key starting with <c>-</c>, a bullet before any day) refuses the append whatever
    /// headings the region holds, since a <c>## </c> line there may be YAML (a comment, a
    /// block-scalar line, a quoted scalar's continuation) and re-rendering the log would delete
    /// the block. Each log is left byte for byte.
    /// </summary>
    [Theory]
    [InlineData("--- \nokf_version: \"0.3\"\ntitle: T\ndescription: |\n  ## Overview\n  text\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\ndescription: Note: text\n## Section\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("--- \nokf_version: \"0.3\"\n## Notes\nowner: team-a\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\ntitle: a\ntitle: b\n## x\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("--- \ntags:\n  - a\n## Notes\nowner:\n  - leaked\n---\n# Log\n")]
    [InlineData("  ---\ntitle: T\nsummary: >\n  ## H\n  more\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("﻿---\ntitle: 'a\n  ## b'\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\ndescription: Note: text\n## 2026-01-01\n* x\n---\n# Log\n")]
    [InlineData("--- \n\"quoted key\": v\n## 2026-01-01\n---\n")]
    [InlineData("--- \n{a: 1}\n## 2026-01-01\n---\n")]
    [InlineData("--- \nmy key:\tv\n## 2026-01-01\n---\n")]
    [InlineData("--- \nlast key:\n## 2026-01-01\n---\n")]
    [InlineData("--- \rtitle: T\r## 2026-01-01\r---\r")]
    // Ruling R25 (round 3): indented keys and keys starting with `-`, which no key-shape test caught.
    [InlineData("--- \n  title: T\n  owner: a\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\n  title: T\n  description: Note: text\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\n  title: a\n  title: b\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("--- \n  description: |\n    ## Overview\n    text\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("--- \n  tags:\n    - a\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("--- \r\n  title: T\r\n## Notes\r\n---\r\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\t\n  title: T\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("--- \n-flag: on\n-owner: a\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    [InlineData("---\n-flag: on\n-flag: off\n## Notes\n---\n# Log\n\n## 2026-01-01\n* **Update**: x\n")]
    // A bullet before any `## ` heading is no entry, a `## ` with no text no day: the re-render
    // would drop them.
    [InlineData("---\n* orphan\n## 2026-01-01\n* x\n---\n")]
    [InlineData("---\n## \n* x\n---\n")]
    // A lone CR in the fences or the region: the log is read line by line on LF only, so the
    // re-render would drop the lines it joins.
    [InlineData("--- \r# Log\r## 2026-01-01\r* x\r---\r")]
    [InlineData("---\r## 2026-01-01\n* x\n---\n")]
    [InlineData("---\n## 2026-01-01\n* x\n---\r# Log\n")]
    [InlineData("---\n## 2026-01-01\r* x\n---\n")]
    public void A_fenced_region_with_a_line_the_log_cannot_take_is_refused_whatever_headings_it_holds(string log)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", log);

        var result = WriterOver(storage).Writer.AppendLog("Update", "Second.");

        Assert.Equal(UnreadableBlockRefusal, result);
        using (var stored = storage.Read(K("log.md")))
        using (var bytes = new MemoryStream())
        {
            stored.Content.CopyTo(bytes);
            Assert.Equal(Encoding.UTF8.GetBytes(log), bytes.ToArray());
        }

        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    /// <summary>
    /// What the refusal leaves alone: a fenced region holding a day heading — any <c>## </c>
    /// heading, as <see cref="ChangeLog.Parse"/> reads one, <c>## Unreleased</c> or a malformed
    /// date included — is a thematic break around the log (#258), whatever its opening fence
    /// looks like; a region the reader takes
    /// for an empty mapping (blank lines, YAML comments such as a <c># Log</c> title) loses
    /// nothing but its fences; an opening fence never closed is no block, and when only lines the
    /// log keeps or drops anywhere come before its first day (ruling R33) the log loses nothing
    /// but that fence. The rewrite retains a bullet's lazy paragraph continuation.
    /// </summary>
    [Theory]
    [InlineData("--- \n## 2026-07-21\n* First.\n---\n", "## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    [InlineData("---\n# Log\n---\n\n## 2026-07-21\n* First.\n", "# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    [InlineData("--- \n# Log\n---\n\n## 2026-07-21\n* First.\n", "# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    [InlineData("---\n# Log\n\n## 2026-07-21\n* First.\n", "# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n")]
    [InlineData("--- \n\n## 2026-07-21\n* First.\nprose after a day\n", "## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\nprose after a day\n")]
    [InlineData("---\n## Unreleased\n* First.\n---\n", "## 2026-07-22\n* **Update**: Second.\n\n## Unreleased\n* First.\n")]
    [InlineData("--- \n## 2026-01-01 (v1)\n* First.\n---\n", "## 2026-07-22\n* **Update**: Second.\n\n## 2026-01-01 (v1)\n* First.\n")]
    [InlineData("---\n## 2026-1-1\n* First.\n---\n", "## 2026-07-22\n* **Update**: Second.\n\n## 2026-1-1\n* First.\n")]
    [InlineData("---\n# Log\n## Unreleased\n* **Update**: x\n- **Fix**: y\n---\n", "# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## Unreleased\n* **Update**: x\n* **Fix**: y\n")]
    [InlineData("--- \n## 2026-07-21\n* see https://example.com/a\n---\n", "## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* see https://example.com/a\n")]
    public void A_log_whose_fenced_region_is_a_break_around_days_or_holds_no_yaml_value_is_rewritten_as_before(string log, string expected)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", log);

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", WriterOver(storage).Writer.AppendLog("Update", "Second."));

        Assert.Equal(expected, Text(storage, "log.md"));
    }

    /// <summary>An entry appended meanwhile to a log with a frontmatter is kept, and so is the frontmatter, on the retried write.</summary>
    [Fact]
    public void A_log_frontmatter_survives_a_retried_append()
    {
        const string Block = "---\ntype: Log\n---\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Block + "\n## 2026-07-22\n* First.\n");
        var (writer, delays) = WriterOver(storage);
        storage.BeforeNextWrite(p => p.Add("log.md", Block + "\n## 2026-07-22\n* First.\n* From elsewhere.\n"));

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", writer.AppendLog("Update", "Mine."));

        Assert.Equal(Block + "\n## 2026-07-22\n* First.\n* From elsewhere.\n* **Update**: Mine.\n", Text(storage, "log.md"));
        Assert.Single(delays);
    }

    /// <summary>A log made of its frontmatter alone, the closing fence ending the file without a line end, gains its first day after it.</summary>
    [Fact]
    public void A_log_that_is_only_a_frontmatter_gains_its_first_day_after_it()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", "---\ntype: Log\n---");
        WriterOver(storage).Writer.AppendLog("Creation", "First.");
        Assert.Equal("---\ntype: Log\n---\n\n## 2026-07-22\n* **Creation**: First.\n", Text(storage, "log.md"));
    }

    /// <summary>Without a frontmatter block the output is what it was before #258.</summary>
    [Fact]
    public void A_log_without_frontmatter_is_rewritten_as_before()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", "# Log\n\n## 2026-07-21\n\n- **Creation**: First.\n");
        WriterOver(storage).Writer.AppendLog("Update", "Second.");
        Assert.Equal("# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* **Creation**: First.\n", Text(storage, "log.md"));
    }

    /// <summary>An opening fence that is never closed is no frontmatter block (spec §4, <see cref="OkfDocument.Parse"/>): the text is the log, as before.</summary>
    [Fact]
    public void An_unclosed_fence_is_no_frontmatter_and_the_log_is_rewritten_as_before()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", "---\n# Log\n\n## 2026-07-21\n* First.\n");
        WriterOver(storage).Writer.AppendLog("Update", "Second.");
        Assert.Equal("# Log\n\n## 2026-07-22\n* **Update**: Second.\n\n## 2026-07-21\n* First.\n", Text(storage, "log.md"));
    }

    /// <summary>A log created from nothing is what it was before #258: no frontmatter, no title.</summary>
    [Fact]
    public void A_new_log_is_created_as_before()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        WriterOver(storage).Writer.AppendLog("Creation", "First.");
        Assert.Equal("## 2026-07-22\n* **Creation**: First.\n", Text(storage, "log.md"));
    }

    [Theory]
    [InlineData("", "text", "Error: invalid kind — it must not be empty.")]
    [InlineData("Update", "a\nb", "Error: invalid text — it must not contain a line break (this would let it forge fake '## date' or '* entry' lines in log.md).")]
    public void The_field_guards_moved_with_their_messages_and_write_nothing(string kind, string text, string expected)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        Assert.Equal(expected, WriterOver(storage).Writer.AppendLog(kind, text));
        Assert.Empty(storage.Calls);
    }

    [Fact]
    public void An_entry_appended_by_another_writer_meanwhile_is_kept()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var (writer, delays) = WriterOver(storage);
        writer.AppendLog("Creation", "First.");
        storage.BeforeNextWrite(p => p.Add("log.md", "# Log\n\n## 2026-07-22\n\n* **Creation**: First.\n* **Update**: From elsewhere.\n"));

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", writer.AppendLog("Update", "Mine."));

        Assert.Equal(["First.", "From elsewhere.", "Mine."], ChangeLog.Parse(Text(storage, "log.md")).Days.Single().Entries.Select(e => e.Text));
        Assert.Single(delays);
    }

    [Fact]
    public void A_log_that_keeps_changing_is_refused_after_three_attempts()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", "# Log\n");
        var (writer, delays) = WriterOver(storage);
        for (var nth = 1; nth <= 3; nth++)
        {
            storage.FailWrite(nth, new BundleWriteConflictException(K("log.md")));
        }

        Assert.Equal("Error: log.md kept changing while it was being written; the write was refused after 3 attempts.", writer.AppendLog("Update", "Mine."));
        Assert.Equal("# Log\n", Text(storage, "log.md"));
        Assert.Equal(2, delays.Count);
    }

    [Fact]
    public void Creating_the_log_where_objects_already_sit_under_its_name_is_refused()
    {
        var storage = new InMemoryBundleProvider(BundleKeyConstraints.FileDirectoryConflict, canWrite: true).Add("log.md/x.md", "x");
        var result = WriterOver(storage).Writer.AppendLog("Update", "Mine.");
        Assert.Equal("Error: \"log.md\" cannot be created: objects exist under it (such as \"log.md/x.md\"), so it cannot also be an object.", result);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The log's key goes through the same validator as a concept's: a host validator that
    /// refuses the name <c>log.md</c> makes the append an <c>Error:</c> text before the provider
    /// is asked anything.
    /// </summary>
    [Fact]
    public void A_log_key_the_hosts_key_policy_refuses_is_reported_and_nothing_is_asked_of_the_storage()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        var options = new BundleLoadOptions
        {
            ExtraKeyValidators = [k => k.ToString() == "log.md" ? "the host reserves that name" : null],
        };
        var writer = new BundleConceptWriter(storage, options: options) { UtcNow = () => Noon };

        Assert.Equal("Error: log.md cannot be written under the bundle's key policy: the host reserves that name.", writer.AppendLog("Update", "Mine."));
        Assert.Empty(storage.Calls);
    }

    [Fact]
    public void A_log_that_is_not_UTF8_is_refused_and_left_as_it_was()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "log.md");
        byte[] bytes = [.. "# Log\n\n## 2026-07-21\n\n* caf"u8, 0xE9, .. "\n"u8];
        File.WriteAllBytes(path, bytes);

        var result = new BundleConceptWriter(tmp.Path) { UtcNow = () => Noon }.AppendLog("Update", "Mine.");

        Assert.StartsWith("Error: ", result, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(["log.md"], Directory.GetFileSystemEntries(tmp.Path).Select(Path.GetFileName));
    }

    /// <summary>
    /// A write notification that throws once the entry is committed (external review, F2, F6):
    /// the result is <c>Error: {message}</c>, as for the other string methods, but the entry is in
    /// <c>log.md</c>, appended once — the failure is not a conflict of the log's write, so nothing
    /// is retried, even when what the notification throws is a conflict of another operation
    /// (B48). Failing once, the next entry is appended normally; failing always, each entry is
    /// still appended once.
    /// </summary>
    [Theory]
    [InlineData("io", false)]
    [InlineData("io", true)]
    [InlineData("conflict", false)]
    [InlineData("conflict", true)]
    public void A_notification_failing_after_the_commit_is_an_error_text_and_the_entry_is_appended_once(string kind, bool always)
    {
        using var tmp = new TempDir();
        Exception failure = kind == "io" ? new IOException("notification failed") : new BundleWriteConflictException(K("elsewhere.md"));
        var notifications = 0;
        var delays = new List<TimeSpan>();
        var writer = new BundleConceptWriter(tmp.Path, onWriteCommitted: () =>
        {
            if (++notifications == 1 || always)
            {
                throw failure;
            }
        })
        { Sleep = delays.Add, UtcNow = () => Noon };

        Assert.Equal("Error: " + failure.Message, writer.AppendLog("Update", "Mine."));
        Assert.Equal(1, notifications);
        Assert.Equal(always ? "Error: " + failure.Message : "Appended a 'Update' entry under 2026-07-22 in log.md.", writer.AppendLog("Update", "Then."));
        Assert.Equal(2, notifications);
        Assert.Empty(delays);
        var lines = File.ReadAllText(Path.Combine(tmp.Path, "log.md")).Split('\n');
        Assert.Single(lines, line => line.Contains("Mine.", StringComparison.Ordinal));
        Assert.Single(lines, line => line.Contains("Then.", StringComparison.Ordinal));
    }

    /// <summary>
    /// A cancellation the notification raises is not converted (B48): it propagates unchanged once
    /// the entry is committed — the entry is in <c>log.md</c>, once, and nothing was retried.
    /// </summary>
    [Fact]
    public void A_notification_cancelled_after_the_commit_propagates_and_the_entry_stays()
    {
        using var tmp = new TempDir();
        var notifications = 0;
        var writer = new BundleConceptWriter(tmp.Path, onWriteCommitted: () =>
        {
            notifications++;
            throw new OperationCanceledException();
        })
        { UtcNow = () => Noon };

        Assert.Throws<OperationCanceledException>(() => writer.AppendLog("Update", "Mine."));
        Assert.Equal(1, notifications);
        Assert.Single(File.ReadAllText(Path.Combine(tmp.Path, "log.md")).Split('\n'), line => line.Contains("Mine.", StringComparison.Ordinal));
    }
}
