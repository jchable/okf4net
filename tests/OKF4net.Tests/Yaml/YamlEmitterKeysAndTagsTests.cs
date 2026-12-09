// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// Design §6.4, points 2 to 4: the emitter writes a value's tag in a form that
/// needs no directive, writes a collection key or an over-long key as an explicit
/// <c>? </c> key, and refuses a mapping built in code with two keys YAML holds
/// equal.
/// </summary>
public class YamlEmitterKeysAndTagsTests
{
    private const string DuplicatePrefix = "YAML emit error: mapping has duplicate keys: ";

    private static YamlMapping Entry(YamlValue key, YamlValue value)
    {
        var map = new YamlMapping();
        map.PushRaw(key, value);
        return map;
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

    private static void AssertReadsBack(YamlValue value, string text) =>
        Assert.True(YamlValue.EqualsTreatingNaNAsEqual(value, YamlValue.Parse(text)), text);

    // ---- explicit keys ----

    [Fact]
    public void A_collection_key_is_written_as_an_explicit_key()
    {
        var keys = new YamlValue[]
        {
            new YamlSequence([new YamlString("a"), new YamlString("b")]),
            Map(("x", new YamlInt(1)), ("y", new YamlString("z"))),
            new YamlSequence([]),
            new YamlString(new string('k', 1025)),
        };
        foreach (var key in keys)
        {
            var map = Entry(key, new YamlString("v"));
            var text = YamlEmitter.Emit(map);
            Assert.StartsWith("? ", text, StringComparison.Ordinal);
            AssertReadsBack(map, text);
        }

        var implicitKey = new string('k', 1024);
        Assert.Equal(implicitKey + ": v\n", YamlEmitter.Emit(Entry(new YamlString(implicitKey), new YamlString("v"))));
    }

    /// <summary>
    /// Task 6 left nested explicit keys untested: a key that is a mapping whose own
    /// first key is a collection writes <c>? ? </c>, and so on down.
    /// </summary>
    [Fact]
    public void A_nested_explicit_key_reads_back()
    {
        var inner = Entry(new YamlSequence([new YamlString("a"), new YamlString("b")]), new YamlString("v1"));
        var outer = Entry(inner, new YamlString("v2"));
        var text = YamlEmitter.Emit(outer);
        Assert.Equal("? ? - a\n    - b\n  : v1\n: v2\n", text);
        AssertReadsBack(outer, text);

        var deeper = Entry(Entry(outer, new YamlSequence([new YamlInt(1)])), Map(("w", YamlNull.Instance)));
        AssertReadsBack(deeper, YamlEmitter.Emit(deeper));

        var inSequence = new YamlSequence([outer, Entry(new YamlSequence([outer]), outer)]);
        AssertReadsBack(inSequence, YamlEmitter.Emit(inSequence));
    }

    // ---- tags ----

    [Fact]
    public void A_tag_is_written_in_a_self_contained_form()
    {
        var local = Map(("k", new YamlString("v") { Tag = "!x" }));
        Assert.Equal("k: !x v\n", YamlEmitter.Emit(local));
        AssertReadsBack(local, YamlEmitter.Emit(local));

        var binary = Map(("k", new YamlString("AAEC") { Tag = "tag:yaml.org,2002:binary" }));
        Assert.Equal("k: !!binary AAEC\n", YamlEmitter.Emit(binary));
        AssertReadsBack(binary, YamlEmitter.Emit(binary));

        var global = Map(("k", new YamlString("42") { Tag = "tag:example.com,2000:app/int" }));
        Assert.Equal("k: !<tag:example.com,2000:app/int> \"42\"\n", YamlEmitter.Emit(global));
        AssertReadsBack(global, YamlEmitter.Emit(global));

        var blockMapping = new YamlMapping { Tag = "!m" };
        blockMapping.Insert("a", new YamlInt(1));
        var mappingValue = Map(("k", blockMapping));
        Assert.Equal("k: !m\n  a: 1\n", YamlEmitter.Emit(mappingValue));
        AssertReadsBack(mappingValue, YamlEmitter.Emit(mappingValue));

        var item = new YamlSequence([new YamlString("v") { Tag = "!i" }, new YamlSequence([new YamlString("w")]) { Tag = "!s" }]);
        var sequenceValue = Map(("k", item));
        Assert.Equal("k:\n  - !i v\n  - !s\n    - w\n", YamlEmitter.Emit(sequenceValue));
        AssertReadsBack(sequenceValue, YamlEmitter.Emit(sequenceValue));

        var root = new YamlMapping { Tag = "!root" };
        root.Insert("a", new YamlString("b"));
        var rootText = YamlEmitter.Emit(root);
        Assert.Equal("--- !root\na: b\n", rootText);
        AssertReadsBack(root, rootText);
    }

    /// <summary>
    /// Every position a tag can take: a key, an empty collection, a collection key, the
    /// value after an explicit key, a root sequence, a root scalar, an empty string.
    /// </summary>
    [Fact]
    public void A_tag_reads_back_in_every_position()
    {
        var values = new List<YamlValue>
        {
            Entry(new YamlString("k") { Tag = "!t" }, new YamlString("v")),
            Map(("e", new YamlSequence([]) { Tag = "!s" }), ("f", new YamlMapping { Tag = "!m" }), ("g", new YamlString("") { Tag = "!t" })),
            Entry(new YamlSequence([new YamlString("a")]) { Tag = "!s" }, new YamlString("v")),
            Entry(new YamlSequence([]) { Tag = "!s" }, new YamlString("v")),
            Entry(new YamlSequence([new YamlString("a")]), Map(("x", new YamlString("y"))).WithTag("!m")),
            new YamlSequence([new YamlString("a")]) { Tag = "!root" },
            new YamlString("v") { Tag = "!root" },
            new YamlMapping { Tag = "!root" },
        };
        foreach (var value in values)
        {
            AssertReadsBack(value, YamlEmitter.Emit(value));
        }

        Assert.Equal("!t k: v\n", YamlEmitter.Emit(values[0]));
        Assert.Equal("? !s\n  - a\n: v\n", YamlEmitter.Emit(values[2]));
        Assert.Equal("!root v\n", YamlEmitter.Emit(values[6]));
    }

    /// <summary>
    /// A tag's characters that a shorthand cannot hold raw are written as UTF-8
    /// <c>%XX</c> escapes, which the reader decodes back: the tag reads back the same.
    /// </summary>
    [Theory]
    [InlineData("!a!b", "!a%21b")]
    [InlineData("!a b", "!a%20b")]
    [InlineData("!a,b[c]{d}", "!a%2Cb%5Bc%5D%7Bd%7D")]
    [InlineData("!é", "!%C3%A9")]
    [InlineData("!a%b", "!a%25b")]
    [InlineData("!!x", "!%21x")]
    [InlineData("tag:yaml.org,2002:a!b", "!!a%21b")]
    [InlineData("tag:yaml.org,2002:", "!<tag:yaml.org,2002:>")]
    [InlineData("tag:example.com,2000:a b", "!<tag:example.com,2000:a%20b>")]
    [InlineData("tag:example.com,2000:a,[b]!", "!<tag:example.com,2000:a,[b]!>")]
    public void A_tag_character_a_shorthand_cannot_hold_is_escaped(string tag, string written)
    {
        var value = Map(("k", new YamlString("v") { Tag = tag }));
        var text = YamlEmitter.Emit(value);
        Assert.Equal("k: " + written + " v\n", text);
        AssertReadsBack(value, text);
    }

    /// <summary>
    /// A tag no reader gives back is refused rather than lost: the non-specific
    /// <c>!</c> and the core schema's own tags (the reader applies them and keeps no
    /// tag), a tag that is neither local nor a URI with a scheme (only a %TAG
    /// directive could write it), and a tag on a scalar other than a string (a tagged
    /// scalar reads back as text).
    /// </summary>
    [Theory]
    [InlineData("!")]
    [InlineData("")]
    [InlineData("tag:yaml.org,2002:str")]
    [InlineData("tag:yaml.org,2002:map")]
    [InlineData("foo")]
    [InlineData("1x:y")]
    public void A_tag_the_reader_would_not_give_back_is_refused(string tag)
    {
        var e = Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(Map(("k", new YamlString("v") { Tag = tag }))));
        Assert.StartsWith("YAML emit error: tag ", e.Message, StringComparison.Ordinal);
        Assert.EndsWith(YamlEmitter.UnwritableTagMessage, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_tag_on_a_scalar_other_than_a_string_is_refused()
    {
        foreach (var scalar in new YamlValue[] { new YamlInt(1) { Tag = "!x" }, new YamlFloat(1.5) { Tag = "!x" }, new YamlBool(true) { Tag = "!x" } })
        {
            var e = Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(Map(("k", scalar))));
            Assert.Equal("YAML emit error: tag !x on a scalar that is not a string: " + YamlEmitter.TaggedNonStringMessage, e.Message);
        }
    }

    /// <summary>
    /// The reader refuses more than <c>YamlLimits.MaxResolvedTagChars</c> characters of tags
    /// resolved through a handle in one document; a verbatim tag does not count. Seventeen
    /// values carrying a local tag of 1 000 000 characters: the first sixteen are written as
    /// shorthands (16 000 000 characters), the seventeenth would pass the bound and is written
    /// verbatim, so the text reads back.
    /// </summary>
    [Fact]
    public void Shorthand_tags_past_the_readers_bound_are_written_verbatim()
    {
        var tag = "!" + new string('a', 999_999);
        var map = new YamlMapping();
        for (var i = 0; i < 17; i++)
        {
            map.PushRaw(new YamlString("k" + i), new YamlString("v") { Tag = tag });
        }

        var text = YamlEmitter.Emit(map);
        Assert.Equal(1, text.Split('\n').Count(line => line.StartsWith("k16: !<!aaa", StringComparison.Ordinal)));
        Assert.Equal(16, text.Split('\n').Count(line => line.Contains(": !aaa", StringComparison.Ordinal)));
        AssertReadsBack(map, text);
    }

    // ---- duplicate keys ----

    [Fact]
    public void A_mapping_with_duplicate_keys_is_refused()
    {
        var twice = new YamlMapping();
        twice.PushRaw(new YamlString("a"), new YamlInt(1));
        twice.PushRaw(new YamlString("a"), new YamlInt(2));
        Assert.Equal(DuplicatePrefix + "\"a\"", Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(twice)).Message);

        // `1` and `01` cannot be built in code: both are the integer 1.
        var ints = new YamlMapping();
        ints.PushRaw(new YamlInt(1), new YamlString("x"));
        ints.PushRaw(new YamlInt(1), new YamlString("y"));
        Assert.Equal(DuplicatePrefix + "1", Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(ints)).Message);

