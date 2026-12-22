// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Tests;

/// <summary>
/// Tests for <see cref="BundleConceptWriter.RecordVerifications"/>: the single
/// governed writer of the §5.2 <c>verified</c> field. Every test pins the
/// clock through the writer's own <c>UtcNow</c> seam so no assertion depends
/// on the day the suite runs.
/// </summary>
public class RecordVerificationTests
{
    [Theory]
    [InlineData("team:finance-fpa")]
    [InlineData("svc:a/b")]
    [InlineData("svc:abc 123")]
    [InlineData("Human:ada")]
    [InlineData("x/y:z")]
    public void Verify_accepts_any_well_formed_actor(string by)
    {
        using var tmp = new TempDir();
        tmp.Write("example.md", "---\ntype: Note\n---\nBody.\n");
        var result = WriterOver(tmp).RecordVerifications(["example"], by);
        Assert.True(result.Recorded, result.Message);
        var fm = OkfDocument.Parse(Read(tmp, "example.md")).Frontmatter;
        Assert.Equal(by, Assert.Single(fm.Verified).By!.Value.Raw);
        Assert.Equal(TrustTier.MachineConfirmed, fm.TrustTier);
    }

    private const string Fm = "---\ntype: Metric\ntitle: Daily Active Users\n";

    private static BundleConceptWriter WriterOver(TempDir tmp) =>
        new(tmp.Path) { UtcNow = () => new DateTime(2026, 8, 28, 9, 14, 0, DateTimeKind.Utc) };

    private static string Read(TempDir tmp, string rel) => File.ReadAllText(Path.Combine(tmp.Path, rel));

    [Fact]
    public void First_stamp_creates_the_list_and_leaves_everything_else_alone()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "custom_key: kept\n---\n\n# Body\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Null(outcome.Records.Single().ReplacedAt);

        // Substring checks would miss a dropped key or a mangled body, so the
        // whole document is compared: the frontmatter is exactly the original
        // keys in order plus `verified`, and the body is untouched.
        var after = OkfDocument.Parse(Read(tmp, "metrics/dau.md"));
        Assert.Equal(["type", "title", "custom_key", "verified"], after.Frontmatter.AsMapping().Keys);
        Assert.Equal("kept", after.Frontmatter.Get("custom_key")!.AsDisplayString());
        // Not "# Body\n": OkfDocument.Parse never returns a trailing newline
        // for a single-trailing-line body (LfLines.Split drops the final
        // empty segment, and Parse strips the leading '\n' left by the blank
        // separator line) -- Serialize() re-adds exactly one on the way out,
        // making this shape idempotent across a parse/serialize round trip.
        // Confirmed against OkfDocument.Parse/Serialize directly, independent
        // of RecordVerifications.
        Assert.Equal("# Body", after.Body);

