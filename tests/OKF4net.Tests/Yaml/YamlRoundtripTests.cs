// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// Round-trip invariant tests: the <c>Roundtrip</c> helper (parse -> emit ->
/// re-parse) and the tests that use it, plus the dedicated quoting/float
/// round-trip tests. This is where <see cref="YamlValue.ToYamlString"/>
/// (backed by <see cref="YamlEmitter"/>) and structural <see cref="YamlValue"/>
/// equality get exercised together.
/// </summary>
public class YamlRoundtripTests
{
    /// <summary>
    /// Round-trip helper: parse -> emit -> re-parse must produce a
    /// structurally equal value. Also asserts emitter stability (re-emitting
    /// the reparsed value reproduces the same text). Returns the original
    /// parsed value.
    /// </summary>
    private static YamlValue Roundtrip(string src)
    {
        var v = YamlValue.Parse(src);
        var emitted = v.ToYamlString();
        var reparsed = YamlValue.Parse(emitted);
        Assert.Equal(v, reparsed);
        Assert.Equal(emitted, reparsed.ToYamlString());
        return v;
    }

    [Fact]
    public void Block_mapping()
    {
        var v = Roundtrip("type: BigQuery Table\ntitle: Orders\ncount: 3\n");
        var m = v.AsMapping()!;
        Assert.Equal("BigQuery Table", m.Get("type")!.AsString());
        Assert.Equal(3L, m.Get("count")!.AsInt());
        // Key order is preserved.
        Assert.Equal(new[] { "type", "title", "count" }, m.Keys.ToArray());
    }

    [Fact]
    public void Flow_and_block_sequences()
    {
        var flow = Roundtrip("tags: [sales, orders, revenue]\n");
        Assert.Equal(3, flow.AsMapping()!.Get("tags")!.AsSequence()!.Count);
        var block = Roundtrip("tags:\n  - sales\n  - orders\n");
        var tags = block.AsMapping()!.Get("tags")!;
        Assert.Equal("sales", tags.AsSequence()![0].AsString());
    }

    [Fact]
    public void Nested_mappings()
    {
        Roundtrip("a:\n  b:\n    c: deep\n  d: 2\ne: top\n");
    }

    [Fact]
    public void Flow_mapping()
    {
        var v = Roundtrip("obj: {x: 1, y: two}\n");
        var obj = v.AsMapping()!.Get("obj")!.AsMapping()!;
        Assert.Equal(1L, obj.Get("x")!.AsInt());
        Assert.Equal("two", obj.Get("y")!.AsString());
    }

    [Fact]
    public void Strings_needing_quotes_roundtrip()
    {
        // A string that looks like a number / bool / has special chars must be
        // quoted on emit so it re-parses as a string.
        foreach (var s in new[] { "42", "true", "null", "a: b", "value # x", "", "  spaced  " })
        {
            YamlValue v = new YamlString(s);
            var m = new YamlMapping();
            m.Insert("k", v);
            var emitted = m.ToYamlString();
            var reparsed = YamlValue.Parse(emitted);
            Assert.Equal(v, reparsed.AsMapping()!.Get("k"));
        }
    }

    /// <summary>
    /// The parser now rejects anchors, aliases, tags, directives and document
    /// markers, so every string the emitter writes that starts with one of those
    /// indicators must come out quoted: as a value, a sequence item, a nested
    /// sequence item and a key.
    /// </summary>
    [Theory]
    [InlineData("&a")]
    [InlineData("*a")]
    [InlineData("!a")]
    [InlineData("!!str")]
    [InlineData("!<tag:x>")]
    [InlineData("%YAML 1.2")]
    [InlineData("%")]
    [InlineData("&")]
    [InlineData("*")]
    [InlineData("!")]
    [InlineData("& b")]
    [InlineData("...")]
    [InlineData("... x")]
    [InlineData("---")]
    [InlineData("--- x")]
    public void Strings_starting_with_a_rejected_indicator_roundtrip(string s)
    {
        var m = new YamlMapping();
        m.Insert("k", new YamlString(s));
        m.Insert("seq", new YamlSequence([new YamlString(s), new YamlSequence([new YamlString(s)])]));
        m.Insert(s, new YamlString("keyed"));

        var emitted = m.ToYamlString();
        var reparsed = YamlValue.Parse(emitted).AsMapping()!;

        Assert.Equal(m, reparsed);
        Assert.Equal(s, reparsed.Get("k")!.AsString());
        Assert.Equal("keyed", reparsed.Get(s)!.AsString());
    }

