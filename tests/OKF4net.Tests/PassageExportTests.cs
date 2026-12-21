// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using OKF4net.Internal;

namespace OKF4net.Tests;

public class PassageExportTests
{
    [Fact]
    public async Task Export_refuses_an_evictable_image_up_front_and_serves_a_compact_one()
    {
        // #153 ruling 7: an evictable document refuses the synchronous body, and the export is synchronous.
        // The refusal is eager (not on the first MoveNext) and names the way out.
        var provider = new Providers.InMemoryBundleProvider().Add("c.md", "---\ntype: Note\ntitle: C\n---\n# H\nbody\n");
        var evictable = await Bundle.LoadAsync(provider, EvictableBodyTests.Options());
        var error = Assert.Throws<InvalidOperationException>(() => PassageExport.Enumerate(evictable));
        Assert.Equal("Passage export needs resident bodies. Load with the default or Compact body storage.", error.Message);

        var compact = await Bundle.LoadAsync(provider, new OKF4net.Providers.BundleLoadOptions
        {
            BodyOptions = new OKF4net.Providers.BundleBodyOptions { Storage = OKF4net.Providers.BundleBodyStorageMode.Compact },
        });
        Assert.Single(PassageExport.Enumerate(compact));
        Assert.Single(PassageExport.Enumerate(await Bundle.LoadAsync(provider)));
    }

