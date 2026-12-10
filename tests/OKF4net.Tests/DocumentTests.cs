// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// A port of the document parse/serialize/validate tests, plus the v0.2
/// <c>Sources()</c> fallback: <c>Sources_falls_back_to_legacy_citations_when_frontmatter_absent</c>
/// below exercises the legacy <c>Citations()</c> path.
/// </summary>
public class DocumentTests
{
    [Fact]
    public void Roundtrip_preserves_frontmatter_and_body()
    {
        var src =
            "---\ntype: BigQuery Table\ntitle: Sample\ndescription: A sample table.\n" +
            "tags: [a, b]\ntimestamp: 2026-05-27T00:00:00+00:00\n---\n\n" +
            "# Sample\n\nBody text.\n";

        var doc = OkfDocument.Parse(src);
        Assert.Equal("BigQuery Table", doc.Frontmatter.Type);
        Assert.Equal(new[] { "a", "b" }, doc.Frontmatter.Tags);
        Assert.StartsWith("# Sample", doc.Body);

        var serialized = doc.Serialize();
        var reparsed = OkfDocument.Parse(serialized);
        Assert.Equal(doc.Frontmatter.AsMapping(), reparsed.Frontmatter.AsMapping());
        Assert.Equal(doc.Body.Trim(), reparsed.Body.Trim());

        // F11: structural equality over frontmatter + body.
        Assert.True(doc.Equals(reparsed));
        Assert.Equal(doc, reparsed);
        Assert.Equal(doc.GetHashCode(), reparsed.GetHashCode());
    }

    [Fact]
    public void Equality_is_structural_and_sensitive_to_body_and_frontmatter()
    {
        // F11: document equality is componentwise over frontmatter + body.
        var a = OkfDocument.Parse("---\ntype: X\n---\nbody\n");
        var sameContent = OkfDocument.Parse("---\ntype: X\n---\nbody\n");
        Assert.Equal(a, sameContent);

        var differentBody = OkfDocument.Parse("---\ntype: X\n---\nother body\n");
        Assert.NotEqual(a, differentBody);
        Assert.False(a.Equals(differentBody));

        var differentFrontmatter = OkfDocument.Parse("---\ntype: Y\n---\nbody\n");
        Assert.NotEqual(a, differentFrontmatter);
        Assert.False(a.Equals(differentFrontmatter));

        Assert.False(a.Equals(null));
    }

    [Fact]
    public void Parse_no_frontmatter_treats_all_as_body()
    {
        var src = "# Hello\n\nNo frontmatter here.\n";
        var doc = OkfDocument.Parse(src);
        Assert.True(doc.Frontmatter.IsEmpty);
        Assert.Contains("Hello", doc.Body);
    }

