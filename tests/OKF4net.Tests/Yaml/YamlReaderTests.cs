// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// The composer and the constructor (design §6.1): tags in the order of points 1 to 5, aliases
/// and their bounds, duplicate keys, the integer range, documents, and the node positions the
/// edit engine works from.
/// </summary>
public class YamlReaderTests
{
    // ---- tags (design §6.1, "Tags", points 1 to 5) ----

    [Fact]
    public void A_core_tag_is_applied_whatever_the_style_and_is_not_kept()
    {
        AssertValue(new YamlString("007"), "!!str 007");
        AssertValue(new YamlInt(12), "!!int \"12\"");
        AssertValue(new YamlFloat(1.0), "!!float 1");
        AssertValue(new YamlFloat(0.5), "!!float '.5'");
        AssertValue(new YamlBool(true), "!!bool TRUE");
        AssertValue(YamlNull.Instance, "!!null ''");
        AssertValue(YamlNull.Instance, "!!null");
        AssertValue(new YamlString(""), "!!str");
        AssertValue(new YamlString("7"), "!<tag:yaml.org,2002:str> 7");
        AssertValue(new YamlSequence([new YamlString("a")]), "!!seq [a]");
        AssertValue(Map(("a", new YamlString("b"))), "!!map {a: b}");
        Assert.IsType<YamlFloat>(Value("!!float 1"));
    }

    [Theory]
    [InlineData("!!int abc")]
    [InlineData("!!int 1.5")]
    [InlineData("!!int")]
    [InlineData("!!float abc")]
    [InlineData("!!bool yes")]
    [InlineData("!!null 0")]
    [InlineData("!!seq {a: b}")]
    [InlineData("!!seq a")]
    [InlineData("!!map [a]")]
    [InlineData("!!str [a]")]
    [InlineData("!!int {a: 1}")]
    [InlineData("k: !!int 99999999999999999999")]
    public void A_core_tag_that_cannot_read_its_content_is_refused(string text) =>
        Assert.Throws<YamlParseException>(() => Value(text));

    /// <summary>
    /// T5 review: a core tag refused on content that starts on a later line (a block collection,
    /// a scalar on the next line) is reported on the tag's line, not the content's.
    /// </summary>
    [Theory]
    [InlineData("k: !!int\n  - a\n", 1, "the tag !!int cannot read a sequence; fix the value or remove the tag")]
    [InlineData("type: T\nk: !!seq\n  a: b\n", 2, "the tag !!seq cannot read a mapping; fix the value or remove the tag")]
    [InlineData("k: &x !!map\n\n  - a\n", 1, "the tag !!map cannot read a sequence; fix the value or remove the tag")]
    [InlineData("k: !!bool\n  maybe\n", 1, "the tag !!bool cannot read this scalar; fix the value or remove the tag")]
    [InlineData("k: !!int [a]\n", 1, "the tag !!int cannot read a sequence; fix the value or remove the tag")]
    public void A_refused_core_tag_is_reported_on_its_own_line(string text, int line, string message)
    {
        var ex = Assert.Throws<YamlParseException>(() => Value(text));
        Assert.Equal(line, ex.Line);
        Assert.Equal($"YAML error at line {line}: {message}", ex.Message);
    }

    [Fact]
    public void The_non_specific_tag_follows_the_kind_of_the_node()
    {
        AssertValue(new YamlString("12"), "! 12");
        AssertValue(new YamlString(""), "!");
        AssertValue(new YamlSequence([new YamlString("a")]), "! [a]");
        AssertValue(Map(("a", new YamlInt(1))), "! {a: 1}");
        Assert.Null(Value("! 12").Tag);
        Assert.Null(Value("! [a]").Tag);
    }

