// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>
/// The tokens → events stage of the YAML 1.2 reader: libyaml's parser state machine, with an
/// explicit stack of states instead of recursion, and the YAML 1.2 document rules (a bare
/// document may follow <c>...</c>; directives need a preceding <c>...</c>; a <c>%YAML</c>
/// directive of another major version is refused). Tag handles are resolved here, so events
/// carry resolved tags.
/// <para>
/// The reader reads <c>text[start..end)</c>, where <c>start</c> begins a line, and never looks
/// outside that range. Event offsets index the whole text; lines are relative to
/// <c>start</c>.
/// </para>
/// </summary>
internal sealed class YamlEventReader
{
    private const string DefaultTagPrefix = "tag:yaml.org,2002:";

    private enum State
    {
        StreamStart,
        DocumentStart,
        DocumentContent,
        DocumentEnd,
        BlockNode,
        BlockSequenceFirstEntry,
        BlockSequenceEntry,
        IndentlessSequenceEntry,
        BlockMappingFirstKey,
        BlockMappingKey,
        BlockMappingValue,
        FlowSequenceFirstEntry,
        FlowSequenceEntry,
        FlowSequenceEntryMappingKey,
        FlowSequenceEntryMappingValue,
        FlowSequenceEntryMappingEnd,
        FlowMappingFirstKey,
        FlowMappingKey,
        FlowMappingValue,
        FlowMappingEmptyValue,
        End,
    }

    private readonly YamlScanner scanner;
    private readonly Stack<State> states = new();
    private readonly Dictionary<string, string> tagHandles = new(StringComparer.Ordinal);
    private readonly HashSet<string> declaredHandles = new(StringComparer.Ordinal);
    private State state = State.StreamStart;
    private int depth;
    private int documents;
    private bool lastEndExplicit;
    private YamlMark? introducer;
    private YamlMark lastEnd;
    private long resolvedTagChars;
    private long tagWork;

    /// <summary>Creates a reader of <c>text[start..end)</c>; <paramref name="start"/> begins a line.</summary>
    public YamlEventReader(string text, int start, int end)
    {
        scanner = new YamlScanner(text, start, end);
    }

    /// <summary>Characters examined, tokens produced and characters of tags resolved so far.</summary>
    public long WorkCount => scanner.WorkCount + tagWork;

    /// <summary>
    /// The next event. <see cref="YamlEventKind.StreamEnd"/> comes last; asking again throws
    /// <see cref="InvalidOperationException"/>. Invalid YAML throws <see cref="YamlParseException"/>.
    /// </summary>
    public YamlEvent Next() => state switch
    {
        State.StreamStart => ParseStreamStart(),
        State.DocumentStart => ParseDocumentStart(),
        State.DocumentContent => ParseDocumentContent(),
        State.DocumentEnd => ParseDocumentEnd(),
        State.BlockNode => ParseNode(block: true, indentlessSequence: false),
        State.BlockSequenceFirstEntry => ParseBlockSequenceEntry(first: true),
        State.BlockSequenceEntry => ParseBlockSequenceEntry(first: false),
        State.IndentlessSequenceEntry => ParseIndentlessSequenceEntry(),
        State.BlockMappingFirstKey => ParseBlockMappingKey(first: true),
        State.BlockMappingKey => ParseBlockMappingKey(first: false),
        State.BlockMappingValue => ParseBlockMappingValue(),
        State.FlowSequenceFirstEntry => ParseFlowSequenceEntry(first: true),
        State.FlowSequenceEntry => ParseFlowSequenceEntry(first: false),
        State.FlowSequenceEntryMappingKey => ParseFlowSequenceEntryMappingKey(),
        State.FlowSequenceEntryMappingValue => ParseFlowSequenceEntryMappingValue(),
        State.FlowSequenceEntryMappingEnd => ParseFlowSequenceEntryMappingEnd(),
        State.FlowMappingFirstKey => ParseFlowMappingKey(first: true),
        State.FlowMappingKey => ParseFlowMappingKey(first: false),
        State.FlowMappingValue => ParseFlowMappingValue(empty: false),
        State.FlowMappingEmptyValue => ParseFlowMappingValue(empty: true),
        _ => throw new InvalidOperationException("the stream has ended"),
    };

