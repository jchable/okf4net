// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Tests.Yaml.Suite;
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// The event reader's bounds, its counted work, its <c>%YAML</c> handling, its source marks and
/// the input characters it accepts (design §6.1; YAML 1.2.2 §5.2 for the byte order mark).
/// </summary>
public class YamlEventReaderTests
{
    private static List<YamlEvent> Read(string text) => YamlSuiteEventTests.ReadAll(text, 0, text.Length);

    private static string Events(string text) => SuiteEventNotation.Format(Read(text));

    [Fact]
    public void A_document_nested_past_the_limit_is_refused()
    {
        static string Flow(int depth) => new string('[', depth) + new string(']', depth);

        static string BlockMappings(int depth)
        {
            var text = new StringBuilder();
            for (var i = 0; i < depth; i++)
            {
                text.Append(' ', i).Append(i == depth - 1 ? "k: v\n" : "k:\n");
            }

            return text.ToString();
        }

        foreach (var build in new Func<int, string>[] { Flow, BlockMappings })
        {
            Read(build(YamlLimits.MaxNestingDepth));
            var ex = Assert.Throws<YamlParseException>(() => Read(build(YamlLimits.MaxNestingDepth + 1)));
            Assert.Contains(YamlLimits.NestingDepthExceededMessage, ex.Message, StringComparison.Ordinal);
        }
    }

    public static TheoryData<string> WorkFamilies => new()
    {
        "long-plain-line", "deep-flow", "many-anchors", "many-short-keys",
        "flow-key-spanning-the-input", "many-documents", "folded-lines", "quoted-lines", "deep-flow-mappings",
    };

    [Theory]
    [MemberData(nameof(WorkFamilies))]
    public void Reading_costs_work_linear_in_the_input(string family)
    {
        const int n = 10_000;
        var small = Work(Build(family, n));
        var large = Work(Build(family, 10 * n));
        Assert.True(large <= 11 * small, $"{family}: work {large} at 10n against {small} at n");

        static string Build(string family, int n)
        {
            var text = new StringBuilder();
            switch (family)
            {
                case "long-plain-line":
                    text.Append('a', n);
                    break;
                case "deep-flow":
                    for (var group = 0; group < n / 1000; group++)
                    {
                        text.Append("- ").Append('[', 999).Append(']', 999).Append('\n');
                    }

                    break;
                case "many-anchors":
                    for (var k = 0; k < n; k++)
                    {
                        text.Append("- &a").Append(k).Append(" x\n");
                    }

                    break;
                case "many-short-keys":
                    for (var k = 0; k < n; k++)
                    {
                        text.Append('k').Append(k).Append(": v\n");
                    }

                    break;
                case "flow-key-spanning-the-input":
                    // A flow mapping key may span lines without bound: every token stays queued
                    // until its ':' is found.
                    text.Append("{ [");
                    for (var k = 0; k < n; k++)
                    {
                        text.Append('a').Append(k).Append(": b,\n");
                    }

                    text.Append("]: v }\n");
                    break;
                case "many-documents":
                    for (var k = 0; k < n; k++)
                    {
                        text.Append("--- &a").Append(k).Append(" !t x\n...\n");
                    }

                    break;
                case "folded-lines":
                    text.Append("k: >\n");
                    for (var k = 0; k < n; k++)
                    {
                        text.Append(k % 3 == 0 ? "" : "  word ").Append(k % 5 == 0 ? "\n" : "\r\n");
                    }

                    break;
                case "quoted-lines":
                    text.Append("k: \"");
                    for (var k = 0; k < n; k++)
                    {
                        text.Append(k % 3 == 0 ? "  \\" : "  w \\t ").Append('\n');
                    }

                    text.Append("  \"\n");
                    break;
                case "deep-flow-mappings":
                    for (var group = 0; group < n / 1000; group++)
                    {
                        text.Append("- ");
                        for (var d = 0; d < 499; d++)
                        {
                            text.Append("{k:\n  ");
                        }

                        text.Append('v').Append('}', 499).Append('\n');
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(family));
            }

            return text.ToString();
        }

        static long Work(string text)
        {
            var reader = new YamlEventReader(text, 0, text.Length);
            while (reader.Next().Kind != YamlEventKind.StreamEnd)
            {
            }

            Assert.True(reader.WorkCount >= text.Length, "every character is examined at least once");
            return reader.WorkCount;
        }
    }