    [Fact]
    public void Another_tag_is_kept_on_the_value_and_its_content_read_as_its_kind()
    {
        var local = Value("!x 12");
        Assert.Equal("12", Assert.IsType<YamlString>(local).Value);
        Assert.Equal("!x", local.Tag);

        var redefined = Value("%TAG !! tag:example.com,2000:app/\n---\n!!int 1 - 3\n");
        Assert.Equal("1 - 3", Assert.IsType<YamlString>(redefined).Value);
        Assert.Equal("tag:example.com,2000:app/int", redefined.Tag);

        var binary = Value("!!binary aGk=");
        Assert.Equal("aGk=", Assert.IsType<YamlString>(binary).Value);
        Assert.Equal("tag:yaml.org,2002:binary", binary.Tag);

        // YamlNull cannot carry a tag: a tagged null-looking scalar is text.
        var empty = Value("!x");
        Assert.Equal("", Assert.IsType<YamlString>(empty).Value);
        Assert.Equal("!x", empty.Tag);
        var tilde = Value("!x ~");
        Assert.Equal("~", Assert.IsType<YamlString>(tilde).Value);
        Assert.Equal("!x", tilde.Tag);

        var sequence = Value("!x [1]");
        Assert.Equal("!x", Assert.IsType<YamlSequence>(sequence).Tag);
        Assert.IsType<YamlInt>(((YamlSequence)sequence).Items[0]);
        var mapping = Value("!<tag:example.com,2000:m> {a: 1}");
        Assert.Equal("tag:example.com,2000:m", Assert.IsType<YamlMapping>(mapping).Tag);
    }

    [Fact]
    public void The_tag_characters_counted_are_those_the_values_keep()
    {
        const string Prefix = "tag:example.com,2000:app/";
        const string Directive = $"%TAG !e! {Prefix}\n---\n";

        // A tag expanded from a handle, on a scalar, a sequence, a mapping and a key: each one written is a string of its own.
        Assert.Equal(Prefix.Length + 1, Read(Directive + "a: !e!s v").RetainedTagChars);
        Assert.Equal(4 * (Prefix.Length + 1), Read(Directive + "- !e!s v\n- !e!s [a]\n- !e!m {a: 1}\n- {!e!k k: v}").RetainedTagChars);

        // Local, secondary-handle and verbatim tags are kept too, in their resolved form.
        Assert.Equal("!x".Length, Read("!x v").RetainedTagChars);
        Assert.Equal("tag:yaml.org,2002:binary".Length, Read("!!binary aGk=").RetainedTagChars);
        Assert.Equal("tag:e,2000:m".Length, Read("!<tag:e,2000:m> {a: 1}").RetainedTagChars);

        // A core tag is applied and dropped, and so is the non-specific one: nothing is kept.
        Assert.Equal(0, Read("- !!str 1\n- !!int '2'\n- !!seq [a]\n- !!map {a: b}\n- ! c").RetainedTagChars);
        Assert.Equal(0, Read("%TAG !y! tag:yaml.org,2002:\n---\n!y!str 1").RetainedTagChars);

        // An alias copy shares the string of the tag it copies.
        Assert.Equal(2 * (Prefix.Length + 1), Read(Directive + "a: &x !e!m {k: !e!s v}\nb: *x\nc: *x").RetainedTagChars);
        Assert.Equal(0, Read("").RetainedTagChars);
    }

    [Fact]
    public void The_nodes_written_out_are_counted_apart_from_alias_copies()
    {
        var read = Read("a: &s [1, !t x]\nb: {k: v}\nc: *s\nd:\n");

        // The root, the keys a b c d, the sequence and its 1 and x, the mapping and its k and v, the empty value of d:
        // the alias is not one, the nodes it copies are counted apart.
        Assert.Equal(12, read.ParsedNodes);
        Assert.Equal(3, read.ParsedCollections); // the root, the sequence, the mapping
        Assert.Equal(5, read.ParsedMappingEntries); // a b c d, and k
        Assert.Equal(1, read.RetainedTags); // !t on x; the alias shares it
        Assert.Equal(3, read.AliasCopiedNodes);

        Assert.Equal(1, Read("v").ParsedNodes);
        Assert.Equal(0, Read("v").ParsedCollections);
        Assert.Equal(0, Read("# only a comment").ParsedNodes);
        Assert.Equal(0, Read("- !!str 1\n- ! c").RetainedTags); // a core tag and the non-specific one are dropped
    }

    // ---- aliases ----