    // ---- tokens ----

    private YamlToken Peek() => scanner.Peek();

    private void Skip()
    {
        var token = scanner.Peek();
        if (token.End.Offset > token.Start.Offset)
        {
            lastEnd = token.End;
        }

        scanner.Skip();
    }

    /// <summary>Consumes an indicator token that introduces the next node.</summary>
    private void SkipIntroducer()
    {
        var token = scanner.Peek();
        introducer = token.End.Offset > token.Start.Offset ? token.End : null;
        Skip();
    }

    private static bool Is(YamlToken token, YamlTokenKind kind) => token.Kind == kind;

    private static YamlParseException Error(YamlToken token, string message) => new(token.Start.Line + 1, message);

    // ---- stream and documents ----

    private YamlEvent ParseStreamStart()
    {
        var token = Peek();
        Skip();
        state = State.DocumentStart;
        return Event(YamlEventKind.StreamStart, token.Start, token.End);
    }

    private YamlEvent ParseDocumentStart()
    {
        var token = Peek();
        while (Is(token, YamlTokenKind.DocumentEnd))
        {
            Skip();
            lastEndExplicit = true;
            token = Peek();
        }

        if (Is(token, YamlTokenKind.StreamEnd))
        {
            Skip();
            state = State.End;
            return Event(YamlEventKind.StreamEnd, token.Start, token.End);
        }

        var mayStart = documents == 0 || lastEndExplicit;
        // Every node event consumes the introducer before it; clearing it here as well keeps one
        // document's indicator from ever reaching the next.
        introducer = null;
        resolvedTagChars = 0;
        tagHandles.Clear();
        tagHandles["!"] = "!";
        tagHandles["!!"] = DefaultTagPrefix;
        declaredHandles.Clear();
        string? version = null;
        var directives = false;
        while (token.Kind is YamlTokenKind.VersionDirective or YamlTokenKind.TagDirective or YamlTokenKind.ReservedDirective)
        {
            if (!mayStart)
            {
                throw Error(token, "a directive must come after '...' ends the previous document");
            }

            directives = true;
            if (Is(token, YamlTokenKind.VersionDirective))
            {
                if (version is not null)
                {
                    throw Error(token, "a document can have only one %YAML directive");
                }

                version = token.Value;
            }
            else if (Is(token, YamlTokenKind.TagDirective))
            {
                if (!declaredHandles.Add(token.Value!))
                {
                    throw Error(token, "a %TAG directive declares a tag handle a second time");
                }

                tagHandles[token.Value!] = token.Suffix!;
            }

            Skip();
            token = Peek();
        }

        if (Is(token, YamlTokenKind.DocumentStart))
        {
            Skip();
            states.Push(State.DocumentEnd);
            state = State.DocumentContent;
            return Event(YamlEventKind.DocumentStart, token.Start, token.End) with { Explicit = true, Version = version };
        }

        if (directives)
        {
            throw Error(token, "directives must be followed by '---'");
        }

        if (!mayStart)
        {
            // A ':' that starts a line after a root scalar (`SECRET` then `: x`) is a key
            // and its ':' split over two lines, more likely than a second document.
            throw Error(token, scanner.NextOpensMappingWithoutKey()
                ? "a ':' cannot start a line after the single value of a document; put a mapping key and its ':' on the same line"
                : "unexpected content after the end of the document; start a new document with '---'");
        }

        states.Push(State.DocumentEnd);
        state = State.BlockNode;
        return Event(YamlEventKind.DocumentStart, token.Start, token.Start);
    }

