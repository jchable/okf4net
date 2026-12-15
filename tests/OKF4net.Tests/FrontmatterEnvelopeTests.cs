// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// The OKF envelope around the YAML reader (design §6.1 "Portée", §6.3): where the
/// frontmatter block starts and ends, what a fence is, how many documents and what root
/// the block may hold. The vendored yaml-test-suite has no CR and no BOM, so the line
/// breaks it cannot reach are covered here.
/// </summary>
public class FrontmatterEnvelopeTests
{
    // ---- the brief's cases ----------------------------------------------------

    [Fact]
    public void A_fence_followed_by_blanks_opens_nothing()
    {
        const string src = "--- \ntype: T\n---\n";
        var doc = OkfDocument.Parse(src);
        Assert.False(doc.HasFrontmatterBlock);
        Assert.True(doc.Frontmatter.IsEmpty);
        Assert.Equal(src, doc.Body);
    }

    [Fact]
    public void A_closing_line_with_blanks_does_not_close()
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntype: T\n--- \nbody\n"));
        Assert.StartsWith("Unterminated YAML frontmatter block", ex.Message, StringComparison.Ordinal);
        Assert.Equal(
            "Unterminated YAML frontmatter block (file line 3 is `---` followed by spaces or tabs, which does not close the frontmatter)",
            ex.Message);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Every_line_break_delimits_a_fence(string eol)
    {
        var doc = OkfDocument.Parse($"---{eol}type: T{eol}---{eol}body");
        Assert.True(doc.HasFrontmatterBlock);
        Assert.Equal("T", doc.Frontmatter.Type);
        Assert.Equal("body", doc.Body);

        // The body has the same form whatever the file's line breaks (design §6.5, point 6).
        var lines = OkfDocument.Parse($"---{eol}type: T{eol}---{eol}{eol}first{eol}second{eol}");
        Assert.Equal("first\nsecond", lines.Body);
        AssertRoundTripIsStable(lines);
    }

    /// <summary>
    /// A lone CR is a line break of the body only in a document whose opening fence ends with
    /// one: in an LF or CRLF file it stays what the author wrote.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_lone_cr_inside_an_lf_or_crlf_body_is_kept(string eol)
    {
        var doc = OkfDocument.Parse($"---{eol}type: T{eol}---{eol}{eol}first\rsecond{eol}third{eol}");
        Assert.Equal("first\rsecond\nthird", doc.Body);
        AssertRoundTripIsStable(doc);
    }

    /// <summary>After an opening fence ending with a lone CR, every line break of the body is one.</summary>
    [Fact]
    public void A_cr_only_envelope_normalises_every_line_break_of_its_body()
    {
        var doc = OkfDocument.Parse("---\rtype: T\r---\r\ra\r\nb\nc\r\rd\r");
        Assert.Equal("a\nb\nc\n\nd", doc.Body);
        AssertRoundTripIsStable(doc);
    }

    /// <summary>
    /// Task 8b review: the opening and the closing fence may end with different line breaks. The
    /// opening fence's decides the body's form (a lone CR is a line break of the body only after an
    /// opening fence ending with one); the closing fence's own break is consumed with it. Pinned:
    /// the body read, what <see cref="OkfDocument.Serialize"/> writes back, and that a second round
    /// trip changes nothing.
    /// </summary>
    [Theory]
    // LF opening, lone-CR closing: the body keeps its lone CRs, a blank line made of one included.
    [InlineData("---\ntype: T\n---\rfirst\rsecond\nthird\n", "first\rsecond\nthird", "---\ntype: T\n---\n\nfirst\rsecond\nthird\n")]
    [InlineData("---\ntype: T\n---\r\rfirst\nsecond\n", "\rfirst\nsecond", "---\ntype: T\n---\n\n\rfirst\nsecond\n")]
    // Lone-CR opening, LF closing: every line break of the body is one, and becomes LF.
    [InlineData("---\rtype: T\r---\nfirst\rsecond\r", "first\nsecond", "---\ntype: T\n---\n\nfirst\nsecond\n")]
    [InlineData("---\rtype: T\r---\n\nfirst\nsecond\rthird\r\n", "first\nsecond\nthird", "---\ntype: T\n---\n\nfirst\nsecond\nthird\n")]
    public void Fences_ending_with_different_line_breaks_are_pinned(string text, string body, string written)
    {
        var doc = OkfDocument.Parse(text);

        Assert.Equal("T", doc.Frontmatter.Type);
        Assert.Equal(body, doc.Body);
        Assert.Equal(written, doc.Serialize());
        AssertRoundTripIsStable(doc);
    }