    [Fact]
    public void Export_projects_the_audit_and_frontmatter()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", "body\n",
            "type: Metric\ntitle: Orders\ntags: [sales, daily]\nstatus: deprecated\n"
            + "generated: {by: pipeline, at: 2026-06-02T00:00:00Z}\n"
            + "verified: [{by: human:ada, at: 2026-06-01T00:00:00Z}]\n"
            + "stale_after: 2030-01-01T02:00:00+02:00\n");
        var bundle = Bundle.Load(dir.Path);
        var finding = Assert.Single(ConceptAudit.Run(bundle, AuditQuery.All).Findings);
        var passage = Assert.Single(PassageExport.Enumerate(bundle));
        var lifecycle = finding.Lifecycle;

        Assert.Equal(finding.Id, passage.ConceptId);
        Assert.Equal("Metric", passage.Type);
        Assert.Equal("Orders", passage.Title);
        Assert.Equal(["sales", "daily"], passage.Tags);
        Assert.Equal(finding.Trust, passage.Trust);
        Assert.Equal(finding.IsReviewOutdated, passage.ReviewOutdated);
        Assert.Equal(lifecycle.Status, passage.Status);
        Assert.Equal(lifecycle.StatusIsKnown, passage.StatusKnown);
        Assert.Equal(lifecycle.StaleAfter, passage.StaleAfter);
        Assert.Equal(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), passage.StaleAfter);
        Assert.Equal(TimeSpan.Zero, passage.StaleAfter!.Value.Offset);
        Assert.Equal(OkfTimestamp.CeilingUnixMilliseconds(lifecycle.StaleAfter), passage.StaleAfterEpochMs);
        Assert.Equal(finding.Freshness == Freshness.Unreadable, passage.StaleAfterMalformed);
        Assert.Equal(finding.IsStale, passage.Stale);
    }

    [Fact]
    public void A_fractional_millisecond_rounds_up_in_the_export()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", "x", "type: Note\ntitle: T\nstale_after: 1970-01-01T00:00:00.0000001Z\n");
        var passage = Assert.Single(PassageExport.Enumerate(Bundle.Load(dir.Path)));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks(1), passage.StaleAfter);
        Assert.Equal(1L, passage.StaleAfterEpochMs);
    }

    [Theory]
    [InlineData("status: retired\nstale_after: not-a-date\n", ConceptStatus.Unknown, "retired", null)]
    [InlineData("status: [deprecated]\nstale_after: { bad: value }\n", ConceptStatus.Unknown, null, null)]
    [InlineData("status: {}\nstale_after: []\n", ConceptStatus.Unknown, null, false)]
    [InlineData("status: null\nstale_after: null\n", ConceptStatus.Stable, null, false)]
    [InlineData("status: ~\nstale_after: ~\n", ConceptStatus.Stable, null, false)]
    [InlineData("status:\nstale_after:\n", ConceptStatus.Stable, null, false)]
    [InlineData("status: \"\"\nstale_after: \"\"\n", ConceptStatus.Stable, null, false)]
    [InlineData("", ConceptStatus.Stable, null, false)]
    public void Lifecycle_flags_distinguish_unknown_unreadable_and_absent(
        string fields, ConceptStatus status, string? statusRaw, bool? stale)
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", "x", "type: Note\ntitle: T\n" + fields);
        var passage = Assert.Single(PassageExport.Enumerate(Bundle.Load(dir.Path)));
        Assert.Equal(status, passage.Status);
        Assert.Equal(statusRaw, passage.StatusRaw);
        Assert.Equal(status != ConceptStatus.Unknown, passage.StatusKnown);
        Assert.Equal(stale is null, passage.StaleAfterMalformed);
        Assert.Equal(stale, passage.Stale);
        Assert.Null(passage.StaleAfter);
        Assert.Null(passage.StaleAfterEpochMs);
    }

    [Theory]
    [InlineData("generated: {by: pipeline, at: 2026-06-02T00:00:00Z}\nverified: [{by: human:ada, at: 2026-06-01T00:00:00Z}]\n", true)]
    [InlineData("timestamp: 2026-06-02T00:00:00Z\nverified: [{by: human:ada, at: 2026-06-01T00:00:00Z}]\n", true)]
    [InlineData("generated: {by: pipeline, at: 2026-06-02T00:00:00Z}\n", false)]
    [InlineData("generated: {by: pipeline, at: 2026-06-02T00:00:00Z}\nverified: [{by: human:ada, at: invalid}]\n", true)]
    [InlineData("generated: {by: pipeline, at: invalid}\ntimestamp: 2026-06-02T00:00:00Z\nverified: [{by: human:ada, at: 2026-06-01T00:00:00Z}]\n", true)]
    public void Review_outdated_means_verification_history_but_no_current_event(string fields, bool expected)
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", "x", "type: Note\ntitle: T\n" + fields);
        var passage = Assert.Single(PassageExport.Enumerate(Bundle.Load(dir.Path)));
        Assert.Equal(expected, passage.ReviewOutdated);
    }

    [Fact]
    public void Output_orders_concepts_by_id_segments_then_sections_by_document()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "a-b.md", "x");
        WriteConcept(dir, "a/b.md", "y");
        WriteConcept(dir, "a.md", "# Z\nz\n# A\na\n");
        var passages = PassageExport.Enumerate(Bundle.Load(dir.Path)).ToArray();
        Assert.Equal(["a", "a/b", "a-b"], passages.Select(p => p.ConceptId.ToString()).Distinct());
        Assert.Equal([("a#z", 0), ("a#a", 1), ("a/b#", 0), ("a-b#", 0)], passages.Select(p => (p.Id, p.Ordinal)));
    }

    [Fact]
    public void Omitted_headings_still_count_in_occurrence_ranks()
    {
        const string body = "# A\n# A\nx\n";
        Assert.Equal(["c#a.2"], Ids(body));
        Assert.Equal(["c#a.2~1"], Ids(body, new PassageBudget(1)));
    }

    [Theory]
    [InlineData("# A\nx\n# A\ny\n# A-1\nz\n", "c#a", "c#a.2", "c#a-1")]
    [InlineData("# !!!\nx\n# ???\ny\n# section-1\nz\n", "c#section", "c#section.2", "c#section-1")]
    public void Occurrence_suffixes_cannot_collide_with_natural_slugs(string body, string first, string second, string third)
    {
        Assert.Equal([first, second, third], Ids(body));
    }

    [Fact]
    public void A_new_homonym_changes_the_path_of_later_siblings_and_their_descendants()
    {
        Assert.Equal(["c#a/x", "c#a.2/x"], Ids("# A\n## X\nun\n# A\n## X\ndeux\n"));
        Assert.Equal(["c#a/x", "c#a.3/x"], Ids("# A\n## X\nun\n# A\n# A\n## X\ndeux\n"));
    }

    [Fact]
    public void A_split_preamble_uses_the_empty_section_path_for_each_piece()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", "a\n\nb");
        var passages = PassageExport.Enumerate(Bundle.Load(dir.Path), new PassageBudget(5)).ToArray();
        Assert.Equal([("c#~1", "c#", 0), ("c#~2", "c#", 1)], passages.Select(p => (p.Id, p.SectionId, p.Ordinal)));
        Assert.Equal([true, false], passages.Select(p => p.Oversize));
    }

    [Fact]
    public void Pieces_do_not_consume_occurrence_ranks_or_change_a_childs_section_id()
    {
        const string body = "# A\npara1\n\npara2\n# A\ny\n## B\nz\n";
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", body);
        var bundle = Bundle.Load(dir.Path);
        var withBudget = PassageExport.Enumerate(bundle, new PassageBudget(20)).ToArray();
        var withoutBudget = PassageExport.Enumerate(bundle).ToArray();
        Assert.Equal([("c#a~1", 0), ("c#a~2", 1), ("c#a.2", 2), ("c#a.2/b", 3)],
            withBudget.Select(p => (p.Id, p.Ordinal)));
        Assert.Equal(["c#a", "c#a", "c#a.2", "c#a.2/b"], withBudget.Select(p => p.SectionId));
        Assert.Equal([18, 13, 13, 18], withBudget.Select(p => p.EmbedText.Length));
        Assert.All(withBudget, p => Assert.False(p.Oversize));
        Assert.Equal([("c#a", 0), ("c#a.2", 1), ("c#a.2/b", 2)], withoutBudget.Select(p => (p.Id, p.Ordinal)));
        Assert.Equal(withoutBudget.Select(p => p.SectionId), withBudget.Select(p => p.SectionId).Distinct());
    }

    [Fact]
    public void Collisions_after_slug_truncation_are_disambiguated()
    {
        var prefix = new string('x', 64);
        Assert.Equal(["c#" + prefix, "c#" + prefix + ".2"], Ids($"# {prefix}AAA\nx\n# {prefix}BBB\ny\n"));
    }

    [Fact]
    public void Defining_an_inline_reference_elsewhere_keeps_the_first_heading_id()
    {
        const string body = "# [A][r]\nx\n# Z\ny\n";
        Assert.Equal("c#ar", Ids(body)[0]);
        Assert.Equal("c#ar", Ids(body + "\n[r]: /target\n")[0]);
    }

    [Fact]
    public void A_fence_that_hides_a_parent_changes_its_childs_path()
    {
        Assert.Equal("c#b/c", Ids("# A\none\n# B\ntwo\n## C\nthree\n")[^1]);
        Assert.Equal("c#a/c", Ids("# A\none\n~~~\n# B\ntwo\n~~~\n## C\nthree\n")[^1]);
    }

    [Fact]
    public void Display_headings_and_embedding_title_are_truncated_but_metadata_keeps_the_title()
    {
        var title = new string('T', 300);
        var heading = new string('h', 300);
        var body = $"# {heading}\nx\n";
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", body, $"type: Note\ntitle: {title}\n");
        var passage = Assert.Single(PassageExport.Enumerate(Bundle.Load(dir.Path)));
        var shownHeading = new string('h', 199) + "\u2026";
        var expected = new string('T', 199) + "\u2026 > " + shownHeading + "\n\n" + body;
        Assert.Equal([shownHeading], passage.Headings);
        Assert.Equal(title, passage.Title);
        Assert.Equal(body, passage.Text);
        Assert.Equal(expected, passage.EmbedText);
        Assert.Equal("sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(expected))), passage.EmbedHash);
    }

    [Fact]
    public void Embedding_header_folds_title_whitespace_before_truncation()
    {
        using var dir = new TempDir();
        const string body = "# H\nbody\n";
        var spaces = new string(' ', 210);
        WriteConcept(dir, "c.md", body, $"type: Note\ntitle: \"line1{spaces}\\r\\n\\tline2\\rline3\\nline4\\N\\L\\P\\_line5\"\n");

        var passage = Assert.Single(PassageExport.Enumerate(Bundle.Load(dir.Path)));
        Assert.Equal($"line1{spaces}\r\n\tline2\rline3\nline4\u0085\u2028\u2029\u00A0line5", passage.Title);
        Assert.Equal("line1 line2 line3 line4 line5 > H\n\n" + body, passage.EmbedText);
    }

    [Fact]
    public void Large_ancestor_headings_keep_exported_heading_and_id_sizes_bounded()
    {
        using var dir = new TempDir();
        var body = "# " + new string('H', 1024 * 1024) + "\nx\n" + string.Concat(Enumerable.Repeat("## A\nx\n", 10000));
        WriteConcept(dir, "c.md", body);
        var passages = PassageExport.Enumerate(Bundle.Load(dir.Path)).ToArray();
        Assert.Equal(10001, passages.Length);
        Assert.All(passages, passage =>
        {
            Assert.True(passage.Id.Length < 10 * (64 + 8));
            Assert.True(passage.SectionId.Length < 10 * (64 + 8));
            Assert.True(passage.Headings.Sum(heading => heading.Length) < 7 * 200);
        });
    }

    [Fact]
    public void Ten_thousand_homonyms_have_unique_ids()
    {
        var ids = Ids(string.Concat(Enumerable.Repeat("# A\nx\n", 10000)));
        Assert.Equal(10000, ids.Length);
        Assert.Equal(10000, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("c#a.10000", ids[^1]);
    }

    [Fact]
    public void A_concept_without_headings_is_a_single_passage()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", "a body\n");
        var passage = Assert.Single(PassageExport.Enumerate(Bundle.Load(dir.Path)));
        Assert.Equal(("c#", "c#", 0), (passage.Id, passage.SectionId, passage.Ordinal));
        Assert.Empty(passage.Headings);
        Assert.Equal("T\n\na body\n", passage.EmbedText);
    }

    [Fact]
    public void Replacement_is_the_final_concept_in_the_bundle_chain()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "a.md", "body", "type: Note\nstatus: deprecated\nsuperseded_by: b.md\n");
        WriteConcept(dir, "b.md", "body", "type: Note\nstatus: deprecated\nsuperseded_by: c%23d.md\n");
        WriteConcept(dir, "c#d.md", "body");
        WriteConcept(dir, "missing.md", "body", "type: Note\nstatus: deprecated\nsuperseded_by: absent.md\n");
        var passages = PassageExport.Enumerate(Bundle.Load(dir.Path)).ToArray();
        Assert.Equal("b.md", passages[0].SupersededBy);
        Assert.Equal("c#d", passages[0].ReplacementId?.ToString());
        Assert.Equal("absent.md", passages[^1].SupersededBy);
        Assert.Null(passages[^1].ReplacementId);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t\n \n")]
    [InlineData("# A\n \t\n \n")]
    public void Empty_or_whitespace_only_content_is_omitted_even_with_a_budget(string body)
    {
        Assert.Empty(Ids(body));
        Assert.Empty(Ids(body, new PassageBudget(1)));
    }

    [Fact]
    public void Only_commonmark_blank_lines_are_omitted()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "ws.md", "# A\n \n# B\n\u3000\n# C\nreal\n");

        var passages = PassageExport.Enumerate(Bundle.Load(dir.Path));
        Assert.Equal(["ws#b", "ws#c"], passages.Select(p => p.Id));
    }

    [Fact]
    public void Cr_lf_and_lf_concepts_keep_ids_and_embedding_hashes()
    {
        const string body = "preamble\n\n# A\none\n## B\ntwo\n";
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", body);
        var lf = PassageExport.Enumerate(Bundle.Load(dir.Path)).Select(p => (p.Id, p.SectionId, p.EmbedHash)).ToArray();
        var path = Path.Combine(dir.Path, "c.md");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text.Replace("\n", "\r\n", StringComparison.Ordinal));
        var crlf = PassageExport.Enumerate(Bundle.Load(dir.Path)).Select(p => (p.Id, p.SectionId, p.EmbedHash));
        Assert.Equal(lf, crlf);
    }

    [Fact]
    public void Enumeration_splits_only_the_current_concept()
    {
        using var dir = new TempDir();
        WriteConcept(dir, "a.md", "x", "type: Note\ntitle: First\n");
        WriteConcept(dir, "b.md", "y", "type: Note\ntitle: Second\n");
        WriteConcept(dir, "c.md", "z", "type: Note\ntitle: Third\n");
        var measured = new List<string>();
        int Measure(string text)
        {
            measured.Add(text);
            return text.Length;
        }

        using var iterator = PassageExport.Enumerate(Bundle.Load(dir.Path), new PassageBudget(100, Measure)).GetEnumerator();
        Assert.Empty(measured);
        Assert.True(iterator.MoveNext());
        Assert.Equal("a#", iterator.Current.Id);
        Assert.Equal(["First\n\nx"], measured);
    }

    private static string[] Ids(string body, PassageBudget? budget = null)
    {
        using var dir = new TempDir();
        WriteConcept(dir, "c.md", body);
        return PassageExport.Enumerate(Bundle.Load(dir.Path), budget).Select(p => p.Id).ToArray();
    }

    private static void WriteConcept(TempDir dir, string path, string body, string fields = "type: Note\ntitle: T\n")
    {
        // Parse removes one leading blank and rejoins lines without the final terminator.
        dir.Write(path, $"---\n{fields}---\n\n{body}\n");
    }
}
