// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using Xunit;

namespace OKF4net.Tests;

/// <summary>
/// Tests for <see cref="FrontmatterBlockEdit.ReplaceTopLevelKey"/>: the
/// surgical block-replace primitive behind
/// <see cref="BundleConceptWriter.RecordVerifications"/>'s in-place
/// <c>verified</c> stamp (finding #11). Every test compares the WHOLE
/// document string, not a substring, because the point of this type is that
/// every byte outside the edited block survives untouched — a substring
/// assertion would miss a mangled line ending or a dropped comment elsewhere.
/// </summary>
public class FrontmatterBlockEditTests
{
    private const string Block = "verified:\n  - by: human:ada\n    at: 2026-07-01T00:00:00Z\n";

    [Fact]
    public void Replaces_an_existing_block_and_keeps_every_other_byte()
    {
        var doc = "---\r\ntype: Metric\r\n# reviewed quarterly\r\ndescription: >\r\n  Daily\r\n  users.\r\nverified:\r\n  - by: human:bob\r\n    at: 2025-01-01T00:00:00Z\r\ntags: [a, b]\r\n---\r\n# Body\r\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\r\ntype: Metric\r\n# reviewed quarterly\r\ndescription: >\r\n  Daily\r\n  users.\r\nverified:\r\n  - by: human:ada\r\n    at: 2026-07-01T00:00:00Z\r\ntags: [a, b]\r\n---\r\n# Body\r\n", edited);
    }

    [Fact]
    public void Inserts_before_the_closing_fence_when_the_key_is_absent()
    {
        var doc = "---\ntype: Metric\ntitle: T\n---\nbody\n";
        Assert.Equal("---\ntype: Metric\ntitle: T\nverified:\n  - by: human:ada\n    at: 2026-07-01T00:00:00Z\n---\nbody\n", FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block));
    }

    [Fact]
    public void A_flow_valued_key_on_one_line_is_replaced_whole()
    {
        var doc = "---\ntype: Metric\nverified: [{by: human:bob, at: 2025-01-01T00:00:00Z}]\ntitle: T\n---\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: Metric\n" + Block + "title: T\n---\n", edited);
    }

    [Fact]
    public void A_key_that_is_a_prefix_of_another_is_not_matched()
    {
        var doc = "---\nverified_by_policy: x\ntype: Metric\n---\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.StartsWith("---\nverified_by_policy: x\ntype: Metric\n" + Block, edited, System.StringComparison.Ordinal);
    }

    [Fact]
    public void No_frontmatter_fence_is_refused()
    {
        Assert.Throws<DocumentValidationException>(() => FrontmatterBlockEdit.ReplaceTopLevelKey("# just a body\n", "verified", Block));
    }

    /// <summary>
    /// The round-trip proof the whole type exists for: replacing a key with a
    /// block that has the SAME content as what is already there must leave
    /// the document byte-for-byte unchanged — line endings, trailing newline,
    /// and every unrelated line included. Run for both an LF and a CRLF
    /// document because <c>ReplaceTopLevelKey</c> picks its output line
    /// ending from the document itself (via <c>documentText.Contains("\r\n")</c>),
    /// and a bug in that choice, or in how the trailing newline is
    /// reattached, would only show up as a mismatch here, not in the
    /// "replaces a different value" tests above.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: Metric\n# a comment\nverified:\n  - by: human:ada\n    at: 2026-07-01T00:00:00Z\ntags: [a, b]\n---\nbody\n")]
    [InlineData("---\r\ntype: Metric\r\n# a comment\r\nverified:\r\n  - by: human:ada\r\n    at: 2026-07-01T00:00:00Z\r\ntags: [a, b]\r\n---\r\nbody\r\n")]
    public void Untouched_document_round_trips_when_the_block_is_identical(string doc)
    {
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal(doc, edited);
    }

    // --- Regression coverage for the review round (finding #C7-1..3) -------

    /// <summary>
    /// Finding #C7-1: the parser reads a whitespace-shifted <c>key :</c> as
    /// the key <c>key</c> (<c>YamlMapping.Get</c> would find it there too), so
    /// the edit must locate it there as well — a hand-rolled
    /// column-0-<c>"verified:"</c>-PREFIX check does not, and used to insert a
    /// silently shadowed second block instead of replacing this one.
    /// </summary>
    [Fact]
    public void A_space_before_the_colon_is_still_recognized_as_the_key()
    {
        var doc = "---\ntype: Metric\nverified : [{by: human:bob, at: 2025-01-01T00:00:00Z}]\ntitle: T\n---\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: Metric\n" + Block + "title: T\n---\n", edited);
    }

    /// <summary>Finding #C7-1, the double-quoted spelling.</summary>
    [Fact]
    public void A_double_quoted_key_is_still_recognized_as_the_key()
    {
        var doc = "---\ntype: Metric\n\"verified\": [{by: human:bob, at: 2025-01-01T00:00:00Z}]\ntitle: T\n---\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: Metric\n" + Block + "title: T\n---\n", edited);
    }

    /// <summary>Finding #C7-1, the single-quoted spelling.</summary>
    [Fact]
    public void A_single_quoted_key_is_still_recognized_as_the_key()
    {
        var doc = "---\ntype: Metric\n'verified': [{by: human:bob, at: 2025-01-01T00:00:00Z}]\ntitle: T\n---\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: Metric\n" + Block + "title: T\n---\n", edited);
    }

    /// <summary>
    /// Finding #C7-1's "worse" case: a quoted AND a later plain
    /// <c>verified:</c> line. The old parser kept both entries (first-wins
    /// lookups), and only the first was touched. Porting rule (iii): YAML holds
    /// <c>"verified"</c> and <c>verified</c> equal, so the reader refuses the
    /// duplicate (design §5, decision 2), and the edit, which reads the block to
    /// find the key, refuses too, before writing anything. Its callers parse
    /// the document first, so they refuse it earlier.
    /// </summary>
    [Fact]
    public void A_quoted_key_followed_by_a_separate_plain_duplicate_is_refused()
    {
        var doc = "---\ntype: Metric\n\"verified\": [{by: human:ada, at: 2025-01-01T00:00:00Z}]\nverified: [{by: human:bob, at: 2025-02-02T00:00:00Z}]\ntitle: T\n---\n";
        var ex = Assert.Throws<OKF4net.Yaml.YamlParseException>(() => FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block));
        Assert.Equal("YAML error at line 3: duplicate mapping key \"verified\" (first at line 2)", ex.Message);
    }

    /// <summary>
    /// Finding #C7-2 (closing fence): this type finds the fences with the
    /// predicate <see cref="OkfDocument.Parse"/> uses,
    /// <see cref="OkfDocument.IsFenceLine"/>. Porting rule (iii): a <c>---</c>
    /// followed by spaces or tabs closed the block until OKF v0.3 §4 made a fence
    /// a line of exactly <c>---</c>; now neither closes it, for either.
    /// </summary>
    [Theory]
    [InlineData("---  ")]
    [InlineData("---\t")]
    public void A_closing_fence_with_trailing_whitespace_is_not_a_fence(string fence)
    {
        var doc = "---\ntype: Metric\ntitle: T\n" + fence + "\nbody\n";
        var ex = Assert.Throws<DocumentValidationException>(() => FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block));
        Assert.Equal("document has no closing frontmatter fence", ex.Message);
        Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(doc));
    }

    /// <summary>
    /// H3 (§4), replacing round-2 finding #C7-A's refusal. An indented <c>---</c>
    /// is not a fence for <see cref="OkfDocument.Parse"/> any more, and the edit
    /// uses the same predicate, so the edit does not see a closing fence there
    /// either: with no column-0 fence after it, the document has no closing fence.
    /// Before H3, <c>Parse</c> took this line as the fence and the edit refused it
    /// as "indented".
    /// </summary>
    [Theory]
    [InlineData("  ---")]
    [InlineData("\t---")]
    public void An_indented_dash_line_is_not_a_closing_fence(string line)
    {
        var doc = "---\ntype: Metric\ntitle: T\n" + line + "\nbody\n";
        var ex = Assert.Throws<DocumentValidationException>(() => FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block));
        Assert.Equal("document has no closing frontmatter fence", ex.Message);
    }

    /// <summary>H3 (§4): an indented first line is not an opening fence, as for <see cref="OkfDocument.Parse"/>.</summary>
    [Fact]
    public void An_indented_dash_first_line_is_not_an_opening_fence()
    {
        var ex = Assert.Throws<DocumentValidationException>(
            () => FrontmatterBlockEdit.ReplaceTopLevelKey("  ---\ntype: Metric\n---\n", "verified", Block));
        Assert.Equal("document has no frontmatter fence to edit", ex.Message);
    }

    /// <summary>
    /// H3 (§4): an indented <c>---</c> inside another key's block scalar is that
    /// scalar's content for the edit as for <see cref="OkfDocument.Parse"/>. The
    /// block is inserted before the real column-0 fence and the <c>---</c> line
    /// stays where it was, and the result parses to the intended document.
    /// </summary>
    [Fact]
    public void An_indented_dash_line_inside_a_block_scalar_is_content_for_the_edit()
    {
        var doc = "---\ntype: Metric\ndescription: |\n  Intro\n  ---\n  Details\ntitle: T\n---\nbody\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: Metric\ndescription: |\n  Intro\n  ---\n  Details\ntitle: T\n" + Block + "---\nbody\n", edited);
        Assert.Equal("Intro\n---\nDetails\n", OkfDocument.Parse(edited).Frontmatter.Description);
    }

    /// <summary>
    /// Finding #C7-3's fallback path: when the closing fence being inserted
    /// before is ALSO the file's last line with no trailing newline (so it
    /// has no terminator of its own to copy), the inserted block falls back
    /// to LF when the document has no CRLF anywhere else.
    /// </summary>
    [Fact]
    public void Inserting_before_a_terminatorless_closing_fence_falls_back_to_LF()
    {
        var doc = "---\ntype: Metric\n---";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: Metric\n" + Block + "---", edited);
    }

    /// <summary>Same fallback path, but the document uses CRLF elsewhere, so the fallback is CRLF too.</summary>
    [Fact]
    public void Inserting_before_a_terminatorless_closing_fence_falls_back_to_CRLF_when_the_document_uses_it_elsewhere()
    {
        var doc = "---\r\ntype: Metric\r\n---";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\r\ntype: Metric\r\nverified:\r\n  - by: human:ada\r\n    at: 2026-07-01T00:00:00Z\r\n---", edited);
    }

    /// <summary>
    /// Finding #C7-2, the opening fence. Porting rule (iii): <c>--- </c> no longer
    /// opens a frontmatter (OKF v0.3 §4), for this type as for
    /// <see cref="OkfDocument.Parse"/>, which reads the whole text as the body.
    /// </summary>
    [Fact]
    public void An_opening_fence_with_trailing_whitespace_is_not_a_fence()
    {
        var doc = "--- \ntype: Metric\ntitle: T\n---\nbody\n";
        var ex = Assert.Throws<DocumentValidationException>(() => FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block));
        Assert.Equal("document has no frontmatter fence to edit", ex.Message);
        Assert.True(OkfDocument.Parse(doc).Frontmatter.IsEmpty);
    }

    /// <summary>
    /// Ruling R4: a file whose lines end with a lone CR has a frontmatter now
    /// (design §6.3), so the edit splits lines as the envelope does
    /// (<see cref="TextLines"/>); splitting on LF only, it found no fence and
    /// <c>okf verify</c> would have thrown on a file it can read. Every untouched
    /// line keeps its CR; the inserted or replaced block takes the CR of the line
    /// it replaces or of the closing fence.
    /// </summary>
    [Fact]
    public void A_cr_only_document_is_edited_with_its_own_line_breaks()
    {
        var inserted = FrontmatterBlockEdit.ReplaceTopLevelKey("---\rtype: Metric\rtitle: T\r---\rbody\r", "verified", Block);
        Assert.Equal("---\rtype: Metric\rtitle: T\rverified:\r  - by: human:ada\r    at: 2026-07-01T00:00:00Z\r---\rbody\r", inserted);

        var replaced = FrontmatterBlockEdit.ReplaceTopLevelKey(
            "---\rtype: Metric\rverified: [{by: human:bob, at: 2025-01-01T00:00:00Z}]\rtitle: T\r---\rbody\r", "verified", Block);
        Assert.Equal("---\rtype: Metric\rverified:\r  - by: human:ada\r    at: 2026-07-01T00:00:00Z\rtitle: T\r---\rbody\r", replaced);
        Assert.Equal("T", OkfDocument.Parse(replaced).Frontmatter.Title);
    }

    /// <summary>
    /// Finding #C7-4: YAML's indentless block-sequence form
    /// (<c>OkfDocument.Parse</c> accepts it via
    /// <c>BlockParser.ParseNested</c>) must not be mistaken for "the next
    /// top-level key" and cut the block off mid-sequence.
    /// </summary>
    [Fact]
    public void An_indentless_block_sequence_is_absorbed_into_the_block()
    {
        var doc = "---\ntype: M\nverified:\n- by: human:bob\n  at: 2025-01-01T00:00:00Z\ntitle: T\n---\nbody\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: M\n" + Block + "title: T\n---\nbody\n", edited);

        // Also prove it re-parses cleanly (the original symptom was a
        // downstream "unexpected trailing content" YAML error, not just a
        // wrong string).
        var reparsed = OkfDocument.Parse(edited);
        Assert.Equal(["type", "verified", "title"], reparsed.Frontmatter.AsMapping().Keys);
        Assert.Equal("body", reparsed.Body);
    }

    /// <summary>
    /// Minor finding #6: a trailing blank line between the block and the next
    /// key is formatting, not part of the value — it must survive, unlike the
    /// (documented, deliberate) column-0-comment case.
    /// </summary>
    [Fact]
    public void A_trailing_blank_line_after_the_block_survives()
    {
        var doc = "---\ntype: M\nverified:\n  - by: human:bob\n    at: 2025-01-01T00:00:00Z\n\ntitle: T\n---\nbody\n";
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(doc, "verified", Block);
        Assert.Equal("---\ntype: M\n" + Block + "\ntitle: T\n---\nbody\n", edited);
    }

    /// <summary>
    /// Minor finding #9: a pathologically deep value under an UNRELATED key
    /// is carried through byte-for-byte, never touched — the direct
    /// consequence of editing only the named key's own block. (The
    /// end-to-end version, proving this through the whole
    /// <c>RecordVerifications</c> pipeline including <c>YamlEmitter</c> never
    /// seeing the deep key, lives in <c>RecordVerificationTests</c>.)
    /// </summary>
    [Fact]
    public void A_deep_value_under_an_unrelated_key_is_carried_through_untouched()
    {
        var deep = DeepYamlDocument.Text(key: "deep");
        var edited = FrontmatterBlockEdit.ReplaceTopLevelKey(deep, "verified", Block);

        // Prefix up to the `deep:` block and the block's own content must be
        // byte-identical; only the appended `verified:` block (inserted
        // before the closing fence) and the fence/body after it differ.
        var deepBlockEnd = deep.IndexOf("---\n\nbody\n", StringComparison.Ordinal);
        Assert.True(deepBlockEnd > 0);
        Assert.StartsWith(deep[..deepBlockEnd], edited, StringComparison.Ordinal);
        Assert.Equal(deep[..deepBlockEnd] + Block + "---\n\nbody\n", edited);
    }
}