    /// <summary>
    /// The fuzz's alphabet: YAML indicators, quotes, brackets, letters, a space,
    /// a newline and a tab.
    /// </summary>
    private const string FuzzAlphabet = "&*!%@`-?:,[]{}#|>'\"abcXYZ .\n\t";

    /// <summary>
    /// 10 000 deterministic strings of length 0 to 8 over <see cref="FuzzAlphabet"/>
    /// (seed 20260915).
    /// </summary>
    private static List<string> FuzzStrings()
    {
        var rng = new Random(20260915);
        var strings = new List<string>(10_000);
        for (var n = 0; n < 10_000; n++)
        {
            var chars = new char[rng.Next(0, 9)];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = FuzzAlphabet[rng.Next(FuzzAlphabet.Length)];
            }

            strings.Add(new string(chars));
        }

        return strings;
    }

    private static YamlMapping MappingOf(string key, YamlValue value)
    {
        var m = new YamlMapping();
        m.Insert(key, value);
        return m;
    }

    /// <summary>Places <paramref name="s"/> in the named emitter position.</summary>
    private static YamlValue PlaceInPosition(string position, string s) => position switch
    {
        "top-level key" => MappingOf(s, new YamlString("v")),
        "nested key" => MappingOf("outer", MappingOf(s, new YamlString("v"))),
        "sequence-item key" => MappingOf("items", new YamlSequence([MappingOf(s, new YamlString("v"))])),
        "value" => MappingOf("k", new YamlString(s)),
        "sequence item" => MappingOf("items", new YamlSequence([new YamlString(s)])),
        "top-level scalar" => new YamlString(s),
        _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
    };

    public static TheoryData<string> FuzzPositions =>
    [
        "top-level key", "nested key", "sequence-item key", "value", "sequence item", "top-level scalar",
    ];

    /// <summary>
    /// Emit then parse must give back the same structure for every fuzzed string
    /// in every position the emitter writes a scalar: a key at the top level,
    /// nested in a mapping, and in a sequence item's mapping; a mapping value; a
    /// sequence item; and a whole document. Keys used to be judged as if they
    /// were values, so the key <c>a[b</c> was written plain and read back as the
    /// top-level string <c>a[b: v</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(FuzzPositions))]
    public void Fuzzed_strings_roundtrip_in_every_scalar_position(string position)
    {
        var failures = new List<string>();
        foreach (var s in FuzzStrings())
        {
            var value = PlaceInPosition(position, s);
            var emitted = value.ToYamlString();
            try
            {
                if (!value.Equals(YamlValue.Parse(emitted)))
                {
                    failures.Add($"{Show(s)} -> {Show(emitted)}: different structure");
                }
            }
            catch (YamlParseException e)
            {
                failures.Add($"{Show(s)} -> {Show(emitted)}: {e.Message}");
            }
        }

        Assert.True(
            failures.Count == 0,
            $"{failures.Count} of 10000 failed as {position}; first: {string.Join(" | ", failures.Take(5))}");

        static string Show(string text) => text.Replace("\n", "\\n").Replace("\t", "\\t");
    }

    /// <summary>
    /// A key the reader would misread comes out double-quoted in every key
    /// position and reads back as the same key. With the YAML 1.2 reader these
    /// are the keys that start with an indicator; a bracket or quote further in a
    /// plain key is text (porting rule (i): those rows moved to the test below).
    /// </summary>
    [Theory]
    [InlineData("[ab", "\"[ab\"")]
    [InlineData("{ab", "\"{ab\"")]
    [InlineData("\"ab", "\"\\\"ab\"")]
    [InlineData("'ab", "\"'ab\"")]
    public void Keys_the_parser_would_misread_are_quoted_and_roundtrip(string key, string quoted)
    {
        foreach (var position in new[] { "top-level key", "nested key", "sequence-item key" })
        {
            var value = PlaceInPosition(position, key);
            var emitted = value.ToYamlString();
            Assert.Contains(quoted + ": v\n", emitted, StringComparison.Ordinal);
            Assert.Equal(value, YamlValue.Parse(emitted));
        }
    }

    /// <summary>
    /// Keys the reader reads back intact keep their plain form, so no golden
    /// capture moves: ordinary keys, and keys with brackets or quotes after their
    /// first character, closed or not: YAML 1.2 reads them as text in a plain
    /// block key. The last nine rows were quoted by the old parser, which read an
    /// unclosed bracket or quote as opening a structure (porting rule (i)).
    /// </summary>
    [Theory]
    [InlineData("abc")]
    [InlineData("a-b")]
    [InlineData("a.b")]
    [InlineData("a b")]
    [InlineData("a]b")]
    [InlineData("a[b]")]
    [InlineData("a\"b\"c")]
    [InlineData("a'b''c'")]
    [InlineData("a\"b\\\"c\"")]
    [InlineData("a[b")]
    [InlineData("a{b")]
    [InlineData("a\"b")]
    [InlineData("a'b")]
    [InlineData("a[b]]c[")]
    [InlineData("a[b\"]\"")]
    [InlineData("a\"b\\")]
    [InlineData("a\"b\\\"")]
    [InlineData("a\"b\\\"c")]
    public void Keys_the_parser_reads_back_intact_stay_plain(string key)
    {
        foreach (var position in new[] { "top-level key", "nested key", "sequence-item key" })
        {
            var value = PlaceInPosition(position, key);
            var emitted = value.ToYamlString();
            Assert.EndsWith(" " + key + ": v\n", "\n " + emitted, StringComparison.Ordinal);
            Assert.Equal(value, YamlValue.Parse(emitted));
        }
    }

    /// <summary>
    /// Design §6.4, point 4, pulled forward from the emitter task (ruling R6): the
    /// reader refuses an implicit key longer than 1 024 characters, so the emitter
    /// writes such a key, and any collection key, after <c>? </c>; the value follows
    /// a bare <c>:</c>. A key of exactly 1 024 characters stays implicit.
    /// </summary>
    [Fact]
    public void An_explicit_key_is_written_for_a_collection_or_an_over_long_key()
    {
        var sequenceKey = new YamlSequence([new YamlString("a"), new YamlString("b")]);
        var mappingKey = new YamlMapping();
        mappingKey.Insert("x", new YamlInt(1));
        mappingKey.Insert("y", new YamlSequence([new YamlString("z")]));
        var keys = new YamlValue[] { sequenceKey, mappingKey, new YamlSequence([]), new YamlMapping(), new YamlString(new string('k', 1025)), new YamlString(new string('"', 1025)) };
        foreach (var key in keys)
        {
            var map = new YamlMapping();
            map.PushRaw(key, new YamlString("v"));
            var text = YamlEmitter.Emit(map);
            Assert.StartsWith("? ", text, StringComparison.Ordinal);
            Assert.EndsWith("\n: v\n", text, StringComparison.Ordinal);
            Assert.Equal(map, YamlValue.Parse(text));

            // Nested in a sequence item, with a collection value.
            var outer = new YamlSequence([map]);
            map.Insert("w", new YamlSequence([new YamlInt(1)]));
            Assert.Equal(outer, YamlValue.Parse(YamlEmitter.Emit(outer)));
        }

        Assert.Equal("? - a\n  - b\n: v\n", Emit(sequenceKey));
        // The key "y" is quoted: a YAML 1.1 reader would read it as true (design §6.4, point 1; porting rule (v)).
        Assert.Equal("? x: 1\n  \"y\":\n    - z\n: v\n", Emit(mappingKey));
        Assert.Equal("? []\n: v\n", Emit(new YamlSequence([])));

        var implicitKey = new string('k', 1024);
        Assert.Equal(implicitKey + ": v\n", Emit(new YamlString(implicitKey)));

        // Code points, as the reader counts them: 1 024 astral characters stay implicit.
        var astral = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F600), 1024));
        Assert.Equal(astral + ": v\n", Emit(new YamlString(astral)));

        static string Emit(YamlValue key)
        {
            var map = new YamlMapping();
            map.PushRaw(key, new YamlString("v"));
            return YamlEmitter.Emit(map);
        }
    }

    [Fact]
    public void Non_finite_and_large_floats_roundtrip()
    {
        // .inf / -.inf / large & tiny finite floats compare by bit pattern
        // (NaN gets a separate, special-cased assertion since NaN != NaN).
        foreach (var f in new[] { double.PositiveInfinity, double.NegativeInfinity, 1e30, -2.5e-12, 1.0 })
        {
            var m = new YamlMapping();
            m.Insert("k", new YamlFloat(f));
            var emitted = m.ToYamlString();
            var reparsed = YamlValue.Parse(emitted);
            var got = reparsed.AsMapping()!.Get("k");
            var gotFloat = Assert.IsType<YamlFloat>(got);
            Assert.Equal(BitConverter.DoubleToInt64Bits(f), BitConverter.DoubleToInt64Bits(gotFloat.Value));
        }

        // NaN is a float on the way back (compared specially).
        var nanMap = new YamlMapping();
        nanMap.Insert("k", new YamlFloat(double.NaN));
        var nanReparsed = YamlValue.Parse(nanMap.ToYamlString());
        var nanValue = Assert.IsType<YamlFloat>(nanReparsed.AsMapping()!.Get("k"));
        Assert.True(double.IsNaN(nanValue.Value));
    }

    [Fact]
    public void Emitting_a_pathologically_deep_value_throws_instead_of_overflowing_the_stack()
    {
        // Construct the deep YamlSequence directly (not via the parser,
        // which has its own independent depth guard) so this exercises
        // YamlEmitter's guard specifically. The emitter adds a depth guard so
        // a pathologically deep value throws instead of overflowing the stack.
        YamlValue v = new YamlSequence([]);
        for (var i = 0; i < 5000; i++)
        {
            v = new YamlSequence([v]);
        }

        // YamlEmitException, NOT InvalidOperationException: the type is what
        // makes this errors-as-data everywhere. Every layer that converts
        // library failures into data catches OkfException (the writer's
        // RunTool, the CLI's top-level handler); a bare
        // InvalidOperationException matched neither filter and escaped both.
        Assert.Throws<YamlEmitException>(() => v.ToYamlString());
    }

    /// <summary>
    /// A document a bundle can hold, mixing block and flow nesting up to the
    /// limit, parses AND re-emits whole: the parser and the emitter count
    /// nesting by one rule. This used to be the reachable asymmetry — the
    /// parser counted block and flow on two counters, the emitter on one, so a
    /// 450 block + 600 flow document parsed and then could not be emitted. That
    /// same document is now refused where it is read.
    /// </summary>
    [Fact]
    public void A_document_at_the_limit_re_emits_and_one_over_it_is_refused_on_read()
    {
        var document = OkfDocument.Parse(DeepYamlDocument.Text());
        var frontmatter = document.Frontmatter.AsMapping();

        Assert.Equal(frontmatter, YamlValue.Parse(frontmatter.ToYamlString()));

        var ex = Assert.Throws<DocumentParseException>(() => OkfDocument.Parse(DeepYamlDocument.Text(blockLevels: 450, flowLevels: 600)));
        Assert.Contains("nesting depth limit exceeded", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Design §6.4: the emitter can write every value the reader accepts, and reads
    /// back what it wrote. 5 000 values from a fixed seed, collections nested at most
    /// 4 deep, keys of every kind (strings, integers, floats with NaN, null,
    /// sequences, mappings, strings over the implicit-key limit), a tag on one value
    /// in ten where a tag reads back (a string or a collection), and strings over an
    /// alphabet holding every YAML indicator, line breaks, NEL, U+2028, a BOM, astral
    /// characters, blanks at either end and the YAML 1.1 look-alikes. A mapping that
    /// draws two keys YAML holds equal is drawn again.
    /// </summary>
    [Fact]
    public void Every_generated_value_reads_back_equal()
    {
        var generator = new ValueGenerator(new Random(20261201));
        var failures = new List<string>();
        for (var n = 0; n < 5_000; n++)
        {
            var value = generator.Value(depth: 0);
            string? text = null;
            try
            {
                text = YamlEmitter.Emit(value);
                if (!YamlValue.EqualsTreatingNaNAsEqual(value, YamlValue.Parse(text)))
                {
                    failures.Add($"#{n}: reads back different: {Show(text)}");
                }
            }
            catch (OkfException e)
            {
                failures.Add($"#{n}: {e.GetType().Name} {e.Message}: {Show(text ?? "(not emitted)")}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of 5000 failed; first: {string.Join(" | ", failures.Take(3))}");

        static string Show(string text)
        {
            var shown = new System.Text.StringBuilder();
            foreach (var c in text.Length > 600 ? text[..600] : text)
            {
                _ = c is >= ' ' and < (char)0x7F ? shown.Append(c) : shown.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
            }

            return shown.ToString();
        }
    }

    /// <summary>The random values of <see cref="Every_generated_value_reads_back_equal"/>.</summary>
    private sealed class ValueGenerator(Random rng)
    {
        private const int MaxDepth = 4;

        /// <summary>Alphabet units: every YAML indicator, blanks and breaks, NEL, U+2028, a BOM, astral characters.</summary>
        private static readonly string[] Units =
        [
            "-", "?", ":", ",", "[", "]", "{", "}", "#", "&", "*", "!", "|", ">", "'", "\"", "%", "@", "`",
            "\\", ".", "~", "=", "+", "_", "/", "<",
            " ", " ", "\t", "\n", "\r", "\r\n",
            ((char)0x85).ToString(), ((char)0x2028).ToString(), ((char)0xFEFF).ToString(), ((char)0xA0).ToString(), ((char)0xE9).ToString(),
            char.ConvertFromUtf32(0x1F600), char.ConvertFromUtf32(0xE0041),
            "0", "1", "7", "9", "e", "x", "a", "b", "y", "n", "N", "Y", "o",
        ];

        /// <summary>YAML 1.1 and core-schema look-alikes and other words worth drawing whole.</summary>
        private static readonly string[] Words =
        [
            "y", "Y", "n", "N", "yes", "No", "ON", "off", "0b101", "1_000", "1:30", "190:20:30", "1_0.5",
            "007", "0x1F", "1e3", ".5", "TRUE", "~", "null", "", "-", "---", "...", "- a", "a: b", "a #b",
            ".inf", "-.Inf", ".NaN", "2026-07-02", "1.2.3", "n/a", "process:nightly",
        ];

        /// <summary>Tags the reader gives back, some needing %XX escapes when written.</summary>
        private static readonly string[] Tags =
        [
            "!x", "!local/a", "!a b", "!a!b", "!" + ((char)0xE9).ToString(), "tag:yaml.org,2002:binary",
            "tag:yaml.org,2002:set", "tag:example.com,2000:app/int", "tag:example.com,2000:a,[b]",
        ];

        public YamlValue Value(int depth)
        {
            var roll = rng.Next(10);
            YamlValue value = depth >= MaxDepth || roll < 5 ? Scalar() : roll < 7 ? Sequence(depth + 1) : Mapping(depth + 1);
            return MaybeTag(value);
        }

        private YamlValue MaybeTag(YamlValue value)
        {
            if (rng.Next(10) != 0 || value is not (YamlString or YamlSequence or YamlMapping))
            {
                return value;
            }

            var tag = Tags[rng.Next(Tags.Length)];
            return value switch
            {
                YamlString s => new YamlString(s.Value) { Tag = tag },
                YamlSequence s => new YamlSequence(s.Items) { Tag = tag },
                _ => Retagged((YamlMapping)value, tag),
            };
        }

        private static YamlMapping Retagged(YamlMapping map, string tag)
        {
            var tagged = new YamlMapping { Tag = tag };
            foreach (var (key, value) in map.Entries)
            {
                tagged.PushRaw(key, value);
            }

            return tagged;
        }

        private YamlValue Scalar() => rng.Next(10) switch
        {
            0 => YamlNull.Instance,
            1 => new YamlBool(rng.Next(2) == 0),
            2 => new YamlInt(Integer()),
            3 => new YamlFloat(Float()),
            _ => new YamlString(Text()),
        };

        private long Integer() => rng.Next(6) switch
        {
            0 => long.MinValue,
            1 => long.MaxValue,
            2 => 0,
            _ => rng.NextInt64(-1_000_000, 1_000_000),
        };

        private double Float() => rng.Next(8) switch
        {
            0 => double.NaN,
            1 => double.PositiveInfinity,
            2 => double.NegativeInfinity,
            3 => -0.0,
            4 => BitConverter.Int64BitsToDouble(rng.NextInt64()) is var d && double.IsFinite(d) ? d : 1.5,
            _ => (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-20, 20)),
        };

        private string Text()
        {
            if (rng.Next(4) == 0)
            {
                return Words[rng.Next(Words.Length)];
            }

            var text = new System.Text.StringBuilder();
            for (var i = rng.Next(0, 10); i > 0; i--)
            {
                text.Append(Units[rng.Next(Units.Length)]);
            }

            if (rng.Next(6) == 0)
            {
                text.Insert(0, rng.Next(2) == 0 ? " " : "\t");
            }

            if (rng.Next(6) == 0)
            {
                text.Append(rng.Next(2) == 0 ? " " : "\t");
            }

            return text.ToString();
        }

        private YamlSequence Sequence(int depth)
        {
            var items = new YamlValue[rng.Next(0, 4)];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = Value(depth);
            }

            return new YamlSequence(items);
        }

        private YamlMapping Mapping(int depth)
        {
            while (true)
            {
                var map = new YamlMapping();
                var forms = new HashSet<string>(StringComparer.Ordinal);
                var distinct = true;
                for (var i = rng.Next(0, 4); i > 0; i--)
                {
                    var key = Key(depth);
                    Assert.True(YamlKeyComparer.TryCanonicalForm(key, 100_000, out var form));
                    distinct &= forms.Add(form);
                    map.PushRaw(key, Value(depth));
                }

                if (distinct)
                {
                    return map;
                }
            }
        }

        private YamlValue Key(int depth) => rng.Next(12) switch
        {
            0 => new YamlInt(Integer()),
            1 => new YamlFloat(Float()),
            2 => YamlNull.Instance,
            3 when depth < MaxDepth => MaybeTag(Sequence(depth + 1)),
            4 when depth < MaxDepth => MaybeTag(Mapping(depth + 1)),
            5 => new YamlString(new string('k', 1_024) + Units[rng.Next(Units.Length)]),
            _ => MaybeTag(new YamlString(Text())),
        };
    }
}