    [Fact]
    public void A_collection_alias_is_a_new_copy_and_a_scalar_alias_shares_the_value()
    {
        var collections = Read("a: &x [1, {k: v}]\nb: *x\n");
        var root = (YamlMapping)collections.Value;
        var a = root.Get("a")!;
        var b = root.Get("b")!;
        Assert.Equal(a, b);
        Assert.NotSame(a, b);
        Assert.NotSame(((YamlSequence)a).Items[1], ((YamlSequence)b).Items[1]);

        // The copied nodes are the sequence, 1, the mapping, its key k and its value v: a key
        // is a node of YAML's representation graph (YAML 1.2.2 §3.2.1), so it counts.
        Assert.Equal(5, collections.AliasCopiedNodes);
        Assert.Equal(2, collections.AliasCopiedCollections); // the sequence and the mapping: new objects, the scalars shared

        var scalars = Read("a: &x text\nb: *x\n");
        var map = (YamlMapping)scalars.Value;
        Assert.Same(map.Get("a"), map.Get("b"));
        Assert.Equal(1, scalars.AliasCopiedNodes);
        Assert.Equal(0, scalars.AliasCopiedCollections);

        // Collections copied as keys count, and so does what an alias copies through an earlier alias.
        var nested = Read("a: &x {[]: v}\nb: &y [*x]\nc: *y\n");
        Assert.Equal(2 + 3, nested.AliasCopiedCollections);
    }

    [Fact]
    public void An_alias_copy_keeps_the_tags()
    {
        var root = (YamlMapping)Value("a: &x !t [!u {k: !v w}]\nb: *x\n");
        var b = (YamlSequence)root.Get("b")!;
        Assert.Equal("!t", b.Tag);
        Assert.Equal("!u", b.Items[0].Tag);
        Assert.Equal("!v", ((YamlMapping)b.Items[0]).Get("k")!.Tag);
    }

    [Fact]
    public void An_alias_refers_to_the_most_recent_anchor_of_its_name()
    {
        AssertValue(new YamlSequence([new YamlString("x"), new YamlString("y"), new YamlString("y")]), "[&a x, &a y, *a]");
        AssertValue(new YamlSequence([new YamlString("x"), new YamlString("x")]), "&a [&a x, *a]");
    }