    private static void AssertRoundTripIsStable(OkfDocument doc)
    {
        var written = doc.Serialize();
        var reread = OkfDocument.Parse(written);
        Assert.Equal(doc, reread);
        Assert.Equal(written, reread.Serialize());
    }

    [Fact]
    public void Yaml_markers_inside_the_block_are_yaml()
    {
        var doc = OkfDocument.Parse("---\n%YAML 1.1\n--- # start\ntype: T\n...\n---\nbody\n");
        Assert.Equal("T", doc.Frontmatter.Type);
        Assert.Equal("1.1", doc.YamlVersionDirective);
        Assert.Equal("body", doc.Body);

        Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\n%YAML 2.0\n--- # start\ntype: T\n...\n---\nbody\n"));
    }

    [Fact]
    public void A_document_without_a_version_directive_has_none()
        => Assert.Null(OkfDocument.Parse("---\ntype: T\n---\nbody\n").YamlVersionDirective);

    [Fact]
    public void A_second_document_is_refused()
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntype: T\n--- # two\na: b\n---\n"));
        Assert.Contains("more than one YAML document", ex.Message, StringComparison.Ordinal);
        Assert.StartsWith("Invalid YAML in frontmatter: YAML error at line 2: ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_root_and_an_empty_block_are_refused()
    {
        foreach (var src in new[] { "---\n~\n---\n", "---\nnull\n---\n", "---\n- a\n---\n", "---\n--- # nothing\n---\n", "---\nplain text\n---\n" })
        {
            var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(src));
            Assert.Equal("Frontmatter must be a YAML mapping", ex.Message);
        }

        foreach (var src in new[] { "---\n---\n", "---\n# c\n---\n", "---\n\n  \n# c\n---\n" })
        {
            // OKF v0.3 §4: no node is not a mapping (lot 3 design §4.6).
            var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(src));
            Assert.Equal("Frontmatter must be a YAML mapping", ex.Message);
        }
    }

    /// <summary>Review focus 1: the reader gets the block's own last line break.</summary>
    [Fact]
    public void A_block_scalar_at_the_end_of_the_frontmatter_keeps_its_line_break()
    {
        Assert.Equal("text\n", OkfDocument.Parse("---\ntype: T\ndescription: |\n  text\n---\n").Frontmatter.Description);
        Assert.Equal("text\n", OkfDocument.Parse("---\r\ntype: T\r\ndescription: |\r\n  text\r\n---\r\n").Frontmatter.Description);
        Assert.Equal("text\n", OkfDocument.Parse("---\rtype: T\rdescription: |\r  text\r---\r").Frontmatter.Description);
    }

    [Fact]
    public void An_indented_dash_line_is_content()
    {
        Assert.Equal("---\n", OkfDocument.Parse("---\ntype: T\nd: |\n  ---\n---\n").Frontmatter.Get("d")!.AsString());
        Assert.Equal("T ---", OkfDocument.Parse("---\ntype: T\n  ---\n---\n").Frontmatter.Type);
    }

    [Theory]
    [InlineData("description: Note: text")]
    [InlineData("k: @handle")]
    [InlineData("k: `cmd`")]
    [InlineData("k: [a,,b]")]
    [InlineData("k: \"a\\qb\"")]
    [InlineData("k: a\nk: b")]
    public void Invalid_yaml_that_used_to_pass_is_refused(string block)
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntype: T\n" + block + "\n---\nbody\n"));
        Assert.StartsWith("Invalid YAML in frontmatter: YAML error at line ", ex.Message, StringComparison.Ordinal);
        if (block.StartsWith("description", StringComparison.Ordinal))
        {
            Assert.Contains("quote", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Escapes_and_blocks_read_as_yaml_says()
    {
        static string Read(string block) => OkfDocument.Parse("---\ntype: T\n" + block + "---\n").Frontmatter.Get("k")!.AsString()!;

        Assert.Equal("A", Read("k: \"\\x41\"\n"));
        Assert.Equal(char.ConvertFromUtf32(0x1F600), Read("k: \"\\U0001F600\"\n"));
        Assert.Equal("\u001B\u0085\u00A0\u2028\u2029\u0007\u000B", Read("k: \"\\e\\N\\_\\L\\P\\a\\v\"\n"));

        // An indentation indicator keeps a first line that starts with spaces.
        Assert.Equal(" lead\nnext\n", Read("k: |2\n   lead\n  next\n"));

        // A folded block keeps the line breaks around more-indented lines.
        Assert.Equal("a\n  b\nc\n", Read("k: >\n  a\n    b\n  c\n"));
    }

    // ---- the blank fence named in the messages ---------------------------------

    [Fact]
    public void Invalid_yaml_names_a_blank_fence_inside_the_block()
    {
        // `--- ` is a YAML document marker inside the block: a second document.
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntype: T\n--- \nk: v\n---\nbody\n"));
        Assert.Equal(
            "Invalid YAML in frontmatter: YAML error at line 2: more than one YAML document (file line 3 is `---` followed by spaces or tabs, which does not close the frontmatter)",
            ex.Message);
    }

    [Fact]
    public void A_blank_fence_that_breaks_nothing_is_not_mentioned()
    {
        // A `--- ` line after the closing fence is body text, and a valid block is read.
        var doc = OkfDocument.Parse("---\ntype: T\n---\n--- \nbody\n");
        Assert.Equal("T", doc.Frontmatter.Type);
        Assert.Equal("--- \nbody", doc.Body);

        // Another error, with no blank fence, keeps its message unchanged.
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntype: T\nk: [a,,b]\n---\n--- \n"));
        Assert.DoesNotContain("file line", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Final review, M-2: a blank fence that makes the root no mapping (here an empty document
    /// opened by <c>--- </c>, so a null root) is named like the two other errors name it; the
    /// message is unchanged without such a line.
    /// </summary>
    [Fact]
    public void A_root_that_is_no_mapping_names_a_blank_fence_inside_the_block()
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\n--- \n---\n"));
        Assert.Equal(
            "Frontmatter must be a YAML mapping (file line 2 is `---` followed by spaces or tabs, which does not close the frontmatter)",
            ex.Message);

        var crlf = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\r\n# c\r\n---\t\r\n---\r\nbody\r\n"));
        Assert.Equal(
            "Frontmatter must be a YAML mapping (file line 3 is `---` followed by spaces or tabs, which does not close the frontmatter)",
            crlf.Message);

        Assert.Equal("Frontmatter must be a YAML mapping", Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\n- a\n---\n--- \n")).Message);
    }

    [Fact]
    public void A_mapping_root_is_the_frontmatter_and_its_alias_copies_are_counted()
    {
        var doc = OkfDocument.Parse("---\ntype: T\na: &x [1]\nb: *x\n---\nbody\n");
        Assert.Equal(YamlValue.Parse("[1]"), doc.Frontmatter.Get("b"));
        Assert.Equal(2, doc.AliasCopiedNodes);
        Assert.Equal(1, doc.AliasCopiedCollections);
        Assert.Equal(0, OkfDocument.Parse("---\ntype: T\n---\n").AliasCopiedNodes);
        Assert.Equal(0, OkfDocument.Parse("---\ntype: T\n---\n").AliasCopiedCollections);
    }

    [Fact]
    public void The_characters_of_the_tags_the_frontmatter_keeps_are_counted()
    {
        var doc = OkfDocument.Parse("---\n%TAG !e! tag:x,2000:\n--- !!map\ntype: T\na: !e!t v\n---\nbody\n");
        Assert.Equal("tag:x,2000:t".Length, doc.RetainedTagChars);
        Assert.Equal(0, OkfDocument.Parse("---\ntype: T\n---\n").RetainedTagChars);
    }

    [Fact]
    public void A_cr_only_file_is_read_with_an_lf_body()
    {
        var doc = OkfDocument.Parse("---\rtype: T\r---\r\rline one\rline two\r");

        // The form every other file's body has: a body that kept its CRs did not round-trip.
        Assert.Equal("T", doc.Frontmatter.Type);
        Assert.Equal("line one\nline two", doc.Body);
    }

    [Fact]
    public void A_mixed_line_break_file_is_read()
    {
        var doc = OkfDocument.Parse("---\r\ntype: T\rtitle: X\n---\r\n\nbody\n");
        Assert.Equal("T", doc.Frontmatter.Type);
        Assert.Equal("X", doc.Frontmatter.Title);
        Assert.Equal("body", doc.Body);
    }

    [Fact]
    public void A_bom_inside_the_block_is_yaml()
    {
        // The block is a YAML stream: a byte-order mark may start it.
        Assert.Equal("T", OkfDocument.Parse("---\n\uFEFFtype: T\n---\n").Frontmatter.Type);
    }

    // ---- R3: the displaced first-line fence ------------------------------------

    [Theory]
    [InlineData("  --- \ntype: X\n---\n", "is not at column 0")]
    [InlineData("\t---\t\ntype: X\n---\n", "is not at column 0")]
    [InlineData("\uFEFF--- \ntype: X\n---\n", "starts with a byte-order mark")]
    [InlineData("\uFEFF ---\n", "starts with a byte-order mark and is not at column 0")]
    [InlineData(" ---\rtype: X\r---\r", "is not at column 0")]
    public void A_displaced_first_line_fence_keeps_its_cause(string src, string cause)
        => Assert.Equal(cause, OkfDocument.Parse(src).DisplacedFirstLineFenceCause());

    [Theory]
    [InlineData("--- \ntype: X\n---\n")]
    [InlineData("---x\n")]
    [InlineData("  --- x\n")]
    public void A_first_line_that_is_neither_displaced_nor_a_fence_has_no_cause(string src)
        => Assert.Null(OkfDocument.Parse(src).DisplacedFirstLineFenceCause());

    // ---- FrontmatterEnvelope.Find ----------------------------------------------

    [Fact]
    public void Find_gives_the_block_and_body_offsets_and_both_terminators()
    {
        const string text = "---\r\ntype: T\r---\nbody";
        Assert.Equal(FrontmatterEnvelopeKind.Found, FrontmatterEnvelope.Find(text, out var envelope, out var blank));
        Assert.Equal(0, blank);
        Assert.Equal(5, envelope.BlockStart);
        Assert.Equal(13, envelope.BlockEnd);
        Assert.Equal(17, envelope.BodyStart);
        Assert.Equal("\r\n", envelope.OpenTerminator);
        Assert.Equal("\n", envelope.CloseTerminator);
        Assert.Equal("type: T\r", text[envelope.BlockStart..envelope.BlockEnd]);
        Assert.Equal("body", text[envelope.BodyStart..]);
    }

    [Theory]
    [InlineData("", nameof(FrontmatterEnvelopeKind.None))]
    [InlineData("body\n", nameof(FrontmatterEnvelopeKind.None))]
    [InlineData("--- \n---\n", nameof(FrontmatterEnvelopeKind.None))]
    [InlineData("\uFEFF---\n---\n", nameof(FrontmatterEnvelopeKind.None))]
    [InlineData("---", nameof(FrontmatterEnvelopeKind.Unterminated))]
    [InlineData("---\ntype: T\n", nameof(FrontmatterEnvelopeKind.Unterminated))]
    [InlineData("---\n---", nameof(FrontmatterEnvelopeKind.Found))]
    public void Find_classifies_the_text(string text, string kind)
        => Assert.Equal(kind, FrontmatterEnvelope.Find(text, out _, out _).ToString());

    [Fact]
    public void Find_at_the_end_of_the_text_has_no_close_terminator()
    {
        Assert.Equal(FrontmatterEnvelopeKind.Found, FrontmatterEnvelope.Find("---\n---", out var envelope, out _));
        Assert.Equal(4, envelope.BlockStart);
        Assert.Equal(4, envelope.BlockEnd);
        Assert.Equal(7, envelope.BodyStart);
        Assert.Equal("\n", envelope.OpenTerminator);
        Assert.Equal(string.Empty, envelope.CloseTerminator);
    }

    [Theory]
    [InlineData("---\na: b\n---\t\n---\n", 3)]
    [InlineData("---\na: b\n--- \t \nc: d\n---  \n---\n", 3)]
    [InlineData("---\na: b\n---\n--- \n", 0)]
    [InlineData("---\na: b\n  --- \n---\n", 0)]
    [InlineData("---\ra: b\r--- \r", 3)]
    [InlineData("--- \na: b\n--- \n", 0)]
    public void Find_names_the_first_blank_fence_line_of_the_block(string text, int line)
    {
        FrontmatterEnvelope.Find(text, out _, out var blank);
        Assert.Equal(line, blank);
    }

    // ---- TextLines ---------------------------------------------------------------

    [Fact]
    public void TextLines_ends_a_line_at_LF_CRLF_or_a_lone_CR()
    {
        Assert.Equal(
            [new LineSpan(0, 1, 2), new LineSpan(2, 3, 5), new LineSpan(5, 6, 7), new LineSpan(7, 8, 8)],
            TextLines.SplitSpans("a\rb\r\nc\nd"));
        Assert.Empty(TextLines.SplitSpans(string.Empty));
        Assert.Equal([new LineSpan(0, 1, 2)], TextLines.SplitSpans("a\r"));
        Assert.Equal([new LineSpan(0, 0, 2)], TextLines.SplitSpans("\r\n"));
        Assert.Equal([new LineSpan(0, 0, 1), new LineSpan(1, 1, 2)], TextLines.SplitSpans("\n\r"));
        Assert.Equal([new LineSpan(0, 0, 1), new LineSpan(1, 1, 3)], TextLines.SplitSpans("\r\r\n"));
    }
}