    [Fact]
    public void A_yaml_directive_of_another_major_version_is_refused()
    {
        var ex = Assert.Throws<YamlParseException>(() => Read("%YAML 2.0\n---\na: b\n"));
        Assert.Contains("unsupported YAML version 2.0", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, ex.Line);

        foreach (var version in new[] { "1.1", "1.3", "1.2" })
        {
            var start = Read($"%YAML {version}\n---\na: b\n").Single(e => e.Kind == YamlEventKind.DocumentStart);
            Assert.Equal(version, start.Version);
            Assert.True(start.Explicit);
        }

        Assert.Null(Read("a: b\n").Single(e => e.Kind == YamlEventKind.DocumentStart).Version);
    }

    [Fact]
    public void The_reader_returns_stream_end_last_then_refuses_to_go_on()
    {
        var reader = new YamlEventReader("a\n", 0, 2);
        while (reader.Next().Kind != YamlEventKind.StreamEnd)
        {
        }

        Assert.Throws<InvalidOperationException>(() => reader.Next());
    }

    [Theory]
    [InlineData("k: v # c\n- x\n")]
    [InlineData("k: v # c\n")]
    [InlineData("k:   v\n")]
    [InlineData("k: v")]
    [InlineData("k:\tv\r\n")]
    public void Marks_point_into_the_source(string text)
    {
        // Only the first document is a mapping in the first input; the second line is refused by
        // the parser after the scalar has been read, so read the events up to the value.
        var reader = new YamlEventReader(text, 0, text.Length);
        YamlEvent e;
        do
        {
            e = reader.Next();
        }
        while (!(e.Kind == YamlEventKind.Scalar && e.Value == "v"));

        Assert.Equal("v", text[e.Start..e.End]);
        Assert.Equal(text.IndexOf(':', StringComparison.Ordinal) + 1, e.IntroducerEnd);
        Assert.Equal(e.Start, e.PropertiesStart);
        Assert.Equal(1, e.Line);
    }

    [Fact]
    public void Marks_of_keys_entries_properties_and_collections()
    {
        const string text = "a:\n  - &x !t b\n  - c: 'd'\n";
        var events = Read(text);
        var b = events.Single(e => e.Value == "b");
        Assert.Equal("b", text[b.Start..b.End]);
        Assert.Equal(text.IndexOf("&x", StringComparison.Ordinal), b.PropertiesStart);
        Assert.Equal(text.IndexOf('-', StringComparison.Ordinal) + 1, b.IntroducerEnd);
        Assert.Equal("x", b.Anchor);
        Assert.Equal("!t", b.Tag);
        Assert.Equal(2, b.Line);

        var key = events.Single(e => e.Value == "c");
        Assert.Equal(-1, key.IntroducerEnd);
        var value = events.Single(e => e.Value == "d");
        Assert.Equal("'d'", text[value.Start..value.End]);
        Assert.Equal(text.LastIndexOf(':') + 1, value.IntroducerEnd);

        var inner = events.Single(e => e.Kind == YamlEventKind.MappingStart && e.Line == 3);
        Assert.Equal(text.LastIndexOf('-') + 1, inner.IntroducerEnd);
        Assert.Equal(text.IndexOf("c:", StringComparison.Ordinal), inner.Start);

        var sequence = events.Single(e => e.Kind == YamlEventKind.SequenceStart);
        Assert.Equal(text.IndexOf('-', StringComparison.Ordinal), sequence.Start);
        Assert.Equal(text.IndexOf(':', StringComparison.Ordinal) + 1, sequence.IntroducerEnd);
        var sequenceEnd = events.Single(e => e.Kind == YamlEventKind.SequenceEnd);
        Assert.Equal(text.Length - 1, sequenceEnd.End);
    }

    [Fact]
    public void A_block_scalar_ends_after_the_line_break_of_its_last_line()
    {
        const string text = "a: |\n  t\n";
        var scalar = Read(text).Single(e => e.Value == "t\n");
        Assert.Equal(text.Length, scalar.End);
        Assert.Equal(text.IndexOf('|', StringComparison.Ordinal), scalar.Start);

        const string crlf = "a: >-\r\n  t\r\n  u\r\n\r\nb: c\r\n";
        var folded = Read(crlf).Single(e => e.Value == "t u");
        Assert.Equal(crlf.IndexOf("b:", StringComparison.Ordinal) - 2, folded.End);

        const string keep = "a: |+\r  t\r\r\rb: c\r";
        var kept = Read(keep).Single(e => e.Value == "t\n\n\n");
        Assert.Equal(keep.IndexOf("b:", StringComparison.Ordinal), kept.End);

        // A last line the end of the text cuts reads as if a line break ended it (yaml-test-suite
        // L24T/01): clipped, the value keeps one.
        const string eof = "a: |\n  t";
        Assert.Equal(eof.Length, Read(eof).Single(e => e.Value == "t\n").End);
    }

