// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// Parser tests: they call <see cref="YamlValue.Parse"/> directly and assert
/// on scalar values via accessors. Round-trip assertions (parse -> emit ->
/// parse) live in <see cref="YamlRoundtripTests"/>.
/// </summary>
public class YamlParserTests
{
    [Fact]
    public void Scalars()
    {
        Assert.Equal("hello", YamlValue.Parse("hello").AsString());
        Assert.Equal(42L, YamlValue.Parse("42").AsInt());
        Assert.Equal(-7L, YamlValue.Parse("-7").AsInt());
        Assert.Equal(2.5, Assert.IsType<YamlFloat>(YamlValue.Parse("2.5")).Value);
        Assert.True(YamlValue.Parse("true").AsBool());
        Assert.False(YamlValue.Parse("false").AsBool());
        Assert.Same(YamlNull.Instance, YamlValue.Parse("null"));
        Assert.Same(YamlNull.Instance, YamlValue.Parse("~"));
        Assert.Same(YamlNull.Instance, YamlValue.Parse(""));
    }

    [Fact]
    public void Quoted_scalars()
    {
        Assert.Equal("42", YamlValue.Parse("\"42\"").AsString());
        Assert.Equal("true", YamlValue.Parse("'true'").AsString());
        Assert.Equal("line1\nline2", YamlValue.Parse("\"line1\\nline2\"").AsString());
        Assert.Equal("it's here", YamlValue.Parse("'it''s here'").AsString());
    }