    private YamlEvent ParseDocumentContent()
    {
        var token = Peek();
        if (token.Kind is YamlTokenKind.VersionDirective or YamlTokenKind.TagDirective or YamlTokenKind.ReservedDirective
            or YamlTokenKind.DocumentStart or YamlTokenKind.DocumentEnd or YamlTokenKind.StreamEnd)
        {
            // An explicit document with no content: its empty root sits just after '---'.
            state = states.Pop();
            return EmptyScalar(lastEnd, null, null, null);
        }

        return ParseNode(block: true, indentlessSequence: false);
    }

    private YamlEvent ParseDocumentEnd()
    {
        var token = Peek();
        var start = token.Start;
        var end = token.Start;
        var explicitEnd = false;
        if (Is(token, YamlTokenKind.DocumentEnd))
        {
            end = token.End;
            explicitEnd = true;
            Skip();
        }

        lastEndExplicit = explicitEnd;
        documents++;
        state = State.DocumentStart;
        return Event(YamlEventKind.DocumentEnd, start, end) with { Explicit = explicitEnd };
    }

    // ---- nodes ----

    private YamlEvent ParseNode(bool block, bool indentlessSequence)
    {
        var token = Peek();
        if (Is(token, YamlTokenKind.Alias))
        {
            state = states.Pop();
            Skip();
            // Through Node, like every node event, so the alias takes the pending introducer.
            return Node(YamlEventKind.Alias, token.Start, token.End, null) with { Value = token.Value };
        }

        string? anchor = null;
        string? tag = null;
        YamlMark? propertiesStart = null;
        var propertiesEnd = token.Start;
        while (token.Kind is YamlTokenKind.Anchor or YamlTokenKind.Tag)
        {
            if (Is(token, YamlTokenKind.Anchor))
            {
                if (anchor is not null)
                {
                    throw Error(token, "a node can have only one anchor");
                }

                anchor = token.Value;
            }
            else
            {
                if (tag is not null)
                {
                    throw Error(token, "a node can have only one tag");
                }

                tag = ResolveTag(token);
            }

            propertiesStart ??= token.Start;
            propertiesEnd = token.End;
            Skip();
            token = Peek();
        }

        if (indentlessSequence && Is(token, YamlTokenKind.BlockEntry))
        {
            state = State.IndentlessSequenceEntry;
            return CollectionStart(YamlEventKind.SequenceStart, token, propertiesStart, anchor, tag, flow: false);
        }

        switch (token.Kind)
        {
            case YamlTokenKind.Scalar:
                state = states.Pop();
                Skip();
                return Node(YamlEventKind.Scalar, token.Start, token.End, propertiesStart) with
                {
                    Anchor = anchor,
                    Tag = tag,
                    Value = token.Value,
                    Style = token.Style,
                };
            case YamlTokenKind.FlowSequenceStart:
                state = State.FlowSequenceFirstEntry;
                return CollectionStart(YamlEventKind.SequenceStart, token, propertiesStart, anchor, tag, flow: true);
            case YamlTokenKind.FlowMappingStart:
                state = State.FlowMappingFirstKey;
                return CollectionStart(YamlEventKind.MappingStart, token, propertiesStart, anchor, tag, flow: true);
            case YamlTokenKind.BlockSequenceStart when block:
                state = State.BlockSequenceFirstEntry;
                return CollectionStart(YamlEventKind.SequenceStart, token, propertiesStart, anchor, tag, flow: false);
            case YamlTokenKind.BlockMappingStart when block:
                state = State.BlockMappingFirstKey;
                return CollectionStart(YamlEventKind.MappingStart, token, propertiesStart, anchor, tag, flow: false);
            case YamlTokenKind.Alias:
                throw Error(token, "an alias cannot have an anchor or a tag");
        }

        if (propertiesStart is not null)
        {
            state = states.Pop();
            return EmptyScalar(propertiesEnd, propertiesStart, anchor, tag);
        }

        throw Error(token, token.Kind switch
        {
            YamlTokenKind.BlockMappingStart or YamlTokenKind.BlockSequenceStart or YamlTokenKind.BlockEntry =>
                "a block collection cannot appear inside a flow collection",
            YamlTokenKind.FlowEntry => "expected a node before ','",
            _ => "expected a node",
        });
    }