        var stamp = Assert.Single(after.Frontmatter.Verified);
        Assert.Equal("human:ada", stamp.By!.Value.Raw);
        Assert.Equal("2026-08-28T09:14:00Z", stamp.At);
    }

    [Fact]
    public void Verify_appends_a_second_event_for_the_same_actor()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            Fm + "verified:\n  - { by: human:ada, at: 2026-01-01T00:00:00Z }\n"
            + "  - { by: process:nightly, at: 2026-02-02T00:00:00Z }\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Null(outcome.Records.Single().ReplacedAt);

        var doc = OkfDocument.Parse(Read(tmp, "metrics/dau.md"));
        var stamps = doc.Frontmatter.Verified;
        Assert.Equal(3, stamps.Count);
        // All history stays in document order; the new event goes last.
        Assert.Equal("human:ada", stamps[0].By!.Value.Raw);
        Assert.Equal("2026-01-01T00:00:00Z", stamps[0].At);
        Assert.Equal("2026-08-28T09:14:00Z", stamps[2].At);
        Assert.Equal("process:nightly", stamps[1].By!.Value.Raw);
        Assert.Equal("2026-02-02T00:00:00Z", stamps[1].At);
    }

    [Fact]
    public void A_different_actor_is_appended_and_never_touches_another_entry()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            Fm + "verified:\n  - { by: human:ada, at: 2026-01-01T00:00:00Z }\n---\n\nbody\n");

        WriterOver(tmp).RecordVerifications(["metrics/dau"], "process:nightly");

        var stamps = OkfDocument.Parse(Read(tmp, "metrics/dau.md")).Frontmatter.Verified;
        Assert.Equal(2, stamps.Count);
        Assert.Equal("human:ada", stamps[0].By!.Value.Raw);
        Assert.Equal("2026-01-01T00:00:00Z", stamps[0].At);
        Assert.Equal("process:nightly", stamps[1].By!.Value.Raw);
    }

    /// <summary>
    /// OKF v0.3 §5.3: duplicate actors do not collapse history. Every call appends.
    /// </summary>
    [Fact]
    public void Existing_duplicate_events_are_kept_and_another_is_appended()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            Fm + "verified:\n  - { by: human:ada, at: 2026-01-01T00:00:00Z }\n"
            + "  - { by: human:ada, at: 2026-02-02T00:00:00Z }\n---\n\nbody\n");

        WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        var stamps = OkfDocument.Parse(Read(tmp, "metrics/dau.md")).Frontmatter.Verified;
        Assert.Equal(3, stamps.Count);
        Assert.Equal("2026-01-01T00:00:00Z", stamps[0].At);
        Assert.Equal("2026-08-28T09:14:00Z", stamps[2].At);
        Assert.Equal("2026-02-02T00:00:00Z", stamps[1].At);
    }

    /// <summary>
    /// `verified: { by, at }` — a single mapping rather than a list — is a
    /// shape <see cref="Trust.ParseVerified"/> accepts (Trust.cs:32), so the
    /// writer must normalize it instead of throwing or overwriting it.
    /// </summary>
    [Fact]
    public void A_single_mapping_verified_is_normalized_to_a_list()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "verified: { by: process:nightly, at: 2026-01-01T00:00:00Z }\n---\n\nbody\n");

        WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        var stamps = OkfDocument.Parse(Read(tmp, "metrics/dau.md")).Frontmatter.Verified;
        Assert.Equal(2, stamps.Count);
        Assert.Equal("process:nightly", stamps[0].By!.Value.Raw);
        Assert.Equal("human:ada", stamps[1].By!.Value.Raw);
    }

    /// <summary>
    /// A concept named twice is refused rather than collapsed: preparing the
    /// same file twice from the same original content would write it twice and
    /// report two lines for one surviving stamp — a result that reads like two
    /// reviews. Nothing is written.
    /// </summary>
    [Fact]
    public void A_duplicate_concept_id_is_refused()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau", "metrics/dau"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("named more than once", outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// The duplicate guard is checked on the RESOLVED target path, not the raw
    /// id string, so two case-variant spellings of the same concept collide
    /// too on a case-insensitive filesystem (Windows/macOS) — matching the
    /// <c>OrdinalIgnoreCase</c> the <c>BundleLocks</c> registry uses for the
    /// same reason. A raw-string, case-sensitive guard would let this pair
    /// through and write two records for the one stamp that survives.
    /// </summary>
    [Fact]
    public void A_case_variant_duplicate_concept_id_is_refused()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau", "metrics/DAU"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("named more than once", outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// A null element must be rejected as data, not thrown: ConceptId.Parse's
    /// <c>s.Split('/')</c> throws NullReferenceException for a null id, which
    /// is not in RunTool's catch filter — and a JSON binder can hand this
    /// list a null element (e.g. <c>["a", null]</c>) regardless of the
    /// compile-time <c>IReadOnlyList&lt;string&gt;</c> annotation.
    /// </summary>
    [Fact]
    public void A_null_concept_id_in_the_batch_is_refused_without_throwing()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau", null!], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("must not be empty", outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// The whole point of a batch is that concept 2 failing rejects concept 1
    /// too, even though concept 1's content was already built successfully in
    /// the prepare loop. A regression that moved validation/writing into a
    /// single per-concept loop (writing as it goes, instead of preparing the
    /// whole batch before writing any of it) would still pass every
    /// single-concept test in this file but fail this one. Also covers the
    /// <see cref="VerificationOutcome.Records"/> contract: rejected during
    /// PREPARE means nothing was ever written, so <c>Records</c> is empty —
    /// not just <c>Recorded == false</c>.
    /// </summary>
    [Fact]
    public void A_later_concept_failing_validation_leaves_an_earlier_one_unwritten()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        tmp.Write("metrics/no-type.md", "---\ntitle: No type\n---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau", "metrics/no-type"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Empty(outcome.Records);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
        Assert.DoesNotContain("verified", Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// C13: a missing <c>type</c> (§3.2) later in a batch must name the
    /// OFFENDING concept, not the writer's old, unattributed
    /// "Error: Missing required frontmatter keys: type" (which
    /// <c>reparsed.ValidateConformance()</c> throws with no concept id at
    /// all, forcing a caller bisecting a multi-id batch by hand to find which
    /// one lacks <c>type</c>). Also proves the batch is still refused
    /// atomically: nothing lands for the earlier, perfectly good concept.
    /// </summary>
    [Fact]
    public void A_later_concept_failing_conformance_names_the_offender()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        tmp.Write("metrics/notype.md", "---\ntitle: No type\n---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau", "metrics/notype"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal(
            "Error: concept \"metrics/notype\" has no `type` and does not qualify as a concept (§3.2).",
            outcome.Message);
        Assert.Empty(outcome.Records);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    [Theory]
    [InlineData("human:", "not a well-formed")]
    [InlineData("", "not a well-formed")]
    public void A_malformed_actor_is_refused(string by, string expected)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], by);

        Assert.False(outcome.Recorded);
        Assert.Contains(expected, outcome.Message);
        Assert.DoesNotContain("verified", Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// The governed gate for a control-bearing actor, and the reason both
    /// renderers above it can stay escaping-free. <c>human:ada\nrecorded …</c>
    /// is WELL-FORMED by <see cref="Actor.Parse"/> (a <c>human:</c> prefix and
    /// a non-empty id), so nothing before this check would have stopped it;
    /// interpolated into the CLI's or the tool's line-oriented output it forged
    /// a complete <c>recorded &lt;concept&gt; …</c> line for a concept the
    /// command never touched, at exit 0.
    ///
    /// Refused here rather than escaped at the renderers: this is the single
    /// governed writer of <c>verified</c>, so one check covers the CLI verb,
    /// the <c>okf_verify</c> tool and every future caller — and the value is
    /// rejected, not sanitized, because an actor is an identity.
    /// <see cref="Actor.Parse"/> itself stays permissive on purpose (it is also
    /// the read path for <c>Trust.DeriveTier</c> and <c>BundleValidator</c>),
    /// and <c>okf_write_concept</c> remains an unguarded path by design — so
    /// this is a WRITE-time restriction, not a promise about what a bundle can
    /// hold.
    /// </summary>
    [Theory]
    [InlineData("human:ada\nrecorded secrets/master-key  human:ceo  2020-01-01T00:00:00Z")]
    [InlineData("human:ada\rrecorded x")]
    // ESC: forges appearance in a terminal rather than a new line.
    [InlineData("human:\u001b[2Kada")]
    // U+2028: not char.IsControl, but a line terminator to JavaScript-family
    // splitters, so the predicate names it explicitly.
    [InlineData("human:ada\u2028recorded x")]
    public void An_actor_carrying_a_control_character_is_refused(string by)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], by);

        Assert.False(outcome.Recorded);
        Assert.Equal("Error: a §7 actor must not contain control, bidirectional or invisible format characters.", outcome.Message);
        // The message must not carry the refused value: echoing it would forge
        // a line in the caller's error output instead of the success output.
        Assert.DoesNotContain("recorded", outcome.Message);
        Assert.Empty(outcome.Records);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// The same trap on <c>at</c>, which stayed open after the actor one was
    /// closed and took an external review to see. Unlike an actor, a malformed
    /// timestamp was ALREADY refused — the strict parse below this check has
    /// always rejected it — so the value never reached a bundle. But the
    /// rejection message QUOTES it, and a caller reading that message line by
    /// line saw a forged <c>recorded …</c> line all the same. Refusing a value
    /// is not the same as refusing to repeat it.
    /// </summary>
    [Theory]
    [InlineData("bad\nrecorded secrets/master-key  human:ceo  2020-01-01T00:00:00Z")]
    [InlineData("2026-08-28T09:14:00Z\rrecorded x")]
    // U+2028: not char.IsControl, but a line terminator to JavaScript-family
    // splitters — kept in step with the actor theory above so the two cannot drift.
    [InlineData("2026-08-28T09:14:00Z\u2028recorded x")]
    public void A_timestamp_carrying_a_control_character_is_refused(string at)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada", at);

        Assert.False(outcome.Recorded);
        Assert.Equal("Error: a timestamp must not contain control, bidirectional or invisible format characters.", outcome.Message);
        // The point of the fix: the refused value is not repeated back.
        Assert.DoesNotContain("recorded", outcome.Message);
        Assert.Empty(outcome.Records);
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// <see cref="VerificationOutcome"/> promises errors-as-data, never thrown
    /// — and a hostile-but-loadable concept used to break that promise. A
    /// frontmatter that parses and cannot be re-emitted (see
    /// <see cref="DeepYamlDocument"/>) made <c>YamlEmitter</c> throw a bare
    /// <c>InvalidOperationException</c>, which is not in <c>RunTool</c>'s catch
    /// filter, so it escaped this method entirely — out of <c>okf_verify</c>
    /// into the MCP host, and out of the CLI as a stack trace. The emitter now
    /// signals it as a <c>YamlEmitException</c> (an <see cref="OkfException"/>,
    /// like the parser's own), which that filter already covered.
    ///
    /// The throw lands in the PREPARE loop, before any write, so batch
    /// atomicity holds: nothing is written and <c>Records</c> is empty.
    ///
    /// Since C7, and still with the targeted edit (<c>FrontmatterEdit</c>), this
    /// method emits only what the stamp changes through <c>YamlEmitter</c> —
    /// every other key survives as untouched raw text, so the deep nesting
    /// has to live IN the pre-existing <c>verified</c> value for this
    /// scenario to still be reachable (<c>DeepYamlDocument.Text(key: "verified")</c>):
    /// the bare mapping becomes the first item of a list, which the edit
    /// writes as the entry's new value, one level deeper than it was read.
    /// Nesting it under an unrelated key, as this test did before C7, would
    /// now be silently carried through untouched and never reach the emitter
    /// at all — the surgical edit's whole point.
    /// </summary>
    [Fact]
    public void A_document_that_parses_but_cannot_be_emitted_is_reported_not_thrown()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        tmp.Write("metrics/deep.md", DeepYamlDocument.Text(key: "verified"));
        var before = Read(tmp, "metrics/dau.md");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau", "metrics/deep"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("nesting depth limit exceeded", outcome.Message);
        // Refused by the EMITTER (the stamp nests the value one level deeper),
        // not by the parser: the document itself loads.
        Assert.Contains("YAML emit error", outcome.Message);
        Assert.StartsWith("Error: ", outcome.Message);
        Assert.Empty(outcome.Records);
        // The earlier concept in the batch is untouched: the failure happened
        // while preparing, not while writing.
        Assert.Equal(before, Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// Pins the deliberate divergence from <c>BundleValidator.IsIso8601DateTime</c>
    /// (which validates only the date part and ignores everything after the
    /// <c>T</c>, because reading frontmatter is permissive): a bare date and a
    /// non-UTC offset both pass that permissive predicate, so testing only a
    /// garbage string like "hier" would stay green even if the strict parse
    /// were "simplified" back to it.
    /// </summary>
    [Theory]
    [InlineData("hier")]
    [InlineData("2026-08-28")]
    [InlineData("2026-08-28T09:14:00+02:00")]
    public void A_non_iso_at_is_refused(string at)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada", at);

        Assert.False(outcome.Recorded);
        Assert.Contains("yyyy-MM-ddTHH:mm:ssZ", outcome.Message);
    }

    [Fact]
    public void An_unknown_concept_is_refused_without_creating_it()
    {
        using var tmp = new TempDir();

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/nope"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("does not exist", outcome.Message);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "metrics", "nope.md")));
    }

    /// <summary>
    /// Concept eligibility (§3.2, non-empty type), NOT producer-grade:
    /// refusing to record a human's review because a third party omitted a
    /// `description` would make exactly the concepts the worklist surfaces
    /// unstampable. See the design spec §4.2.
    /// </summary>
    [Fact]
    public void A_concept_missing_description_is_still_stampable()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", "---\ntype: Metric\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Contains("by: human:ada", Read(tmp, "metrics/dau.md"));
    }

    [Fact]
    public void A_concept_without_type_is_refused()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", "---\ntitle: No type\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("type", outcome.Message);
    }

    [Fact]
    public void Generated_is_never_written_or_refreshed()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Fm + "generated: { by: okf4net/0.3.0, at: 2020-01-01T00:00:00Z }\n---\n\nbody\n");
        tmp.Write("b.md", Fm + "---\n\nbody\n");

        // AutoStampGenerated defaults to false, so a bare writer would pass this
        // test even if RecordVerifications went through the auto-stamping path.
        // OkfBundleTools turns it ON, which is the configuration that matters.
        var stamping = new BundleConceptWriter(tmp.Path)
        {
            AutoStampGenerated = true,
            UtcNow = () => new DateTime(2026, 8, 28, 9, 14, 0, DateTimeKind.Utc),
        };
        stamping.RecordVerifications(["b"], "human:ada");
        Assert.DoesNotContain("generated", Read(tmp, "b.md"));

        var writer = WriterOver(tmp);
        writer.RecordVerifications(["a"], "human:ada");
        writer.RecordVerifications(["b"], "human:ada");

        Assert.Contains("at: 2020-01-01T00:00:00Z", Read(tmp, "a.md"));
        Assert.DoesNotContain("generated", Read(tmp, "b.md"));
    }

    /// <summary>The tier okf audit reads moves as a direct consequence.</summary>
    [Fact]
    public void The_trust_tier_moves_after_a_stamp()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var writer = WriterOver(tmp);

        Assert.Equal(TrustTier.Unverified, Bundle.Load(tmp.Path).Concepts[0].Document.Frontmatter.TrustTier);

        writer.RecordVerifications(["metrics/dau"], "process:nightly");
        Assert.Equal(TrustTier.MachineConfirmed, Bundle.Load(tmp.Path).Concepts[0].Document.Frontmatter.TrustTier);

        writer.RecordVerifications(["metrics/dau"], "human:ada");
        Assert.Equal(TrustTier.HumanReviewed, Bundle.Load(tmp.Path).Concepts[0].Document.Frontmatter.TrustTier);
    }

    /// <summary>
    /// The C7 fix, proven at the writer level (the edit's own tests,
    /// <c>FrontmatterEditTests</c>, never touch <c>RecordVerifications</c> or a real bundle file):
    /// a CRLF document with a column-0 comment, a folded <c>description: &gt;</c>
    /// scalar, and a flow-style <c>tags: [a, b]</c> list is stamped, and the
    /// on-disk result differs from the original by ONLY the <c>verified:</c>
    /// lines — every CRLF ending, the comment, and the folded/flow spellings
    /// survive. Asserted by stripping the <c>verified:</c> block out of both
    /// texts and comparing what remains byte-for-byte, which a substring
    /// assertion on the stamp alone would not catch (it would miss e.g. a
    /// silently normalized CRLF elsewhere in the file).
    /// </summary>
    [Fact]
    public void Only_the_verified_lines_change_on_disk_everything_else_is_byte_identical()
    {
        using var tmp = new TempDir();
        const string before =
            "---\r\n"
            + "type: Metric\r\n"
            + "title: Daily Active Users\r\n"
            + "# reviewed quarterly\r\n"
            + "description: >\r\n"
            + "  Daily\r\n"
            + "  active users.\r\n"
            + "tags: [engagement, kpi]\r\n"
            + "---\r\n"
            + "\r\n"
            + "# Body\r\n";
        tmp.Write("metrics/dau.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");
        Assert.True(outcome.Recorded);

        var after = Read(tmp, "metrics/dau.md");

        // The stamped fields, checked structurally.
        var stamp = Assert.Single(OkfDocument.Parse(after).Frontmatter.Verified);
        Assert.Equal("human:ada", stamp.By!.Value.Raw);
        Assert.Equal("2026-08-28T09:14:00Z", stamp.At);

        // Every other byte, checked by removing the `verified:` lines from
        // both texts and comparing what remains. The stamp was appended
        // (no `verified:` key existed before), so the CRLF-joined lines
        // added are exactly these three.
        var verifiedBlockCrlf = "verified:\r\n  -\r\n    by: human:ada\r\n    at: 2026-08-28T09:14:00Z\r\n";
        Assert.Contains(verifiedBlockCrlf, after);
        Assert.Equal(before, after.Replace(verifiedBlockCrlf, string.Empty));
    }

    /// <summary>
    /// Two verifications of the same concept must not lose a stamp: the read,
    /// the transform and the write all happen inside one hold of the writer's
    /// bundle lock.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Concurrent_verifications_of_one_concept_both_land(bool separateWriters)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", Fm + "---\n\nbody\n");
        var writer = WriterOver(tmp);
        var otherWriter = separateWriters ? WriterOver(tmp) : writer;

        Parallel.Invoke(
            () =>
            {
                var result = writer.RecordVerifications(["metrics/dau"], "human:ada");
                Assert.True(result.Recorded, result.Message);
            },
            () =>
            {
                var result = otherWriter.RecordVerifications(["metrics/dau"], "process:nightly");
                Assert.True(result.Recorded, result.Message);
            });

        var stamps = OkfDocument.Parse(Read(tmp, "metrics/dau.md")).Frontmatter.Verified;
        Assert.Equal(2, stamps.Count);
        Assert.Contains(stamps, stamp => stamp.By?.Raw == "human:ada");
        Assert.Contains(stamps, stamp => stamp.By?.Raw == "process:nightly");
    }

    /// <summary>
    /// #131: hold a cooperating writer's lock while its file is mid-write.
    /// The other writer must wait before reading, including in the standalone
    /// preflight used by CLI/agent callers. Exercise both a sharing violation
    /// and readable, incomplete YAML, without relying on a lucky scheduling race.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Verification_reads_wait_for_an_in_progress_write(bool preflightOnly, bool exclusiveHandle)
    {
        using var tmp = new TempDir();
        const string before = Fm + "---\n\nbody\n";
        tmp.Write("metrics/dau.md", before);
        var writer = WriterOver(tmp);
        var otherWriter = WriterOver(tmp);
        var path = Path.Combine(tmp.Path, "metrics/dau.md");
        string? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                if (preflightOnly)
                {
                    failure = otherWriter.CheckVerificationTargets(["metrics/dau"])?.ToString();
                }
                else
                {
                    var result = otherWriter.RecordVerifications(["metrics/dau"], "process:nightly");
                    if (!result.Recorded)
                    {
                        failure = result.Message;
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex.ToString();
            }
        })
        { IsBackground = true };

        var settled = false;
        try
        {
            using (writer.EnterWriteLock())
            {
                File.WriteAllText(path, "---\ntype: [\n");
                // Close the handle in the partial-YAML case: ReadAllBytes's
                // FileShare.Read otherwise refuses even a shared writer handle
                // on Windows, masking the parse failure we want to exercise.
                using (exclusiveHandle ? new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None) : null)
                {
                    worker.Start();
                    // A dedicated thread has no other managed wait in this call:
                    // it either blocks on the bundle monitor or returns a refusal.
                    // The timeout is a deadlock guard, not an ordering delay.
                    settled = SpinWait.SpinUntil(
                        () => (worker.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0,
                        TimeSpan.FromSeconds(10));
                }

                File.WriteAllText(path, before);
            }

            // Not under the lease: it is not re-entrant (#152). The worker, released with the
            // lease, and this call serialize on the bundle's lock in either order.
            var first = writer.RecordVerifications(["metrics/dau"], "human:ada");
            Assert.True(first.Recorded, first.Message);
        }
        finally
        {
            if ((worker.ThreadState & ThreadState.Unstarted) == 0)
            {
                Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "The verification worker did not finish.");
            }
        }

        Assert.True(settled, "The verification worker neither waited nor completed.");
        Assert.True(failure is null, failure);
        var stamps = OkfDocument.Parse(Read(tmp, "metrics/dau.md")).Frontmatter.Verified;
        Assert.Equal(preflightOnly ? 1 : 2, stamps.Count);
        Assert.Contains(stamps, stamp => stamp.By?.Raw == "human:ada");
        if (!preflightOnly)
        {
            Assert.Contains(stamps, stamp => stamp.By?.Raw == "process:nightly");
        }
    }

    // --- End-to-end regression coverage for the review round (#C7-1..4) ----
    // FrontmatterEditTests covers the text edit in isolation; these prove the
    // shapes the interim block edit got wrong through the real writer --
    // UpsertStamp's merge semantics, the edit's read-back check, and the actual
    // file on disk -- which is the only way to see whether the edit still adds
    // up to a correct end-to-end stamp.

    /// <summary>
    /// Finding #C7-3: a document that is otherwise all-LF but has ONE CRLF
    /// line in the BODY must keep that one CRLF exactly where it was --
    /// compared as bytes, since <c>OkfDocument.Parse</c> strips '\r' on read
    /// and could never see a regression here.
    /// </summary>
    [Fact]
    public void A_single_CRLF_body_line_in_an_LF_document_is_not_normalized()
    {
        using var tmp = new TempDir();
        const string before = "---\ntype: Metric\ntitle: Daily Active Users\n---\n\nbody line1\r\nline2\n";
        tmp.Write("metrics/dau.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Equal(
            "---\ntype: Metric\ntitle: Daily Active Users\nverified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n---\n\nbody line1\r\nline2\n",
            Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// Finding #C7-3, the other direction: a document that is otherwise
    /// all-LF but has ONE CRLF frontmatter line (not the one being edited)
    /// must keep it, compared as bytes. The inserted stamp lines take the line
    /// break of the line before them (design §6.5, point 5), here that CRLF;
    /// the interim edit used to write them with LF.
    /// </summary>
    [Fact]
    public void A_single_CRLF_frontmatter_line_in_an_LF_document_is_not_normalized()
    {
        using var tmp = new TempDir();
        const string before = "---\ntype: Metric\ntitle: Daily Active Users\r\n---\n\nbody\n";
        tmp.Write("metrics/dau.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Equal(
            "---\ntype: Metric\ntitle: Daily Active Users\r\nverified:\r\n  -\r\n    by: human:ada\r\n    at: 2026-08-28T09:14:00Z\r\n---\n\nbody\n",
            Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// Finding #C7-2 / #C7-A, revisited by H3 (§4): a <c>---</c> line indented
    /// inside a <c>verified: |</c> block scalar used to be taken by
    /// <see cref="OkfDocument.Parse"/> as the closing fence, and the edit refused
    /// to work against that misread boundary. An indented <c>---</c> is block
    /// content now: the frontmatter is <c>type</c>, a (malformed, scalar)
    /// <c>verified</c> and <c>title</c>, with the real fence after <c>title</c>.
    /// The malformed scalar is replaced by a one-entry sequence, which is
    /// <c>UpsertStamp</c>'s documented handling of a non-sequence <c>verified</c>,
    /// and every other byte is kept.
    /// </summary>
    [Fact]
    public void A_dash_line_inside_a_verified_block_scalar_is_content_and_the_scalar_is_replaced()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\ntype: M\nverified: |\n  ---\ntitle: T\n---\nBody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Equal(
            "---\ntype: M\nverified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\ntitle: T\n---\nBody\n",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// The spaced verified key is edited, never shadowed by a duplicate key.
    /// Appending to its flow list emits the list in block form, retaining both events.
    /// </summary>
    [Fact]
    public void A_space_before_the_colon_key_is_replaced_not_duplicated_end_to_end()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/x.md",
            "---\ntype: M\nverified : [{by: human:ada, at: 2025-01-01T00:00:00Z}]\ntitle: T\n---\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Null(outcome.Records.Single().ReplacedAt);
        var after = Read(tmp, "metrics/x.md");
        Assert.Equal(
            "---\ntype: M\nverified :\n  -\n    by: human:ada\n    at: 2025-01-01T00:00:00Z\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\ntitle: T\n---\nbody\n",
            after);
        // Belt and braces on the exact corruption the finding described: only
        // ONE `verified` key, containing both historical and new events.
        Assert.Equal(2, OkfDocument.Parse(after).Frontmatter.Verified.Count);
    }

    /// <summary>
    /// Finding #C7-2 / #C7-A, revisited by H3 (§4): an indented <c>---</c> is no
    /// longer a fence. Inside a block sequence, where it cannot start an entry, it
    /// breaks the YAML grammar, so the concept is refused as unparseable before any
    /// edit, and the file is untouched. Before H3 the line was taken as the closing
    /// fence and the edit refused it as indented. Porting rule (ii): the YAML 1.2
    /// reader names the grammar error (it used to be an indented-fence error).
    /// </summary>
    [Fact]
    public void A_dash_line_indented_inside_a_verified_sequence_is_refused_as_unparseable()
    {
        using var tmp = new TempDir();
        const string before = "---\ntype: M\nverified:\n  - {by: human:ada, at: 2025-01-01T00:00:00Z}\n  ---\ntags: [x]\n---\nBody\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Contains("could not be parsed", outcome.Message);
        Assert.Contains("YAML error at line 4: expected ':' after a mapping key on the same line", outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Finding #C7-A's "x04" shape, revisited by H3 (§4). Before H3,
    /// <see cref="OkfDocument.Parse"/> took the indented <c>---</c> inside
    /// <c>description: |</c> as the closing fence, which pushed the genuine
    /// <c>verified: [bob]</c> entry into the body where no edit could see it; the
    /// edit refused rather than orphan bob's stamp. An indented <c>---</c> is block
    /// content now, so bob's entry is part of the frontmatter and the stamp merges
    /// into it: bob is kept as written, ada is appended, and <c>description</c> keeps its
    /// <c>---</c> line. The fixture gained <c>type: M</c> so the concept is
    /// eligible under §3.2 and the merge can be observed (without it, the concept is now
    /// refused as having no <c>type</c>, which proves nothing about the fence).
    /// </summary>
    [Fact]
    public void A_verified_entry_after_a_dash_line_in_a_block_scalar_is_merged_not_orphaned()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/x04.md",
            "---\ntype: M\ndescription: |\n  Intro\n  ---\n  Details\nverified:\n  - {by: human:bob, at: 2025-01-01T00:00:00Z}\ntitle: T\n---\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x04"], "human:ada");

        Assert.True(outcome.Recorded);
        var after = Read(tmp, "metrics/x04.md");
        Assert.Equal(
            "---\ntype: M\ndescription: |\n  Intro\n  ---\n  Details\nverified:\n  - {by: human:bob, at: 2025-01-01T00:00:00Z}\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\ntitle: T\n---\n",
            after);
        var reparsed = OkfDocument.Parse(after);
        Assert.Equal("Intro\n---\nDetails\n", reparsed.Frontmatter.Description);
        Assert.Equal(2, reparsed.Frontmatter.Verified.Count);
    }

    /// <summary>
    /// H3 review I1: the parser and the edit (the interim <c>FrontmatterBlockEdit</c>,
    /// now <c>FrontmatterEdit</c>, which reads with the parser) agree on indented
    /// <c>---</c> lines. With the line inside a block scalar, before or after
    /// <c>verified</c>, under each line ending, the stamp lands. Only <c>verified</c>
    /// changes, and the block keeps its <c>---</c>. With a line that breaks the YAML
    /// grammar, the concept is refused before any edit and the file is untouched.
    ///
    /// Ported to the YAML 1.2 reader: the second and third rows closed the block
    /// with <c>---</c> followed by a tab or spaces, no longer a fence (OKF v0.3 §4,
    /// porting rule (iii)): they are refused as unterminated, the message naming the
    /// blank fence line. The fourth row is valid YAML 1.2, <c>description</c> being
    /// <c>"one ---"</c> (porting rule (i)), and is stamped. The fifth stays refused,
    /// by the grammar (porting rule (ii)).
    /// </summary>
    [Theory]
    [InlineData("---\ntype: M\ndescription: |\n  one\n  ---\n  two\nverified:\n- {by: human:bob, at: 2025-01-01T00:00:00Z}\n---\nbody\n", null)]
    [InlineData("---\ntype: M\nverified:\n  - {by: human:bob, at: 2025-01-01T00:00:00Z}\ndescription: >\n  one\n  ---\n---\t\nbody\n", "Unterminated YAML frontmatter block (file line 8 is `---` followed by spaces or tabs, which does not close the frontmatter)")]
    [InlineData("---\r\ntype: M\r\ndescription: |\r\n  one\r\n  ---\r\nverified: [{by: human:bob, at: 2025-01-01T00:00:00Z}]\r\n---  \r\nbody\r\n", "Unterminated YAML frontmatter block (file line 7 is `---` followed by spaces or tabs, which does not close the frontmatter)")]
    [InlineData("---\ntype: M\ndescription: one\n  ---\nverified: [{by: human:bob, at: 2025-01-01T00:00:00Z}]\n---\nbody\n", null)]
    [InlineData("---\ntype: M\nverified:\n  - {by: human:bob, at: 2025-01-01T00:00:00Z}\n ---\n\n# Heading\n\n---\nbody\n", "YAML error at line 4: expected a mapping key")]
    public void Parser_and_block_edit_agree_on_indented_dash_lines(string before, string? refusal)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        var after = Read(tmp, "metrics/x.md");
        if (refusal is not null)
        {
            Assert.False(outcome.Recorded);
            Assert.Contains("could not be parsed", outcome.Message);
            Assert.Contains(refusal, outcome.Message);
            Assert.Equal(before, after);
            return;
        }

        Assert.True(outcome.Recorded, outcome.Message);
        var original = OkfDocument.Parse(before);
        var reparsed = OkfDocument.Parse(after);
        Assert.Equal(original.Body, reparsed.Body);
        Assert.Equal(original.Frontmatter.Description, reparsed.Frontmatter.Description);
        Assert.Contains("---", reparsed.Frontmatter.Description);
        Assert.Equal(new[] { "human:bob", "human:ada" }, reparsed.Frontmatter.Verified.Select(v => v.By!.Value.Raw).ToArray());
        Assert.Equal(original.Frontmatter.AsMapping().Keys, reparsed.Frontmatter.AsMapping().Keys);
    }

    /// <summary>
    /// Finding #C7-4: YAML's indentless block-sequence form must be absorbed
    /// into the block, not mistaken for the next top-level key -- proven
    /// end-to-end (a merge that both keeps the untouched <c>process:nightly</c>-
    /// style entry AND appends the new one, through a real write). With the
    /// targeted edit, bob's entry keeps its bytes and ada's is inserted after
    /// it at the list's own column 0.
    /// </summary>
    [Fact]
    public void An_indentless_sequence_is_stampable_end_to_end()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/x.md",
            "---\ntype: M\nverified:\n- by: human:bob\n  at: 2025-01-01T00:00:00Z\ntitle: T\n---\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded);
        Assert.Null(outcome.Records.Single().ReplacedAt);
        Assert.Equal(
            "---\ntype: M\nverified:\n- by: human:bob\n  at: 2025-01-01T00:00:00Z\n-\n  by: human:ada\n  at: 2026-08-28T09:14:00Z\ntitle: T\n---\nbody\n",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Minor finding #9: a pathologically deep value under an UNRELATED key
    /// (<see cref="DeepYamlDocument"/>, nested at the YAML reader's limit) is
    /// stampable -- <c>RecordVerifications</c> never hands it to the emitter
    /// -- and survives completely byte-identical.
    /// </summary>
    [Fact]
    public void A_deep_value_under_an_unrelated_key_is_stampable_and_survives_byte_identical()
    {
        using var tmp = new TempDir();
        var before = DeepYamlDocument.Text(key: "deep");
        tmp.Write("metrics/deep.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/deep"], "human:ada");

        Assert.True(outcome.Recorded);
        var insertPoint = before.LastIndexOf("---\n\nbody\n", StringComparison.Ordinal);
        Assert.True(insertPoint > 0);
        Assert.Equal(
            before[..insertPoint] + "verified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n---\n\nbody\n",
            Read(tmp, "metrics/deep.md"));
    }

    /// <summary>
    /// A clean refusal with NOTHING WRITTEN for a hostile shape (round-2
    /// review's "k16"): a NO-BREAK SPACE (U+00A0) sitting on its own line
    /// between two <c>verified</c> sequence entries. The old parser's
    /// blank-line check (<c>string.TrimStart()</c>) treated U+00A0 as
    /// whitespace and skipped it, while <c>FrontmatterBlockEdit</c>'s own
    /// continuation scan stopped at it, so the edit was refused by the
    /// round-trip check. The YAML 1.2 reader does not take U+00A0 for white
    /// space: the line is a plain scalar at column 0 and the document is
    /// refused as unparseable before any edit. Either way, an independent
    /// hostile input that must never corrupt the file.
    /// </summary>
    [Fact]
    public void A_no_break_space_line_inside_the_verified_sequence_is_refused_not_corrupted()
    {
        using var tmp = new TempDir();
        var nbsp = char.ConvertFromUtf32(0x00A0);
        var before = "---\ntype: M\nverified:\n  - {by: human:bob, at: 2025-01-01T00:00:00Z}\n" + nbsp
            + "\n  - {by: human:carol, at: 2025-02-02T00:00:00Z}\ntitle: T\n---\nbody\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        // Porting rule (iii): the old parser skipped the NBSP line as blank. YAML
        // 1.2 does not (NBSP is not white space, YAML 1.2.2 rule 33): the line is
        // a plain scalar at column 0, so the document is refused before any edit.
        Assert.False(outcome.Recorded);
        Assert.Contains("could not be parsed", outcome.Message);
        Assert.Contains("YAML error at line 4: expected ':' after a mapping key on the same line", outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Same shape as the NBSP test above, with a FORM FEED (U+000C) line
    /// instead (round-2 review's "x09"). The old parser skipped it as blank;
    /// YAML 1.2 does not allow the character at all, so the document is refused
    /// as unparseable before any edit. Kept for the same reason: an independent
    /// hostile input that must end in a clean refusal, whichever check catches it.
    /// </summary>
    [Fact]
    public void A_form_feed_line_inside_the_verified_sequence_is_refused_not_corrupted()
    {
        using var tmp = new TempDir();
        var formFeed = char.ConvertFromUtf32(0x000C);
        var before = "---\ntype: M\nverified:\n  - {by: human:bob, at: 2025-01-01T00:00:00Z}\n" + formFeed
            + "\n  - {by: human:carol, at: 2025-02-02T00:00:00Z}\ntitle: T\n---\nbody\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        // Porting rule (iii): a form feed is not printable in YAML 1.2 (rule 1),
        // so the document is refused before any edit.
        Assert.False(outcome.Recorded);
        Assert.Contains("could not be parsed", outcome.Message);
        Assert.Contains("YAML error at line 4: non-printable character", outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Task 6 review, fix round 1, then the targeted edit: two valid YAML 1.2 shapes the interim
    /// textual edit refused because its text did not read back, and that the engine stamps. A
    /// <c>...</c> end marker before the closing fence: the stamp is inserted after the last entry,
    /// before the marker, and the marker stays. An anchored <c>verified</c> that an alias elsewhere
    /// uses: the anchor ties the stamps to <c>other</c>, so the whole frontmatter is emitted again
    /// (design §6.5, point 4), each value kept and the alias written out as the value it stood for;
    /// the body keeps its bytes. The concepts around it in the batch are stamped too.
    /// </summary>
    [Theory]
    [InlineData(
        "---\ntype: M\ntitle: T\n...\n---\nbody\n",
        "---\ntype: M\ntitle: T\nverified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n...\n---\nbody\n")]
    [InlineData(
        "---\ntype: M\nverified: &v [{by: human:bob, at: 2025-01-01T00:00:00Z}]\nother: *v\n---\nbody\n",
        "---\ntype: M\nverified:\n  -\n    by: human:bob\n    at: 2025-01-01T00:00:00Z\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\nother:\n  -\n    by: human:bob\n    at: 2025-01-01T00:00:00Z\n---\nbody\n")]
    public void An_end_marker_or_an_anchored_verified_is_stamped(string content, string expected)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/a.md", Fm + "---\n\nbody\n");
        tmp.Write("metrics/x.md", content);
        tmp.Write("metrics/c.md", Fm + "---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/a", "metrics/x", "metrics/c"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(["metrics/a", "metrics/x", "metrics/c"], outcome.Records.Select(r => r.ConceptId));
        Assert.Equal(expected, Read(tmp, "metrics/x.md"));
        const string stampedNeighbour = Fm + "verified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n---\n\nbody\n";
        Assert.Equal(stampedNeighbour, Read(tmp, "metrics/a.md"));
        Assert.Equal(stampedNeighbour, Read(tmp, "metrics/c.md"));
    }

    /// <summary>
    /// Ruling R4: a concept whose lines end with a lone CR has a frontmatter now
    /// (design §6.3). <c>okf verify</c> stamps it in place, every other line and
    /// its CR kept, instead of failing on a file it can read.
    /// </summary>
    [Fact]
    public void A_cr_only_concept_is_stamped_in_place()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\rtype: M\rtitle: T\r---\r\rbody\r");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(
            "---\rtype: M\rtitle: T\rverified:\r  -\r    by: human:ada\r    at: 2026-08-28T09:14:00Z\r---\r\rbody\r",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Round-3 finding: <c>verified:\n  - by: human:bob\n</c>, then a lone
    /// NO-BREAK-SPACE line, then an indented continuation <c>    note: x</c>,
    /// then <c>title: T</c>. The old parser skipped the NBSP line as blank and
    /// folded <c>note: x</c> into bob's item, while <c>FrontmatterBlockEdit</c>
    /// stopped at it and left <c>note: x</c> to fold into the new stamp: the
    /// stamp count matched (2 == 2), so only full structural equality refused
    /// the edit, with the located "verified block" message. This test was the
    /// proof that the count check had to go.
    ///
    /// Porting rule (iii): YAML 1.2 does not take U+00A0 for white space, so the
    /// NBSP line is a plain scalar at column 0 and the document is refused as
    /// unparseable before any edit, with nothing written. The input no longer
    /// reaches any edit, so this test no longer discriminates full equality from
    /// a count: <see cref="A_stamp_leaves_the_whole_document_as_intended"/> does.
    /// </summary>
    [Fact]
    public void A_stray_indented_line_after_a_no_break_space_line_is_refused_as_unparseable()
    {
        using var tmp = new TempDir();
        var nbsp = char.ConvertFromUtf32(0x00A0);
        const string note = "    note: x\n";
        var before = "---\ntype: M\nverified:\n  - by: human:bob\n" + nbsp + "\n" + note + "title: T\n---\nbody\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal(
            "Error: concept \"metrics/x\" could not be parsed as a valid OKF document: Invalid YAML in frontmatter: YAML error at line 4: expected ':' after a mapping key on the same line.",
            outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/x.md"));
    }

    // ---- the targeted edit (design §6.5): only the stamp changes ---------------

    /// <summary>Document A of the targeted-edit corpus (<c>FrontmatterEditTests</c>): comments, quotes, a flow list and flow stamps.</summary>
    private const string DocumentA =
        "---\n"
        + "# header\n"
        + "type: Metric   # kind\n"
        + "title: 'DAU'\n"
        + "tags: [a, b]\n"
        + "verified:\n"
        + "  - { by: process:nightly, at: 2026-07-02T00:00:00Z }\n"
        + "  - { by: human:ada, at: 2026-07-01T00:00:00Z }\n"
        + "---\n"
        + "\n"
        + "Body.\n";

    private const string AdaLineOfA = "  - { by: human:ada, at: 2026-07-01T00:00:00Z }\n";

    /// <summary>
    /// OKF v0.3 §5.3: appending for the same actor preserves every historical byte,
    /// including the old date, comments, quotes and flow mappings.
    /// </summary>
    [Fact]
    public void A_stamp_appends_without_touching_historical_scalars()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", DocumentA);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:ada", "2026-08-28T09:14:00Z");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Null(outcome.Records.Single().ReplacedAt);
        Assert.Equal(DocumentA.Replace(AdaLineOfA, AdaLineOfA + "  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n"), Read(tmp, "metrics/dau.md"));
    }

    /// <summary>A new actor's stamp is one entry inserted after the last stamp, in the emitter's form for a mapping in a sequence; nothing else moves.</summary>
    [Fact]
    public void A_new_actor_is_appended_after_the_last_stamp()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", DocumentA);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/dau"], "human:bob", "2026-09-01T00:00:00Z");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Null(outcome.Records.Single().ReplacedAt);
        Assert.Equal(
            DocumentA.Replace(AdaLineOfA, AdaLineOfA + "  -\n    by: human:bob\n    at: 2026-09-01T00:00:00Z\n"),
            Read(tmp, "metrics/dau.md"));
    }

    /// <summary>
    /// Design §6.5 point 7 and §7: the result is compared with NaN equal to NaN, so a concept
    /// holding <c>.nan</c> is stamped. Until the targeted edit, every verify of such a concept was
    /// refused, the comparison never confirming any edit.
    /// </summary>
    [Fact]
    public void A_concept_holding_nan_can_be_verified()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\ntype: M\nthreshold: .nan\n---\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(
            "---\ntype: M\nthreshold: .nan\nverified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n---\nbody\n",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Moved from the deleted <c>FrontmatterBlockEditTests</c>: a CRLF file with a comment line, a
    /// folded scalar and a flow list keeps every byte, CRLF included; the new stamp is inserted
    /// after the last one, with the CRLF of the line before it (design §6.5, point 5).
    /// </summary>
    [Fact]
    public void A_crlf_file_keeps_every_byte_but_the_new_stamp()
    {
        using var tmp = new TempDir();
        const string before = "---\r\ntype: Metric\r\n# reviewed quarterly\r\ndescription: >\r\n  Daily\r\n  users.\r\nverified:\r\n  - by: human:bob\r\n    at: 2025-01-01T00:00:00Z\r\ntags: [a, b]\r\n---\r\n# Body\r\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(
            before.Replace(
                "    at: 2025-01-01T00:00:00Z\r\n",
                "    at: 2025-01-01T00:00:00Z\r\n  -\r\n    by: human:ada\r\n    at: 2026-08-28T09:14:00Z\r\n"),
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Two calls at the same instant are two events. Their identical values are
    /// retained independently, with LF and CRLF bytes preserved outside the insertion.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: Metric\n# a comment\nverified:\n  - by: human:ada\n    at: 2026-07-01T00:00:00Z\ntags: [a, b]\n---\nbody\n")]
    [InlineData("---\r\ntype: Metric\r\n# a comment\r\nverified:\r\n  - by: human:ada\r\n    at: 2026-07-01T00:00:00Z\r\ntags: [a, b]\r\n---\r\nbody\r\n")]
    public void Restamping_with_the_same_value_appends_an_identical_event(string before)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada", "2026-07-01T00:00:00Z");

        Assert.True(outcome.Recorded, outcome.Message);
        var eol = before.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var appended = "  -" + eol + "    by: human:ada" + eol + "    at: 2026-07-01T00:00:00Z" + eol;
        Assert.Equal(before.Replace("tags:", appended + "tags:", StringComparison.Ordinal), Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Moved from the deleted <c>FrontmatterBlockEditTests</c> (finding #C7-1): <c>verified</c>
    /// written with a space before the colon or quoted is the key <c>verified</c>, so the stamp
    /// goes into it, never into a second, shadowed key. The flow list gains an item, which a flow
    /// collection cannot take in place, so the entry's value is written again in block form; the
    /// key keeps its spelling.
    /// </summary>
    [Theory]
    [InlineData("verified :")]
    [InlineData("\"verified\":")]
    [InlineData("'verified':")]
    public void A_spaced_or_quoted_verified_key_is_the_key_stamped(string key)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\ntype: Metric\n" + key + " [{by: human:bob, at: 2025-01-01T00:00:00Z}]\ntitle: T\n---\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var after = Read(tmp, "metrics/x.md");
        Assert.Equal(
            "---\ntype: Metric\n" + key + "\n  -\n    by: human:bob\n    at: 2025-01-01T00:00:00Z\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\ntitle: T\n---\n",
            after);
        Assert.Equal(2, OkfDocument.Parse(after).Frontmatter.Verified.Count);
    }

    /// <summary>Moved from the deleted <c>FrontmatterBlockEditTests</c>: a key that merely starts with <c>verified</c> is another key, left as it is.</summary>
    [Fact]
    public void A_key_that_starts_with_verified_is_another_key()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\nverified_by_policy: x\ntype: Metric\n---\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(
            "---\nverified_by_policy: x\ntype: Metric\nverified:\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n---\n",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Moved from the deleted <c>FrontmatterBlockEditTests</c>: a closing fence that ends the file
    /// without a line break stays so; the inserted lines take the line break of the line before
    /// them, LF or CRLF.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_closing_fence_that_ends_the_file_stays_without_a_line_break(string eol)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---" + eol + "type: Metric" + eol + "---");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(
            "---" + eol + "type: Metric" + eol + "verified:" + eol + "  -" + eol + "    by: human:ada" + eol + "    at: 2026-08-28T09:14:00Z" + eol + "---",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// Moved from the deleted <c>FrontmatterBlockEditTests</c> (ruling R4): in a file whose lines
    /// end with a lone CR, a flow <c>verified</c> that gains an item is written again in block
    /// form with the CR of its line; every other line keeps its CR.
    /// </summary>
    [Fact]
    public void A_cr_only_concept_has_its_flow_stamps_rewritten_with_its_own_line_breaks()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\rtype: Metric\rverified: [{by: human:bob, at: 2025-01-01T00:00:00Z}]\rtitle: T\r---\rbody\r");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var after = Read(tmp, "metrics/x.md");
        Assert.Equal(
            "---\rtype: Metric\rverified:\r  -\r    by: human:bob\r    at: 2025-01-01T00:00:00Z\r  -\r    by: human:ada\r    at: 2026-08-28T09:14:00Z\rtitle: T\r---\rbody\r",
            after);
        Assert.Equal("T", OkfDocument.Parse(after).Frontmatter.Title);
    }

    /// <summary>
    /// Moved from the deleted <c>FrontmatterBlockEditTests</c>: a blank line after the last stamp
    /// is not part of it and stays after the new one.
    /// </summary>
    [Fact]
    public void A_blank_line_after_the_last_stamp_stays_after_the_new_one()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", "---\ntype: M\nverified:\n  - by: human:bob\n    at: 2025-01-01T00:00:00Z\n\ntitle: T\n---\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(
            "---\ntype: M\nverified:\n  - by: human:bob\n    at: 2025-01-01T00:00:00Z\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n\ntitle: T\n---\nbody\n",
            Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// The one exception the interim edit documented is gone: a comment line inside the
    /// <c>verified</c> block belongs to no stamp (design §6.5, point 3), so it stays where it is
    /// when a stamp beside it is replaced or one is added.
    /// </summary>
    [Fact]
    public void A_comment_line_inside_the_verified_block_is_kept()
    {
        using var tmp = new TempDir();
        const string before = "---\ntype: M\nverified:\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\n# bob reviewed the SQL\n  - { by: human:ada, at: 2025-02-02T00:00:00Z }\ntitle: T\n---\nbody\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        Assert.Equal(before.Replace("title: T", "  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\ntitle: T"), Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// RecordVerifications still refuses a concept with no frontmatter block, with the message it
    /// gave before the targeted edit, and writes nothing: the engine would emit a whole new
    /// document there (no base, design §6.5), which only <c>WriteConcept</c> may do. A first line
    /// that only looks like a fence (indented, or followed by a space) opens no frontmatter (§4).
    /// </summary>
    [Theory]
    [InlineData("# just a body\n")]
    [InlineData("  ---\ntype: Metric\n---\n")]
    [InlineData("--- \ntype: Metric\ntitle: T\n---\nbody\n")]
    public void A_concept_without_a_frontmatter_block_is_refused_and_nothing_is_written(string content)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/a.md", Fm + "---\n\nbody\n");
        tmp.Write("metrics/x.md", content);
        var before = new[] { "a", "x" }.Select(id => Read(tmp, $"metrics/{id}.md")).ToArray();

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/a", "metrics/x"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Empty(outcome.Records);
        Assert.Equal("Error: document has no frontmatter fence to edit", outcome.Message);
        Assert.Equal(before, new[] { "a", "x" }.Select(id => Read(tmp, $"metrics/{id}.md")).ToArray());
    }

    /// <summary>
    /// Moved from the deleted <c>FrontmatterBlockEditTests</c> (finding #C7-1's worse case): a
    /// quoted and a plain <c>verified</c> in one mapping are the same key twice, which the reader
    /// refuses (design §5, decision 2); the concept is refused before any edit.
    /// </summary>
    [Fact]
    public void A_quoted_and_a_plain_verified_key_are_a_duplicate_and_refused()
    {
        using var tmp = new TempDir();
        const string before = "---\ntype: Metric\n\"verified\": [{by: human:ada, at: 2025-01-01T00:00:00Z}]\nverified: [{by: human:bob, at: 2025-02-02T00:00:00Z}]\ntitle: T\n---\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Equal(
            "Error: concept \"metrics/x\" could not be parsed as a valid OKF document: Invalid YAML in frontmatter: YAML error at line 3: duplicate mapping key \"verified\" (first at line 2).",
            outcome.Message);
        Assert.Equal(before, Read(tmp, "metrics/x.md"));
    }

    /// <summary>
    /// A count of stamps is not enough: what RecordVerifications writes must read back as the
    /// WHOLE intended document. The engine re-reads every candidate against the whole expected
    /// document (design §6.5, point 7), but that check is only as good as the wanted document the
    /// writer hands it; this test pins the writer's side, end to end. For each shape, the intended
    /// document is computed here, independently of the writer: the file's own frontmatter with
    /// only <c>verified</c> extended by one event (a bare mapping made the first item;
    /// the list's tag and every historical entry kept), every other key with
    /// its value and in the file's order, and the body. The file on disk must read back as exactly
    /// that, and every byte after the closing fence must be the input's.
    ///
    /// The shapes are those where a wrong edit could keep the stamp count right while changing
    /// something else: an alias of <c>verified</c> elsewhere, a <c>...</c> marker, a comment line
    /// or an indentless list in the block, a keep-chomped scalar or a nested value beside it, a
    /// duplicate actor, a stamp carrying an extra key, a flow root, an explicit key, mixed line
    /// breaks, a NaN beside a tagged key.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: M\nverified: &v [{by: human:ada, at: 2025-01-01T00:00:00Z}]\nother: *v\n---\nbody\n")]
    [InlineData("---\ntype: M\nlist: &l [1, 2]\nverified:\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\ncopy: *l\n---\nbody\n")]
    [InlineData("---\ntype: M\ntitle: T\n...\n---\nbody\n")]
    [InlineData("---\ntype: M\nverified:\n# a note\n  - { by: human:ada, at: 2025-01-01T00:00:00Z }\n  # another\ntitle: T\n---\nbody\n")]
    [InlineData("---\ntype: M\nverified:\n- by: human:bob\n  at: 2025-01-01T00:00:00Z\n- by: human:ada\n  at: 2025-01-02T00:00:00Z\ntitle: T\n---\nbody\n")]
    [InlineData("---\ntype: M\nnote: |+\n  kept\n\nverified:\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\nnested:\n  a:\n    - [1, {b: c}]\n---\nbody\n")]
    [InlineData("---\ntype: M\nverified:\n  - { by: human:ada, at: 2025-01-01T00:00:00Z }\n  - { by: human:ada, at: 2025-02-02T00:00:00Z }\n---\nbody\n")]
    [InlineData("---\ntype: M\nverified:\n  - by: human:ada\n    at: 2025-01-01T00:00:00Z\n    note: checked the SQL\n  - { by: process:nightly, at: 2025-01-02T00:00:00Z }\n---\nbody\n")]
    [InlineData("---\ntype: M\nverified: { by: process:nightly, at: 2025-01-01T00:00:00Z }\n---\nbody\n")]
    [InlineData("---\n{type: M, title: T, verified: [{by: human:bob, at: 2025-01-01T00:00:00Z}]}\n---\nbody\n")]
    [InlineData("---\ntype: M\n? verified\n: - { by: human:ada, at: 2025-01-01T00:00:00Z }\ntitle: T\n---\nbody\n")]
    [InlineData("---\r\ntype: M\ntitle: >\r\n  folded\n  text\r\nverified:\n  - { by: human:ada, at: 2025-01-01T00:00:00Z }\r\n---\r\n\r\nbody\r\nline\n")]
    [InlineData("---\ntype: M\nthreshold: .nan\n!x tagged: kept\nverified: !list\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\n---\nbody\n")]
    public void A_stamp_leaves_the_whole_document_as_intended(string before)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", before);
        var intended = IntendedAfterStamp(before, "human:ada", "2026-08-28T09:14:00Z");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var text = Read(tmp, "metrics/x.md");
        var after = OkfDocument.Parse(text);
        Assert.Equal(intended.Keys, after.Frontmatter.AsMapping().Keys);
        Assert.True(
            OKF4net.Yaml.YamlValue.EqualsTreatingNaNAsEqual(intended, after.Frontmatter.AsMapping()),
            $"wrote:\n{text}");
        Assert.Equal(OkfDocument.Parse(before).Body, after.Body);
        Assert.EndsWith(before[BodyStart(before)..], text, StringComparison.Ordinal);
    }

    /// <summary>The document a stamp by <paramref name="by"/> at <paramref name="at"/> is meant to give, computed from <paramref name="text"/> without the writer.</summary>
    private static OKF4net.Yaml.YamlMapping IntendedAfterStamp(string text, string by, string at)
    {
        var map = OkfDocument.Parse(text).Frontmatter.AsMapping();
        var existing = map.Get("verified");
        List<OKF4net.Yaml.YamlValue> items = existing switch
        {
            OKF4net.Yaml.YamlSequence sequence => [.. sequence.Items],
            OKF4net.Yaml.YamlMapping single => [single],
            _ => [],
        };
        var stamp = new OKF4net.Yaml.YamlMapping();
        stamp.Insert("by", by);
        stamp.Insert("at", at);
        items.Add(stamp);

        map.Insert("verified", new OKF4net.Yaml.YamlSequence(items) { Tag = (existing as OKF4net.Yaml.YamlSequence)?.Tag });
        return map;
    }

    /// <summary>The offset just after the closing fence's line break (or the end of the text), found by lines as the envelope finds it.</summary>
    private static int BodyStart(string text)
    {
        var offset = 0;
        var line = 0;
        while (offset < text.Length)
        {
            var end = offset;
            while (end < text.Length && text[end] is not ('\n' or '\r'))
            {
                end++;
            }

            var next = end < text.Length && text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? end + 2 : Math.Min(end + 1, text.Length);
            if (line > 0 && text[offset..end] == "---")
            {
                return next;
            }

            offset = next;
            line++;
        }

        return text.Length;
    }

    // ---- tags (design §6.2): a stamp never drops one ----------------------------

    /// <summary>
    /// The <c>verified</c> sequence is rebuilt, and keeps the tag the file's one carried. With
    /// the targeted edit, a block list keeps its <c>!x</c> where it is written (the new stamp is
    /// appended); a flow list that gains an
    /// item is written again in block form with the tag.
    /// </summary>
    [Theory]
    [InlineData(
        "verified: !x\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\n",
        "verified: !x\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n")]
    [InlineData(
        "verified: !x\n- { by: human:bob, at: 2025-01-01T00:00:00Z }\n",
        "verified: !x\n- { by: human:bob, at: 2025-01-01T00:00:00Z }\n-\n  by: human:ada\n  at: 2026-08-28T09:14:00Z\n")]
    [InlineData(
        "verified: !x [{ by: human:bob, at: 2025-01-01T00:00:00Z }]\n",
        "verified: !x\n  -\n    by: human:bob\n    at: 2025-01-01T00:00:00Z\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n")]
    [InlineData(
        "verified: !x\n  - { by: human:ada, at: 2025-01-01T00:00:00Z }\n",
        "verified: !x\n  - { by: human:ada, at: 2025-01-01T00:00:00Z }\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n")]
    public void A_tagged_verified_sequence_keeps_its_tag(string verified, string expected)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", Fm + verified + "other: kept\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var after = Read(tmp, "metrics/x.md");
        Assert.Equal(Fm + expected + "other: kept\n---\n\nbody\n", after);
        var document = OkfDocument.Parse(after);
        Assert.Equal("!x", document.Frontmatter.Get("verified")!.Tag);
        Assert.Contains(document.Frontmatter.Verified, s => s.By!.Value.Raw == "human:ada" && s.At == "2026-08-28T09:14:00Z");
    }

    /// <summary>
    /// A tagged bare mapping normalised into a list stays the same mapping, now the list's
    /// first item: its tag stays on it.
    /// </summary>
    [Fact]
    public void A_tagged_bare_stamp_keeps_its_tag_when_another_actor_is_added()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", Fm + "verified: !x { by: process:nightly, at: 2025-01-01T00:00:00Z }\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var verified = Assert.IsType<OKF4net.Yaml.YamlSequence>(OkfDocument.Parse(Read(tmp, "metrics/x.md")).Frontmatter.Get("verified"));
        Assert.Null(verified.Tag);
        Assert.Equal(2, verified.Items.Count);
        Assert.Equal("!x", verified.Items[0].Tag);
        Assert.Equal("process:nightly", verified.Items[0].AsMapping()!.Get("by")!.AsDisplayString());
        Assert.Null(verified.Items[1].Tag);
    }

    /// <summary>
    /// Task 8b review: a tagged stamp of ANOTHER actor is neither replaced nor discarded, so it
    /// blocks nothing: the stamp is recorded beside it, and it keeps its tag and its values.
    /// </summary>
    [Fact]
    public void A_tagged_stamp_of_another_actor_is_kept_and_the_stamp_recorded_beside_it()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", Fm + "verified:\n  - !x { by: human:bob, at: 2025-01-01T00:00:00Z }\nother: kept\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        // The tagged item stays as it is written; only the new stamp is added after it.
        var after = Read(tmp, "metrics/x.md");
        Assert.Equal(
            Fm + "verified:\n  - !x { by: human:bob, at: 2025-01-01T00:00:00Z }\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\nother: kept\n---\n\nbody\n",
            after);
        var verified = Assert.IsType<OKF4net.Yaml.YamlSequence>(OkfDocument.Parse(after).Frontmatter.Get("verified"));
        Assert.Equal(2, verified.Items.Count);
        Assert.Equal("!x", verified.Items[0].Tag);
        Assert.Equal("human:bob", verified.Items[0].AsMapping()!.Get("by")!.AsDisplayString());
        Assert.Null(verified.Items[1].Tag);
        Assert.Equal("human:ada", verified.Items[1].AsMapping()!.Get("by")!.AsDisplayString());
    }

    /// <summary>
    /// Appending leaves the old event and all its tags intact, even for the same actor.
    /// A bare mapping is normalized to the first list item; block entries keep their bytes.
    /// </summary>
    [Theory]
    [InlineData("verified:\n  - !x { by: human:ada, at: 2025-01-01T00:00:00Z }\n")]
    [InlineData("verified: !x { by: human:ada, at: 2025-01-01T00:00:00Z }\n")]
    [InlineData("verified:\n  - { by: !x human:ada, at: 2025-01-01T00:00:00Z }\n")]
    [InlineData("verified:\n  - { by: human:ada, at: !x 2025-01-01T00:00:00Z }\n")]
    [InlineData("verified:\n  - { by: human:ada, at: 2025-01-01T00:00:00Z, !x note: n }\n")]
    [InlineData("verified:\n  - { by: human:ada, at: 2025-01-01T00:00:00Z, note: [!x n] }\n")]
    public void A_tagged_historical_event_is_kept_when_the_same_actor_records_again(string verified)
    {
        using var tmp = new TempDir();
        var before = Fm + verified + "---\n\nbody\n";
        tmp.Write("metrics/x.md", before);
        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");
        Assert.True(outcome.Recorded, outcome.Message);
        var expected = IntendedAfterStamp(before, "human:ada", "2026-08-28T09:14:00Z");
        var after = OkfDocument.Parse(Read(tmp, "metrics/x.md"));
        Assert.True(OKF4net.Yaml.YamlValue.EqualsTreatingNaNAsEqual(expected, after.Frontmatter.AsMapping()));
        if (verified.StartsWith("verified:\n", StringComparison.Ordinal))
        {
            Assert.Contains(verified, Read(tmp, "metrics/x.md"), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("verified: !x 2025-01-01\n")]
    [InlineData("verified: !x\n")]
    public void A_stamp_that_would_drop_a_tag_is_refused_and_nothing_is_written(string verified)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/a.md", Fm + "---\n\nbody\n");
        tmp.Write("metrics/x.md", Fm + verified + "---\n\nbody\n");
        var before = new[] { "a", "x" }.Select(id => Read(tmp, $"metrics/{id}.md")).ToArray();

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/a", "metrics/x"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.Empty(outcome.Records);
        Assert.Equal(
            "Error: concept \"metrics/x\": the verified block could not be edited in place (the value the stamp would replace carries a YAML tag, which the new stamp would drop).",
            outcome.Message);
        Assert.Equal(before, new[] { "a", "x" }.Select(id => Read(tmp, $"metrics/{id}.md")).ToArray());
    }

    /// <summary>
    /// A tag only a <c>%TAG</c> directive can write is one the emitter refuses. Where the edit
    /// leaves that tag where it is written (a stamp appended to a block list), the stamp is
    /// recorded and the tag kept as written: the interim edit, which emitted the whole list
    /// again, refused this.
    /// </summary>
    [Fact]
    public void A_tag_only_a_directive_can_write_is_kept_where_it_is_written()
    {
        using var tmp = new TempDir();
        const string before = "---\n%TAG !e! foo\n--- # start\ntype: M\ntitle: T\nverified: !e!bar\n  - { by: human:bob, at: 2025-01-01T00:00:00Z }\n---\n\nbody\n";
        tmp.Write("metrics/x.md", before);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var after = Read(tmp, "metrics/x.md");
        Assert.Equal(
            before.Replace("2025-01-01T00:00:00Z }\n", "2025-01-01T00:00:00Z }\n  -\n    by: human:ada\n    at: 2026-08-28T09:14:00Z\n"),
            after);
        Assert.Equal("foobar", OkfDocument.Parse(after).Frontmatter.Get("verified")!.Tag);
    }

    /// <summary>
    /// Where the edit has to emit such a tag again (a flow list that gains an item is written
    /// again in block form), keeping it is impossible, so the refusal names the concept like the
    /// others and nothing is written.
    /// </summary>
    [Fact]
    public void A_tag_the_emitter_cannot_write_is_refused_naming_the_concept()
    {
        using var tmp = new TempDir();
        var before = "---\n%TAG !e! foo\n--- # start\ntype: M\ntitle: T\nverified: !e!bar [{ by: human:bob, at: 2025-01-01T00:00:00Z }]\n---\n\nbody\n";
        tmp.Write("metrics/x.md", before);
        Assert.Equal("foobar", OkfDocument.Parse(before).Frontmatter.Get("verified")!.Tag);

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.False(outcome.Recorded);
        Assert.StartsWith(
            "Error: concept \"metrics/x\": the verified block could not be edited in place (YAML emit error: tag foobar cannot be written",
            outcome.Message,
            StringComparison.Ordinal);
        Assert.Equal(before, Read(tmp, "metrics/x.md"));
    }

    /// <summary>A tagged <c>verified</c> key is another key (design §6.2): it is left as it is, beside the new one.</summary>
    [Fact]
    public void A_tagged_verified_key_is_left_alone()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/x.md", Fm + "!x verified: kept\n---\n\nbody\n");

        var outcome = WriterOver(tmp).RecordVerifications(["metrics/x"], "human:ada");

        Assert.True(outcome.Recorded, outcome.Message);
        var after = Read(tmp, "metrics/x.md");
        Assert.StartsWith(Fm + "!x verified: kept\nverified:\n", after, StringComparison.Ordinal);
        Assert.Single(OkfDocument.Parse(after).Frontmatter.Verified);
    }
}