    [Theory]
    [InlineData("a: *y\n", "alias *y has no anchor", 1)]
    [InlineData("a: &y 1\n---\nb: *y\n", "alias *y has no anchor", 3)]
    [InlineData("a: &x [*x]\n", "alias *x refers to the node that contains it", 1)]
    [InlineData("&x {k: [1, *x]}\n", "alias *x refers to the node that contains it", 1)]
    [InlineData("&x\n? *x\n: 1\n", "alias *x refers to the node that contains it", 2)]
    public void An_alias_without_a_complete_anchor_is_refused(string text, string message, int line)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(text, 0, text.Length));
        Assert.Equal(line, ex.Line);
        Assert.EndsWith(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_alias_name_is_cut_in_the_message()
    {
        var name = new string('n', 5000);
        var text = "a: *" + name + "\n";
        var ex = Assert.Throws<YamlParseException>(() => Value(text));
        Assert.True(ex.Message.Length < 200, ex.Message);
    }

    [Fact]
    public void The_alias_node_bound_is_inclusive()
    {
        // An anchored list of 999 items: 1 000 nodes per alias.
        static string Text(int aliases) =>
            "l: &l [" + string.Join(", ", Enumerable.Repeat("x", 999)) + "]\nc: [" + string.Join(", ", Enumerable.Repeat("*l", aliases)) + "]\n";

        Assert.Equal(YamlLimits.MaxAliasCopiedNodes, Read(Text(100)).AliasCopiedNodes);
        var ex = Assert.Throws<YamlParseException>(() => Read(Text(101)));
        Assert.EndsWith("alias expansion limit exceeded: more than 100000 nodes copied by aliases", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, ex.Line);
    }

    [Fact]
    public void The_alias_text_bound_is_inclusive()
    {
        static string Text(int aliases) =>
            "s: &s " + new string('t', 1_048_576) + "\nc: [" + string.Join(", ", Enumerable.Repeat("*s", aliases)) + "]\n";

        Assert.Equal(16, Read(Text(16)).AliasCopiedNodes);

        var refused = Text(17);
        var counters = new YamlReadCounters();
        var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(refused, 0, refused.Length, counters));
        Assert.EndsWith("alias expansion limit exceeded: more than 16777216 characters copied by aliases", ex.Message, StringComparison.Ordinal);

        // Refused before any copy: the reader read the text about once and built nothing.
        Assert.True(counters.EventWork < 2L * refused.Length, $"event work {counters.EventWork} for {refused.Length} characters");
        Assert.Equal(0, counters.ConstructedValues);
    }

    /// <summary>
    /// Ruling R21 b: the tags the copies keep are written with each copy, so their characters
    /// count toward the alias-copied-character bound, a tag of 1 MiB copied 16 times being
    /// exactly the bound. A core tag, applied and dropped, keeps nothing and counts nothing.
    /// </summary>
    [Fact]
    public void The_tags_of_alias_copies_count_toward_the_alias_text_bound()
    {
        var tag = "tag:x," + new string('t', 1_048_576 - 6);
        string Collections(int aliases) =>
            "s: &s !<" + tag + "> []\nc: [" + string.Join(", ", Enumerable.Repeat("*s", aliases)) + "]\n";
        string Scalars(int aliases) =>
            "s: &s !<" + tag[..^1] + "> v\nc: [" + string.Join(", ", Enumerable.Repeat("*s", aliases)) + "]\n";

        foreach (var text in new Func<int, string>[] { Collections, Scalars })
        {
            Assert.Equal(16, Read(text(16)).AliasCopiedNodes);

            var refused = text(17);
            var counters = new YamlReadCounters();
            var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(refused, 0, refused.Length, counters));
            Assert.EndsWith("alias expansion limit exceeded: more than 16777216 characters copied by aliases", ex.Message, StringComparison.Ordinal);
            Assert.Equal(2, ex.Line);
            Assert.Equal(0, counters.ConstructedValues);
        }

        // A core tag is not kept: 16 copies of 1 MiB of text under !!str are the bound, as untagged.
        var core = "s: &s !!str " + new string('t', 1_048_576) + "\nc: [" + string.Join(", ", Enumerable.Repeat("*s", 16)) + "]\n";
        Assert.Equal(16, Read(core).AliasCopiedNodes);
    }

    /// <summary>
    /// Ruling R21 c: the block indentation alias-copied nodes would take when written (2 x each
    /// copied node's depth, the root mapping's entries at depth 1) is at most 16 MiB per
    /// document, inclusive, checked before anything is copied. Here 16 copies of a list nested
    /// 998 deep (999 000 each), one of a list nested 889 deep (792 990) and 113 copies of a
    /// scalar (2 each) at depth 1 make exactly 16 777 216; one more scalar copy passes it.
    /// </summary>
    [Fact]
    public void The_alias_indentation_bound_is_inclusive()
    {
        static string Nested(int depth) => new string('[', depth) + "x" + new string(']', depth);
        static string Text(int scalarCopies)
        {
            var text = new StringBuilder("a: &a ").Append(Nested(998)).Append("\nc: &c ").Append(Nested(889)).Append("\ns: &s x\n");
            for (var i = 0; i < 16; i++)
            {
                text.Append("b").Append(i).Append(": *a\n");
            }

            text.Append("d: *c\n");
            for (var i = 0; i < scalarCopies; i++)
            {
                text.Append("e").Append(i).Append(": *s\n");
            }

            return text.ToString();
        }

        Assert.Equal(16 * 999 + 890 + 113, Read(Text(113)).AliasCopiedNodes);

        var refused = Text(114);
        var counters = new YamlReadCounters();
        var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(refused, 0, refused.Length, counters));
        Assert.EndsWith("alias expansion limit exceeded: more than 16777216 characters of indentation copied by aliases", ex.Message, StringComparison.Ordinal);
        Assert.Equal(3 + 16 + 1 + 114, ex.Line);
        Assert.Equal(0, counters.ConstructedValues);
    }

    /// <summary>
    /// The adversarial review's shape: a mapping spine 990 deep around 40 items, anchored, then
    /// 49 aliases of it, about 5 KB of text that wrote a page of 53 MB. Refused on the alias
    /// line, before anything is copied.
    /// </summary>
    [Fact]
    public void A_deep_anchor_aliased_into_megabytes_of_indentation_is_refused()
    {
        var spine = string.Concat(Enumerable.Repeat("{a: ", 990)) + "[" + string.Join(",", Enumerable.Repeat("a", 40)) + "]" + new string('}', 990);
        var text = "x: &s " + spine + "\ny: [" + string.Join(", ", Enumerable.Repeat("*s", 49)) + "]\n";
        var counters = new YamlReadCounters();
        var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(text, 0, text.Length, counters));
        Assert.EndsWith("alias expansion limit exceeded: more than 16777216 characters of indentation copied by aliases", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, ex.Line);
        Assert.Equal(0, counters.ConstructedValues);
    }

    [Fact]
    public void A_billion_laughs_is_refused()
    {
        var text = new StringBuilder("a0: &a0 [lol, lol, lol, lol, lol, lol, lol, lol, lol, lol]\n");
        for (var level = 1; level < 10; level++)
        {
            text.Append('a').Append(level).Append(": &a").Append(level).Append(" [")
                .AppendJoin(", ", Enumerable.Repeat("*a" + (level - 1), 10)).Append("]\n");
        }

        var yaml = text.ToString();
        var counters = new YamlReadCounters();
        var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(yaml, 0, yaml.Length, counters));
        Assert.EndsWith("alias expansion limit exceeded: more than 100000 nodes copied by aliases", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, counters.ConstructedValues);
    }

    [Fact]
    public void An_alias_cannot_nest_the_value_past_the_depth_limit()
    {
        // The anchored list is 999 levels deep inside the root mapping: 1 000 in all.
        var anchored = "a: &a " + new string('[', 999) + new string(']', 999) + "\n";
        Read(anchored + "b: *a\n");
        var ex = Assert.Throws<YamlParseException>(() => Read(anchored + "b: [*a]\n"));
        Assert.Contains(YamlLimits.NestingDepthExceededMessage, ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, ex.Line);

        // Chained anchors, each within the limit in the source, would otherwise stack up.
        var chain = new StringBuilder("x0: &x0 " + new string('[', 600) + new string(']', 600) + "\n");
        chain.Append("x1: &x1 ").Append('[', 300).Append("*x0").Append(']', 300).Append('\n');
        Read(chain.ToString());
        chain.Append("x2: &x2 ").Append('[', 300).Append("*x1").Append(']', 300).Append('\n');
        var chained = Assert.Throws<YamlParseException>(() => Read(chain.ToString()));
        Assert.Contains(YamlLimits.NestingDepthExceededMessage, chained.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Alias_bounds_are_counted_per_document()
    {
        static string Document(int aliases) =>
            "---\nl: &l [" + string.Join(", ", Enumerable.Repeat("x", 999)) + "]\nc: [" + string.Join(", ", Enumerable.Repeat("*l", aliases)) + "]\n";

        var text = Document(100) + Document(100);
        var documents = YamlReader.ReadDocuments(text, 0, text.Length);
        Assert.Equal([100_000, 100_000], documents.Select(d => d.AliasCopiedNodes));
    }

    // ---- duplicate keys ----

    [Theory]
    [InlineData("a: 1\na: 2\n", 2, 1, "\"a\"")]
    [InlineData("a: 1\n\"a\": 2\n", 2, 1, "\"a\"")]
    [InlineData("1: x\n01: y\n", 2, 1, "1")]
    [InlineData(".nan: x\n.NaN: y\n", 2, 1, ".nan")]
    [InlineData("? {a: 1, b: 2}\n: x\n? {b: 2, a: 1}\n: y\n", 3, 1, "(a collection)")]
    [InlineData("k:\n  a: 1\n  a: 2\n", 3, 2, "\"a\"")]
    [InlineData("k: {a: 1, a: 2}\n", 1, 1, "\"a\"")]
    [InlineData("- [{x: 1}, {y: 1, y: 2}]\n", 1, 1, "\"y\"")]
    [InlineData("? {a: 1, a: 2}\n: x\n", 1, 1, "\"a\"")]
    [InlineData(": a\n: b\n", 2, 1, "null")]
    [InlineData("true: a\nTrue: b\n", 2, 1, "true")]
    [InlineData("0.5: a\n.5: b\n", 2, 1, "0.5")]
    [InlineData("-0.0: a\n0.0: b\n", 2, 1, "0.0")]
    [InlineData("!x a: 1\n!x 'a': 2\n", 2, 1, "!x \"a\"")]
    [InlineData("&k a: 1\n*k : 2\n", 2, 1, "\"a\"")]
    [InlineData("a: &k [1]\n? *k\n: x\n? [1]\n: y\n", 4, 2, "(a collection)")]
    public void A_duplicate_key_is_refused_with_both_lines(string text, int line, int firstLine, string display)
    {
        var ex = Assert.Throws<YamlParseException>(() => Value(text));
        Assert.Equal(line, ex.Line);
        Assert.EndsWith($"duplicate mapping key {display} (first at line {firstLine})", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1: x\n\"1\": y\n")]
    [InlineData("? [a, b]\n: x\n? [b, a]\n: y\n")]
    [InlineData("!x a: 1\na: 2\n")]
    [InlineData("1: x\n1.0: y\n")]
    [InlineData("~: x\n'': y\n")]
    [InlineData("a: 1\nb: {a: 2}\n")]
    public void Keys_yaml_holds_different_are_accepted(string text) =>
        Assert.IsType<YamlMapping>(Value(text));

    [Fact]
    public void A_long_duplicate_key_is_cut_and_its_controls_escaped_in_the_message()
    {
        var key = new string('k', 50);
        var ex = Assert.Throws<YamlParseException>(() => Value($"{key}: 1\n{key}: 2\n"));
        Assert.EndsWith($"duplicate mapping key \"{new string('k', 40)}...\" (first at line 1)", ex.Message, StringComparison.Ordinal);

        var escaped = Assert.Throws<YamlParseException>(() => Value("\"a\\nb\\\"\": 1\n\"a\\nb\\\"\": 2\n"));
        Assert.EndsWith("duplicate mapping key \"a\\nb\\\"\" (first at line 1)", escaped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_detection_work_is_linear_for_colliding_collection_keys()
    {
        // m keys that are sequences of 2 001 items, equal on the first 2 000: YamlValue's hash
        // reads 1 024 nodes, so it would give them all the same hash.
        static long KeyWork(int m)
        {
            var prefix = string.Join(", ", Enumerable.Repeat("x", 2000));
            var text = new StringBuilder();
            for (var j = 0; j < m; j++)
            {
                text.Append("? [").Append(prefix).Append(", k").Append(j).Append("]\n: ~\n");
            }

            var yaml = text.ToString();
            var counters = new YamlReadCounters();
            YamlReader.ReadDocuments(yaml, 0, yaml.Length, counters);
            return counters.KeyWork;
        }

        const int m = 200;
        var small = KeyWork(m);
        var large = KeyWork(10 * m);
        Assert.True(large <= 11 * small, $"key work {large} at 10m against {small} at m");
    }

    [Fact]
    public void Duplicate_detection_work_is_linear_in_a_chain_of_nested_keys()
    {
        // Each mapping key holds the next: a key's form must not write the keys below it again.
        static long KeyWork(int depth)
        {
            var text = new StringBuilder();
            for (var i = 0; i < depth; i++)
            {
                text.Append("{ ");
            }

            text.Append('"').Append('t', 100_000).Append('"');
            for (var i = 0; i < depth; i++)
            {
                text.Append(" : v }");
            }

            var yaml = text.ToString();
            var counters = new YamlReadCounters();
            YamlReader.ReadDocuments(yaml, 0, yaml.Length, counters);
            return counters.KeyWork;
        }

        var shallow = KeyWork(90);
        var deep = KeyWork(900);
        Assert.True(deep <= 2 * shallow, $"key work {deep} at depth 900 against {shallow} at depth 90");
    }

    [Fact]
    public void Duplicate_detection_reads_a_shared_tag_once_not_once_per_copy()
    {
        // A tagged collection aliased as the key of many mappings: every copy is a new object that
        // shares the tag's string. Interning the tag by reference makes the key work independent
        // of (tag length x copies).
        static long KeyWork(int tagLength)
        {
            var yaml = "k: &a !<tag:x,2000:" + new string('a', tagLength) + "> []\nl: ["
                + string.Join(", ", Enumerable.Repeat("{*a : 1}", 1_000)) + "]\n";
            var counters = new YamlReadCounters();
            YamlReader.ReadDocuments(yaml, 0, yaml.Length, counters);
            return counters.KeyWork;
        }

        var shortTags = KeyWork(10);
        var longTags = KeyWork(10_000);
        Assert.True(longTags <= shortTags + 4L * 10_000, $"key work {longTags} with tags of 10 000 characters against {shortTags} with tags of 10");
    }

    // ---- integers, documents ----

    [Fact]
    public void An_integer_out_of_range_is_refused_on_its_line()
    {
        var ex = Assert.Throws<YamlParseException>(() => Value("a: 1\nb: 99999999999999999999\n"));
        Assert.Equal(2, ex.Line);
        Assert.EndsWith("integer out of the signed 64-bit range; quote the value if it is an identifier", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n\n  # another\n")]
    public void No_document_reads_as_no_root(string text)
    {
        var read = YamlReader.ReadSingle(text, 0, text.Length);
        Assert.Null(read.Root);
        Assert.Same(YamlNull.Instance, read.Value);
        Assert.Equal(0, read.AliasCopiedNodes);
        Assert.Null(read.VersionDirective);
        Assert.Empty(YamlReader.ReadDocuments(text, 0, text.Length));
    }

    [Theory]
    [InlineData("a\n---\nb\n", 2)]
    [InlineData("--- a\n--- b\n", 2)]
    [InlineData("a: 1\n...\n\n# c\nb: 2\n", 5)]
    [InlineData("---\n---\n", 2)]
    public void Two_documents_are_refused_by_read_single(string text, int line)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadSingle(text, 0, text.Length));
        Assert.Equal(line, ex.Line);
        Assert.EndsWith("more than one YAML document", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, YamlReader.ReadDocuments(text, 0, text.Length).Count);
    }

    [Fact]
    public void A_document_reports_its_version_directive()
    {
        Assert.Equal("1.1", Read("%YAML 1.1\n---\na: 1\n").VersionDirective);
        Assert.Null(Read("a: 1\n").VersionDirective);
    }

    [Fact]
    public void An_explicit_empty_document_has_an_empty_scalar_root()
    {
        var read = Read("--- # nothing\n");
        Assert.NotNull(read.Root);
        Assert.Equal(YamlNodeKind.Scalar, read.Root!.Kind);
        Assert.Same(YamlNull.Instance, read.Value);
    }

    // ---- node positions ----

    [Fact]
    public void Nodes_carry_the_positions_of_their_source()
    {
        //          0         1         2         3
        //          0123456789012345678901234567890123456
        var text = "k: v # c\nt: &a !x w\n? e\n: [1, *a]\n";
        var root = Read(text).Root!;
        Assert.Equal(YamlNodeKind.Mapping, root.Kind);
        Assert.False(root.Flow);
        Assert.Equal(0, root.ContentStart);
        Assert.Equal(-1, root.IntroducerEnd);
        Assert.Equal(3, root.Entries.Count);

        var (k, v, kExplicit) = root.Entries[0];
        Assert.False(kExplicit);
        AssertSpan(k, text, "k", line: 1, introducerEnd: -1);
        AssertSpan(v, text, "v", line: 1, introducerEnd: 2);
        Assert.Equal(YamlScalarStyle.Plain, v.Style);
        Assert.Equal("v", v.ScalarText);

        var w = root.Entries[1].Value;
        AssertSpan(w, text, "w", line: 2, introducerEnd: 11);
        Assert.Equal(12, w.PropertiesStart);
        Assert.Equal("a", w.Anchor);
        Assert.Equal("!x", w.Tag);
        Assert.True(w.AnchorIsUsed);

        var (e, flow, eExplicit) = root.Entries[2];
        Assert.True(eExplicit);
        AssertSpan(e, text, "e", line: 3, introducerEnd: 21);
        Assert.Equal(YamlNodeKind.Sequence, flow.Kind);
        Assert.True(flow.Flow);
        AssertSpan(flow, text, "[1, *a]", line: 4, introducerEnd: 25);
        var alias = flow.Items[1];
        Assert.Equal(YamlNodeKind.Alias, alias.Kind);
        AssertSpan(alias, text, "*a", line: 4, introducerEnd: -1);
        Assert.Same(w, alias.AliasTarget);
        Assert.False(v.AnchorIsUsed);
        Assert.Empty(v.Items);
        Assert.Empty(v.Entries);
        Assert.Empty(flow.Entries);
    }

    [Fact]
    public void Positions_index_the_whole_text_and_lines_the_range_read()
    {
        const string prefix = "---\ntitle: before\n";
        var text = prefix + "a: |\n  x\nb: [c]\n---\nbody";
        var end = text.IndexOf("---\nbody", StringComparison.Ordinal);
        var root = YamlReader.ReadSingle(text, prefix.Length, end).Root!;
        var block = root.Entries[0].Value;
        Assert.Equal(YamlScalarStyle.Literal, block.Style);
        Assert.Equal(prefix.Length + 3, block.ContentStart);
        Assert.Equal(prefix.Length + 9, block.ContentEnd);
        Assert.Equal(1, block.Line);
        Assert.Equal("x\n", block.ScalarText);
        var b = root.Entries[1].Key;
        Assert.Equal(prefix.Length + 9, b.ContentStart);
        Assert.Equal(3, b.Line);
        Assert.Equal(end, root.Entries[1].Value.ContentEnd + 1);
    }

    [Fact]
    public void A_block_collection_ends_after_its_last_node()
    {
        var text = "a:\n  - x\n  - y # c\nb: z\n";
        var root = Read(text).Root!;
        var sequence = root.Entries[0].Value;
        Assert.Equal(YamlNodeKind.Sequence, sequence.Kind);
        Assert.Equal(text.IndexOf("- x", StringComparison.Ordinal), sequence.ContentStart);
        Assert.Equal(text.IndexOf(" # c", StringComparison.Ordinal), sequence.ContentEnd);
        Assert.Equal(text.Length - 1, root.ContentEnd);
        Assert.Equal(6, sequence.Items[0].IntroducerEnd);
    }

    [Fact]
    public void A_mapping_key_keeps_its_source_text()
    {
        var root = Read("01: a\n0x1F: b\n~: c\n").Root!;
        Assert.Equal(["01", "0x1F", "~"], root.Entries.Select(e => e.Key.ScalarText));
        Assert.Equal(["int:1", "int:31", "null"], root.Entries.Select(e => YamlCoreSchemaTests.Describe(e.Key.Value!)));
    }

    // ---- helpers ----

    private static YamlDocumentRead Read(string text) => YamlReader.ReadSingle(text, 0, text.Length);

    private static YamlValue Value(string text) => Read(text).Value;

    private static void AssertValue(YamlValue expected, string text)
    {
        var actual = Value(text);
        Assert.True(YamlValue.EqualsTreatingNaNAsEqual(expected, actual), $"{text}: expected {expected.GetType().Name}, read {actual.GetType().Name}");
    }

    private static YamlMapping Map(params (string Key, YamlValue Value)[] entries)
    {
        var map = new YamlMapping();
        foreach (var (key, value) in entries)
        {
            map.PushRaw(new YamlString(key), value);
        }

        return map;
    }

    private static void AssertSpan(YamlNode node, string text, string source, int line, int introducerEnd)
    {
        Assert.Equal(source, text[node.ContentStart..node.ContentEnd]);
        Assert.Equal(line, node.Line);
        Assert.Equal(introducerEnd, node.IntroducerEnd);
    }
}
