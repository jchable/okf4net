// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml.Suite;

/// <summary>
/// The event reader judged by <c>yaml-test-suite</c> (design §6.8, "Événements"): every valid
/// case reads as the events its <c>test.event</c> records, every <c>error</c> case is refused.
/// The same cases are read again with CRLF and with lone CR line breaks, which the vendored
/// data never holds, and from inside a larger text, the way a frontmatter block is read.
/// </summary>
public class YamlSuiteEventTests
{
    /// <summary>
    /// Valid cases whose events this design cannot produce, id → the design section that says
    /// so. The target is empty: an entry for which no section applies is a reader bug.
    /// </summary>
    internal static readonly Dictionary<string, string> EventExclusions = new(StringComparer.Ordinal);

    /// <summary>
    /// Error cases the event reader accepts because only the composer can see the error,
    /// id → reason. Expected to stay empty.
    /// </summary>
    internal static readonly Dictionary<string, string> ErrorsOnlyTheComposerSees = new(StringComparer.Ordinal);

    private static readonly Lazy<Dictionary<string, SuiteCase>> Cases =
        new(() => YamlTestSuite.All().ToDictionary(c => c.Id, StringComparer.Ordinal));

    public static TheoryData<string> ValidCases => Ids(c => !c.IsError);

    public static TheoryData<string> ErrorCases => Ids(c => c.IsError);

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Every_valid_case_reads_as_the_events_the_suite_records(string id)
    {
        if (EventExclusions.ContainsKey(id))
        {
            return;
        }

        AssertReadsAsRecorded(Cases.Value[id]);
    }

    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void Every_error_case_is_refused_by_the_event_reader(string id)
    {
        if (ErrorsOnlyTheComposerSees.ContainsKey(id))
        {
            return;
        }

        var text = Cases.Value[id].InYaml;
        Assert.Throws<YamlParseException>(() => ReadAll(text, 0, text.Length));
    }

    [Fact]
    public void The_event_exclusions_still_fail()
    {
        foreach (var (id, reason) in EventExclusions)
        {
            Assert.False(Cases.Value[id].IsError, $"{id} ({reason}) is an error case");
            var passes = true;
            try
            {
                AssertReadsAsRecorded(Cases.Value[id]);
            }
            catch (Exception)
            {
                passes = false;
            }

            Assert.False(passes, $"{id} is excluded ({reason}) but now reads as recorded: remove it from the list");
        }

        foreach (var (id, reason) in ErrorsOnlyTheComposerSees)
        {
            Assert.True(Cases.Value[id].IsError, $"{id} ({reason}) is not an error case");
            var text = Cases.Value[id].InYaml;
            var refused = false;
            try
            {
                ReadAll(text, 0, text.Length);
            }
            catch (YamlParseException)
            {
                refused = true;
            }

            Assert.False(refused, $"{id} is excused ({reason}) but the event reader now refuses it: remove it from the list");
        }
    }

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Every_valid_case_reads_the_same_with_CRLF_line_breaks(string id) =>
        AssertReadsTheSameWithLineBreak(Cases.Value[id], "\r\n");

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Every_valid_case_reads_the_same_with_lone_CR_line_breaks(string id) =>
        AssertReadsTheSameWithLineBreak(Cases.Value[id], "\r");

    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void Every_error_case_is_still_refused_with_CRLF_or_lone_CR_line_breaks(string id)
    {
        if (ErrorsOnlyTheComposerSees.ContainsKey(id))
        {
            return;
        }

        foreach (var lineBreak in new[] { "\r\n", "\r" })
        {
            var text = Cases.Value[id].InYaml.Replace("\n", lineBreak, StringComparison.Ordinal);
            Assert.Throws<YamlParseException>(() => ReadAll(text, 0, text.Length));
        }
    }

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Every_valid_case_reads_the_same_inside_a_larger_text(string id)
    {
        var yaml = Cases.Value[id].InYaml;
        var direct = ReadAll(yaml, 0, yaml.Length);
        foreach (var (prefix, suffix) in Surroundings)
        {
            var text = prefix + yaml + suffix;
            var embedded = ReadAll(text, prefix.Length, prefix.Length + yaml.Length);
            Assert.Equal(direct.Count, embedded.Count);
            for (var i = 0; i < direct.Count; i++)
            {
                AssertSameEventAt(direct[i], embedded[i], offset => offset + prefix.Length);
            }
        }
    }

    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void Every_error_case_is_still_refused_inside_a_larger_text(string id)
    {
        if (ErrorsOnlyTheComposerSees.ContainsKey(id))
        {
            return;
        }

        var yaml = Cases.Value[id].InYaml;
        foreach (var (prefix, suffix) in Surroundings)
        {
            var text = prefix + yaml + suffix;
            Assert.Throws<YamlParseException>(() => ReadAll(text, prefix.Length, prefix.Length + yaml.Length));
        }
    }