    [Fact]
    public void A_flow_collection_spans_its_brackets()
    {
        const string text = "k: &a [x, {y: z}]  # c\n";
        var events = Read(text);
        var start = events.Single(e => e.Kind == YamlEventKind.SequenceStart);
        var end = events.Single(e => e.Kind == YamlEventKind.SequenceEnd);
        Assert.True(start.Flow);
        Assert.Equal(text.IndexOf('[', StringComparison.Ordinal), start.Start);
        Assert.Equal(text.IndexOf("&a", StringComparison.Ordinal), start.PropertiesStart);
        Assert.Equal(text.IndexOf(']', StringComparison.Ordinal) + 1, end.End);
        Assert.Equal("a", start.Anchor);
    }

    [Fact]
    public void Lines_and_marks_are_relative_to_the_start_of_the_range()
    {
        const string before = "---\r\ntitle: x\r\n";
        const string yaml = "a: b\r\nc: d\r\n";
        var text = before + yaml + "---\nbody\n";
        var events = YamlSuiteEventTests.ReadAll(text, before.Length, before.Length + yaml.Length);
        var d = events.Single(e => e.Value == "d");
        Assert.Equal(2, d.Line);
        Assert.Equal("d", text[d.Start..d.End]);

        var ex = Assert.Throws<YamlParseException>(() =>
            YamlSuiteEventTests.ReadAll(before + "a: b\nc: d: e\n", before.Length, before.Length + 13));
        Assert.Equal(2, ex.Line);
    }

    [Theory]
    [InlineData("\uFEFFa: b\n")]
    [InlineData("\uFEFF# comment\na: b\n")]
    [InlineData("\uFEFF---\na: b\n")]
    [InlineData("\uFEFF%YAML 1.2\n---\na: b\n")]
    [InlineData("a: b\n...\n\uFEFF---\nc: d\n")]
    [InlineData("a: b\n...\n\uFEFFc: d\n")]
    [InlineData("a: b\n\uFEFF---\nc: d\n")]
    [InlineData("a: b\n\uFEFF# comment\n---\nc: d\n")]
    [InlineData("a: b\n\uFEFF\n...\n")]
    [InlineData("--- x\n\uFEFF--- y\n")]
    [InlineData("x\n\uFEFF---\ny\n")]
    [InlineData("x\n\uFEFF...\n")]
    [InlineData("--- x\n\uFEFF# c\n--- y\n")]
    [InlineData("--- |\nx\n\uFEFF--- y\n")]
    [InlineData("a: \"\uFEFF\"\n")]
    [InlineData("a: '\uFEFF'\n")]
    public void A_byte_order_mark_is_accepted_before_a_document(string text)
    {
        var events = Read(text);
        Assert.Equal(YamlEventKind.StreamEnd, events[^1].Kind);
    }

    [Fact]
    public void A_byte_order_mark_is_not_content_nor_indentation()
    {
        Assert.Equal(Events("a:\n  b: c\n"), Events("\uFEFFa:\n  b: c\n"));
        Assert.Equal("+STR\n+DOC\n=VAL \"\uFEFF\n-DOC\n-STR\n", Events("\"\uFEFF\"\n"));
    }

    [Theory]
    [InlineData("a: \uFEFFb\n")]
    [InlineData("a: b\uFEFF\n")]
    [InlineData("a: b\n\uFEFFc: d\n")]
    [InlineData("a: b\n\uFEFF# comment\nc: d\n")]
    [InlineData("a: b # \uFEFF\n")]
    [InlineData("[a, \uFEFF]\n")]
    [InlineData("a: |\n  \uFEFFb\n")]
    [InlineData("- a\n \uFEFF- b\n")]
    [InlineData("x\n\uFEFFy\n")]
    [InlineData("--- |\nx\n\uFEFFy\n")]
    [InlineData("--- x\n\uFEFF# c\ny\n")]
    [InlineData("&\uFEFFa b\n")]
    public void A_byte_order_mark_elsewhere_outside_quotes_is_refused(string text) =>
        Assert.Throws<YamlParseException>(() => Read(text));