    [Fact]
    public void Unterminated_frontmatter_raises()
    {
        var src = "---\ntype: X\nstill in frontmatter\n";
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(src));
        Assert.Equal("Unterminated YAML frontmatter block", ex.Message);
    }

    // ---- §4 fence: "`---` on its own line" -----------------------------------

    [Fact]
    public void A_column_0_fence_opens_and_closes()
    {
        var doc = OkfDocument.Parse("---\ntype: X\n---\nbody\n");
        Assert.Equal("X", doc.Frontmatter.Type);
        Assert.Equal("body", doc.Body);
    }

    /// <summary>
    /// Porting rule (iii): these opened and closed a frontmatter until OKF v0.3 §4
    /// (design §6.3) made a fence a line of exactly <c>---</c>. A first line followed
    /// by spaces or tabs opens nothing: the whole text is the body.
    /// </summary>
    [Theory]
    [InlineData("---  \ntype: X\n---  \nbody\n")]
    [InlineData("---\t\ntype: X\n---\t\nbody\n")]
    [InlineData("--- \t\ntype: X\n---\nbody\n")]
    public void A_fence_with_trailing_spaces_or_tabs_opens_nothing(string src)
    {
        var doc = OkfDocument.Parse(src);
        Assert.True(doc.Frontmatter.IsEmpty);
        Assert.Equal(src, doc.Body);
    }

    [Fact]
    public void A_CRLF_fence_opens_and_closes()
    {
        var doc = OkfDocument.Parse("---\r\ntype: X\r\n---\r\nbody\r\n");
        Assert.Equal("X", doc.Frontmatter.Type);
        Assert.Equal("body", doc.Body);
    }

    /// <summary>
    /// §4: an indented <c>---</c> is not "<c>---</c> on its own line", so it no
    /// longer closes the frontmatter. With no other fence, the block is unterminated.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: X\n  ---\nbody\n")]
    [InlineData("---\ntype: X\n\t---\nbody\n")]
    [InlineData("---\ntype: X\n ---\nbody\n")]
    public void An_indented_dash_line_does_not_close_the_frontmatter(string src)
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(src));
        Assert.Equal("Unterminated YAML frontmatter block", ex.Message);
    }

    /// <summary>
    /// H3 review I1 (§4) made an indented <c>---</c> line inside the frontmatter a
    /// parse error of its own, naming the mistyped fence. OKF v0.3 §4 and design §6.3
    /// make it YAML content again, valid or not by the grammar ("Une ligne --- indentée
    /// n'est plus une erreur à part"). Porting rule (i): these rows are valid YAML 1.2
    /// and are read with the value YAML gives, an indented <c>---</c> being a plain
    /// scalar or a plain scalar's continuation (YAML 1.2.2 §7.3.3). The reviewer's
    /// first shape now loads with <c>title</c> = <c>"T ---"</c> and its
    /// <c># Heading</c> line read as a YAML comment, as any YAML reader reads it.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: X\n  ---\n---\nbody\n", "type", "X ---", "body")]
    [InlineData("---\ntype: Metric\ntitle: T\n ---\n\n# Heading\n\n---\n\n## Section\ntext\n", "title", "T ---", "## Section\ntext")]
    [InlineData("---\ntype: X\nk:\n  ---\n---\nbody\n", "k", "---", "body")]
    [InlineData("---\ntype: X\n  ---  \n---\nbody\n", "type", "X ---", "body")]
    [InlineData("---\r\ntype: X\r\n ---\r\n---\r\nbody\r\n", "type", "X ---", "body")]
    public void An_indented_dash_line_inside_the_frontmatter_is_yaml_content(string src, string key, string value, string body)
    {
        var doc = OkfDocument.Parse(src);
        Assert.Equal(value, doc.Frontmatter.Get(key)!.AsString());
        Assert.Equal(body, doc.Body);
    }

    /// <summary>The flow rows of the theory above: an indented <c>---</c> inside an open flow sequence is a plain scalar, continued by <c>b</c> (porting rule (i)).</summary>
    [Theory]
    [InlineData("---\ntype: X\ntags: [a,\n  ---\n  b]\n---\nbody\n", "tags")]
    [InlineData("---\ntype: X\nk:\n  [a,\n  ---\n  b]\n---\nbody\n", "k")]
    public void An_indented_dash_line_inside_a_flow_sequence_is_an_item(string src, string key)
    {
        var items = OkfDocument.Parse(src).Frontmatter.Get(key)!.AsSequence()!;
        Assert.Equal(new[] { "a", "--- b" }, items.Select(i => i.AsString()).ToArray());
    }

    /// <summary>
    /// Porting rule (ii): these rows stay refused, by the YAML grammar rather than as
    /// a mistyped fence, so the message changes, and the line with it where the
    /// grammar breaks elsewhere: the indented <c>---</c> cannot continue the value
    /// before it, an unterminated flow collection or quoted scalar runs to the end of
    /// the block, a tab cannot indent. No "file line" is added: there is no blank
    /// fence line in these blocks.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: Metric\ntitle: T\n ---\n\n# Heading\n\nSome text.\n\n---\n\nMore.\n", 7, "expected ':' after a mapping key on the same line")]
    [InlineData("---\ntype: X\nouter:\n  a: 1\n  ---\n---\nbody\n", 4, "expected ':' after a mapping key on the same line")]
    [InlineData("---\ntype: X\ntags:\n  - a\n  ---\n---\nbody\n", 4, "expected ':' after a mapping key on the same line")]
    [InlineData("---\ntype: X\n\t---\n---\nbody\n", 2, "a tab character cannot indent a block collection or a mapping key; indent with spaces")]
    [InlineData("---\ntype: Metric\ndescription: |\n  text\n ---\n\n# Heading\n\n---\n\n## Section\n", 4, "expected a mapping key")]
    [InlineData("---\ntype: X\nd:\n  - |\n      deep\n    ---\n---\nbody\n", 5, "expected '-' to start the next entry of a block sequence")]
    [InlineData("---\ntype: X\nk:\n  {a: 1,\n  ---\n---\nbody\n", 5, "a flow collection is not closed: its ']' or '}' is missing")]
    [InlineData("---\ntype: X\nk:\n  \"abc\n  ---\n---\nbody\n", 3, "a quoted scalar is not closed")]
    [InlineData("---\ntype: X\nk:\n  'abc\n  ---\n---\nbody\n", 3, "a quoted scalar is not closed")]
    public void An_indented_dash_line_that_breaks_the_grammar_is_refused_by_it(string src, int line, string message)
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(src));
        Assert.Equal($"Invalid YAML in frontmatter: YAML error at line {line}: {message}", ex.Message);
    }

    /// <summary>
    /// A YAML error's line counts from the first frontmatter line (the golden-locked
    /// convention, <c>validate-reserved.out</c>), and only a blank fence line adds a
    /// file line (<see cref="FrontmatterEnvelopeTests"/>). Porting rule (ii): the
    /// reader's message, and its line, the end of the block where the open flow
    /// sequence is found unterminated (it was line 1 with the old parser).
    /// </summary>
    [Fact]
    public void Other_yaml_errors_keep_their_exact_format()
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntitle: [unterminated\n---\nbody\n"));
        Assert.Equal("Invalid YAML in frontmatter: YAML error at line 2: a flow collection is not closed: its ']' or '}' is missing", ex.Message);
    }

    /// <summary>
    /// Block-scalar content is exempt: an indented <c>---</c> inside a <c>|</c> or
    /// <c>&gt;</c> block, whether a mapping value or a sequence item, stays content.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: X\nd: >\n  a\n  ---\n  b\n---\nbody\n", "a --- b\n")]
    [InlineData("---\ntype: X\nd: |-\n  ---\n---\nbody\n", "---")]
    [InlineData("---\ntype: X\nd:\n  - |\n    ---\n---\nbody\n", "---\n")]
    [InlineData("---\ntype: X\nd:\n  - k: |\n      ---\n---\nbody\n", "---\n")]
    [InlineData("---\ntype: X\nd: |\n  a\n  ---\n---\nbody\n", "a\n---\n")]
    [InlineData("---\ntype: X\nd: |\n ---\n---\nbody\n", "---\n")]
    [InlineData("---\ntype: X\nd: |\n  a\n    ---\n---\nbody\n", "a\n  ---\n")]
    public void An_indented_dash_line_inside_block_scalar_content_is_content(string src, string expected)
    {
        var d = OkfDocument.Parse(src).Frontmatter.Get("d")!;
        var value = d switch
        {
            YamlSequence s when s.Items[0] is YamlMapping m => m.Get("k")!,
            YamlSequence s => s.Items[0],
            _ => d,
        };
        Assert.Equal(expected, value.AsString());
    }

    [Theory]
    [InlineData("  ---\ntype: X\n---\nbody\n")]
    [InlineData("\t---\ntype: X\n---\nbody\n")]
    [InlineData("----\ntype: X\n----\nbody\n")]
    [InlineData("--- x\ntype: X\n---\nbody\n")]
    [InlineData("---x\ntype: X\n---\nbody\n")]
    public void A_first_line_that_is_not_a_column_0_fence_means_no_frontmatter(string src)
    {
        var doc = OkfDocument.Parse(src);
        Assert.True(doc.Frontmatter.IsEmpty);
        Assert.Equal(src, doc.Body);
    }

    /// <summary>
    /// Nothing may follow the three dashes. Other whitespace that
    /// <c>string.Trim</c> used to strip (NO-BREAK SPACE, vertical tab, form feed)
    /// leaves the line ordinary text. A lone carriage return was a row here too; it
    /// is a line break now (OKF v0.3 §4 via YAML 1.2.2 §5.4, design §6.3), so
    /// <c>---\r</c> closes the block: see
    /// <see cref="FrontmatterEnvelopeTests.Every_line_break_delimits_a_fence"/>.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: X\n---\u00A0\nbody\n")]
    [InlineData("---\ntype: X\n---\v\nbody\n")]
    [InlineData("---\ntype: X\n---\f\nbody\n")]
    [InlineData("---\ntype: X\n----\n--- x\n")]
    public void A_dash_line_with_anything_but_spaces_or_tabs_after_it_does_not_close(string src)
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(src));
        Assert.Equal("Unterminated YAML frontmatter block", ex.Message);
    }

    /// <summary>
    /// A leading UTF-8 BOM (U+FEFF) is not stripped by <see cref="OkfDocument.Parse"/>:
    /// the first line is then not a fence and the whole text is body. The old
    /// <c>Trim()</c>-based predicate behaved the same, since U+FEFF is not
    /// <c>char.IsWhiteSpace</c>; pinned so the new predicate keeps it.
    /// </summary>
    [Fact]
    public void A_leading_BOM_means_no_frontmatter_as_before()
    {
        const string src = "\uFEFF---\ntype: X\n---\nbody\n";
        var doc = OkfDocument.Parse(src);
        Assert.True(doc.Frontmatter.IsEmpty);
        Assert.Equal(src, doc.Body);
    }

    /// <summary>
    /// The §4 hint's cause (<see cref="OkfDocument.DisplacedFirstLineFenceCause"/>) is
    /// only reported for a line that is really displaced. A document built by the
    /// constructor has no frontmatter block, so a column-0 fence at the start of its
    /// body must not be called "not at column 0". A parsed document with a block gets
    /// no cause, whatever its body starts with.
    /// </summary>
    [Fact]
    public void Displaced_fence_cause_needs_a_displaced_line_and_no_frontmatter_block()
    {
        Assert.Null(new OkfDocument(new Frontmatter(), "---\ntype: X\n").DisplacedFirstLineFenceCause());
        Assert.Null(new OkfDocument(new Frontmatter(), "---").DisplacedFirstLineFenceCause());
        Assert.Equal("is not at column 0", new OkfDocument(new Frontmatter(), " ---\r\nx").DisplacedFirstLineFenceCause());
        Assert.Null(OkfDocument.Parse("---\n{}\n---\n ---\n").DisplacedFirstLineFenceCause());
        Assert.Equal("starts with a byte-order mark", OkfDocument.Parse("\uFEFF---\n").DisplacedFirstLineFenceCause());
    }

    /// <summary>
    /// The case that used to truncate silently: an indented <c>---</c> inside a
    /// <c>|</c> block scalar was taken as the closing fence, cutting the block and
    /// pushing the rest of the frontmatter into the body. It is block content now.
    /// </summary>
    [Fact]
    public void An_indented_dash_line_inside_a_block_scalar_round_trips()
    {
        const string src = "---\ntype: X\ndescription: |\n  Intro\n  ---\n  Details\ntitle: T\n---\nbody\n";
        var doc = OkfDocument.Parse(src);
        Assert.Equal("Intro\n---\nDetails\n", doc.Frontmatter.Description);
        Assert.Equal("T", doc.Frontmatter.Title);
        Assert.Equal("body", doc.Body);

        var reparsed = OkfDocument.Parse(doc.Serialize());
        Assert.Equal(doc, reparsed);
        Assert.Equal("Intro\n---\nDetails\n", reparsed.Frontmatter.Description);
    }

    /// <summary>
    /// A reader refusal surfaces from <see cref="OkfDocument.Parse"/> as a
    /// <see cref="DocumentParseException"/>, with the line counted from the first
    /// frontmatter line, like every other YAML error. Porting rule (ii): aliases
    /// are YAML now, and one without an anchor is refused as such (it used to be
    /// refused as an unsupported feature).
    /// </summary>
    [Fact]
    public void A_rejected_yaml_feature_is_a_document_parse_error()
    {
        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse("---\ntype: X\nk: *a\n---\nbody\n"));
        Assert.Equal("Invalid YAML in frontmatter: YAML error at line 2: alias *a has no anchor", ex.Message);
    }

    [Fact]
    public void Validate_rejects_missing_required_keys()
    {
        var doc = OkfDocument.Parse("---\ntype: X\ntitle: Y\n---\n");
        var ex = Assert.Throws<DocumentValidationException>(() => doc.Validate());
        Assert.Contains("description", ex.Message);
        Assert.Equal(new[] { "description" }, ex.MissingKeys);
    }

    [Fact]
    public void Validate_accepts_full_frontmatter()
    {
        var doc = OkfDocument.Parse(
            "---\ntype: X\ntitle: Y\ndescription: Z\ntimestamp: 2026-05-27T00:00:00+00:00\n---\n");
        doc.Validate(); // does not throw
    }

    [Fact]
    public void Conformance_requires_only_type()
    {
        var doc = OkfDocument.Parse("---\ntype: Metric\n---\nbody\n");
        doc.ValidateConformance(); // does not throw
        Assert.Throws<DocumentValidationException>(() => doc.Validate()); // strict producer validation still fails

        var noType = OkfDocument.Parse("---\ntitle: X\n---\n");
        Assert.Throws<DocumentValidationException>(() => noType.ValidateConformance());
    }

    [Fact]
    public void Empty_type_is_not_conformant()
    {
        var doc = OkfDocument.Parse("---\ntype: \"\"\n---\n");
        Assert.Throws<DocumentValidationException>(() => doc.ValidateConformance());
    }

    [Fact]
    public void Unknown_keys_are_preserved_on_roundtrip()
    {
        var src = "---\ntype: X\ncustom_key: custom value\nnested:\n  a: 1\n  b: 2\n---\nbody\n";
        var doc = OkfDocument.Parse(src);
        Assert.NotNull(doc.Frontmatter.Get("custom_key"));
        var extensions = doc.Frontmatter.ExtensionKeys;
        Assert.Contains("custom_key", extensions);
        Assert.Contains("nested", extensions);

        var reparsed = OkfDocument.Parse(doc.Serialize());
        Assert.Equal(doc.Frontmatter.AsMapping(), reparsed.Frontmatter.AsMapping());
        Assert.Equal(YamlValue.Parse("{a: 1, b: 2}"), reparsed.Frontmatter.Get("nested"));
    }

    [Fact]
    public void An_empty_mapping_is_still_read()
    {
        var doc = OkfDocument.Parse("---\n{}\n---\nbody\n");
        Assert.True(doc.HasFrontmatterBlock);
        Assert.True(doc.Frontmatter.IsEmpty);
        // The trailing newline is dropped on parse (splitlines/join
        // semantics); serialize restores it.
        Assert.Equal("body", doc.Body);
        Assert.EndsWith("body\n", doc.Serialize());
    }

    /// <summary>OKF v0.3 §4 requires a mapping; an absent YAML node is not one (lot 3 design §4.6).</summary>
    [Theory]
    [InlineData("---\n---\n")]
    [InlineData("---\n# c\n---\n")]
    [InlineData("---\n\n---\n")]
    [InlineData("---\r\n---\r\n")]
    [InlineData("---\r\n# c\r\n---\r\n")]
    [InlineData("---\r\n\r\n---\r\n")]
    [InlineData("---\r---\r")]
    [InlineData("---\r# c\r---\r")]
    [InlineData("---\r\r---\r")]
    public void An_empty_block_is_refused(string text)
    {
        var error = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(text));
        Assert.Equal("Frontmatter must be a YAML mapping", error.Message);
    }

    [Fact]
    public void What_serialize_writes_for_an_empty_frontmatter_reads_back()
    {
        var doc = new OkfDocument(new Frontmatter(), "b");
        Assert.False(doc.HasFrontmatterBlock);
        Assert.False(OkfDocument.Parse("b").HasFrontmatterBlock);

        var serialized = doc.Serialize();
        Assert.Equal("---\n{}\n---\n\nb\n", serialized);
        var reparsed = OkfDocument.Parse(serialized);
        Assert.Equal(doc, reparsed);
        Assert.True(reparsed.HasFrontmatterBlock);
        Assert.False(doc.HasFrontmatterBlock);
    }

    [Fact]
    public void A_concept_file_with_an_empty_block_is_a_validation_error()
    {
        using var tmp = new TempDir();
        var path = tmp.Write("empty.md", "---\n---\nbody\n");

        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diagnostic = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.UnparseableDocument);
        Assert.Equal(Severity.Error, diagnostic.Severity);
        Assert.Equal(path, diagnostic.Path);
        Assert.Contains("Frontmatter must be a YAML mapping", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(bundle.Concepts);
        Assert.Empty(bundle.NonConceptFiles);
    }

    [Fact]
    public void A_root_index_with_an_empty_block_is_a_validation_error_and_is_left_unchanged()
    {
        using var tmp = new TempDir();
        const string text = "---\n---\n# Existing index\n";
        var path = tmp.Write("index.md", text);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: A note.\n---\nbody\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diagnostic = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.UnparseableIndex);
        Assert.Equal(Severity.Error, diagnostic.Severity);
        Assert.Equal(path, diagnostic.Path);
        Assert.Contains("Frontmatter must be a YAML mapping", diagnostic.Message, StringComparison.Ordinal);

        var result = IndexGenerator.RegenerateIndexes(new FileSystemBundleProvider(tmp.Path));
        var failure = Assert.Single(result.Failed);
        Assert.Equal(BundleKey.Parse("index.md"), failure.Key);
        Assert.Equal("the existing index.md could not be read or parsed, so it was left as it is", failure.Reason);
        Assert.Empty(result.Written);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void Sources_reads_frontmatter_sources_when_present()
    {
        var doc = OkfDocument.Parse("---\ntype: T\nsources:\n  - resource: https://a\n---\nbody\n");
        var s = doc.Sources();
        Assert.Single(s);
        Assert.Equal("https://a", s[0].Resource);
        Assert.False(doc.UsesLegacyCitations());
    }

    [Fact]
    public void Sources_falls_back_to_legacy_citations_when_frontmatter_absent()
    {
        var doc = OkfDocument.Parse("---\ntype: T\n---\n\n# Citations\n\n[1] [Schema](https://a)\n");
        var s = doc.Sources();
        Assert.Single(s);
        Assert.Equal("https://a", s[0].Resource);
        Assert.Equal("Schema", s[0].Title);
        Assert.True(doc.UsesLegacyCitations());
    }

    [Fact]
    public void Sources_is_empty_with_neither_field_nor_citations()
        => Assert.Empty(OkfDocument.Parse("---\ntype: T\n---\nbody\n").Sources());

    [Fact]
    public void Validate_requires_type_title_description_but_not_timestamp()
    {
        // v0.2: timestamp is no longer required by the producer-side check.
        OkfDocument.Parse("---\ntype: T\ntitle: X\ndescription: D\n---\nbody\n").Validate();

        var ex = Assert.Throws<DocumentValidationException>(
            () => OkfDocument.Parse("---\ntype: T\ntitle: X\n---\nbody\n").Validate());
        Assert.Contains("description", ex.Message);
    }

    /// <summary>
    /// The full serialized text, in one assertion: `---`, three frontmatter
    /// keys in order, `---`, one blank line, the body, one trailing newline.
    /// Every other test here round-trips through Parse and compares structure;
    /// this is the only place the envelope itself is pinned outside a snapshot.
    /// </summary>
    [Fact]
    public void Serialize_emits_the_canonical_envelope_exactly()
    {
        var doc = OkfDocument.Parse("---\ntype: BigQuery Table\ntitle: Users\ndescription: Application users.\n---\n\nApplication users; not part of the sales domain.\n");

        Assert.Equal(
            "---\ntype: BigQuery Table\ntitle: Users\ndescription: Application users.\n---\n\nApplication users; not part of the sales domain.\n",
            doc.Serialize());
    }

    /// <summary>A document already in canonical form re-serializes to the same bytes.</summary>
    [Fact]
    public void Serialize_is_idempotent_on_a_canonical_document()
    {
        var canonical = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "appendix_a", "tables", "users.md"));

        var once = OkfDocument.Parse(canonical).Serialize();
        var twice = OkfDocument.Parse(once).Serialize();

        Assert.Equal(canonical, once);
        Assert.Equal(once, twice);
    }

    /// <summary>
    /// Design §6.2 and §6.4, point 2: a tag the reader kept is written back by
    /// <see cref="OkfDocument.Serialize"/>, on a value, on a sequence (here
    /// <c>verified</c>) and on the root mapping (plan decision 4: <c>--- !tag</c> on
    /// the block's first line, inside the fences).
    /// </summary>
    [Fact]
    public void Serialize_keeps_the_tags_it_read()
    {
        const string Text =
            "---\ntype: T\ntitle: !x v\nverified: !stamps\n  - by: alice\n    at: 2026-12-01\n---\n\nbody\n";
        var serialized = OkfDocument.Parse(Text).Serialize();
        Assert.Equal(
            "---\ntype: T\ntitle: !x v\nverified: !stamps\n  -\n    by: alice\n    at: 2026-12-01\n---\n\nbody\n",
            serialized);
        var reparsed = OkfDocument.Parse(serialized).Frontmatter;
        Assert.Equal("!x", reparsed.Get("title")!.Tag);
        Assert.Equal("!stamps", reparsed.Get("verified")!.Tag);

        const string Rooted = "---\n--- !root\ntype: T\n---\n\nbody\n";
        var root = OkfDocument.Parse(Rooted);
        Assert.Equal("!root", root.Frontmatter.AsMapping().Tag);
        Assert.Equal(Rooted, root.Serialize());
        Assert.Equal("!root", OkfDocument.Parse(root.Serialize()).Frontmatter.AsMapping().Tag);
    }

    /// <summary>
    /// YAML's white space is the space and the tab only, so any other character .NET calls
    /// white space is content, at the end of the last frontmatter value too: trimming the
    /// emitted block with <c>string.TrimEnd()</c> dropped it.
    /// </summary>
    [Theory]
    [InlineData(0x85)]
    [InlineData(0xA0)]
    [InlineData(0x1680)]
    [InlineData(0x2000)]
    [InlineData(0x2003)]
    [InlineData(0x200A)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    [InlineData(0x202F)]
    [InlineData(0x205F)]
    [InlineData(0x3000)]
    public void Serialize_keeps_a_trailing_unicode_space_of_the_last_frontmatter_value(int codePoint)
    {
        var space = ((char)codePoint).ToString();

        // The last line of the block ends with the value: quoted or plain, alone, or in a list.
        foreach (var (block, expected) in new[]
        {
            ($"type: T\ntitle: \"x{space}\"", (YamlValue)new YamlString("x" + space)),
            ($"type: T\ntitle: x{space}", new YamlString("x" + space)),
            ($"type: T\ntitle: {space}", new YamlString(space)),
            ($"type: T\ntitle:\n  - x{space}", new YamlSequence([new YamlString("x" + space)])),
        })
        {
            var doc = OkfDocument.Parse($"---\n{block}\n---\n\nbody\n");
            Assert.Equal(expected, doc.Frontmatter.Get("title"));

            var reread = OkfDocument.Parse(doc.Serialize());

            Assert.Equal(expected, reread.Frontmatter.Get("title"));
            Assert.Equal(doc, reread);
        }
    }

    /// <summary>
    /// A lone CR ending the body is part of it. Writing one LF after it made a CRLF, which
    /// the next parse read as the body's final line break and dropped.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: T\n---\n\nbody\r", "body\r")]
    [InlineData("---\ntype: T\n---\r\rfirst\rsecond\r", "\rfirst\rsecond\r")]
    [InlineData("---\r\ntype: T\r\n---\r\n\r\nbody\r", "body\r")]
    [InlineData("---\ntype: T\n---\n\nbody\r\r\n", "body\r")]
    [InlineData("a\rb\r", "a\rb\r")]
    public void A_body_ending_in_a_lone_cr_survives_serialize_and_parse(string text, string body)
    {
        var doc = OkfDocument.Parse(text);
        Assert.Equal(body, doc.Body);

        var written = doc.Serialize();
        var reread = OkfDocument.Parse(written);

        Assert.Equal(body, reread.Body);
        Assert.Equal(doc, reread);
        Assert.Equal(written, reread.Serialize());
    }
}