    /// <summary>
    /// The marks of every event of every valid case point at the construct they name: a quoted
    /// or block scalar starts at its quote or indicator, a one-line plain scalar's text is its
    /// value, an alias spans <c>*name</c>, a flow collection spans its brackets, properties start
    /// at <c>&amp;</c> or <c>!</c>, an introducer ends just after <c>:</c>, <c>-</c> or <c>?</c>, and
    /// introducer, properties, start and end come in that order.
    /// </summary>
    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Every_mark_points_at_its_construct(string id)
    {
        var text = Cases.Value[id].InYaml;
        var events = ReadAll(text, 0, text.Length);
        AssertNestedInOrder(text, events);
        foreach (var e in events)
        {
            Assert.InRange(e.Start, 0, text.Length);
            Assert.InRange(e.End, e.Start, text.Length);
            Assert.InRange(e.PropertiesStart, 0, e.Start);
            Assert.Equal(text.Take(e.Start).Count(c => c == '\n') + 1, e.Line);
            if (e.IntroducerEnd >= 0)
            {
                Assert.True(e.IntroducerEnd <= e.PropertiesStart, $"{e.Kind} introducer after its properties");
                Assert.Contains(text[e.IntroducerEnd - 1], ":-?");
            }

            if (e.Anchor is not null || e.Tag is not null)
            {
                Assert.Contains(text[e.PropertiesStart], "&!");
            }

            switch (e.Kind)
            {
                case YamlEventKind.Alias:
                    Assert.Equal("*" + e.Value, text[e.Start..e.End]);
                    break;
                case YamlEventKind.SequenceStart or YamlEventKind.MappingStart when e.Flow && text[e.Start] is '[' or '{':
                    break;
                case YamlEventKind.SequenceStart or YamlEventKind.MappingStart when e.Flow:
                    // The single pair of a flow sequence entry starts at its key.
                    Assert.Equal(YamlEventKind.MappingStart, e.Kind);
                    break;
                case YamlEventKind.SequenceEnd or YamlEventKind.MappingEnd when e.End > e.Start:
                    break;
                case YamlEventKind.Scalar when e.End > e.Start:
                    var source = text[e.Start..e.End];
                    switch (e.Style)
                    {
                        case YamlScalarStyle.SingleQuoted:
                            Assert.True(source.Length >= 2 && source[0] == '\'' && source[^1] == '\'', source);
                            break;
                        case YamlScalarStyle.DoubleQuoted:
                            Assert.True(source.Length >= 2 && source[0] == '"' && source[^1] == '"', source);
                            break;
                        case YamlScalarStyle.Literal:
                            Assert.Equal('|', source[0]);
                            break;
                        case YamlScalarStyle.Folded:
                            Assert.Equal('>', source[0]);
                            break;
                        default:
                            if (!source.Contains('\n', StringComparison.Ordinal))
                            {
                                Assert.Equal(e.Value, source);
                            }

                            break;
                    }

                    break;
                case YamlEventKind.Scalar:
                    Assert.Equal("", e.Value);
                    Assert.Equal(YamlScalarStyle.Plain, e.Style);
                    break;
            }
        }
    }