    [Theory]
    [InlineData("a: b\u0001\n")]
    [InlineData("a: b\u007F\n")]
    [InlineData("a: b\u0080\n")]
    [InlineData("# \u0007\n")]
    [InlineData("a: |\n  \u001B\n")]
    [InlineData("a: \"\u0001\"\n")]
    [InlineData("a: '\u0008'\n")]
    [InlineData("a: \"\\uD800\"\n")]
    [InlineData("\0")]
    public void A_non_printable_character_is_refused(string text) =>
        Assert.Throws<YamlParseException>(() => Read(text));

    [Fact]
    public void A_lone_surrogate_is_refused()
    {
        // Built in code: a theory's serialized arguments would replace a lone surrogate by U+FFFD.
        foreach (var text in new[] { "a: b" + '\uD800' + "\n", "a: \"" + '\uDC00' + "\"\n", "a: '" + '\uD800' + "'\n", "# " + '\uDC00' + "\n", "a: b" + '\uD800' })
        {
            Assert.Throws<YamlParseException>(() => Read(text));
        }
    }

    [Fact]
    public void Quoted_scalars_accept_json_characters_that_are_not_printable()
    {
        Assert.Equal("+STR\n+DOC\n=VAL \"\u007F\u0080\u009F\n-DOC\n-STR\n", Events("\"\u007F\u0080\u009F\"\n"));
        Assert.Equal("+STR\n+DOC\n=VAL :a\u0085b\u2028c\U0001F600\n-DOC\n-STR\n", Events("a\u0085b\u2028c\U0001F600\n"));
    }

    [Theory]
    [InlineData("a\u0085b: c\n", "a\u0085b")]
    [InlineData("a\u2028b: c\n", "a\u2028b")]
    [InlineData("a\u2029b: c\n", "a\u2029b")]
    public void NEL_LS_and_PS_are_not_line_breaks(string text, string key) =>
        Assert.Equal(key, Read(text).First(e => e.Kind == YamlEventKind.Scalar).Value);

    [Theory]
    [InlineData("a: b\rc: d\r", "a", "c")]
    [InlineData("a: b\r\nc: d\r\n", "a", "c")]
    [InlineData("a: |\r  x\r  y\r", "x\ny\n", null)]
    [InlineData("a: \"x\r\n\r\n  y\"\r\n", "x\ny", null)]
    public void CR_and_CRLF_are_line_breaks(string text, string expected, string? also)
    {
        var values = Read(text).Where(e => e.Kind == YamlEventKind.Scalar).Select(e => e.Value).ToList();
        Assert.Contains(expected, values);
        if (also is not null)
        {
            Assert.Contains(also, values);
        }
    }

    [Fact]
    public void An_implicit_key_longer_than_1024_characters_is_refused()
    {
        Read(new string('k', 1024) + ": v\n");
        var ex = Assert.Throws<YamlParseException>(() => Read(new string('k', 1025) + ": v\n"));
        Assert.Contains("1024", ex.Message, StringComparison.Ordinal);
        Read("? " + new string('k', 2000) + "\n: v\n");

        // Inside a flow sequence, the key of a pair is an implicit key; inside a flow mapping, a
        // key has no such limit (YAML 1.2.2 rules 144 to 155).
        Read("[ " + new string('k', 1024) + ": v ]\n");
        var pair = Assert.Throws<YamlParseException>(() => Read("[ " + new string('k', 1025) + ": v ]\n"));
        Assert.Contains("1024", pair.Message, StringComparison.Ordinal);
        Read("{ " + new string('k', 5000) + ": v }\n");
        Read("{ \"" + new string('k', 5000) + "\": v }\n");
    }