    private YamlEvent CollectionStart(YamlEventKind kind, YamlToken token, YamlMark? propertiesStart, string? anchor, string? tag, bool flow)
    {
        if (++depth > YamlLimits.MaxNestingDepth)
        {
            throw Error(token, YamlLimits.NestingDepthExceededMessage);
        }

        return Node(kind, token.Start, token.Start, propertiesStart) with { Anchor = anchor, Tag = tag, Flow = flow };
    }

    private YamlEvent CollectionEnd(YamlEventKind kind, YamlMark start, YamlMark end)
    {
        depth--;
        return Event(kind, start, end);
    }

    private YamlEvent EmptyScalar(YamlMark position, YamlMark? propertiesStart, string? anchor, string? tag)
    {
        var at = propertiesStart is null && introducer is { } after ? after : position;
        return Node(YamlEventKind.Scalar, at, at, propertiesStart) with { Anchor = anchor, Tag = tag, Value = "" };
    }

    private YamlEvent Node(YamlEventKind kind, YamlMark start, YamlMark end, YamlMark? propertiesStart)
    {
        var introduced = introducer;
        introducer = null;
        return Event(kind, start, end) with
        {
            PropertiesStart = propertiesStart?.Offset ?? start.Offset,
            PropertiesLine = (propertiesStart?.Line ?? start.Line) + 1,
            IntroducerEnd = introduced?.Offset ?? -1,
        };
    }

    private static YamlEvent Event(YamlEventKind kind, YamlMark start, YamlMark end) => new()
    {
        Kind = kind,
        Start = start.Offset,
        End = end.Offset,
        Line = start.Line + 1,
        PropertiesStart = start.Offset,
        PropertiesLine = start.Line + 1,
        IntroducerEnd = -1,
    };

    private string ResolveTag(YamlToken token)
    {
        if (token.Value is null)
        {
            return token.Suffix!;
        }

        if (token.Value == "!" && token.Suffix!.Length == 0)
        {
            return "!";
        }

        if (!tagHandles.TryGetValue(token.Value, out var prefix))
        {
            throw Error(token, "a tag uses a handle no %TAG directive of this document declares");
        }

        // A prefix is written once and copied into every tag that uses its handle: bound the
        // copies before building one, and count what is built as work.
        long length = prefix.Length + token.Suffix!.Length;
        if (resolvedTagChars + length > YamlLimits.MaxResolvedTagChars)
        {
            throw Error(token, $"tag expansion limit exceeded: more than {YamlLimits.MaxResolvedTagChars} characters of resolved tags");
        }

        resolvedTagChars += length;
        tagWork += length;
        return prefix + token.Suffix;
    }

    // ---- block collections ----

    private YamlEvent ParseBlockSequenceEntry(bool first)
    {
        if (first)
        {
            Skip();
        }

        var token = Peek();
        if (Is(token, YamlTokenKind.BlockEntry))
        {
            SkipIntroducer();
            token = Peek();
            if (token.Kind is not (YamlTokenKind.BlockEntry or YamlTokenKind.BlockEnd))
            {
                states.Push(State.BlockSequenceEntry);
                return ParseNode(block: true, indentlessSequence: false);
            }

            state = State.BlockSequenceEntry;
            return EmptyScalar(token.Start, null, null, null);
        }

        if (Is(token, YamlTokenKind.BlockEnd))
        {
            state = states.Pop();
            var end = CollectionEnd(YamlEventKind.SequenceEnd, lastEnd, lastEnd);
            Skip();
            return end;
        }

        throw Error(token, "expected '-' to start the next entry of a block sequence");
    }