    /// <summary>
    /// Every node lies inside its parent (a document or a collection) and after its previous
    /// sibling; a mapping value that is empty, with no indicator and no property, sits at the end
    /// of its key; and every node, alias included, reports as its introducer exactly the
    /// <c>:</c>, <c>-</c> or <c>?</c> that stands between what precedes it and its first character.
    /// </summary>
    internal static void AssertNestedInOrder(string text, List<YamlEvent> events)
    {
        // For each open document or collection: its start event, the end of its last child (its
        // own end until a child comes), how many children it has, whether it is a mapping.
        var open = new Stack<(YamlEvent Start, int ChildEnd, int Children, bool Mapping)>();
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case YamlEventKind.DocumentStart:
                    open.Push((e, e.End, 0, false));
                    break;
                case YamlEventKind.Scalar or YamlEventKind.Alias or YamlEventKind.MappingStart or YamlEventKind.SequenceStart:
                    var parent = open.Peek();
                    Assert.True(
                        e.PropertiesStart >= parent.ChildEnd,
                        $"{e.Kind} at {e.PropertiesStart} (line {e.Line}) starts before the end of what precedes it, {parent.ChildEnd}");
                    if (e.IntroducerEnd >= 0)
                    {
                        Assert.True(e.IntroducerEnd >= parent.ChildEnd, $"{e.Kind} introduced at {e.IntroducerEnd} before {parent.ChildEnd}");
                    }

                    Assert.True(
                        IntroducerBetween(text, parent.ChildEnd, e.PropertiesStart) == e.IntroducerEnd,
                        $"{e.Kind} at {e.Start} (line {e.Line}) reports introducer {e.IntroducerEnd}; the text gives {IntroducerBetween(text, parent.ChildEnd, e.PropertiesStart)}");

                    if (parent.Mapping && parent.Children % 2 == 1 && e is { Kind: YamlEventKind.Scalar, Value: "", Style: YamlScalarStyle.Plain, IntroducerEnd: -1, Anchor: null, Tag: null })
                    {
                        Assert.Equal(parent.ChildEnd, e.Start);
                    }

                    if (e.Kind is YamlEventKind.MappingStart or YamlEventKind.SequenceStart)
                    {
                        open.Push((e, e.Start, 0, e.Kind == YamlEventKind.MappingStart));
                    }
                    else
                    {
                        open.Push(Child(open.Pop(), e.End));
                    }

                    break;
                case YamlEventKind.MappingEnd or YamlEventKind.SequenceEnd or YamlEventKind.DocumentEnd:
                    var closed = open.Pop();
                    Assert.True(closed.ChildEnd <= e.End, $"{e.Kind} at {e.End} (line {e.Line}) ends before its last child, {closed.ChildEnd}");
                    Assert.True(e.Start >= closed.Start.Start, $"{e.Kind} starts before its start event");
                    if (e.Kind != YamlEventKind.DocumentEnd)
                    {
                        open.Push(Child(open.Pop(), e.End));
                    }

                    break;
            }
        }

        Assert.Empty(open);

        // The end of the first ':', '-' or '?' between from and the node's first character, skipping
        // white space, line breaks, comments, flow separators and a flow collection's opening
        // bracket; -1 when there is none.
        static int IntroducerBetween(string text, int from, int nodeStart)
        {
            for (var i = from; i < nodeStart; i++)
            {
                switch (text[i])
                {
                    case ' ' or '\t' or '\n' or '\r' or ',' or '[' or '{':
                        continue;
                    case '#':
                        while (i + 1 < nodeStart && text[i + 1] is not ('\n' or '\r'))
                        {
                            i++;
                        }

                        continue;
                    case ':' or '-' or '?':
                        return i + 1;
                    default:
                        return -1;
                }
            }

            return -1;
        }

        static (YamlEvent, int, int, bool) Child((YamlEvent Start, int ChildEnd, int Children, bool Mapping) parent, int end) =>
            (parent.Start, end, parent.Children + 1, parent.Mapping);
    }

    /// <summary>
    /// Texts placed around a case: what precedes ends with a line break, the way a frontmatter
    /// block follows its opening fence; what follows would change the reading if the reader
    /// looked past the end of its range (it continues a last line that has no line break, opens
    /// an unterminated quote, closes flow collections, or holds a character no YAML allows).
    /// </summary>
    private static readonly (string Prefix, string Suffix)[] Surroundings =
    [
        ("---\n", "x\n---\nbody"),
        ("\"\n", "\"' ]} \u0001"),
        ("line one\r\nline two\r", ": [\n"),
    ];

    internal static List<YamlEvent> ReadAll(string text, int start, int end)
    {
        var reader = new YamlEventReader(text, start, end);
        var events = new List<YamlEvent>();
        while (true)
        {
            var e = reader.Next();
            events.Add(e);
            if (e.Kind == YamlEventKind.StreamEnd)
            {
                return events;
            }
        }
    }

    private static void AssertReadsAsRecorded(SuiteCase suiteCase)
    {
        var events = ReadAll(suiteCase.InYaml, 0, suiteCase.InYaml.Length);
        Assert.Equal(suiteCase.Events, SuiteEventNotation.Format(events));
    }

    private static void AssertReadsTheSameWithLineBreak(SuiteCase suiteCase, string lineBreak)
    {
        if (EventExclusions.ContainsKey(suiteCase.Id))
        {
            return;
        }

        var lf = suiteCase.InYaml;
        var other = lf.Replace("\n", lineBreak, StringComparison.Ordinal);
        var lfEvents = ReadAll(lf, 0, lf.Length);
        var otherEvents = ReadAll(other, 0, other.Length);

        Assert.Equal(suiteCase.Events, SuiteEventNotation.Format(otherEvents));

        // An offset in the LF text maps to the offset of the same character in the other text.
        var extra = lineBreak.Length - 1;
        var linesBefore = new int[lf.Length + 1];
        for (var i = 0; i < lf.Length; i++)
        {
            linesBefore[i + 1] = linesBefore[i] + (lf[i] == '\n' ? 1 : 0);
        }

        Assert.Equal(lfEvents.Count, otherEvents.Count);
        for (var i = 0; i < lfEvents.Count; i++)
        {
            AssertSameEventAt(lfEvents[i], otherEvents[i], offset => offset + (extra * linesBefore[offset]));
        }
    }

    private static void AssertSameEventAt(YamlEvent expected, YamlEvent actual, Func<int, int> map)
    {
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.Value, actual.Value);
        Assert.Equal(expected.Anchor, actual.Anchor);
        Assert.Equal(expected.Tag, actual.Tag);
        Assert.Equal(expected.Style, actual.Style);
        Assert.Equal(expected.Line, actual.Line);
        Assert.Equal(map(expected.Start), actual.Start);
        Assert.Equal(map(expected.End), actual.End);
        Assert.Equal(map(expected.PropertiesStart), actual.PropertiesStart);
        Assert.Equal(expected.IntroducerEnd < 0 ? -1 : map(expected.IntroducerEnd), actual.IntroducerEnd);
    }

    private static TheoryData<string> Ids(Func<SuiteCase, bool> predicate)
    {
        var data = new TheoryData<string>();
        foreach (var suiteCase in Cases.Value.Values.Where(predicate).OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            data.Add(suiteCase.Id);
        }

        return data;
    }
}
