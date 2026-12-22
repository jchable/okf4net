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

    [Fact]
    public void An_entry_before_a_setext_day_keeps_the_heading_and_its_entry()
    {
        const string Before = "## 2026-07-22\n";
        const string After = "2026-07-21\n----------\n* Old.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Before + After);

        Assert.StartsWith("Appended", WriterOver(storage).Writer.AppendLog("Update", "New."));

        Assert.Equal(Before + "* **Update**: New.\n\n" + After, Text(storage, "log.md"));
    }

    [Theory]
    [InlineData("# Archive\n* Archived.\n")]
    [InlineData("### Archive\n* Archived.\n")]
    [InlineData("\nArchive\n=======\n* Archived.\n")]
    public void A_top_level_heading_ends_the_day_before_the_next_section(string section)
    {
        const string Before = "## 2026-07-22\n- First.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Before + section);

        Assert.StartsWith("Appended", WriterOver(storage).Writer.AppendLog("Update", "New."));

        var result = Text(storage, "log.md");
        Assert.Equal(Before + "* **Update**: New.\n" + section, result);
        Assert.Equal(["First.", "New."], Assert.Single(ChangeLog.Parse(result).Days).Entries.Select(entry => entry.Text));
    }

    [Theory]
    [InlineData("```markdown", true)]
    [InlineData("<!--", true)]
    [InlineData("<pre>", true)]
    [InlineData("<pre>", false)]
    public async Task Append_rejects_an_entry_hidden_in_an_unclosed_block(string block, bool hasDay)
    {
        var original = (hasDay ? "## 2026-07-22\n* First.\n" : "") + block + "\nHidden.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", original);
        var writer = new BundleConceptWriter(storage, onWriteCommitted: () => Assert.Fail("Unexpected commit")) { UtcNow = () => Noon };

        Assert.StartsWith("Error:", await writer.AppendLogAsync("Update", "New."));
        Assert.DoesNotContain(storage.Calls, call => call.StartsWith("write ", StringComparison.Ordinal));
        Assert.Equal(original, Text(storage, "log.md"));
    }

    [Fact]
    public void An_indented_top_level_heading_stays_outside_the_appended_list_item()
    {
        const string Before = "## 2026-07-22\n";
        const string Archive = "   ### Archive\n* Archived.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Before + Archive);

        Assert.StartsWith("Appended", WriterOver(storage).Writer.AppendLog("Update", "New."));

        var result = Text(storage, "log.md");
        Assert.EndsWith(Archive, result);
        Assert.Equal("New.", Assert.Single(Assert.Single(ChangeLog.Parse(result).Days).Entries).Text);
    }

    [Fact]
    public void Append_rejects_a_candidate_that_does_not_read_back_the_requested_kind()
    {
        const string Original = "## 2026-07-22\n* First.\n\n## 2026-07-20\n* Older.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Original);

        Assert.StartsWith("Error:", WriterOver(storage).Writer.AppendLog("Update **open", "New.", new DateOnly(2026, 7, 21)));
        Assert.DoesNotContain(storage.Calls, call => call.StartsWith("write ", StringComparison.Ordinal));
        Assert.Equal(Original, Text(storage, "log.md"));
    }

    [Fact]
    public void Append_log_preserves_intro_prose_wrapped_bullets_frontmatter_and_code()
    {
        const string Before = "\uFEFF---\n# retain this YAML comment\nnotes: |\n  ## 2026-07-22\n---\n"
            + "# History\n\nIntro prose.\n\n- Ungrouped entry.\n\n## 2026-07-22 ###\n"
            + "- First line\n  wrapped line\n\nA prose entry with two lines\nand trailing spaces.  \n\n"
            + "```markdown\n## 2026-07-22\n~~~\n```\n";
        const string After = "\n## 2026-07-21\n- Older entry.";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Before + After);

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", WriterOver(storage).Writer.AppendLog("Update", "Second."));

        Assert.Equal(Encoding.UTF8.GetBytes(Before + "* **Update**: Second.\n" + After), Bytes(storage));
    }

    [Theory]
    [InlineData(23, "## 2026-07-23\n* **Update**: New.\n\n## 2026-07-22\n* Recent.\n\n## 2026-07-20\n* Older.\n")]
    [InlineData(21, "## 2026-07-22\n* Recent.\n\n## 2026-07-21\n* **Update**: New.\n\n## 2026-07-20\n* Older.\n")]
    [InlineData(19, "## 2026-07-22\n* Recent.\n\n## 2026-07-20\n* Older.\n\n## 2026-07-19\n* **Update**: New.\n")]
    public void A_new_day_is_inserted_at_its_date_position(int day, string expected)
    {
        const string Intro = "# History\n\nBefore any day.\n\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md",
            Intro + "## 2026-07-22\n* Recent.\n\n## 2026-07-20\n* Older.\n");

        WriterOver(storage).Writer.AppendLog("Update", "New.", new DateOnly(2026, 7, day));

        Assert.Equal(Intro + expected, Text(storage, "log.md"));
    }

    [Fact]
    public void A_same_day_entry_is_added_after_the_last_line_of_that_day()
    {
        const string Before = "2026-07-22\n----------\n\n- Before.\n";
        const string After = "\n### Detail\n\nClosing prose.\n \t\n\n## 2026-07-22\n- Duplicate.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Before + After);

        WriterOver(storage).Writer.AppendLog("Update", "Mine.");

        var result = Text(storage, "log.md");
        Assert.Equal(Before + "* **Update**: Mine.\n" + After, result);
        var days = ChangeLog.Parse(result).Days;
        Assert.Equal("Mine.", days[0].Entries.Last().Text);
        Assert.Equal("Duplicate.", Assert.Single(days[1].Entries).Text);
    }

    [Theory]
    [InlineData("\n\n## 2026-07-21\n- Older.\n")]
    [InlineData("")]
    public void An_entry_after_an_html_block_is_outside_the_block(string suffix)
    {
        const string Before = "## 2026-07-22\n<div>\n## 2026-07-22\n```\n</div>";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Before + suffix);

        WriterOver(storage).Writer.AppendLog("Update", "Second.");

        var result = Text(storage, "log.md");
        var after = suffix.Length == 0 ? "" : "\n" + suffix[2..];
        Assert.Equal(Before + "\n\n* **Update**: Second.\n" + after, result);
        Assert.Equal("Second.", Assert.Single(ChangeLog.Parse(result).Days[0].Entries).Text);
    }

    [Theory]
    [InlineData("\r\n", true)]
    [InlineData("\r\n", false)]
    [InlineData("\r", true)]
    [InlineData("\r", false)]
    public async Task CRLF_and_lone_CR_logs_keep_their_line_endings(string eol, bool sameDay)
    {
        string Lines(string s) => s.Replace("\n", eol, StringComparison.Ordinal);

        const string Log = "\uFEFF---\n## 2026-07-22\ntitle: Log\n---\n\n- Ungrouped.\n\n## 2026-07-22\n- First.";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", Lines(Log));
        var day = new DateOnly(2026, 7, sameDay ? 22 : 21);

        await WriterOver(storage).Writer.AppendLogAsync("Update", "Second.", day);

        var insertion = sameDay ? "\n* **Update**: Second.\n" : "\n\n## 2026-07-21\n* **Update**: Second.\n";
        Assert.Equal(Encoding.UTF8.GetBytes(Lines(Log + insertion)), Bytes(storage));
    }

    [Theory]
    [InlineData("---\nkey: [broken\n---\n\n")]
    [InlineData("---\nAn unclosed frontmatter-looking block.\n\n")]
    [InlineData("\n--- # looks like frontmatter\n\nLeading prose.\n\n")]
    [InlineData("---\n{}\n---\n\n")]
    [InlineData("```markdown\n## 2026-07-22\n~~~\n```\n\n")]
    [InlineData("    ## 2026-07-22\n    ```\n\n")]
    [InlineData("<!--\n## 2026-07-22\n```\n-->\n\n")]
    [InlineData("<div>\n## 2026-07-22\n```\n</div>\n\n")]
    [InlineData("> ## 2026-07-22\n> ```\n> ```\n\n")]
    [InlineData("- ## 2026-07-22\n  ```\n  ```\n\n")]
    [InlineData("## 2026-02-30\n\n## 2026-13-01\n\n## 0000-01-01\n\n")]
    [InlineData("\uFEFF")]
    public void Append_log_never_removes_text(string prefix)
    {
        const string BeforeEntry = "## 2026-07-22\n- First.\n";
        const string AfterEntry = "\n\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", prefix + BeforeEntry + AfterEntry);

        Assert.Equal("Appended a 'Update' entry under 2026-07-22 in log.md.", WriterOver(storage).Writer.AppendLog("Update", "Second."));

        Assert.Equal(Encoding.UTF8.GetBytes(prefix + BeforeEntry + "* **Update**: Second.\n" + AfterEntry), Bytes(storage));
    }

    [Fact]
    public void A_ten_megabyte_log_is_extended_without_rewriting_its_prose()
    {
        var log = "## 2026-07-22\n" + new string('x', 10 * 1024 * 1024) + "\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("log.md", log);

        WriterOver(storage).Writer.AppendLog("Update", "Second.");

        Assert.Equal(log + "* **Update**: Second.\n", Text(storage, "log.md"));
    }

    private static byte[] Bytes(IBundleProvider storage)
    {
        using var stored = storage.Read(K("log.md"));
        using var bytes = new MemoryStream();
        stored.Content.CopyTo(bytes);
        return bytes.ToArray();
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