        var maps = new YamlMapping();
        maps.PushRaw(Map(("a", new YamlInt(1)), ("b", new YamlInt(2))), new YamlString("x"));
        maps.PushRaw(Map(("b", new YamlInt(2)), ("a", new YamlInt(1))), new YamlString("y"));
        Assert.Equal(DuplicatePrefix + "(a collection)", Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(maps)).Message);

        // Nested, and NaN equal to NaN as YAML holds keys.
        var nans = new YamlMapping();
        nans.PushRaw(new YamlFloat(double.NaN), new YamlString("x"));
        nans.PushRaw(new YamlFloat(double.NaN), new YamlString("y"));
        var e = Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(Map(("outer", new YamlSequence([nans])))));
        Assert.Equal(DuplicatePrefix + ".nan", e.Message);

        // A tagged duplicate shows its tag, as the reader's message does.
        var tagged = new YamlMapping();
        tagged.PushRaw(new YamlString("a") { Tag = "!t" }, new YamlInt(1));
        tagged.PushRaw(new YamlString("a") { Tag = "!t" }, new YamlInt(2));
        Assert.Equal(DuplicatePrefix + "!t \"a\"", Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(tagged)).Message);
    }

    [Fact]
    public void Keys_yaml_holds_different_are_not_duplicates()
    {
        var map = new YamlMapping();
        map.PushRaw(new YamlString("a"), new YamlInt(1));
        map.PushRaw(new YamlString("a") { Tag = "!t" }, new YamlInt(2));
        map.PushRaw(new YamlInt(1), new YamlInt(3));
        map.PushRaw(new YamlFloat(1.0), new YamlInt(4));
        map.PushRaw(new YamlString("1"), new YamlInt(5));
        map.PushRaw(new YamlSequence([new YamlString("a")]), new YamlInt(6));
        map.PushRaw(new YamlSequence([new YamlString("a")]) { Tag = "!s" }, new YamlInt(7));
        AssertReadsBack(map, YamlEmitter.Emit(map));
    }

    [Fact]
    public void A_self_containing_key_is_refused_never_loops()
    {
        var self = new YamlMapping();
        self.Insert("a", new YamlInt(1));
        self.PushRaw(new YamlString("b"), self);

        var holder = new YamlMapping();
        holder.PushRaw(self, new YamlString("x"));
        holder.PushRaw(new YamlString("y"), new YamlString("z"));
        var e = Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(holder));
        Assert.Equal("YAML emit error: mapping key too large to compare", e.Message);

        // Alone in its mapping there is nothing to compare: the nesting rule refuses it.
        var alone = Entry(self, new YamlString("x"));
        e = Assert.Throws<YamlEmitException>(() => YamlEmitter.Emit(alone));
        Assert.Equal("YAML emit error: " + YamlLimits.NestingDepthExceededMessage, e.Message);
    }
}

/// <summary>Test helper: a mapping given a tag after it was filled.</summary>
internal static class YamlMappingTestExtensions
{
    public static YamlMapping WithTag(this YamlMapping map, string tag)
    {
        var tagged = new YamlMapping { Tag = tag };
        foreach (var (key, value) in map.Entries)
        {
            tagged.PushRaw(key, value);
        }

        return tagged;
    }
}