    /// <summary>
    /// Porting rule (iii): the old parser kept both entries and <c>Get</c> returned
    /// the first. YAML refuses two equal keys in one mapping (design §5, decision 2),
    /// on the line of the second, naming the first.
    /// </summary>
    [Fact]
    public void Duplicate_string_keys_are_refused()
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse("type: foo\ntype: bar\n"));
        Assert.Equal(2, ex.Line);
        Assert.Equal("YAML error at line 2: duplicate mapping key \"type\" (first at line 1)", ex.Message);
    }

    [Fact]
    public void Non_string_keys_are_invisible_to_get_and_keys_but_kept_in_entries()
    {
        // Mapping.Get/Keys both filter on the string variant, so a bool or
        // float key is invisible to them, but Entries still yields it (raw,
        // typed). The emitter runs every key through scalar emission, so a
        // float key "1.50" re-emits as "1.5" (trailing zero dropped), same
        // as any float scalar value. The value "y" is quoted: a YAML 1.1 reader
        // would read it as true (design §6.4, point 1; porting rule (v)).
        var v = YamlValue.Parse("true: x\n1.50: y\n");
        var m = v.AsMapping()!;
        Assert.Null(m.Get("true"));
        Assert.Empty(m.Keys);
        var entries = m.Entries.ToList();
        Assert.Equal(2, entries.Count);
        Assert.IsType<YamlBool>(entries[0].Key);
        Assert.IsType<YamlFloat>(entries[1].Key);
        Assert.Equal("true: x\n1.5: \"y\"\n", v.ToYamlString());
    }

    [Fact]
    public void Block_mapping()
    {
        var v = YamlValue.Parse("type: BigQuery Table\ntitle: Orders\ncount: 3\n");
        var m = v.AsMapping()!;
        Assert.Equal("BigQuery Table", m.Get("type")!.AsString());
        Assert.Equal(3L, m.Get("count")!.AsInt());
        // Key order is preserved.
        Assert.Equal(new[] { "type", "title", "count" }, m.Keys.ToArray());
    }

    [Fact]
    public void Flow_and_block_sequences()
    {
        var flow = YamlValue.Parse("tags: [sales, orders, revenue]\n");
        Assert.Equal(3, flow.AsMapping()!.Get("tags")!.AsSequence()!.Count);
        var block = YamlValue.Parse("tags:\n  - sales\n  - orders\n");
        var tags = block.AsMapping()!.Get("tags")!;
        Assert.Equal("sales", tags.AsSequence()![0].AsString());
    }

    [Fact]
    public void Nested_mappings()
    {
        var v = YamlValue.Parse("a:\n  b:\n    c: deep\n  d: 2\ne: top\n");
        var m = v.AsMapping()!;
        var a = m.Get("a")!.AsMapping()!;
        var b = a.Get("b")!.AsMapping()!;
        Assert.Equal("deep", b.Get("c")!.AsString());
        Assert.Equal(2L, a.Get("d")!.AsInt());
        Assert.Equal("top", m.Get("e")!.AsString());
    }

    [Fact]
    public void Flow_mapping()
    {
        var v = YamlValue.Parse("obj: {x: 1, y: two}\n");
        var obj = v.AsMapping()!.Get("obj")!.AsMapping()!;
        Assert.Equal(1L, obj.Get("x")!.AsInt());
        Assert.Equal("two", obj.Get("y")!.AsString());
    }

    [Fact]
    public void Flow_scalar_keeps_a_bare_colon_that_is_not_a_key_value_separator()
    {
        // A ':' inside a flow-style plain scalar only terminates the scalar
        // when it is a genuine key/value colon (followed by whitespace, a
        // flow indicator, or end-of-input) -- mirroring the block-style
        // SplitKeyValue rule. A bare ':' inside a value (e.g. "human:ada",
        // a URL, or an ISO timestamp) must be kept.
        var byHuman = YamlValue.Parse("x: {by: human:ada}\n");
        Assert.Equal("human:ada", byHuman.AsMapping()!.Get("x")!.AsMapping()!.Get("by")!.AsString());

        var resource = YamlValue.Parse("x: {resource: https://example.com/a}\n");
        Assert.Equal("https://example.com/a", resource.AsMapping()!.Get("x")!.AsMapping()!.Get("resource")!.AsString());

        var at = YamlValue.Parse("x: {at: 2026-07-03T00:00:00Z}\n");
        Assert.Equal("2026-07-03T00:00:00Z", at.AsMapping()!.Get("x")!.AsMapping()!.Get("at")!.AsString());

        var seq = YamlValue.Parse("v: [{by: human:ada}, {by: bot/1}]\n");
        var entries = seq.AsMapping()!.Get("v")!.AsSequence()!;
        Assert.Equal(2, entries.Count);
        Assert.Equal("human:ada", entries[0].AsMapping()!.Get("by")!.AsString());
        Assert.Equal("bot/1", entries[1].AsMapping()!.Get("by")!.AsString());

        // Regression guard: a genuine key/value colon still splits normally.
        var m = YamlValue.Parse("m: {a: b, c: d}\n").AsMapping()!.Get("m")!.AsMapping()!;
        Assert.Equal("b", m.Get("a")!.AsString());
        Assert.Equal("d", m.Get("c")!.AsString());
    }

    [Fact]
    public void Comments_are_ignored()
    {
        var v = YamlValue.Parse("# leading comment\ntype: X  # trailing\ntitle: Y\n");
        var m = v.AsMapping()!;
        Assert.Equal("X", m.Get("type")!.AsString());
        Assert.Equal("Y", m.Get("title")!.AsString());
    }

    [Fact]
    public void Literal_block_scalar()
    {
        var v = YamlValue.Parse("body: |\n  line one\n  line two\n");
        Assert.Equal("line one\nline two\n", v.AsMapping()!.Get("body")!.AsString());
    }

    [Fact]
    public void Folded_block_scalar()
    {
        var v = YamlValue.Parse("body: >\n  line one\n  line two\n");
        Assert.Equal("line one line two\n", v.AsMapping()!.Get("body")!.AsString());
    }

    // #335: at the root of a document YAML 1.2.2 (8.1.1.1) puts the content at n+m with n = -1, so an explicit
    // indentation indicator m means column m-1 there. libyaml reads it as m; we keep the reading of the
    // specification (docs/spec-conformance/2026-12-21-yaml-root-block-scalar-indentation.md), which refuses nothing
    // the grammar accepts. These cases pin it.
    [Theory]
    [InlineData("|2-\n  a", " a")]
    [InlineData("|-2\n  a", " a")]
    [InlineData("|2\n  a\n", " a\n")]
    [InlineData(">2-\n  a\n  b", " a\n b")]
    [InlineData("--- |2-\n  a", " a")]
    [InlineData("|2-\n a", "a")]
    [InlineData("|1\na", "a\n")]
    [InlineData("|2-\n    a", "   a")]
    public void Root_block_scalar_indicator_counts_from_minus_one_as_in_YAML_1_2(string yaml, string expected)
    {
        Assert.Equal(expected, YamlValue.Parse(yaml).AsString());
    }

    [Fact]
    public void Nested_block_scalar_indicators_are_relative_to_the_collection_indent()
    {
        var mapping = YamlValue.Parse("outer:\n  key: |2-\n     a").AsMapping()!;
        Assert.Equal(" a", mapping.Get("outer")!.AsMapping()!.Get("key")!.AsString());

        var sequence = YamlValue.Parse("items:\n  - |2-\n     a").AsMapping()!.Get("items")!.AsSequence()!;
        Assert.Equal(" a", sequence[0].AsString());
    }

    [Fact]
    public void Root_block_scalar_detects_indentation_without_an_indicator()
    {
        Assert.Equal("a\n  b", YamlValue.Parse("|-\n  a\n    b").AsString());
    }

    [Fact]
    public void Block_sequence_at_parent_indent()
    {
        // This is exactly what PyYAML's safe_dump (the reference serializer) emits
        // for list values: dashes at the same column as the key.
        var v = YamlValue.Parse("type: X\ntags:\n- sales\n- orders\ntitle: Y\n");
        var m = v.AsMapping()!;
        var tags = m.Get("tags")!.AsSequence()!;
        Assert.Equal(2, tags.Count);
        Assert.Equal("sales", tags[0].AsString());
        Assert.Equal("Y", m.Get("title")!.AsString());
        // And nested under a deeper mapping.
        var nested = YamlValue.Parse("outer:\n  tags:\n  - a\n  - b\n");
        var inner = nested.AsMapping()!.Get("outer")!.AsMapping()!;
        Assert.Equal(2, inner.Get("tags")!.AsSequence()!.Count);
    }

    /// <summary>
    /// Porting rule (iv): the old parser kept zero-padded codes and bare-exponent
    /// forms as strings. The YAML 1.2 core schema (§10.3.2) reads <c>007</c> and
    /// <c>08</c> as integers and <c>1e3</c> as a float; a string needs quotes.
    /// </summary>
    [Fact]
    public void Number_resolution_follows_the_core_schema()
    {
        Assert.Equal(7L, YamlValue.Parse("007").AsInt());
        Assert.Equal(8L, YamlValue.Parse("08").AsInt());
        Assert.Equal(1000.0, Assert.IsType<YamlFloat>(YamlValue.Parse("1e3")).Value);
        Assert.Equal("007", YamlValue.Parse("\"007\"").AsString());
        Assert.Equal(1500.0, Assert.IsType<YamlFloat>(YamlValue.Parse("1.5e3")).Value);
        Assert.Equal(0L, YamlValue.Parse("0").AsInt());
        Assert.Equal(-42L, YamlValue.Parse("-42").AsInt());
    }

    [Fact]
    public void Unterminated_flow_is_error()
    {
        Assert.Throws<YamlParseException>(() => YamlValue.Parse("tags: [a, b"));
    }

    [Fact]
    public void Culture_sensitive_StartsWith_does_not_misparse_a_soft_hyphen_line()
    {
        // string.StartsWith(string) without an explicit StringComparison
        // uses CurrentCulture, whose linguistic comparison treats certain
        // zero-width "format" characters -- e.g. U+00AD SOFT HYPHEN -- as
        // ignorable: "­- x".StartsWith("- ") is empirically true under
        // CurrentCulture/InvariantCulture, but false under ordinal
        // (byte-exact) comparison. The parser uses ordinal (byte-exact)
        // prefix checks, so a line beginning with a soft hyphen must NOT be
        // misread as a block-sequence item ("- ").
        var v = YamlValue.Parse("outer:\n  ­- x\n");
        var value = v.AsMapping()!.Get("outer")!;
        Assert.Equal("­- x", value.AsString());
    }

    [Fact]
    public void Tab_indentation_is_error()
    {
        Assert.Throws<YamlParseException>(() => YamlValue.Parse("a:\n\tb: 1"));
    }

    [Fact]
    public void Deeply_nested_flow_sequence_throws_instead_of_overflowing_the_stack()
    {
        // The parser adds an explicit recursion-depth limit as a deliberate
        // safety measure -- an uncatchable StackOverflowException would
        // otherwise take down the whole process. A flow sequence with 5000
        // nested '[' must throw a catchable YamlParseException, and the
        // parser (and process) must survive to run subsequent tests.
        var text = "tags: " + new string('[', 5000);
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(text));
        Assert.Contains("nesting depth", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Porting rule (i): the old parser read a run of bare <c>-</c> lines as
    /// sequences nested one in another and refused 5 000 of them past its nesting
    /// limit. In YAML they are one flat sequence of 5 000 null items (YAML 1.2.2
    /// §8.2.1: every entry of a block sequence sits at the same indentation). The
    /// reader never recurses, so the length costs no stack.
    /// </summary>
    [Fact]
    public void A_long_run_of_bare_dashes_is_one_flat_sequence()
    {
        var text = string.Concat(Enumerable.Repeat("-\n", 5000));
        var items = YamlValue.Parse(text).AsSequence()!;
        Assert.Equal(5000, items.Count);
        Assert.All(items, item => Assert.Same(YamlNull.Instance, item));
    }

    /// <summary>
    /// Porting rule (i): the old parser split lines on LF only, so a lone CR stayed
    /// inside the scalar <c>"doc\rtitle: foo"</c>. CR is a line break in YAML (YAML
    /// 1.2.2 §5.4, design §6.1 "Fins de ligne"): the text is two entries.
    /// </summary>
    [Fact]
    public void A_lone_carriage_return_is_a_line_break()
    {
        var m = YamlValue.Parse("type: doc\rtitle: foo").AsMapping()!;
        Assert.Equal(["type", "title"], m.Keys);
        Assert.Equal("doc", m.Get("type")!.AsString());
        Assert.Equal("foo", m.Get("title")!.AsString());
    }

    [Fact]
    public void Multiline_plain_scalar_in_mapping_folds_with_a_space()
    {
        // Real-world case: upstream OKF bundles (the reference_agent
        // generator) write long `description:` values as a folded plain
        // scalar spanning two lines -- valid YAML, but the parser previously
        // only read a mapping entry's value from its own line, then threw
        // "unexpected indentation in mapping" on the deeper-indented
        // continuation line.
        var v = YamlValue.Parse(
            "description: Computes the count or list of users who have completed a purchase or\n  in-app purchase.\n");
        var m = v.AsMapping()!;
        Assert.Equal(
            "Computes the count or list of users who have completed a purchase or in-app purchase.",
            m.Get("description")!.AsString());
    }

    [Fact]
    public void Multiline_plain_scalar_blank_line_folds_to_a_newline_and_mapping_continues()
    {
        var v = YamlValue.Parse(
            "description: First line\n  continues here.\n\n  New paragraph starts.\nstatus: stable\n");
        var m = v.AsMapping()!;
        Assert.Equal(
            "First line continues here.\nNew paragraph starts.",
            m.Get("description")!.AsString());
        Assert.Equal("stable", m.Get("status")!.AsString());
    }

    [Fact]
    public void Multiline_plain_scalar_in_sequence_item_folds_and_sequence_continues()
    {
        var v = YamlValue.Parse("notes:\n- Some item text continues\n  onto a second line.\n- next item\n");
        var notes = v.AsMapping()!.Get("notes")!.AsSequence()!;
        Assert.Equal(2, notes.Count);
        Assert.Equal("Some item text continues onto a second line.", notes[0].AsString());
        Assert.Equal("next item", notes[1].AsString());
    }

    /// <summary>
    /// Porting rule (i): the old parser refused a <c>- </c> line that follows a plain
    /// scalar value. In YAML it is a continuation line of that plain scalar: a
    /// continuation may start with <c>-</c> (YAML 1.2.2 rule 134,
    /// <c>s-ns-plain-next-line</c>; yaml-test-suite case AB8U), folded with a space.
    /// </summary>
    [Fact]
    public void A_dash_line_after_a_plain_scalar_value_continues_it()
    {
        var notes = YamlValue.Parse("notes: Some notes here\n  - looks like a sequence item\n").AsMapping()!.Get("notes")!;
        Assert.Equal("Some notes here - looks like a sequence item", notes.AsString());
    }

    [Fact]
    public void Multiline_plain_scalar_comment_only_continuation_line_is_dropped()
    {
        // A comment-only continuation line is indentation-blind, matching
        // every other comment check in this parser -- it does not become
        // literal scalar text, and (here, as the value's last line before
        // dedent) leaves no trailing artifact once trailing blanks are
        // stripped.
        var v = YamlValue.Parse("description: some text\n  # a comment\nnext: value\n");
        var m = v.AsMapping()!;
        Assert.Equal("some text", m.Get("description")!.AsString());
        Assert.Equal("value", m.Get("next")!.AsString());
    }

    [Fact]
    public void Quoted_and_flow_values_are_unaffected_by_continuation_folding()
    {
        // Continuation folding is for plain scalars only: a quoted scalar or a
        // flow collection is a whole node once closed, so a deeper-indented
        // line after it is not part of it, and YAML refuses it.
        Assert.Throws<YamlParseException>(() =>
            YamlValue.Parse("title: \"Some title\"\n  extra\n"));
        Assert.Throws<YamlParseException>(() =>
            YamlValue.Parse("tags: [a, b]\n  extra\n"));
    }

    // ---- YAML features the old subset refused: read as YAML 1.2 now ----------

    /// <summary>
    /// A compact rendering of a value for the expectations below, independent of the
    /// reader: a mapping <c>{k: v}</c>, a sequence <c>[a, b]</c>, a string in double
    /// quotes, <c>~</c> for null, <c>int:1</c>; a tag follows its value as <c>&lt;!t&gt;</c>.
    /// </summary>
    private static string Show(YamlValue value)
    {
        var text = value switch
        {
            YamlMapping m => "{" + string.Join(", ", m.Entries.Select(e => Show(e.Key) + ": " + Show(e.Value))) + "}",
            YamlSequence s => "[" + string.Join(", ", s.Items.Select(Show)) + "]",
            YamlString s => "\"" + s.Value + "\"",
            YamlNull => "~",
            YamlInt i => "int:" + i.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => value.GetType().Name,
        };
        return value.Tag is null ? text : text + "<" + value.Tag + ">";
    }

    /// <summary>
    /// Porting rule (i). The old subset refused each of these with a message naming
    /// the feature (anchor, tag, document marker, indented fence). Each is valid YAML
    /// 1.2, read with the value the specification gives: an anchor is transparent
    /// (YAML 1.2.2 §3.2.2.2), a core tag is applied and leaves no tag, any other tag
    /// stays on the value (design §6.1 "Tags"), the non-specific tag <c>!</c> on an
    /// empty scalar is the empty string, <c>...</c> ends the document (§9.1.4), and
    /// an indented <c>---</c> is a plain scalar or its continuation (§7.3.3).
    /// </summary>
    [Theory]
    [InlineData("k: &a v", "{\"k\": \"v\"}")]
    [InlineData("k: !!str v", "{\"k\": \"v\"}")]
    [InlineData("k: !tag v", "{\"k\": \"v\"<!tag>}")]
    [InlineData("- &a v", "[\"v\"]")]
    [InlineData("&a k: v", "{\"k\": \"v\"}")]
    [InlineData("...", "~")]
    [InlineData("type: T\nk: &a\n  b: 1\n", "{\"type\": \"T\", \"k\": {\"b\": int:1}}")]
    [InlineData("type: T\nitems:\n  - x\n  - !custom y\n", "{\"type\": \"T\", \"items\": [\"x\", \"y\"<!custom>]}")]
    [InlineData("type: T\ntags: [a, &b c]\n", "{\"type\": \"T\", \"tags\": [\"a\", \"c\"]}")]
    [InlineData("type: T\nm: {&k x: 1}\n", "{\"type\": \"T\", \"m\": {\"x\": int:1}}")]
    [InlineData("type: T\nk: !<tag:example.com,2000:x> v\n", "{\"type\": \"T\", \"k\": \"v\"<tag:example.com,2000:x>}")]
    [InlineData("type: T\nk: !!str |\n  x\n", "{\"type\": \"T\", \"k\": \"x\n\"}")]
    [InlineData("type: T\nk: &a # comment\n", "{\"type\": \"T\", \"k\": ~}")]
    [InlineData("type: T\nk: !\n", "{\"type\": \"T\", \"k\": \"\"}")]
    [InlineData("- &a k: v\n", "[{\"k\": \"v\"}]")]
    [InlineData("&a\n", "~")]
    [InlineData("type: T\n...\n", "{\"type\": \"T\"}")]
    [InlineData("type: T\n...  \n", "{\"type\": \"T\"}")]
    [InlineData("type: T\n... # end\n", "{\"type\": \"T\"}")]
    [InlineData("type: T\ndescription: |\n...\n", "{\"type\": \"T\", \"description\": \"\"}")]
    [InlineData("type: T\nk:\t&a\n", "{\"type\": \"T\", \"k\": ~}")]
    [InlineData("type: T\r\nk: !!str v\r\n", "{\"type\": \"T\", \"k\": \"v\"}")]
    [InlineData("title: T\n ---\n", "{\"title\": \"T ---\"}")]
    [InlineData("title: T\n  ---  \n", "{\"title\": \"T ---\"}")]
    [InlineData("tags: [a,\n  ---\n  b]\n", "{\"tags\": [\"a\", \"--- b\"]}")]
    [InlineData("k:\n  ---\n", "{\"k\": \"---\"}")]
    [InlineData("k: first\n  more\n  ---\n", "{\"k\": \"first more ---\"}")]
    [InlineData("k:\n  [a,\n  ---\n  b]\n", "{\"k\": [\"a\", \"--- b\"]}")]
    public void A_feature_the_subset_refused_is_read_as_yaml(string src, string expected)
    {
        Assert.Equal(expected, Show(YamlValue.Parse(src)));
    }

    /// <summary>
    /// Porting rule (ii). These stay refused, by the YAML grammar now rather than by
    /// a feature ban, so the message and sometimes the line change: an alias to an
    /// anchor the document does not define (YAML 1.2.2 §3.2.2.2), a directive not
    /// followed by <c>---</c> or not after <c>...</c> (§9.2), a second document where
    /// one is read, a plain scalar that cannot start or continue there, a tab used as
    /// indentation (§6.1), and a flow collection or quoted scalar left open. Five
    /// lines move: an indented <c>---</c> is now read as content, so the refusal is on
    /// the line that really breaks the grammar (old lines 2, 2, 3, 3, 2 for the rows
    /// that now report 3, 4, 4, 2, 3).
    /// </summary>
    [Theory]
    [InlineData("k: *a", 1, "alias *a has no anchor")]
    [InlineData("- *a", 1, "alias *a has no anchor")]
    [InlineData("[*a]", 1, "alias *a has no anchor")]
    [InlineData("{x: *a}", 1, "alias *a has no anchor")]
    [InlineData("%YAML 1.2", 1, "directives must be followed by '---'")]
    [InlineData("type: T\nk:\n  *a\n", 3, "alias *a has no anchor")]
    [InlineData("type: T\nlist:\n- *a\n", 3, "alias *a has no anchor")]
    [InlineData("type: T\nk: *\n", 2, "an alias must name an anchor after '*'")]
    [InlineData("- k: *a\n", 1, "alias *a has no anchor")]
    [InlineData("type: T\n%TAG ! tag:example.com,2000:\n", 2, "a directive must come after '...' ends the previous document")]
    [InlineData("type: T\n---\nk: v\n", 2, "more than one YAML document")]
    [InlineData("type: T\ndescription: |\n  kept\n%YAML 1.2\n", 4, "a directive must come after '...' ends the previous document")]
    [InlineData("type: T\ndescription: >\n  x\n&a: 1\n", 4, "expected ':' after a mapping key on the same line")]
    [InlineData("type: T\nk: [[*a]]\n", 2, "alias *a has no anchor")]
    [InlineData("type: T\nk: {a: 1, *b : 2}\n", 2, "alias *b has no anchor")]
    [InlineData("type: T\n*a: v\n", 2, "expected ':' after a mapping key on the same line")]
    [InlineData("type: T\nitems:\n  - *a: v\n", 3, "alias *a: has no anchor")]
    [InlineData("outer:\n  a: 1\n  ---\n", 3, "expected ':' after a mapping key on the same line")]
    [InlineData("tags:\n  - a\n  ---\n", 3, "expected ':' after a mapping key on the same line")]
    [InlineData("k: \"a\"\n  ---\n", 2, "expected a mapping key")]
    [InlineData("k: |\n\t---\n", 2, "a tab character cannot indent a block scalar's line; indent with spaces")]
    [InlineData("title: T\n ---\n*a: b\n", 3, "expected ':' after a mapping key on the same line")]
    [InlineData("title: T\n ---\n\n%YAML 1.2\n", 4, "a directive must come after '...' ends the previous document")]
    [InlineData("k:\n  {a: 1,\n  ---\n", 4, "a flow collection is not closed: its ']' or '}' is missing")]
    [InlineData("k:\n  \"abc\n  ---\n", 2, "a quoted scalar is not closed")]
    [InlineData("- [a,\n  ---\n", 3, "a flow collection is not closed: its ']' or '}' is missing")]
    public void Invalid_yaml_is_refused_with_its_line(string src, int line, string message)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(src));
        Assert.Equal(line, ex.Line);
        Assert.Equal($"YAML error at line {line}: {message}", ex.Message);
    }

    /// <summary>
    /// Porting rule (i): the old parser refused an indented <c>---</c> with a message
    /// naming a mistyped fence. A line inside the frontmatter is YAML content now
    /// (design §6.3): here the continuation of a plain scalar.
    /// </summary>
    [Fact]
    public void An_indented_dash_line_is_yaml_content()
    {
        Assert.Equal("T ---", YamlValue.Parse("title: T\n ---\n").AsMapping()!.Get("title")!.AsString());
    }

    /// <summary>
    /// A message never quotes the input, except a name the reader must point at: an
    /// alias's name (cut at 40 characters and escaped, as the reader's other names).
    /// Porting rule (ii) for the alias row, whose message used to name the feature
    /// only. The anchor and tag rows of this test are valid YAML now (porting rule
    /// (i)) and moved to <see cref="A_feature_the_subset_refused_is_read_as_yaml"/>.
    /// </summary>
    [Theory]
    [InlineData("%SentinelName")]
    [InlineData("... SentinelName")]
    public void A_message_does_not_quote_the_input(string src)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(src));
        Assert.DoesNotContain("SentinelName", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_alias_message_names_the_alias()
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse("k: *SentinelName"));
        Assert.Equal("YAML error at line 1: alias *SentinelName has no anchor", ex.Message);
    }

    /// <summary>
    /// Only an indicator at the start of an unquoted node is a construct. Quoted
    /// scalars, indicators in the middle of a plain scalar, block-scalar content,
    /// and continuation lines of a multi-line plain scalar (YAML restricts only a
    /// plain scalar's first character) stay strings.
    /// </summary>
    [Theory]
    [InlineData("k: \"*a\"", "*a")]
    [InlineData("k: 'a&'", "a&")]
    [InlineData("k: '&b'", "&b")]
    [InlineData("k: \"!!str\"", "!!str")]
    [InlineData("k: '%YAML 1.2'", "%YAML 1.2")]
    [InlineData("k: \"...\"", "...")]
    [InlineData("k: a & b", "a & b")]
    [InlineData("k: x*y", "x*y")]
    [InlineData("k: wow!", "wow!")]
    [InlineData("k: |\n  *a\n  &b\n  !c\n", "*a\n&b\n!c\n")]
    [InlineData("k: |\n  %YAML 1.2\n  ...\n  ---\n", "%YAML 1.2\n...\n---\n")]
    [InlineData("k: >\n  *a\n  ...\n  %TAG\n", "*a ... %TAG\n")]
    [InlineData("k: |\n  first\n\n  *after a blank\n", "first\n\n*after a blank\n")]
    [InlineData("k: first\n  *second\n", "first *second")]
    [InlineData("k: first\n  &second\n  !third\n", "first &second !third")]
    [InlineData("k: first\n  %second\n  ...\n  --- x\n", "first %second ... --- x")]
    [InlineData("k: 50%", "50%")]
    [InlineData("k: 100% done", "100% done")]
    [InlineData("k: |\n  ---\n  x\n", "---\nx\n")]
    [InlineData("k: >\n  a\n  ---\n", "a ---\n")]
    [InlineData("k: \"a\" # comment", "a")]
    [InlineData("k: 'a'   ", "a")]
    [InlineData("k: 'it''s' # c", "it's")]
    [InlineData("k: \"a \\\" b\" # c", "a \" b")]
    public void Indicators_outside_node_start_stay_strings(string src, string expected)
    {
        var v = YamlValue.Parse(src).AsMapping()!.Get("k")!;
        Assert.Equal(expected, v.AsString());
    }

    [Fact]
    public void Indicators_outside_node_start_stay_strings_in_keys_sequences_and_flow()
    {
        var m = YamlValue.Parse("a&b: 1\n\"&a\": 2\n'*b': 3\nseq:\n  - x*y\n  - \"*a\"\n  - first\n    *cont\nflow: [x*y, \"*a\", '&b', wow!]\nmap: {\"*k\": v, a&b: c}\n").AsMapping()!;
        Assert.Equal(1L, m.Get("a&b")!.AsInt());
        Assert.Equal(2L, m.Get("&a")!.AsInt());
        Assert.Equal(3L, m.Get("*b")!.AsInt());
        Assert.Equal(new[] { "x*y", "*a", "first *cont" }, m.Get("seq")!.AsSequence()!.Select(i => i.AsString()).ToArray());
        Assert.Equal(new[] { "x*y", "*a", "&b", "wow!" }, m.Get("flow")!.AsSequence()!.Select(i => i.AsString()).ToArray());
        var flowMap = m.Get("map")!.AsMapping()!;
        Assert.Equal("v", flowMap.Get("*k")!.AsString());
        Assert.Equal("c", flowMap.Get("a&b")!.AsString());
    }

    /// <summary>
    /// Porting rule (iii). The old subset read a node starting with <c>%</c> as a
    /// plain string (only a column-0 line was a directive), and dropped nothing after
    /// a closing quote followed by <c>#</c>. YAML 1.2 forbids both: <c>%</c> is an
    /// indicator that cannot start a plain scalar (YAML 1.2.2 rule 126,
    /// <c>ns-plain-first</c>), and a comment must be separated from what precedes it
    /// by white space (rule 77). A <c>%</c> further in a scalar stays text.
    /// </summary>
    [Theory]
    [InlineData("k: %foo", 1, "'%' cannot start a plain scalar; put the value in quotes")]
    [InlineData("seq:\n  - %x", 2, "'%' cannot start a plain scalar; put the value in quotes")]
    [InlineData("seq2:\n- %y", 2, "'%' cannot start a plain scalar; put the value in quotes")]
    [InlineData("flow: [%a]", 1, "'%' cannot start a plain scalar; put the value in quotes")]
    [InlineData("map: {%k: v}", 1, "'%' cannot start a plain scalar; put the value in quotes")]
    [InlineData("map: {k: %v}", 1, "'%' cannot start a plain scalar; put the value in quotes")]
    [InlineData("k: \"a\"#comment", 1, "a comment must be separated from the content before it by white space")]
    public void A_node_starting_with_percent_or_a_comment_glued_to_a_quote_is_refused(string src, int line, string message)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(src));
        Assert.Equal($"YAML error at line {line}: {message}", ex.Message);
    }

    [Fact]
    public void A_percent_sign_after_a_scalars_first_character_is_text()
    {
        var m = YamlValue.Parse("ratio: 50%\nflow: [50%, a%b]\nmap: {k%: v%}\n").AsMapping()!;
        Assert.Equal("50%", m.Get("ratio")!.AsString());
        Assert.Equal(new[] { "50%", "a%b" }, m.Get("flow")!.AsSequence()!.Select(i => i.AsString()).ToArray());
        Assert.Equal("v%", m.Get("map")!.AsMapping()!.Get("k%")!.AsString());
    }

    /// <summary>
    /// Porting rule (ii): text after a closing quote is still refused, by the YAML
    /// grammar (a quoted scalar is a whole node, YAML 1.2.2 §7.3), with the reader's
    /// message, on the same line as before. Round 2 (N3) pinned two of these inputs:
    /// <c>k: "a": b</c> and a JSON-style <c>"k":v</c> with no space after the colon,
    /// which block context does not allow (rule 148 needs separation after <c>:</c>).
    /// </summary>
    [Theory]
    [InlineData("k: \"a\" *b", 1, "expected a mapping key")]
    [InlineData("k: 'a' b", 1, "expected a mapping key")]
    [InlineData("k: \"a\"b", 1, "expected a mapping key")]
    [InlineData("k: 'it''s' x", 1, "expected a mapping key")]
    [InlineData("- \"a\" b\n", 1, "expected '-' to start the next entry of a block sequence")]
    [InlineData("list:\n- \"a\" b\n", 2, "expected a mapping key")]
    [InlineData("items:\n  - 'a' b\n", 2, "expected '-' to start the next entry of a block sequence")]
    [InlineData("\"a\" b", 1, "unexpected content after the end of the document; start a new document with '---'")]
    [InlineData("type: T\n\"k\" x: v\n", 2, "expected a mapping key")]
    [InlineData("k:\n  \"a\" b\n", 2, "expected a mapping key")]
    [InlineData("k: \"a\": b", 1, "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line")]
    [InlineData("\"k\":v", 1, "unexpected content after the end of the document; start a new document with '---'")]
    [InlineData("- \"k\":v", 1, "expected '-' to start the next entry of a block sequence")]
    public void Content_after_a_quoted_scalar_is_rejected(string src, int line, string message)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(src));
        Assert.Equal(line, ex.Line);
        Assert.Equal($"YAML error at line {line}: {message}", ex.Message);
    }

    /// <summary>
    /// T3 and T7 reviews: each message says what the input holds. A quoted key spread over
    /// lines is not told to be put in quotes; a <c>:</c> that starts a line after a single value
    /// is not called content after the end of the document; a value ending with <c>:</c> is not
    /// said to hold <c>': '</c>; after a quoted value, a flow collection or an alias, a <c>:</c> is
    /// never answered with "put the value in quotes". The messages never quote the input.
    /// </summary>
    [Theory]
    [InlineData("\"multi\n line\": x\n", 2, "an implicit mapping key must be on a single line; write it as an explicit key after '? ', or write the key on one line")]
    [InlineData("multi\n line: x\n", 2, "an implicit mapping key must be on a single line; write it as an explicit key after '? ', or write the key on one line")]
    [InlineData("SECRET\n: x\n", 2, "a ':' cannot start a line after the single value of a document; put a mapping key and its ':' on the same line")]
    [InlineData("\"SECRET\"\n\n  : x\n", 3, "a ':' cannot start a line after the single value of a document; put a mapping key and its ':' on the same line")]
    [InlineData("title: A:\n", 1, "a mapping value is not allowed here; if the value ends with ':', put the value in quotes")]
    [InlineData("title: A:", 1, "a mapping value is not allowed here; if the value ends with ':', put the value in quotes")]
    [InlineData("title: A:\tb\n", 1, "a mapping value is not allowed here; if the value holds ':' followed by a tab, put the value in quotes")]
    [InlineData("title: A: b\n", 1, "a mapping value is not allowed here; if the value holds ': ', put the value in quotes")]
    [InlineData("k: \"a\":\n", 1, "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line")]
    [InlineData("k: [a]:\n", 1, "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line")]
    [InlineData("k: [a]: b\n", 1, "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line")]
    [InlineData("k: &x a\nl: *x : b\n", 2, "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line")]
    [InlineData("k: 'a':\tb\n", 1, "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line")]
    public void Messages_say_what_the_input_holds(string src, int line, string message)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(src));
        Assert.Equal($"YAML error at line {line}: {message}", ex.Message);
        Assert.DoesNotContain("SECRET", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Porting rule (iii). The old subset did not parse these structures (compact
    /// nested sequences, flow-collection keys, <c>?</c> complex keys) and read them as
    /// plain strings, so the alias inside went undetected (a documented gap). The
    /// reader parses them as YAML, finds the alias, and refuses it: the document
    /// defines no anchor <c>a</c>. <c>k: - *a</c> is refused earlier, by the grammar:
    /// a block sequence cannot start on its key's line.
    /// </summary>
    [Theory]
    [InlineData("- - *a", "alias *a has no anchor")]
    [InlineData("k: - *a", "a block sequence entry is not allowed here; start the sequence on a new line")]
    [InlineData("[*a]: v", "alias *a has no anchor")]
    [InlineData("? *a", "alias *a has no anchor")]
    [InlineData("k: {? *a : b}", "alias *a has no anchor")]
    public void Structures_the_subset_did_not_parse_are_read_and_their_alias_found(string src, string message)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlValue.Parse(src));
        Assert.Equal("YAML error at line 1: " + message, ex.Message);
    }

    /// <summary>A quoted key or item followed by a colon or a comment is not trailing content.</summary>
    [Fact]
    public void Quoted_keys_and_items_with_comments_still_parse()
    {
        var m = YamlValue.Parse("\"k\": v\n'q' : w # c\nitems:\n  - \"a\" # c\n  - 'b'\n  - \"c\": 1\n").AsMapping()!;
        Assert.Equal("v", m.Get("k")!.AsString());
        Assert.Equal("w", m.Get("q")!.AsString());
        var items = m.Get("items")!.AsSequence()!;
        Assert.Equal("a", items[0].AsString());
        Assert.Equal("b", items[1].AsString());
        Assert.Equal(1L, items[2].AsMapping()!.Get("c")!.AsInt());
    }

    /// <summary>
    /// The emitter's key test, ported from the old parser's <c>SplitsAtKeyEnd</c>
    /// (which no longer exists): a key is written plain only when the reader reads
    /// <c>key: v</c> back as that key. An earlier split (<c>a: b</c>) and a trimmed
    /// key (<c> a</c>) are quoted. YAML 1.2 reads an unclosed <c>[</c>, <c>{</c> or
    /// quote inside a plain key as text, so those keys are plain now (porting rule (i)).
    /// </summary>
    [Theory]
    [InlineData("abc", true)]
    [InlineData("a[b]", true)]
    [InlineData("a\"b\"c", true)]
    [InlineData("a[b", true)]
    [InlineData("a{b", true)]
    [InlineData("a\"b", true)]
    [InlineData("a'b", true)]
    [InlineData("a: b", false)]
    [InlineData(" a", false)]
    [InlineData("a ", false)]
    public void A_key_is_written_plain_only_when_it_reads_back_as_the_key(string key, bool plain)
    {
        var map = new YamlMapping();
        map.Insert(key, new YamlString("v"));
        var text = YamlEmitter.Emit(map);
        Assert.Equal(plain, text.StartsWith(key + ": ", StringComparison.Ordinal));
        Assert.Equal(map, YamlValue.Parse(text));
    }
}
