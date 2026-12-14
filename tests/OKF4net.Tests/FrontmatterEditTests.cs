// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// The targeted edit (design §6.5): an existing text and the wanted document give a text that
/// reads back as the expected document, written at the smallest grain of the design's table, with
/// every byte outside the replaced zones kept. Each corpus case states its whole expected text,
/// built from the input by the one difference the case names, so a byte changed anywhere else
/// fails it; the generated test checks the same thing against the zone the change may touch.
/// </summary>
public class FrontmatterEditTests
{
    private const string A =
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

    private const string AdaLine = "  - { by: human:ada, at: 2026-07-01T00:00:00Z }\n";

    /// <summary>One corpus case: the input, what the caller wants, and everything the result must be.</summary>
    private sealed record Case(
        string Input,
        YamlMapping Wanted,
        string WantedBody,
        EditGrain Grain,
        string? ExpectedText,
        YamlMapping ExpectedFrontmatter,
        string ExpectedBody);

    public static IEnumerable<object[]> CaseNumbers() => Enumerable.Range(1, 24).Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(CaseNumbers))]
    public void An_edit_touches_only_what_it_changes(int number)
    {
        var c = Build(number);
        var result = FrontmatterEdit.Apply(c.Input, c.Wanted, c.WantedBody);

        Assert.Equal(c.Grain, result.Coarsest);
        Assert.Equal(0, result.UnannouncedEscalations);
        if (c.ExpectedText is not null)
        {
            Assert.Equal(c.ExpectedText, result.Text);
        }

        var read = OkfDocument.Parse(result.Text);
        Assert.True(
            YamlValue.EqualsTreatingNaNAsEqual(c.ExpectedFrontmatter, read.Frontmatter.AsMapping()),
            $"read back:\n{read.Frontmatter.AsMapping().ToYamlString()}");
        Assert.Equal(c.ExpectedBody, read.Body);
    }

    private static Case Build(int number)
    {
        switch (number)
        {
            case 1:
                {
                    // Nothing changes; the caller gives the keys in another order, the file keeps its own.
                    var reversed = new YamlMapping();
                    foreach (var (k, v) in Fm(A).Entries.Reverse())
                    {
                        reversed.PushRaw(k, v);
                    }

                    return new Case(A, reversed, "Body.", EditGrain.None, A, Fm(A), "Body.");
                }

            case 2:
                return Edit(A, m => m.Insert("title", "MAU"), EditGrain.ScalarInPlace, A.Replace("title: 'DAU'", "title: MAU"));
            case 3:
                return Edit(A, m => m.Insert("type", "Dimension"), EditGrain.ScalarInPlace, A.Replace("type: Metric   # kind", "type: Dimension   # kind"));
            case 4:
                return Edit(A, m => m.Insert("tags", new YamlValue[] { "a", "c, d" }), EditGrain.ScalarInPlace, A.Replace("tags: [a, b]", "tags: [a, \"c, d\"]"));
            case 5:
                return Edit(
                    A,
                    m => m.Insert("verified", WithItem(m.Get("verified")!, 1, item => ((YamlMapping)item).Insert("at", "2026-08-28T09:14:00Z"))),
                    EditGrain.ScalarInPlace,
                    A.Replace(AdaLine, "  - { by: human:ada, at: 2026-08-28T09:14:00Z }\n"));
            case 6:
                return Edit(A, m => m.Insert("title", "a\nb"), EditGrain.ScalarInPlace, A.Replace("title: 'DAU'", "title: \"a\\nb\""));
            case 7:
                return Edit(A, m => m.Insert("tags", new YamlValue[] { "a", "b", "c" }), EditGrain.EntryValue, A.Replace("tags: [a, b]\n", "tags:\n  - a\n  - b\n  - c\n"));
            case 8:
                return Edit(A, m => m.Insert("type", Map(("a", 1L))), EditGrain.EntryValue, A.Replace("type: Metric   # kind\n", "type:\n  a: 1\n"));
            case 9:
                return Edit(
                    A,
                    m => m.Insert("verified", Append(m.Get("verified")!, Map(("by", "human:bob"), ("at", "2026-09-01T00:00:00Z")))),
                    EditGrain.EntryAdded,
                    A.Replace(AdaLine, AdaLine + "  -\n    by: human:bob\n    at: 2026-09-01T00:00:00Z\n"));
            case 10:
                return Edit(A, m => m.Insert("status", "draft"), EditGrain.EntryAdded, A.Replace(AdaLine, AdaLine + "status: draft\n"));
            case 11:
                return Edit(A, m => m.Remove("tags"), EditGrain.EntryRemoved, A.Replace("tags: [a, b]\n", ""));
            case 12:
                return Edit("---\na: &A old\nb: *A\ntype: T\n---\n", m => m.Insert("a", "new"), EditGrain.WholeFrontmatter, "---\na: new\nb: old\ntype: T\n---\n");
            case 13:
                return Edit(
                    "---\ndescription: |\n  line1\n  line2\ntitle: x\n---\n",
                    m => m.Insert("description", "z"),
                    EditGrain.EntryValue,
                    "---\ndescription: z\ntitle: x\n---\n");
            case 14:
                return Edit("---\ntitle:\n  long value\n---\n", m => m.Insert("title", "s"), EditGrain.EntryValue, "---\ntitle: s\n---\n");
            case 15:
                return Edit(
                    "---\nitems:\n  - a: 1\n    b: 2\n---\n",
                    m => m.Insert("items", WithItem(m.Get("items")!, 0, item => ((YamlMapping)item).Remove("a"))),
                    EditGrain.EntryValue,
                    "---\nitems:\n  -\n    b: 2\n---\n");
            case 16:
                // The brief writes `title: y`; the emitter quotes `y`, a YAML 1.1 boolean
                // (design §6.4, point 1; §13, choice 4), and the whole frontmatter is the emitter's.
                return Edit("---\n{type: T, title: x}\n---\n", m => m.Insert("title", "y"), EditGrain.WholeFrontmatter, "---\ntype: T\ntitle: \"y\"\n---\n");
            case 17:
                {
                    var crlf = A.Replace("\n", "\r\n");
                    return Edit(crlf, m => m.Insert("status", "draft"), EditGrain.EntryAdded, crlf.Replace(AdaLine.Replace("\n", "\r\n"), AdaLine.Replace("\n", "\r\n") + "status: draft\r\n"));
                }

            case 18:
                {
                    var cr = A.Replace("\n", "\r");
                    return Edit(cr, m => m.Insert("status", "draft"), EditGrain.EntryAdded, cr.Replace(AdaLine.Replace("\n", "\r"), AdaLine.Replace("\n", "\r") + "status: draft\r"));
                }

            case 19:
                return Edit("---\ntype: T\n---", m => m.Insert("status", "x"), EditGrain.EntryAdded, "---\ntype: T\nstatus: x\n---");
            case 20:
                return new Case(A, Fm(A), "Body.\n\n## More", EditGrain.None, A + "\n## More\n", Fm(A), "Body.\n\n## More");
            case 21:
                return new Case(A, Fm(A), "Other.", EditGrain.None, A[..(A.LastIndexOf("---\n", StringComparison.Ordinal) + 4)] + "\nOther.\n", Fm(A), "Other.");
            case 22:
                {
                    var wanted = Map(("type", "T"), ("title", "x"));
                    var serialized = new OkfDocument(Frontmatter.FromMapping(wanted), "Body").Serialize();
                    return new Case("---\ntype: T\ntype: U\n---\nBody\n", wanted, "Body", EditGrain.NoBase, serialized, Map(("type", "T"), ("title", "x")), "Body");
                }

            case 23:
                {
                    const string input = "---\n? [a, b]\n: v\ntype: T\n---\n";
                    var expected = Fm(input);
                    var wanted = SetCollectionKeyValue(Fm(input), "w");
                    expected = SetCollectionKeyValue(expected, "w");
                    return new Case(input, wanted, "", EditGrain.WholeFrontmatter, null, expected, "");
                }

            case 24:
                {
                    var input = A.Replace("tags: [a, b]\n", "tags: [a, b]\nthreshold: .nan\n");
                    return Edit(input, m => m.Insert("title", "MAU"), EditGrain.ScalarInPlace, input.Replace("title: 'DAU'", "title: MAU"));
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(number));
        }
    }

    /// <summary>
    /// A case whose wanted frontmatter is the input's with <paramref name="change"/> applied, which
    /// is also the expected one: the change keeps the file's key order (a new key goes last).
    /// </summary>
    private static Case Edit(string input, Action<YamlMapping> change, EditGrain grain, string expectedText)
    {
        var wanted = Fm(input);
        change(wanted);
        var expected = Fm(input);
        change(expected);
        var body = OkfDocument.Parse(input).Body;
        return new Case(input, wanted, body, grain, expectedText, expected, body);
    }

    private static YamlMapping Fm(string text) => OkfDocument.Parse(text).Frontmatter.AsMapping();

    private static YamlMapping Map(params (string Key, YamlValue Value)[] entries)
    {
        var map = new YamlMapping();
        foreach (var (key, value) in entries)
        {
            map.Insert(key, value);
        }

        return map;
    }

    private static YamlSequence WithItem(YamlValue sequence, int index, Action<YamlValue> change)
    {
        var items = ((YamlSequence)sequence).Items.ToList();
        change(items[index]);
        return new YamlSequence(items);
    }

    private static YamlSequence Append(YamlValue sequence, YamlValue item) => new([.. ((YamlSequence)sequence).Items, item]);

    private static YamlMapping SetCollectionKeyValue(YamlMapping map, string value)
    {
        var result = new YamlMapping();
        foreach (var (k, v) in map.Entries)
        {
            result.PushRaw(k, k is YamlSequence ? value : v);
        }

        return result;
    }

    // ---- other contract points --------------------------------------------------

    /// <summary>
    /// R29: the body read is compared as read, never normalised again. <c>line0\r\r\n</c> reads
    /// as a content CR then a line break: a wanted body without that CR is another body and is
    /// written; the body as read changes nothing.
    /// </summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_content_cr_before_a_line_break_is_part_of_the_body_compared(string eol)
    {
        var text = $"---{eol}type: T{eol}---{eol}{eol}line0\r\r\nline1{eol}";

        var removed = FrontmatterEdit.Apply(text, Fm(text), "line0\nline1\n");
        Assert.Equal($"---{eol}type: T{eol}---{eol}{eol}line0{eol}line1{eol}", removed.Text);
        Assert.Equal(0, removed.UnannouncedEscalations);

        Assert.Equal(text, FrontmatterEdit.Apply(text, Fm(text), "line0\r\nline1").Text);

        // Not the body read once a final line break is added: normalised once, its CRLF is a
        // line break, so the wanted body is "line0\nline1", which the edit writes.
        Assert.Equal(removed.Text, FrontmatterEdit.Apply(text, Fm(text), "line0\r\nline1\n").Text);
    }

    [Fact]
    public void A_text_without_a_frontmatter_block_has_no_base()
    {
        var wanted = Map(("type", "T"));
        var result = FrontmatterEdit.Apply("just text\n", wanted, "just text");
        Assert.Equal(EditGrain.NoBase, result.Coarsest);
        Assert.Equal(new OkfDocument(Frontmatter.FromMapping(wanted), "just text").Serialize(), result.Text);
    }

    [Fact]
    public void An_empty_block_has_no_base()
    {
        // OKF v0.3 §4: Parse refuses a block with no mapping, so the existing NoBase rule applies.
        var result = FrontmatterEdit.Apply("---\n# only a comment\n---\nbody\n", Map(("type", "T")), "body");
        Assert.Equal(EditGrain.NoBase, result.Coarsest);
        Assert.Equal("---\ntype: T\n---\n\nbody\n", result.Text);
        Assert.Equal(0, result.UnannouncedEscalations);
    }

    [Fact]
    public void A_nested_key_removed_takes_its_lines_and_leaves_its_neighbours()
    {
        const string input = "---\nm:\n  # about a\n  a: 1   # one\n  b: 2\n---\n";
        var wanted = Fm(input);
        ((YamlMapping)wanted.Get("m")!).Remove("a");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryRemoved, result.Coarsest);
        Assert.Equal("---\nm:\n  # about a\n  b: 2\n---\n", result.Text);
    }

    [Fact]
    public void Removing_every_key_of_a_nested_mapping_rewrites_its_entry()
    {
        const string input = "---\nm:\n  a: 1\nt: x\n---\n";
        var wanted = Fm(input);
        ((YamlMapping)wanted.Get("m")!).Remove("a");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryValue, result.Coarsest);
        Assert.Equal("---\nm: {}\nt: x\n---\n", result.Text);
    }

    /// <summary>
    /// A root left with no entry would not be a mapping any more once its lines go (with a
    /// <c>--- </c> marker in the block it becomes an empty document, a null root): it climbs to
    /// the whole frontmatter, as an emptied nested mapping climbs to its entry.
    /// </summary>
    [Theory]
    [InlineData("---\na: 1\n---\n")]
    [InlineData("---\n%YAML 1.2\n--- \na: 1\n---\n")]
    public void Removing_every_root_key_rewrites_the_frontmatter(string input)
    {
        var result = FrontmatterEdit.Apply(input, new YamlMapping(), "");
        Assert.Equal(EditGrain.WholeFrontmatter, result.Coarsest);
        Assert.Equal(0, result.UnannouncedEscalations);
        Assert.Equal("---\n{}\n---\n", result.Text);
    }

    [Fact]
    public void Trailing_items_removed_take_their_lines()
    {
        const string input = "---\nl:\n  - a\n  - b   # two\n  - c\nt: x\n---\n";
        var wanted = Fm(input);
        wanted.Insert("l", new YamlValue[] { "a" });
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryRemoved, result.Coarsest);
        Assert.Equal("---\nl:\n  - a\nt: x\n---\n", result.Text);
    }

    [Fact]
    public void A_change_beside_an_alias_keeps_the_anchor()
    {
        const string input = "---\na: &A old\nb: *A\nc: x\n---\n";
        var wanted = Fm(input);
        wanted.Insert("b", "other");
        wanted.Insert("c", "z");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryValue, result.Coarsest);
        Assert.Equal("---\na: &A old\nb: other\nc: z\n---\n", result.Text);
    }

    [Fact]
    public void Removing_an_entry_that_holds_a_used_anchor_rewrites_the_frontmatter()
    {
        const string input = "---\na: &A old\nb: *A\n---\n";
        var wanted = Fm(input);
        wanted.Remove("a");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.WholeFrontmatter, result.Coarsest);
        Assert.Equal("---\nb: old\n---\n", result.Text);
    }

    [Fact]
    public void A_scalar_with_a_tag_is_replaced_in_place_when_the_tag_stays()
    {
        const string input = "---\na: !x old   # c\n---\n";
        var wanted = new YamlMapping();
        wanted.Insert("a", new YamlString("new") { Tag = "!x" });
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.ScalarInPlace, result.Coarsest);
        Assert.Equal("---\na: !x new   # c\n---\n", result.Text);
    }

    [Fact]
    public void A_scalar_whose_tag_changes_is_rewritten_with_its_entry()
    {
        const string input = "---\na: !!str 5\n---\n";
        var wanted = Map(("a", 6L));
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryValue, result.Coarsest);
        Assert.Equal("---\na: 6\n---\n", result.Text);
    }

    [Fact]
    public void A_first_key_of_a_compact_mapping_is_removed_with_its_item()
    {
        const string input = "---\nl:\n  - a: 1\n    b: 2\n  - c\n---\n";
        var wanted = Fm(input);
        wanted.Insert("l", WithItem(wanted.Get("l")!, 0, item => ((YamlMapping)item).Remove("a")));
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryValue, result.Coarsest);
        Assert.Equal("---\nl:\n  -\n    b: 2\n  - c\n---\n", result.Text);
    }

    [Fact]
    public void An_explicit_key_entry_in_a_nested_mapping_rewrites_the_enclosing_entry()
    {
        const string input = "---\nm:\n  ? k\n  : v\n  o: 1\nt: x\n---\n";
        var wanted = Fm(input);
        ((YamlMapping)wanted.Get("m")!).Insert("k", "w");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.EntryValue, result.Coarsest);
        Assert.Equal("---\nm:\n  k: w\n  o: 1\nt: x\n---\n", result.Text);
    }

    [Fact]
    public void The_closing_fence_without_a_line_break_gets_one_when_the_body_changes()
    {
        var result = FrontmatterEdit.Apply("---\r\ntype: T\r\n---", Map(("type", "T")), "Now a body.");
        Assert.Equal(EditGrain.None, result.Coarsest);
        Assert.Equal("---\r\ntype: T\r\n---\r\n\r\nNow a body.\r\n", result.Text);
    }

    [Fact]
    public void A_body_that_ends_with_a_carriage_return_keeps_it_when_lines_are_added()
    {
        const string input = "---\ntype: T\n---\n\nfirst\r";
        var current = OkfDocument.Parse(input).Body;
        Assert.Equal("first\r", current);
        // The body as Parse reads it after Serialize (design §6.5, point 2): "\r\r\n" is a CR
        // that stays, then a line break.
        var result = FrontmatterEdit.Apply(input, Map(("type", "T")), "first\r\r\nsecond");
        Assert.Equal("first\r\nsecond", OkfDocument.Parse(result.Text).Body);
        Assert.StartsWith(input, result.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// In a document whose opening fence ends with a lone CR the reader takes every CR of the
    /// body for a line break, so the wanted body is read the same way: a CR or a CRLF in it is a
    /// line break, written as the file writes its own.
    /// </summary>
    [Theory]
    [InlineData("Body.\nx\ry\r\nz\r", "x\ry\rz\r", "Body.\nx\ny\nz")] // prolonged
    [InlineData("Body.\rx", "x\r", "Body.\nx")] // prolonged, the join itself a CR
    [InlineData("Body.\r\r\nx", "\rx\r", "Body.\n\nx")] // a CR then a CRLF: two line breaks
    [InlineData("Body.\r", "", "Body.")] // the body as read: nothing changes
    public void In_a_lone_cr_document_every_cr_of_the_wanted_body_is_a_line_break(string wantedBody, string added, string readBack)
    {
        const string input = "---\rtype: T\r---\r\rBody.\r";

        var result = FrontmatterEdit.Apply(input, Map(("type", "T")), wantedBody);

        Assert.Equal(input + added, result.Text);
        Assert.Equal(readBack, OkfDocument.Parse(result.Text).Body);
        Assert.Equal(EditGrain.None, result.Coarsest);
        Assert.Equal(0, result.UnannouncedEscalations);
    }

    [Fact]
    public void A_replaced_body_of_a_lone_cr_document_reads_its_crs_as_line_breaks()
    {
        var result = FrontmatterEdit.Apply("---\rtype: T\r---\r\rBody.\r", Map(("type", "T")), "Other.\r\nMore\rLast");

        Assert.Equal("---\rtype: T\r---\r\rOther.\rMore\rLast\r", result.Text);
        Assert.Equal(0, result.UnannouncedEscalations);
    }

    /// <summary>After an LF or CRLF opening fence a lone CR in a body stays the character it is.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_lone_cr_stays_content_in_an_lf_or_crlf_document(string eol)
    {
        var input = $"---{eol}type: T{eol}---{eol}{eol}Body.{eol}";

        var result = FrontmatterEdit.Apply(input, Map(("type", "T")), "Body.\na\rb");

        Assert.Equal(input + "a\rb" + eol, result.Text);
        Assert.Equal("Body.\na\rb", OkfDocument.Parse(result.Text).Body);
    }

    [Fact]
    public void Duplicate_wanted_keys_are_refused_like_the_emitter_refuses_them()
    {
        var wanted = new YamlMapping();
        wanted.PushRaw(new YamlString("a"), "1");
        wanted.PushRaw(new YamlString("a"), "2");
        Assert.Throws<YamlEmitException>(() => FrontmatterEdit.Apply("---\na: 0\n---\n", wanted, ""));
    }

    [Fact]
    public void A_deep_frontmatter_is_edited_without_recursion()
    {
        // 900 nested block mappings: a recursive walk would still fit, so the point is the
        // targeted grain at depth (the change is one line deep inside).
        var sb = new StringBuilder("---\n");
        for (var i = 0; i < 900; i++)
        {
            sb.Append(' ', i).Append("k:\n");
        }

        sb.Append(' ', 900).Append("leaf: old\n---\n");
        var input = sb.ToString();
        var wanted = Fm(input);
        var cursor = wanted;
        for (var i = 0; i < 900; i++)
        {
            cursor = (YamlMapping)cursor.Get("k")!;
        }

        cursor.Insert("leaf", "new");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal(EditGrain.ScalarInPlace, result.Coarsest);
        Assert.Equal(input.Replace("leaf: old", "leaf: new"), result.Text);
    }

    // ---- fix round 1 ------------------------------------------------------------

    /// <summary>
    /// R27: a body is unchanged when the wanted one and the one read are equal once both go
    /// through the same normalisation (Parse after Serialize); then every byte after the closing
    /// fence stays, a final blank line, a CRLF or a content CR included.
    /// </summary>
    [Theory]
    [InlineData("---\ntype: T\n---\nL1\nL2\n\n")]
    [InlineData("---\r\ntype: T\r\n---\r\nA\r\n\r\n")]
    [InlineData("---\ntype: T\n---\nX\r\n\r\n")]
    [InlineData("---\ntype: T\n---\r\r\r\n\r\nX\r\n")]
    public void A_body_handed_back_keeps_every_byte(string input)
    {
        var body = OkfDocument.Parse(input).Body;
        var unchanged = FrontmatterEdit.Apply(input, Fm(input), body);
        Assert.Equal(input, unchanged.Text);
        Assert.Equal(EditGrain.None, unchanged.Coarsest);
        Assert.Equal(0, unchanged.UnannouncedEscalations);

        var wanted = Fm(input);
        wanted.Insert("type", "U");
        var edited = FrontmatterEdit.Apply(input, wanted, body);
        Assert.Equal(input.Replace("type: T", "type: U"), edited.Text);
        Assert.Equal(EditGrain.ScalarInPlace, edited.Coarsest);
        Assert.Equal(0, edited.UnannouncedEscalations);
    }

    [Theory]
    [InlineData("---\ntype: T\n---\nL1\nL2\n\n", "More\n")]
    [InlineData("---\r\ntype: T\r\n---\r\nA\r\n\r\n", "More\r\n")]
    public void A_body_ending_with_a_blank_line_is_prolonged_after_it(string input, string appended)
    {
        var body = OkfDocument.Parse(input).Body;
        var result = FrontmatterEdit.Apply(input, Fm(input), body + "\nMore");
        Assert.Equal(input + appended, result.Text);
        Assert.Equal(body + "\nMore", OkfDocument.Parse(result.Text).Body);
        Assert.Equal(0, result.UnannouncedEscalations);
    }

    /// <summary>
    /// A closing fence ending with a lone CR in an LF file: the body's line breaks are the opening
    /// fence's, since a lone CR there is no line break of the body.
    /// </summary>
    [Fact]
    public void A_closing_fence_ending_with_a_lone_CR_in_an_LF_file_takes_the_opening_line_break()
    {
        const string input = "---\ntype: T\n---\rBody.\n";
        var replaced = FrontmatterEdit.Apply(input, Fm(input), "Other.");
        Assert.Equal("---\ntype: T\n---\n\nOther.\n", replaced.Text);
        Assert.Equal(EditGrain.None, replaced.Coarsest);
        Assert.Equal(0, replaced.UnannouncedEscalations);

        var prolonged = FrontmatterEdit.Apply(input, Fm(input), "Body.\nMore");
        Assert.Equal(input + "More\n", prolonged.Text);
        Assert.Equal(0, prolonged.UnannouncedEscalations);
    }

    /// <summary>
    /// A keep-chomped block scalar (<c>|+</c>) takes the blank lines that follow it as content: a
    /// removal right after one takes the blank lines (and the comment lines indented into it)
    /// that the scalar would otherwise absorb, so its value does not change.
    /// </summary>
    public static IEnumerable<object[]> KeepChompingCases() =>
    [
        ["---\na: |+\n  x\n\nb: 1\n\nc: 2\n---\n", "remove b", "---\na: |+\n  x\n\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\n\nb: 1\n\n---\n", "remove b", "---\na: |+\n  x\n\n---\n", "EntryRemoved"],
        ["---\nm:\n  a: |+\n    x\n\n  b: 1\n\nz: 1\n---\n", "remove m/b", "---\nm:\n  a: |+\n    x\n\nz: 1\n---\n", "EntryRemoved"],
        ["---\nl:\n  - |+\n    x\n\n  - y\n\nz: 1\n---\n", "truncate l", "---\nl:\n  - |+\n    x\n\nz: 1\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\n\nb: 1\n\nc: 2\n\nd: 3\n---\n", "remove b c", "---\na: |+\n  x\n\nd: 3\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\nb: 1\n  # about b\nc: 2\n---\n", "remove b", "---\na: |+\n  x\n# about b\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\nb: 1\n# c\nc: 2\n---\n", "remove b", "---\na: |+\n  x\n# c\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\n\n---\n", "add b", "---\na: |+\n  x\n\nb: 1\n---\n", "EntryAdded"],
        ["---\nm:\n  a: |+\n    x\n\nz: 1\n---\n", "add m/b", "---\nm:\n  a: |+\n    x\n\n  b: 1\nz: 1\n---\n", "EntryAdded"],
        ["---\na: |+\n  x\n\nb: 1\n\nc: 2\n---\n", "replace b", "---\na: |+\n  x\n\nb:\n  p: 1\n\nc: 2\n---\n", "EntryValue"],
        ["---\na: |+\n  x\n\nb: 1\n\nc: 2\n---\n", "remove b, add d", "---\na: |+\n  x\n\nc: 2\nd: 1\n---\n", "EntryRemoved"],
    ];

    [Theory]
    [MemberData(nameof(KeepChompingCases))]
    public void A_keep_chomped_scalar_keeps_its_value_beside_an_edit(string input, string change, string expectedText, string grain)
    {
        var wanted = Fm(input);
        switch (change)
        {
            case "remove b":
                wanted.Remove("b");
                break;
            case "remove m/b":
                ((YamlMapping)wanted.Get("m")!).Remove("b");
                break;
            case "truncate l":
                wanted.Insert("l", new YamlSequence([((YamlSequence)wanted.Get("l")!).Items[0]]));
                break;
            case "remove b c":
                wanted.Remove("b");
                wanted.Remove("c");
                break;
            case "add b":
                wanted.Insert("b", 1L);
                break;
            case "add m/b":
                ((YamlMapping)wanted.Get("m")!).Insert("b", 1L);
                break;
            case "replace b":
                wanted.Insert("b", Map(("p", 1L)));
                break;
            case "replace a":
                wanted.Insert("a", "z");
                break;
            case "remove b, add d":
                wanted.Remove("b");
                wanted.Insert("d", 1L);
                break;
        }

        var result = FrontmatterEdit.Apply(input, wanted, OkfDocument.Parse(input).Body);
        Assert.Equal(expectedText, result.Text);
        Assert.Equal(grain, result.Coarsest.ToString());
        Assert.Equal(0, result.UnannouncedEscalations);
        Assert.True(YamlValue.EqualsTreatingNaNAsEqual(wanted, OkfDocument.Parse(result.Text).Frontmatter.AsMapping()));
    }

    /// <summary>
    /// Round 2: after a removal right after any block scalar (<c>|</c>, <c>|-</c>, <c>&gt;</c>,
    /// <c>|+</c>, <c>|2+</c>), the whitespace-only lines the scalar would take in go, and the first
    /// comment line is re-indented to the removed entry's column, below the scalar's content, so it
    /// reads as the scalar's trail comment; every later line stays. No comment is lost.
    /// </summary>
    public static IEnumerable<object[]> BlockScalarNeighbourCases() =>
    [
        ["---\ntype: T\na: |\n  x\nb: 1\n  # about b\nc: 2\n---\n", "remove b", "---\ntype: T\na: |\n  x\n# about b\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |-\n  x\nb: 1\n  # about b\nc: 2\n---\n", "remove b", "---\na: |-\n  x\n# about b\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: >\n  x\nb: 1\n  # about b\nc: 2\n---\n", "remove b", "---\na: >\n  x\n# about b\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |\n  x\nb: 1\n     \nc: 2\n---\n", "remove b", "---\na: |\n  x\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\nb: 1\n\t# c\nc: 2\n---\n", "remove b", "---\na: |+\n  x\n# c\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |2+\n   x\nb: 1\n # c1\nc: 2\n---\n", "remove b", "---\na: |2+\n   x\n# c1\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |+\n  x\n\nb: 1\n\n  # about\n\n    # more\nc: 2\n---\n", "remove b", "---\na: |+\n  x\n\n# about\n\n    # more\nc: 2\n---\n", "EntryRemoved"],
        ["---\na: |\n  x\nb: 1\n  # about b\n---\n", "remove b", "---\na: |\n  x\n# about b\n---\n", "EntryRemoved"],
        ["---\na: |\n  x\n\nb: 1\n  # about b\nc: 2\n---\n", "remove b", "---\na: |\n  x\n\n# about b\nc: 2\n---\n", "EntryRemoved"],
        ["---\nm:\n  a: |\n    x\n  b: 1\n    # about b\n  c: 2\nz: 1\n---\n", "remove m/b", "---\nm:\n  a: |\n    x\n  # about b\n  c: 2\nz: 1\n---\n", "EntryRemoved"],
        ["---\nm:\n  a: |\n    x\nb: 1\n    # about b\nz: 1\n---\n", "remove b", "---\nm:\n  a: |\n    x\n# about b\nz: 1\n---\n", "EntryRemoved"],
        ["---\nl:\n  - |\n    x\n  - y\n    # about y\nz: 1\n---\n", "truncate l", "---\nl:\n  - |\n    x\n  # about y\nz: 1\n---\n", "EntryRemoved"],
        ["---\na: |\n  x\n # trail\nb: 1\n  # about b\nc: 2\n---\n", "remove b", "---\na: |\n  x\n # trail\n  # about b\nc: 2\n---\n", "EntryRemoved"],

        // An insertion or a replacement next to a block scalar leaves no line after it.
        ["---\na: |\n  x\n\n # trail\n---\n", "add b", "---\na: |\n  x\nb: 1\n\n # trail\n---\n", "EntryAdded"],
        ["---\nm:\n  a: |\n    x\n   # trail\nz: 1\n---\n", "add m/b", "---\nm:\n  a: |\n    x\n  b: 1\n   # trail\nz: 1\n---\n", "EntryAdded"],
        ["---\na: |\n  x\nb: 1\n  # about b\nc: 2\n---\n", "replace b", "---\na: |\n  x\nb:\n  p: 1\n  # about b\nc: 2\n---\n", "EntryValue"],
        ["---\na: |\n  x\n # trail\nb: 1\n---\n", "replace a", "---\na: z\n # trail\nb: 1\n---\n", "EntryValue"],
    ];

    [Theory]
    [MemberData(nameof(BlockScalarNeighbourCases))]
    public void A_block_scalar_keeps_its_value_and_comments_beside_an_edit(string input, string change, string expectedText, string grain) =>
        A_keep_chomped_scalar_keeps_its_value_beside_an_edit(input, change, expectedText, grain);

    /// <summary>A comment or blank line between sequence items belongs to no item: truncation takes each item's own lines.</summary>
    [Fact]
    public void Truncating_a_sequence_keeps_the_comment_lines_between_its_items()
    {
        const string input = "---\ntype: T\nlist:\n  - x\n  - y\n  # about z\n\n  - z\n# after list\n---\n";
        var wanted = Fm(input);
        wanted.Insert("list", new YamlValue[] { "x" });
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal("---\ntype: T\nlist:\n  - x\n  # about z\n\n# after list\n---\n", result.Text);
        Assert.Equal(EditGrain.EntryRemoved, result.Coarsest);
        Assert.Equal(0, result.UnannouncedEscalations);
    }

    /// <summary>
    /// Lines removed after a line ending with a lone CR, before an empty LF line: the CR and the
    /// LF would join into one CRLF. The preceding line keeps its CR, and the empty line stays one.
    /// </summary>
    [Fact]
    public void A_removal_never_joins_a_lone_CR_with_the_next_LF()
    {
        const string input = "---\ntype: T\rlit: x\n\nnext: 1\n---\n";
        var wanted = Fm(input);
        wanted.Remove("lit");
        var result = FrontmatterEdit.Apply(input, wanted, "");
        Assert.Equal("---\ntype: T\r\r\nnext: 1\n---\n", result.Text);
        Assert.Equal(EditGrain.EntryRemoved, result.Coarsest);
        Assert.Equal(0, result.UnannouncedEscalations);
    }

    /// <summary>
    /// Layouts the generator does not write (directive and document markers inside the block,
    /// keep chomping, a line break that differs from its neighbours', an indentless sequence, a
    /// flow collection over two lines, an anchor on a key): each edit keeps every other byte.
    /// </summary>
    [Fact]
    public void Unusual_layouts_keep_every_byte_outside_the_edit()
    {
        static void Check(string input, Action<YamlMapping> change, EditGrain grain, string expectedText)
        {
            var wanted = Fm(input);
            change(wanted);
            var result = FrontmatterEdit.Apply(input, wanted, OkfDocument.Parse(input).Body);
            Assert.Equal(expectedText, result.Text);
            Assert.Equal(grain, result.Coarsest);
            Assert.Equal(0, result.UnannouncedEscalations);
            Assert.True(YamlValue.EqualsTreatingNaNAsEqual(wanted, OkfDocument.Parse(result.Text).Frontmatter.AsMapping()));
        }

        Check("---\n%YAML 1.2\n--- \ntype: T\n---\n", m => m.Insert("status", "x"), EditGrain.EntryAdded, "---\n%YAML 1.2\n--- \ntype: T\nstatus: x\n---\n");
        Check("---\n--- !t\na: 1\n---\n", m => m.Insert("a", 2L), EditGrain.ScalarInPlace, "---\n--- !t\na: 2\n---\n");
        Check("---\nk: v\n...\n---\n", m => m.Insert("z", "w"), EditGrain.EntryAdded, "---\nk: v\nz: w\n...\n---\n");
        Check(
            "---\nm:\n  a: |+\n    x\n\nb: 1\n---\n",
            m => ((YamlMapping)m.Get("m")!).Insert("c", 3L),
            EditGrain.EntryAdded,
            "---\nm:\n  a: |+\n    x\n\n  c: 3\nb: 1\n---\n");

        // An insertion takes the line break of the line before it; a rewritten value, its indicator line's.
        Check("---\r\na: 1\nb: 2\r\n---\r\n", m => m.Insert("c", 3L), EditGrain.EntryAdded, "---\r\na: 1\nb: 2\r\nc: 3\r\n---\r\n");
        Check("---\r\na: 1\nb: 2\r\n---\r\n", m => m.Insert("a", new YamlValue[] { "p", "q" }), EditGrain.EntryValue, "---\r\na:\n  - p\n  - q\nb: 2\r\n---\r\n");

        Check("---\nl:\n- a\n- b\nt: x\n---\n", m => m.Insert("l", new YamlValue[] { "a", "b", "c" }), EditGrain.EntryAdded, "---\nl:\n- a\n- b\n- c\nt: x\n---\n");
        Check("---\nl:\n- a\n- b\nt: x\n---\n", m => m.Insert("l", new YamlValue[] { "a" }), EditGrain.EntryRemoved, "---\nl:\n- a\nt: x\n---\n");
        Check("---\na: [x,\n  y]\nb: x\n---\n", m => m.Insert("a", new YamlValue[] { "x", "z" }), EditGrain.ScalarInPlace, "---\na: [x,\n  z]\nb: x\n---\n");
        Check("---\n&k a: 1\nb: *k\n---\n", m => m.Insert("a", 2L), EditGrain.ScalarInPlace, "---\n&k a: 2\nb: *k\n---\n");
    }

    // ---- the generated test -----------------------------------------------------

    [Fact]
    public void Any_generated_edit_reads_back_as_the_wanted_document()
    {
        var rng = new Random(20261202);
        var grains = new Dictionary<EditGrain, int>();
        var truncations = 0;
        for (var i = 0; i < 2000; i++)
        {
            var g = GeneratedCase.Make(rng, i);
            FrontmatterEditResult result;
            try
            {
                result = FrontmatterEdit.Apply(g.Input, g.Wanted, g.WantedBody);
            }
            catch (Exception e)
            {
                Assert.Fail($"pair {i}: {e}\n--- input:\n{g.Input}\n--- change: {g.Change}");
                throw;
            }

            var context = $"pair {i}, change {g.Change}, grain {result.Coarsest}\n--- input:\n{g.Input}\n--- result:\n{result.Text}";
            Assert.True(OkfDocument.TryParse(result.Text, out var read, out var error), $"{context}\n{error}");
            Assert.True(YamlValue.EqualsTreatingNaNAsEqual(g.Expected, read!.Frontmatter.AsMapping()), context);
            Assert.True(g.ExpectedBody == read.Body, context);
            Assert.True(result.UnannouncedEscalations == 0, context);
            Assert.True(result.Coarsest != EditGrain.NoBase, context);
            if (g.WholeExpected)
            {
                Assert.True(result.Coarsest == EditGrain.WholeFrontmatter, context);
            }
            else
            {
                Assert.True(result.Coarsest is not (EditGrain.WholeFrontmatter or EditGrain.None), context);
            }

            g.AssertOnlyTheZoneChanged(result.Text, context);
            g.AssertNoCommentLost(result.Text, result.Coarsest, context);
            if (g.TruncatedFrontmatter is { } truncatedText)
            {
                FrontmatterEnvelope.Find(result.Text, out var resultEnvelope, out _);
                Assert.True(truncatedText == result.Text[..resultEnvelope.BodyStart], $"{context}\nexpected frontmatter:\n{truncatedText}");
                truncations++;
            }

            grains[result.Coarsest] = grains.GetValueOrDefault(result.Coarsest) + 1;
        }

        // A truncation of a block sequence has an exact oracle: it must be reached too.
        Assert.True(truncations >= 25, $"truncations: {truncations}");

        // The generator must reach every grain, or the test proves less than it says.
        foreach (var grain in new[] { EditGrain.ScalarInPlace, EditGrain.EntryValue, EditGrain.EntryAdded, EditGrain.EntryRemoved, EditGrain.WholeFrontmatter })
        {
            Assert.True(grains.GetValueOrDefault(grain) >= 50, $"{grain}: {grains.GetValueOrDefault(grain)} — " + string.Join(", ", grains.Select(p => $"{p.Key}={p.Value}")));
        }
    }

    /// <summary>
    /// One generated pair: a mapping written in a mix of styles (block and flow collections,
    /// plain, single- and double-quoted scalars, block scalars with keep chomping among them,
    /// values on the next line, compact collections in sequences, blank and comment lines between
    /// entries, trailing comments, LF, CRLF or CR line breaks, an anchor and its alias), and one
    /// change at a random path (a removal in a sequence may truncate it, which has an exact oracle). The test knows which root entry the change lies in, so it
    /// knows the zone the edit may touch: that entry's lines (or, for a key added to the root,
    /// the point after the last entry), and the whole block only when the change touches the
    /// anchored entry.
    /// </summary>
    private sealed class GeneratedCase
    {
        private static readonly string[] Keys =
            ["type", "title", "description", "tags", "alpha", "beta", "gamma", "delta", "eps", "zeta", "eta", "theta", "items", "owner", "status"];

        private static readonly string[] Strings =
        [
            "x", "hello world", "a:b", "c, d", "it's", "say \"hi\"", "two\nlines", "#tag", "- dash", "yes", "123", "",
            "\u00fcn\u00ef", "a [b]", "{q}", "trail ", "x # y", "2026-07-01T00:00:00Z", "human:ada", "null", "1.5",
            "tab\there", "multi\nline\ntext\n", "back\\slash", "*star", "&amp", "!bang", "50%", "kept\n\n", "kept\n",
        ];

        private const string AnchorKey = "ref";

        public required string Input { get; init; }

        public required YamlMapping Wanted { get; init; }

        public required string WantedBody { get; init; }

        public required YamlMapping Expected { get; init; }

        public required string ExpectedBody { get; init; }

        public required bool WholeExpected { get; init; }

        public required string Change { get; init; }

        /// <summary>The offsets of the input's frontmatter text the change may touch, [start, end].</summary>
        private int ZoneStart { get; init; }

        private int ZoneEnd { get; init; }

        private bool BodyChanged { get; init; }

        public static GeneratedCase Make(Random rng, int index)
        {
            var generated = new YamlMapping();
            var rootCount = rng.Next(2, 6);
            foreach (var key in Keys.OrderBy(_ => rng.Next()).Take(rootCount))
            {
                generated.Insert(key, Gen(rng, 1));
            }

            // An anchor on one root value and its alias under "ref", in one pair out of four.
            string? anchored = rng.Next(4) == 0 ? generated.Keys.ElementAt(rng.Next(generated.Count)) : null;
            if (anchored is not null)
            {
                generated.Insert(AnchorKey, generated.Get(anchored)!);
            }

            var writer = new Restyler(rng, comments: rng.Next(2) == 0);
            var fm = writer.Write(generated, anchored);
            var body = rng.Next(4) switch
            {
                0 => "",
                1 => "\nBody text.\n",
                2 => rng.Next(2) == 0 ? "\nBody.\n\nMore.\n" : "\nL1\nL2\n\n",
                _ => "No blank line.\n",
            };
            var lf = "---\n" + fm + "---\n" + body;
            var eol = rng.Next(3) switch { 0 => "\n", 1 => "\r\n", _ => "\r" };
            var input = lf.Replace("\n", eol);

            var parsed = OkfDocument.Parse(input);
            Assert.True(
                YamlValue.EqualsTreatingNaNAsEqual(generated, parsed.Frontmatter.AsMapping()),
                $"pair {index}: the generator wrote a document that does not read back:\n{input}");

            // The change, applied to a copy of the value as read; the caller may list keys in any
            // order, and the expected document is the file's order (design §6.5, point 2).
            var changed = (YamlMapping)Clone(parsed.Frontmatter.AsMapping());
            var (change, rootKey, rootAdd, truncated, removed) = ApplyChange(rng, changed);
            var wanted = rng.Next(3) == 0 ? (YamlMapping)Shuffle(rng, changed) : (YamlMapping)Clone(changed);
            var expected = (YamlMapping)InFileOrder(parsed.Frontmatter.AsMapping(), wanted);

            var currentBody = parsed.Body;
            var wantedBody = rng.Next(5) switch
            {
                0 => currentBody + "\n\nAdded line.",
                1 => "Replaced.",
                _ => currentBody,
            };
            // R27: the body is unchanged when both sides agree once normalised alike (Parse after
            // Serialize); then the body read stays, byte for byte.
            static string Normalised(string b) => OkfDocument.Parse(new OkfDocument(new Frontmatter(), b).Serialize()).Body;
            var bodyChanged = Normalised(wantedBody) != Normalised(currentBody);
            var expectedBody = bodyChanged ? Normalised(wantedBody) : currentBody;

            FrontmatterEnvelope.Find(input, out var envelope, out _);
            var root = YamlReader.ReadSingle(input, envelope.BlockStart, envelope.BlockEnd).Root!;
            // A change under the anchored entry, or under a root entry written with `?`, has no
            // grain but the whole frontmatter (design §6.5, point 4); any other one stays in its entry.
            var whole = !rootAdd && ((anchored is not null && rootKey == anchored) || writer.ExplicitRootKeys.Contains(rootKey));
            int zoneStart, zoneEnd;
            if (whole)
            {
                (zoneStart, zoneEnd) = (envelope.BlockStart, envelope.BlockEnd);
            }
            else if (rootAdd)
            {
                var last = root.Entries[^1];
                zoneStart = zoneEnd = TerminatorEnd(input, Math.Max(LastChar(last.Key), LastChar(last.Value)));
            }
            else
            {
                var entry = root.Entries.Single(e => e.Key.Value is YamlString { Value: var k } && k == rootKey);
                zoneStart = LineStart(input, entry.Key.PropertiesStart);
                zoneEnd = TerminatorEnd(input, LastChar(entry.Value));
            }

            // A removal right after a block scalar also takes the whitespace-only lines the scalar
            // would take in, and may re-indent the comment line after them: the zone reaches past them.
            if (!whole && change.StartsWith("remove", StringComparison.Ordinal))
            {
                while (zoneEnd < envelope.BlockEnd && IsWhitespaceLine(input, zoneEnd))
                {
                    zoneEnd = TerminatorEnd(input, zoneEnd);
                }

                if (zoneEnd < envelope.BlockEnd && IsCommentLine(input, zoneEnd))
                {
                    zoneEnd = TerminatorEnd(input, zoneEnd);
                }
            }

            return new GeneratedCase
            {
                Input = input,
                Wanted = wanted,
                WantedBody = wantedBody,
                Expected = expected,
                ExpectedBody = expectedBody,
                WholeExpected = whole,
                Change = change + (wantedBody == currentBody ? "" : " + body"),
                ZoneStart = zoneStart,
                ZoneEnd = zoneEnd,
                BodyChanged = bodyChanged,
                TruncatedFrontmatter = whole || truncated is null ? null : TruncationOracle(input, envelope, root, truncated),
                RemovableComments = whole ? null : removed is null ? [] : RemovedZones(input, root, removed, truncated is not null),
                CommentCheckGrain = change.StartsWith("set ", StringComparison.Ordinal) ? EditGrain.ScalarInPlace : removed is null ? EditGrain.EntryAdded : EditGrain.EntryRemoved,
                BlockStart = envelope.BlockStart,
                BlockEnd = envelope.BlockEnd,
            };
        }

        /// <summary>
        /// The zones of the input whose comment lines the edit may drop: those of the removed
        /// entry or items (for a removal; none for a set or an addition). Null when the removed
        /// node lies under an alias, a flow collection or an explicit key, where the edit climbs,
        /// and for one item taken out of a sequence (see <see cref="RemovedZones"/>).
        /// </summary>
        public List<(int Start, int End)>? RemovableComments { get; init; }

        /// <summary>
        /// The grain at which the comment check applies: the one this change makes by itself (in
        /// place for a set, an insertion for an addition, lines removed for a removal). At another
        /// grain the edit has rewritten some entry value, which takes its own comments with it.
        /// </summary>
        private EditGrain CommentCheckGrain { get; init; }

        private int BlockStart { get; init; }

        private int BlockEnd { get; init; }

        private static List<(int Start, int End)>? RemovedZones(string input, YamlNode root, List<object> removed, bool truncate)
        {
            var node = root;
            foreach (var step in removed.Take(removed.Count - 1))
            {
                if (node.Kind == YamlNodeKind.Alias || node.Flow)
                {
                    return null;
                }

                if (step is string key)
                {
                    var entry = node.Entries.Single(e => e.Key.Value is YamlString { Value: var k } && k == key);
                    if (entry.ExplicitKey)
                    {
                        return null;
                    }

                    node = entry.Value;
                }
                else
                {
                    node = node.Items[(int)step];
                }
            }

            if (node.Kind == YamlNodeKind.Alias || node.Flow)
            {
                return null;
            }

            if (removed[^1] is string removedKey)
            {
                var entry = node.Entries.Single(e => e.Key.Value is YamlString { Value: var k } && k == removedKey);
                return entry.ExplicitKey
                    ? null
                    : [(LineStart(input, entry.Key.PropertiesStart), TerminatorEnd(input, Math.Max(LastChar(entry.Key), LastChar(entry.Value))))];
            }

            // One item taken out of a sequence: the items after it move up (items pair by
            // position), so the edit may rewrite some of them as entry values, which take their
            // own comments; the grain then shows only the coarsest, EntryRemoved. Not checked.
            if (!truncate)
            {
                return null;
            }

            return [.. node.Items.Skip((int)removed[^1]).Select(item => (LineStart(input, item.IntroducerEnd - 1), TerminatorEnd(input, LastChar(item))))];
        }

        /// <summary>
        /// Every comment line of the input's frontmatter outside the removed zones is still a
        /// comment line of the result (by its text, its indentation aside): an edit that only
        /// replaces scalars in place, adds or removes entries loses no comment it does not remove.
        /// </summary>
        public void AssertNoCommentLost(string result, EditGrain grain, string context)
        {
            if (RemovableComments is not { } removable || grain != CommentCheckGrain)
            {
                return;
            }

            FrontmatterEnvelope.Find(result, out var after, out _);
            var kept = CommentLines(result, after.BlockStart, after.BlockEnd).Select(c => c.Text).ToList();
            foreach (var (offset, comment) in CommentLines(Input, BlockStart, BlockEnd))
            {
                if (removable.Any(z => offset >= z.Start && offset < z.End))
                {
                    continue;
                }

                Assert.True(kept.Remove(comment), $"{context}\nthe comment line `{comment}` at offset {offset} was lost");
            }
        }

        private static List<(int Offset, string Text)> CommentLines(string text, int start, int end)
        {
            var result = new List<(int, string)>();
            var p = start;
            while (p < end)
            {
                var next = TerminatorEnd(text, p);
                var line = text[p..next].Trim(' ', '\t', '\r', '\n');
                if (line.StartsWith('#'))
                {
                    result.Add((p, line));
                }

                p = next;
            }

            return result;
        }

        /// <summary>
        /// For a block sequence truncated from item <c>i &gt; 0</c>, reached through block
        /// collections only (no alias, no flow, no explicit key), the frontmatter text the edit
        /// must give: the input without each removed item's own lines, every comment and blank
        /// line between them kept. Null when the path leaves that case.
        /// </summary>
        public string? TruncatedFrontmatter { get; init; }

        private static string? TruncationOracle(string input, FrontmatterEnvelope envelope, YamlNode root, List<object> truncated)
        {
            var node = root;
            foreach (var step in truncated.Take(truncated.Count - 1))
            {
                if (node.Kind == YamlNodeKind.Alias || node.Flow)
                {
                    return null;
                }

                if (step is string key)
                {
                    var entry = node.Entries.Single(e => e.Key.Value is YamlString { Value: var k } && k == key);
                    if (entry.ExplicitKey)
                    {
                        return null;
                    }

                    node = entry.Value;
                }
                else
                {
                    node = node.Items[(int)step];
                }
            }

            var from = (int)truncated[^1];
            if (node.Kind != YamlNodeKind.Sequence || node.Flow || from == 0)
            {
                return null;
            }

            // Right after a block scalar (whitespace-only lines aside), the removal also handles
            // the lines the scalar would take in (the block-scalar cases test that): no exact text here.
            var scalarEnds = new HashSet<int>();
            var stack = new Stack<YamlNode>([root]);
            while (stack.TryPop(out var n))
            {
                if (n.Kind == YamlNodeKind.Scalar && n.Style is YamlScalarStyle.Literal or YamlScalarStyle.Folded)
                {
                    scalarEnds.Add(n.ContentEnd);
                }

                foreach (var child in n.Items.Concat(n.Entries.SelectMany(e => new[] { e.Key, e.Value })))
                {
                    stack.Push(child);
                }
            }

            var sb = new StringBuilder();
            var cursor = 0;
            for (var i = from; i < node.Items.Count; i++)
            {
                var start = LineStart(input, node.Items[i].IntroducerEnd - 1);
                var back = start;
                while (back > envelope.BlockStart && !scalarEnds.Contains(back) && IsWhitespaceLine(input, LineStart(input, back - 1)))
                {
                    back = LineStart(input, back - 1);
                }

                if (scalarEnds.Contains(back))
                {
                    return null;
                }

                sb.Append(input, cursor, start - cursor);
                cursor = TerminatorEnd(input, LastChar(node.Items[i]));
            }

            sb.Append(input, cursor, envelope.BodyStart - cursor);
            return sb.ToString();
        }

        /// <summary>Whether the line at <paramref name="start"/> holds only spaces and tabs.</summary>
        private static bool IsWhitespaceLine(string text, int start)
        {
            var i = start;
            while (i < text.Length && text[i] is ' ' or '\t')
            {
                i++;
            }

            return i >= text.Length || text[i] is '\n' or '\r';
        }

        /// <summary>Whether the line at <paramref name="start"/> is a comment line (blanks, then <c>#</c>).</summary>
        private static bool IsCommentLine(string text, int start)
        {
            var i = start;
            while (i < text.Length && text[i] is ' ' or '\t')
            {
                i++;
            }

            return i < text.Length && text[i] == '#';
        }

        /// <summary>
        /// Every byte of the result's frontmatter outside the zone is the input's (the common
        /// prefix reaches the zone's start and the common suffix its end), and, when the body does
        /// not change, every byte after the closing fence too.
        /// </summary>
        public void AssertOnlyTheZoneChanged(string result, string context)
        {
            FrontmatterEnvelope.Find(Input, out var before, out _);
            FrontmatterEnvelope.Find(result, out var after, out _);
            var inFm = Input[..before.BodyStart];
            var outFm = result[..after.BodyStart];
            var head = inFm[..ZoneStart];
            var tail = inFm[ZoneEnd..];
            Assert.True(outFm.StartsWith(head, StringComparison.Ordinal), $"{context}\nchanged before the zone (offset {ZoneStart})");
            Assert.True(outFm.EndsWith(tail, StringComparison.Ordinal) && outFm.Length >= head.Length + tail.Length, $"{context}\nchanged after the zone (offset {ZoneEnd})");
            if (!BodyChanged)
            {
                Assert.True(Input[before.BodyStart..] == result[after.BodyStart..], $"{context}\nthe body's bytes changed");
            }
        }

        private static int LastChar(YamlNode node) => node.ContentEnd > node.ContentStart ? node.ContentEnd - 1 : node.ContentStart;

        private static int LineStart(string text, int pos)
        {
            while (pos > 0 && text[pos - 1] is not ('\n' or '\r'))
            {
                pos--;
            }

            return pos;
        }

        /// <summary>The offset just after the terminator of the line holding <paramref name="pos"/>.</summary>
        private static int TerminatorEnd(string text, int pos)
        {
            var i = LineStart(text, pos);
            while (i < text.Length && text[i] is not ('\n' or '\r'))
            {
                i++;
            }

            if (i < text.Length && text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                return i + 2;
            }

            return Math.Min(i + 1, text.Length);
        }

        private static YamlValue Gen(Random rng, int depth)
        {
            var roll = rng.Next(depth >= 3 ? 7 : 10);
            return roll switch
            {
                // One string in six is a text that ends with line breaks: a `|`/`|+` block scalar.
                0 or 1 or 2 => rng.Next(6) == 0 ? (rng.Next(2) == 0 ? "kept\n\n" : "kept\n") : Strings[rng.Next(Strings.Length)],
                3 => new YamlInt(rng.Next(-1000, 1000)),
                4 => new YamlFloat(rng.Next(4) switch { 0 => 1.5, 1 => -0.25, 2 => 1e10, _ => double.NaN }),
                5 => new YamlBool(rng.Next(2) == 0),
                6 => YamlNull.Instance,
                7 or 8 => GenMapping(rng, depth),
                _ => new YamlSequence([.. Enumerable.Range(0, rng.Next(0, 4)).Select(_ => Gen(rng, depth + 1))]),
            };
        }

        private static YamlMapping GenMapping(Random rng, int depth)
        {
            var map = new YamlMapping();
            foreach (var key in Keys.OrderBy(_ => rng.Next()).Take(rng.Next(0, 4)))
            {
                map.Insert(key, Gen(rng, depth + 1));
            }

            return map;
        }

        private static YamlValue Clone(YamlValue value) => value switch
        {
            YamlMapping m => CloneMapping(m, m.Entries.Select(e => (e.Key, e.Value))),
            YamlSequence s => new YamlSequence([.. s.Items.Select(Clone)]) { Tag = s.Tag },
            _ => value,
        };

        private static YamlMapping CloneMapping(YamlMapping source, IEnumerable<(YamlValue Key, YamlValue Value)> entries)
        {
            var copy = new YamlMapping { Tag = source.Tag };
            foreach (var (k, v) in entries)
            {
                copy.PushRaw(k, Clone(v));
            }

            return copy;
        }

        /// <summary>
        /// The oracle of design §6.5, point 2, written plainly (the test's own, recursive): where
        /// the file and the wanted value both hold a mapping, the file's keys the wanted value keeps,
        /// in the file's order, then its new keys in its own order; where both hold a sequence,
        /// item by item; anywhere else the wanted value. String keys only, as generated.
        /// </summary>
        private static YamlValue InFileOrder(YamlValue file, YamlValue wanted)
        {
            if (file is YamlMapping fm && wanted is YamlMapping wm)
            {
                var result = new YamlMapping { Tag = wm.Tag };
                foreach (var key in fm.Keys.Where(wm.ContainsKey))
                {
                    result.Insert(key, InFileOrder(fm.Get(key)!, wm.Get(key)!));
                }

                foreach (var key in wm.Keys.Where(k => !fm.ContainsKey(k)))
                {
                    result.Insert(key, wm.Get(key)!);
                }

                return result;
            }

            if (file is YamlSequence fs && wanted is YamlSequence ws)
            {
                return new YamlSequence([.. ws.Items.Select((w, i) => i < fs.Items.Count ? InFileOrder(fs.Items[i], w) : w)]) { Tag = ws.Tag };
            }

            return wanted;
        }

        /// <summary>A copy whose mappings list their keys in a random order: what a caller may hand over.</summary>
        private static YamlValue Shuffle(Random rng, YamlValue value) => value switch
        {
            YamlMapping m => ShuffledMapping(rng, m),
            YamlSequence s => new YamlSequence([.. s.Items.Select(i => Shuffle(rng, i))]) { Tag = s.Tag },
            _ => value,
        };

        private static YamlMapping ShuffledMapping(Random rng, YamlMapping m)
        {
            var copy = new YamlMapping { Tag = m.Tag };
            foreach (var (k, v) in m.Entries.OrderBy(_ => rng.Next()).ToList())
            {
                copy.PushRaw(k, Shuffle(rng, v));
            }

            return copy;
        }

        /// <summary>
        /// Applies one change in place on <paramref name="root"/>: set a value, add a key or an
        /// item, or remove a key or an item, at a random path. Returns its description, the root
        /// key it lies under, and whether it adds a key to the root itself.
        /// </summary>
        private static (string Change, string RootKey, bool RootAdd, List<object>? Truncated, List<object>? Removed) ApplyChange(Random rng, YamlMapping root)
        {
            while (true)
            {
                var paths = new List<List<object>>();
                Collect(root, [], paths);
                var kind = rng.Next(10);
                if (kind < 4)
                {
                    // Set a value somewhere (a root value or deeper).
                    var path = paths.Where(p => p.Count > 0).ElementAt(rng.Next(paths.Count(p => p.Count > 0)));
                    var old = Get(root, path);
                    YamlValue fresh;
                    do
                    {
                        fresh = Gen(rng, path.Count);
                    }
                    while (YamlValue.EqualsTreatingNaNAsEqual(fresh, old));

                    Replace(root, path, _ => fresh);
                    return ("set " + Show(path), (string)path[0], false, null, null);
                }

                if (kind < 7)
                {
                    // Add a key to a mapping, or an item at the end of a sequence.
                    var containers = paths.Where(p => Get(root, p) is YamlMapping or YamlSequence).ToList();
                    var path = containers[rng.Next(containers.Count)];
                    var target = Get(root, path);
                    var item = Gen(rng, path.Count + 1);
                    if (target is YamlMapping m)
                    {
                        var key = Keys.Concat(["new1", "new2"]).First(k => !m.ContainsKey(k) && k != AnchorKey);
                        if (path.Count == 0)
                        {
                            root.Insert(key, item);
                            return ($"add {key} to the root", key, true, null, null);
                        }

                        Replace(root, path, v =>
                        {
                            var copy = (YamlMapping)Clone(v);
                            copy.Insert(key, item);
                            return copy;
                        });
                        return ($"add {key} to {Show(path)}", (string)path[0], false, null, null);
                    }

                    Replace(root, path, v => new YamlSequence([.. ((YamlSequence)v).Items, item]) { Tag = v.Tag });
                    return ($"append to {Show(path)}", (string)path[0], false, null, null);
                }

                // Remove a key or an item (items after it move up: sequences pair by position). One
                // time in three, a sequence is truncated from an item past its first, when it has one.
                var truncations = rng.Next(2) == 0 ? paths.Where(p => p.Count > 1 && p[^1] is int and > 0).ToList() : [];
                var removable = truncations.Count > 0 ? truncations : paths.Where(p => p.Count > 0).ToList();
                var victim = removable[rng.Next(removable.Count)];
                if (victim.Count == 1 && root.Count <= 1)
                {
                    continue;
                }

                var parent = victim.Take(victim.Count - 1).ToList();
                var last = victim[^1];

                // In a sequence, half the time the item and every item after it go (a truncation).
                var truncate = last is int && (truncations.Count > 0 || rng.Next(2) == 0);
                if (parent.Count == 0)
                {
                    root.Remove((string)last);
                }
                else
                {
                    Replace(root, parent, v => v switch
                    {
                        YamlMapping m => RemoveKey(m, (string)last),
                        YamlSequence s => new YamlSequence([.. s.Items.Where((_, i) => truncate ? i < (int)last : i != (int)last)]) { Tag = s.Tag },
                        _ => throw new InvalidOperationException(),
                    });
                }

                return ((truncate ? "remove from " : "remove ") + Show(victim), (string)victim[0], false, truncate ? victim : null, victim);
            }
        }

        private static YamlMapping RemoveKey(YamlMapping m, string key)
        {
            var copy = (YamlMapping)Clone(m);
            copy.Remove(key);
            return copy;
        }

        private static string Show(List<object> path) => string.Join("/", path);

        private static void Collect(YamlValue value, List<object> path, List<List<object>> paths)
        {
            paths.Add(path);
            switch (value)
            {
                case YamlMapping m:
                    foreach (var (k, v) in m.Entries)
                    {
                        Collect(v, [.. path, ((YamlString)k).Value], paths);
                    }

                    break;
                case YamlSequence s:
                    for (var i = 0; i < s.Items.Count; i++)
                    {
                        Collect(s.Items[i], [.. path, i], paths);
                    }

                    break;
            }
        }

        private static YamlValue Get(YamlValue root, List<object> path)
        {
            var v = root;
            foreach (var step in path)
            {
                v = step is string k ? ((YamlMapping)v).Get(k)! : ((YamlSequence)v).Items[(int)step];
            }

            return v;
        }

        /// <summary>Replaces the value at <paramref name="path"/> (not the root) by <paramref name="f"/> of it, rebuilding the sequences on the way.</summary>
        private static void Replace(YamlMapping root, List<object> path, Func<YamlValue, YamlValue> f)
        {
            root.Insert((string)path[0], ReplaceIn(root.Get((string)path[0])!, path, 1, f));
        }

        private static YamlValue ReplaceIn(YamlValue v, List<object> path, int i, Func<YamlValue, YamlValue> f)
        {
            if (i == path.Count)
            {
                return f(v);
            }

            if (path[i] is string k)
            {
                var m = (YamlMapping)v;
                m.Insert(k, ReplaceIn(m.Get(k)!, path, i + 1, f));
                return m;
            }

            var s = (YamlSequence)v;
            var items = s.Items.ToList();
            items[(int)path[i]] = ReplaceIn(items[(int)path[i]], path, i + 1, f);
            return new YamlSequence(items) { Tag = s.Tag };
        }
    }

    /// <summary>
    /// Writes a generated mapping in a random mix of the styles a hand-written frontmatter uses.
    /// Every choice is one YAML reads back as the same value; <see cref="GeneratedCase.Make"/>
    /// checks it on every document.
    /// </summary>
    private sealed class Restyler(Random rng, bool comments)
    {
        private readonly StringBuilder sb = new();

        /// <summary>The root keys written as explicit keys (<c>? k</c>): a change under one has no grain but the whole frontmatter.</summary>
        public HashSet<string> ExplicitRootKeys { get; } = [];

        /// <summary>
        /// Whether the last thing written is a keep-chomped block scalar (<c>|+</c>): a blank line
        /// after it would be its content, so none is written there.
        /// </summary>
        private bool afterKeep;

        public string Write(YamlMapping root, string? anchored)
        {
            foreach (var (k, v) in root.Entries)
            {
                Blank();
                if (comments && rng.Next(4) == 0)
                {
                    sb.Append("# note\n");
                }

                afterKeep = false;
                var key = ((YamlString)k).Value;
                if (key == "ref" && anchored is not null)
                {
                    sb.Append(Key(k)).Append(": *a1");
                    Comment();
                    sb.Append('\n');
                    continue;
                }

                if (WriteKey(k, 0))
                {
                    ExplicitRootKeys.Add(key);
                }

                AfterIndicator(v, 0, key == anchored ? "&a1" : null, seqItem: false);
            }

            return sb.ToString();
        }

        /// <summary>Writes <c>k:</c>, or, one time in ten, <c>? k</c> then <c>:</c> on the next line at <paramref name="indent"/>; true for the latter.</summary>
        private bool WriteKey(YamlValue k, int indent)
        {
            if (rng.Next(10) == 0)
            {
                sb.Append("? ").Append(Key(k)).Append('\n').Append(' ', indent).Append(':');
                return true;
            }

            sb.Append(Key(k)).Append(':');
            return false;
        }

        private static string Key(YamlValue key) => YamlEmitter.Emit(key).TrimEnd('\n');

        private void Comment()
        {
            if (comments && rng.Next(4) == 0)
            {
                sb.Append("  # c");
            }
        }

        /// <summary>A blank line, one time in five, unless it would be a keep-chomped scalar's content.</summary>
        private void Blank()
        {
            if (!afterKeep && rng.Next(3) == 0)
            {
                sb.Append('\n');
            }
        }

        /// <summary>Before an entry that is not the first of its collection: a blank line or a comment line, which belong to no entry.</summary>
        private void Between(int indent)
        {
            Blank();
            if (comments && rng.Next(4) == 0)
            {
                sb.Append(' ', indent).Append("# about\n");
            }

            afterKeep = false;
        }

        private void BlockMapping(YamlMapping m, int indent, bool firstOnLine)
        {
            var first = true;
            foreach (var (k, v) in m.Entries)
            {
                if (!first)
                {
                    Between(indent);
                }

                if (!(first && firstOnLine))
                {
                    sb.Append(' ', indent);
                }

                if (first && firstOnLine)
                {
                    sb.Append(Key(k)).Append(':');
                }
                else
                {
                    WriteKey(k, indent);
                }

                first = false;
                AfterIndicator(v, indent, null, seqItem: false);
            }
        }

        private void BlockSequence(YamlSequence s, int indent, bool firstOnLine)
        {
            var first = true;
            foreach (var item in s.Items)
            {
                if (!first)
                {
                    Between(indent);
                }

                if (!(first && firstOnLine))
                {
                    sb.Append(' ', indent);
                }

                first = false;
                sb.Append('-');
                AfterIndicator(item, indent, null, seqItem: true);
            }
        }

        /// <summary>Writes <paramref name="v"/> after a <c>:</c> or a <c>-</c> at <paramref name="indent"/>, through the end of its last line.</summary>
        private void AfterIndicator(YamlValue v, int indent, string? props, bool seqItem)
        {
            var p = props is null ? "" : " " + props;
            var nonEmpty = v is YamlMapping { IsEmpty: false } or YamlSequence { Items.Count: > 0 };
            if (nonEmpty && rng.Next(3) == 0)
            {
                sb.Append(p).Append(' ').Append(Flow(v));
                Comment();
                sb.Append('\n');
                return;
            }

            if (nonEmpty)
            {
                if (seqItem && props is null && rng.Next(2) == 0)
                {
                    // Compact: `- k: v` or `- - x`, the rest at the column of the first.
                    sb.Append(' ');
                    if (v is YamlMapping cm)
                    {
                        BlockMapping(cm, indent + 2, firstOnLine: true);
                    }
                    else
                    {
                        BlockSequence((YamlSequence)v, indent + 2, firstOnLine: true);
                    }

                    return;
                }

                sb.Append(p);
                Comment();
                sb.Append('\n');
                if (v is YamlMapping m)
                {
                    BlockMapping(m, indent + 2, firstOnLine: false);
                }
                else
                {
                    // A mapping's sequence may sit at the key's own column (indentless).
                    BlockSequence((YamlSequence)v, !seqItem && rng.Next(3) == 0 ? indent : indent + 2, firstOnLine: false);
                }

                return;
            }

            if (v is YamlString { Value: var s } && BlockScalarHeader(s) is { } header && rng.Next(4) != 0)
            {
                if (header == "|" && rng.Next(2) == 0)
                {
                    header = "|+";
                }

                // One content line folds to itself: `>`, `>-`, `>+` read as `|`, `|-`, `|+`.
                var contentLines = s.TrimEnd('\n').Split('\n');
                if (contentLines.Length == 1 && rng.Next(3) == 0)
                {
                    header = ">" + header[1..];
                }

                sb.Append(p).Append(' ').Append(header);
                Comment();
                sb.Append('\n');
                foreach (var line in contentLines)
                {
                    sb.Append(' ', indent + 2).Append(line).Append('\n');
                }

                // Keep chomping: each line break after the first is a blank line of the scalar.
                if (header[1..] == "+")
                {
                    sb.Append('\n', s.Length - s.TrimEnd('\n').Length - 1);
                    afterKeep = true;
                }

                return;
            }

            var text = Scalar(v, flow: false);
            if (props is null && rng.Next(6) == 0)
            {
                // The value on the next line.
                sb.Append('\n').Append(' ', indent + 2).Append(text);
                Comment();
                sb.Append('\n');
                AfterEntry(indent);
                return;
            }

            sb.Append(p).Append(' ').Append(text);
            Comment();
            sb.Append('\n');
            AfterEntry(indent);
        }

        /// <summary>
        /// After an entry written on one line (never after a block scalar, whose content it would
        /// be): sometimes a comment line indented past the entry, or a whitespace-only line indented
        /// further still. Neither belongs to an entry; next to a block scalar, after a removal, both
        /// would be taken in by it.
        /// </summary>
        private void AfterEntry(int indent)
        {
            if (comments && rng.Next(4) == 0)
            {
                sb.Append(' ', indent + 2).Append("# after\n");
            }
            else if (rng.Next(10) == 0)
            {
                sb.Append(' ', indent + 6).Append('\n');
            }
        }

        /// <summary>
        /// `|+` (several final line breaks), `|` (one) or `|-` (none) when <paramref name="s"/> can be
        /// written as a literal block scalar with no indentation indicator.
        /// </summary>
        private static string? BlockScalarHeader(string s)
        {
            if (!s.Contains('\n'))
            {
                return null;
            }

            var lines = s.TrimEnd('\n').Split('\n');
            if (lines.Any(l => l.Length == 0 || l[0] == ' ' || l.Any(c => c is '\t' or '\r' || char.IsControl(c))))
            {
                return null;
            }

            return s.EndsWith("\n\n", StringComparison.Ordinal) ? "|+" : s.EndsWith('\n') ? "|" : "|-";
        }

        private string Scalar(YamlValue v, bool flow)
        {
            var canonical = YamlEmitter.Emit(v).TrimEnd('\n');
            if (v is not YamlString || canonical.StartsWith('"'))
            {
                return canonical;
            }

            var mustQuote = flow && canonical.AsSpan().IndexOfAny(",[]{}:#") >= 0;
            return mustQuote || rng.Next(3) == 0 ? "'" + canonical.Replace("'", "''") + "'" : canonical;
        }

        private string Flow(YamlValue v)
        {
            var (open, close) = rng.Next(2) == 0 ? ("[", "]") : ("[ ", " ]");
            if (v is YamlSequence s)
            {
                return open + string.Join(", ", s.Items.Select(FlowItem)) + close;
            }

            var m = (YamlMapping)v;
            (open, close) = open.Length == 1 ? ("{", "}") : ("{ ", " }");
            return open + string.Join(", ", m.Entries.Select(e => Key(e.Key) + ": " + FlowItem(e.Value))) + close;
        }

        private string FlowItem(YamlValue v) =>
            v is YamlMapping { IsEmpty: false } or YamlSequence { Items.Count: > 0 } ? Flow(v) : Scalar(v, flow: true);
    }
}