    private YamlEvent ParseIndentlessSequenceEntry()
    {
        var token = Peek();
        if (Is(token, YamlTokenKind.BlockEntry))
        {
            SkipIntroducer();
            token = Peek();
            if (token.Kind is not (YamlTokenKind.BlockEntry or YamlTokenKind.Key or YamlTokenKind.Value or YamlTokenKind.BlockEnd))
            {
                states.Push(State.IndentlessSequenceEntry);
                return ParseNode(block: true, indentlessSequence: false);
            }

            state = State.IndentlessSequenceEntry;
            return EmptyScalar(token.Start, null, null, null);
        }

        state = states.Pop();
        return CollectionEnd(YamlEventKind.SequenceEnd, lastEnd, lastEnd);
    }

    private YamlEvent ParseBlockMappingKey(bool first)
    {
        if (first)
        {
            Skip();
        }

        var token = Peek();
        if (Is(token, YamlTokenKind.Key))
        {
            SkipIntroducer();
            token = Peek();
            if (token.Kind is not (YamlTokenKind.Key or YamlTokenKind.Value or YamlTokenKind.BlockEnd))
            {
                states.Push(State.BlockMappingValue);
                return ParseNode(block: true, indentlessSequence: true);
            }

            state = State.BlockMappingValue;
            return EmptyScalar(token.Start, null, null, null);
        }

        if (Is(token, YamlTokenKind.Value))
        {
            // An empty implicit key (YAML 1.2.2 rule 192: e-node before ':').
            introducer = null;
            state = State.BlockMappingValue;
            return EmptyScalar(token.Start, null, null, null);
        }

        if (Is(token, YamlTokenKind.BlockEnd))
        {
            state = states.Pop();
            var end = CollectionEnd(YamlEventKind.MappingEnd, lastEnd, lastEnd);
            Skip();
            return end;
        }

        throw Error(token, "expected a mapping key");
    }

    private YamlEvent ParseBlockMappingValue()
    {
        var token = Peek();
        if (Is(token, YamlTokenKind.Value))
        {
            SkipIntroducer();
            token = Peek();
            if (token.Kind is not (YamlTokenKind.Key or YamlTokenKind.Value or YamlTokenKind.BlockEnd))
            {
                states.Push(State.BlockMappingKey);
                return ParseNode(block: true, indentlessSequence: true);
            }

            state = State.BlockMappingKey;
            return EmptyScalar(token.Start, null, null, null);
        }

        // An explicit key without ':': its empty value sits at the end of the key.
        introducer = null;
        state = State.BlockMappingKey;
        return EmptyScalar(lastEnd, null, null, null);
    }

    // ---- flow collections ----

    private YamlEvent ParseFlowSequenceEntry(bool first)
    {
        if (first)
        {
            Skip();
        }

        var token = Peek();
        if (!Is(token, YamlTokenKind.FlowSequenceEnd))
        {
            if (!first)
            {
                if (!Is(token, YamlTokenKind.FlowEntry))
                {
                    throw Error(token, "expected ',' or ']' in a flow sequence");
                }

                Skip();
                token = Peek();
            }

            introducer = null;
            if (Is(token, YamlTokenKind.Key))
            {
                state = State.FlowSequenceEntryMappingKey;
                var pair = PairStart(token);
                SkipIntroducer();
                return pair;
            }

            if (Is(token, YamlTokenKind.Value))
            {
                // A pair with an empty key (YAML 1.2.2 rule 151).
                state = State.FlowSequenceEntryMappingKey;
                return PairStart(token);
            }

            if (!Is(token, YamlTokenKind.FlowSequenceEnd))
            {
                states.Push(State.FlowSequenceEntry);
                return ParseNode(block: false, indentlessSequence: false);
            }
        }

        state = states.Pop();
        Skip();
        return CollectionEnd(YamlEventKind.SequenceEnd, token.Start, token.End);
    }