    [Theory]
    [InlineData("k: a: b\n")]
    [InlineData("- k: a: b\n")]
    public void A_plain_value_holding_colon_space_says_to_quote_it(string text)
    {
        var ex = Assert.Throws<YamlParseException>(() => Read(text));
        Assert.Contains("quote", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(": a: b\n")]
    [InlineData("- : a: b\n")]
    [InlineData(": - a\n")]
    [InlineData("k: v\n: a: b\n")]
    public void A_compact_collection_cannot_follow_the_colon_of_an_empty_implicit_key(string text) =>
        Assert.Throws<YamlParseException>(() => Read(text));

    [Theory]
    [InlineData("? x\n: a: b\n")]
    [InlineData("? x\n: - a\n")]
    [InlineData("- ? x\n  : a: b\n")]
    [InlineData(": \n  a: b\n")]
    [InlineData("- : a\n")]
    public void A_compact_collection_may_follow_the_colon_of_an_explicit_key(string text) =>
        Assert.Equal(YamlEventKind.StreamEnd, Read(text)[^1].Kind);

    [Theory]
    [InlineData("a\nb: c\n", "single line")]
    [InlineData("\"a\nb\": c\n", "single line")]
    [InlineData("[a,\nb]: c\n", "single line")]
    [InlineData("[ a\n: b ]\n", "single line")]
    public void A_multi_line_implicit_key_is_refused(string text, string fragment)
    {
        var ex = Assert.Throws<YamlParseException>(() => Read(text));
        Assert.Contains(fragment, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ a\n  b: c }\n", "a b")]
    [InlineData("{ \"a\"\n  : c }\n", "a")]
    public void A_flow_mapping_key_may_span_lines(string text, string key) =>
        Assert.Equal(key, Read(text).First(e => e.Kind == YamlEventKind.Scalar).Value);

    private const string TagLimitMessage = "tag expansion limit exceeded: more than 16777216 characters of resolved tags";

    /// <summary>Reads until the reader refuses the text; returns the refusal and the work counted up to it.</summary>
    private static (YamlParseException Error, long Work) ReadUntilRefused(string text)
    {
        var reader = new YamlEventReader(text, 0, text.Length);
        try
        {
            while (reader.Next().Kind != YamlEventKind.StreamEnd)
            {
            }
        }
        catch (YamlParseException ex)
        {
            return (ex, reader.WorkCount);
        }

        throw new Xunit.Sdk.XunitException("the reader accepted the text");
    }

    // A %TAG prefix of 2^20 - 1 characters: each use of '!e!x' resolves to exactly 2^20 characters,
    // so 16 uses reach the bound of 16 MiB and 17 cross it.
    private static readonly string LongPrefix = "tag:" + new string('a', (1 << 20) - 5);

    private static string TaggedDocument(string handle, int uses) =>
        $"%TAG {handle} {LongPrefix}\n--- [" + string.Concat(Enumerable.Repeat(handle + "x a,", uses)) + "]\n";

    [Fact]
    public void Tag_expansion_is_bounded_per_document()
    {
        Assert.Equal(1 << 20, LongPrefix.Length + 1);

        var atBound = TaggedDocument("!e!", 16);
        var events = Read(atBound);
        Assert.Equal(16, events.Count(e => e.Tag?.Length == 1 << 20));
        var reader = new YamlEventReader(atBound, 0, atBound.Length);
        while (reader.Next().Kind != YamlEventKind.StreamEnd)
        {
        }

        // The resolved characters are counted as work.
        Assert.True(reader.WorkCount >= YamlLimits.MaxResolvedTagChars, $"work {reader.WorkCount}");

        foreach (var handle in new[] { "!e!", "!", "!!" })
        {
            var (error, _) = ReadUntilRefused(TaggedDocument(handle, 17));
            Assert.Contains(TagLimitMessage, error.Message, StringComparison.Ordinal);
        }

        // The count starts again with each document.
        Read(TaggedDocument("!e!", 16) + "...\n" + TaggedDocument("!e!", 16));
    }

    [Fact]
    public void A_refused_tag_expansion_does_not_build_the_product()
    {
        // The reviewer's input: 358 912 characters that resolved to 3 000 288 890 characters of tags.
        var text = new StringBuilder("%TAG !e! tag:").Append('a', 100_000).Append(":\n--- [");
        for (var i = 0; i < 30_000; i++)
        {
            text.Append("!e!").Append(i).Append(',');
        }

        text.Append("]\n");
        var (error, work) = ReadUntilRefused(text.ToString());
        Assert.Contains(TagLimitMessage, error.Message, StringComparison.Ordinal);
        Assert.True(work <= (4L * text.Length) + YamlLimits.MaxResolvedTagChars, $"work {work} for {text.Length} characters");
    }

    [Theory]
    [InlineData("? a\n# comment\n\nb: c\n", 3, 1)]
    [InlineData("? a # comment\n\n? b\n", 3, 1)]
    [InlineData("{a\n# c\n}\n", 2, 1)]
    [InlineData("{? a\n# c\n}\n", 4, 1)]
    [InlineData("[? a\n# c\n]\n", 4, 1)]
    [InlineData("--- # nothing\n\n...\n", 3, 1)]
    public void An_empty_value_without_an_indicator_sits_at_the_end_of_what_precedes_it(string text, int offset, int line)
    {
        var events = Read(text);
        var key = events.FindIndex(e => e.Value == "a");
        var value = key >= 0 ? events[key + 1] : events.First(e => e.Kind == YamlEventKind.Scalar);
        Assert.Equal(YamlEventKind.Scalar, value.Kind);
        Assert.Equal("", value.Value);
        Assert.Equal(offset, value.Start);
        Assert.Equal(offset, value.End);
        Assert.Equal(line, value.Line);
    }

    [Theory]
    [InlineData("{? *a }\n")]
    [InlineData("{? *a\n# c\n}\n")]
    [InlineData("[? *a ]\n")]
    [InlineData("[? *a\n# c\n]\n")]
    public void The_empty_value_of_an_alias_key_sits_after_the_alias(string text)
    {
        var events = Read(text);
        YamlSuiteEventTests.AssertNestedInOrder(text, events);
        var alias = events.FindIndex(e => e.Kind == YamlEventKind.Alias);
        Assert.Equal(3, events[alias].Start);
        Assert.Equal(5, events[alias].End);
        Assert.Equal(2, events[alias].IntroducerEnd);
        var value = events[alias + 1];
        Assert.Equal((YamlEventKind.Scalar, "", 5, 5, -1), (value.Kind, value.Value, value.Start, value.End, value.IntroducerEnd));
    }

    [Theory]
    [InlineData("k: *a\n", 2)]
    [InlineData("- *a\n", 1)]
    [InlineData("? *a\n: *b\n", 1)]
    public void An_alias_reports_its_introducer(string text, int introducerEnd)
    {
        var events = Read(text);
        YamlSuiteEventTests.AssertNestedInOrder(text, events);
        Assert.Equal(introducerEnd, events.First(e => e.Kind == YamlEventKind.Alias).IntroducerEnd);
    }

    [Fact]
    public void An_alias_leaves_no_introducer_to_the_next_document()
    {
        const string empty = "k: &a v\nj: *a\n---\n";
        var events = Read(empty);
        YamlSuiteEventTests.AssertNestedInOrder(empty, events);
        var root = events.Last(e => e.Kind == YamlEventKind.Scalar);
        Assert.Equal((17, 17, -1, 3), (root.Start, root.End, root.IntroducerEnd, root.Line));

        const string foo = "k: *a\n--- foo\n";
        events = Read(foo);
        YamlSuiteEventTests.AssertNestedInOrder(foo, events);
        Assert.Equal(-1, events.Single(e => e.Value == "foo").IntroducerEnd);
    }

    [Theory]
    [InlineData("- !<!> foo\n")]
    [InlineData("- !<$:?> bar\n")]
    [InlineData("- !<:x> bar\n")]
    [InlineData("- !<1a:x> bar\n")]
    [InlineData("- !<tag> bar\n")]
    public void An_invalid_verbatim_tag_is_refused(string text) =>
        Assert.Throws<YamlParseException>(() => Read(text));

    [Theory]
    [InlineData("!<!bar> x\n", "!bar")]
    [InlineData("!<tag:yaml.org,2002:str> x\n", "tag:yaml.org,2002:str")]
    [InlineData("!<a+b-c.9:x> y\n", "a+b-c.9:x")]
    [InlineData("%TAG !e! %41bc\n--- !e!x y\n", "Abcx")]
    [InlineData("%TAG !e! !%41\n--- !e!x y\n", "!Ax")]
    public void A_tag_resolves_to(string text, string tag) =>
        Assert.Equal(tag, Read(text).Single(e => e.Kind == YamlEventKind.Scalar).Tag);

    [Fact]
    public void Messages_never_quote_the_input()
    {
        foreach (var text in new[] { "k: a: SECRET\n", "SECRET\n: x\n", "\"SECRET\\q\"", "!SECRET!x y", "k: @SECRET", "[SECRET,,]", "%YAML SECRET\n---\n" })
        {
            var ex = Assert.Throws<YamlParseException>(() => Read(text));
            Assert.DoesNotContain("SECRET", ex.Message, StringComparison.Ordinal);
        }
    }
}