    private YamlEvent PairStart(YamlToken token)
    {
        if (++depth > YamlLimits.MaxNestingDepth)
        {
            throw Error(token, YamlLimits.NestingDepthExceededMessage);
        }

        return Node(YamlEventKind.MappingStart, token.Start, token.Start, null) with { Flow = true };
    }

    private YamlEvent ParseFlowSequenceEntryMappingKey()
    {
        var token = Peek();
        if (token.Kind is not (YamlTokenKind.Value or YamlTokenKind.FlowEntry or YamlTokenKind.FlowSequenceEnd))
        {
            states.Push(State.FlowSequenceEntryMappingValue);
            return ParseNode(block: false, indentlessSequence: false);
        }

        state = State.FlowSequenceEntryMappingValue;
        return EmptyScalar(token.Start, null, null, null);
    }

    private YamlEvent ParseFlowSequenceEntryMappingValue()
    {
        var token = Peek();
        if (Is(token, YamlTokenKind.Value))
        {
            SkipIntroducer();
            token = Peek();
            if (token.Kind is not (YamlTokenKind.FlowEntry or YamlTokenKind.FlowSequenceEnd))
            {
                states.Push(State.FlowSequenceEntryMappingEnd);
                return ParseNode(block: false, indentlessSequence: false);
            }
        }

        // After ':', the empty value sits just after it; without ':', at the end of the key.
        state = State.FlowSequenceEntryMappingEnd;
        return EmptyScalar(lastEnd, null, null, null);
    }

    private YamlEvent ParseFlowSequenceEntryMappingEnd()
    {
        state = State.FlowSequenceEntry;
        return CollectionEnd(YamlEventKind.MappingEnd, lastEnd, lastEnd);
    }

    private YamlEvent ParseFlowMappingKey(bool first)
    {
        if (first)
        {
            Skip();
        }

        var token = Peek();
        if (!Is(token, YamlTokenKind.FlowMappingEnd))
        {
            if (!first)
            {
                if (!Is(token, YamlTokenKind.FlowEntry))
                {
                    throw Error(token, "expected ',' or '}' in a flow mapping");
                }

                Skip();
                token = Peek();
            }

            introducer = null;
            if (Is(token, YamlTokenKind.Key))
            {
                SkipIntroducer();
                token = Peek();
                if (token.Kind is not (YamlTokenKind.Value or YamlTokenKind.FlowEntry or YamlTokenKind.FlowMappingEnd))
                {
                    states.Push(State.FlowMappingValue);
                    return ParseNode(block: false, indentlessSequence: false);
                }

                state = State.FlowMappingValue;
                return EmptyScalar(token.Start, null, null, null);
            }

            if (Is(token, YamlTokenKind.Value))
            {
                // An empty key (YAML 1.2.2 rule 144).
                state = State.FlowMappingValue;
                return EmptyScalar(token.Start, null, null, null);
            }

            if (!Is(token, YamlTokenKind.FlowMappingEnd))
            {
                states.Push(State.FlowMappingEmptyValue);
                return ParseNode(block: false, indentlessSequence: false);
            }
        }

        state = states.Pop();
        Skip();
        return CollectionEnd(YamlEventKind.MappingEnd, token.Start, token.End);
    }

    private YamlEvent ParseFlowMappingValue(bool empty)
    {
        var token = Peek();
        if (empty)
        {
            // A key without ':': its empty value sits at the end of the key.
            state = State.FlowMappingKey;
            return EmptyScalar(lastEnd, null, null, null);
        }

        if (Is(token, YamlTokenKind.Value))
        {
            SkipIntroducer();
            token = Peek();
            if (token.Kind is not (YamlTokenKind.FlowEntry or YamlTokenKind.FlowMappingEnd))
            {
                states.Push(State.FlowMappingKey);
                return ParseNode(block: false, indentlessSequence: false);
            }
        }

        // After ':', the empty value sits just after it; without ':', at the end of the key.
        state = State.FlowMappingKey;
        return EmptyScalar(lastEnd, null, null, null);
    }
}
