// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;

namespace OKF4net.Yaml;

/// <summary>
/// A position in the text: <see cref="Offset"/> indexes the whole text; <see cref="Line"/>
/// (0-based), <see cref="Column"/> and <see cref="Index"/> count code points from the start of
/// the range read, a line break counting as one.
/// </summary>
internal readonly record struct YamlMark(int Offset, int Line, int Column, int Index);

/// <summary>The tokens of <see cref="YamlScanner"/> (libyaml's token set).</summary>
internal enum YamlTokenKind : byte
{
    StreamStart,
    StreamEnd,
    VersionDirective,
    TagDirective,
    ReservedDirective,
    DocumentStart,
    DocumentEnd,
    BlockSequenceStart,
    BlockMappingStart,
    BlockEnd,
    FlowSequenceStart,
    FlowSequenceEnd,
    FlowMappingStart,
    FlowMappingEnd,
    BlockEntry,
    FlowEntry,
    Key,
    Value,
    Alias,
    Anchor,
    Tag,
    Scalar,
}

/// <summary>
/// One token. <see cref="Value"/> holds a scalar's decoded text, an anchor or alias name, a tag
/// handle (null for a verbatim tag), a directive's version or tag handle; <see cref="Suffix"/>
/// holds a tag's decoded suffix or a <c>%TAG</c> prefix.
/// </summary>
internal struct YamlToken
{
    internal YamlTokenKind Kind;
    internal YamlMark Start;
    internal YamlMark End;
    internal string? Value;
    internal string? Suffix;
    internal YamlScalarStyle Style;

    // The KEY and BLOCK-MAPPING-START tokens libyaml inserts in front of a simple key once its ':'
    // is found. Here they are flags on the key's first token, so resolving a key costs O(1)
    // whatever the number of tokens queued behind it.
    internal bool KeyBefore;
    internal bool MappingStartBefore;
}

/// <summary>
/// The characters → tokens stage of the YAML 1.2 reader. Its architecture is libyaml's (a token
/// queue, a table of possible simple keys per flow level, a stack of block indentations), with
/// the YAML 1.2 rules where they differ: only LF, CR and CRLF break lines; implicit keys hold on
/// one line and at most 1024 characters except inside a flow mapping; a plain scalar may hold
/// <c>:</c> or start with <c>-?:</c> when a safe character follows; a comment needs white space
/// before it; tabs never indent; flow content is indented past its block parent; a JSON-like key
/// takes an adjacent <c>:</c>.
/// <para>
/// Nothing recurses. <see cref="WorkCount"/> counts every character examined and every token
/// produced; each character is examined a bounded number of times, so the count stays linear.
/// </para>
/// </summary>
internal sealed class YamlScanner
{
    private const string TabIndentationMessage =
        "a tab character cannot indent a block collection or a mapping key; indent with spaces";

    private const string LongKeyMessage =
        "an implicit mapping key is longer than 1024 characters; write it as an explicit key after '? '";

    private struct SimpleKey
    {
        internal bool Possible;
        internal bool Required;
        internal bool TabBefore;
        internal int TokenNumber;
        internal int Serial;
        internal YamlMark Mark;
        internal StaleReason Stale;
    }

    private enum StaleReason : byte
    {
        None,
        Line,
        Length,
    }

    private readonly string text;
    private readonly int end;
    private int pos;
    private int line;
    private int column;
    private int index;
    private int lineStart;
    private long work;

    private YamlToken[] queue = new YamlToken[16];
    private int queueHead;
    private int queueCount;
    private int tokensParsed;
    private bool tokenAvailable;
    private bool streamStartProduced;
    private bool streamEndFetched;

    private int indent = -1;

    // Whether the block mapping at the current indentation has an explicit key ('?') waiting for
    // its ':'. Only that ':' may be followed by a compact collection on its line (YAML 1.2.2
    // rule 197); the ':' of an empty implicit key may not (rule 194).
    private bool explicitKeyOpen;
    private readonly List<bool> explicitKeys = [];
    private readonly List<int> indents = [];
    private bool simpleKeyAllowed;
    private SimpleKey[] simpleKeys = new SimpleKey[8];
    private bool[] flowIsMapping = new bool[8];
    private int flowLevel;
    private readonly SortedSet<int> possibleLevels = [];
    private readonly Queue<(int Level, int Serial)> staleCandidates = new();
    private int keySerial;
    private bool afterJsonNode;
    private int tokenLine = -1;
    private bool tabBeforeToken;

    /// <summary>Whether the token enqueued last, in source order, is a plain scalar (what a refused ':' after it says).</summary>
    private bool lastTokenIsPlainScalar;
    private int leadingSpacesLine = -1;
    private int leadingSpacesValue;
    private bool documentBoundary = true;
    private bool bomRequiresDocument;
    private int bomLine = -1;
    private readonly StringBuilder buffer = new();
    private readonly StringBuilder whitespace = new();

    /// <summary>Creates a scanner over <c>text[start..end)</c>; <paramref name="start"/> begins a line.</summary>
    internal YamlScanner(string text, int start, int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (start < 0 || end < start || end > text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "the range must lie inside the text");
        }

        this.text = text;
        this.end = end;
        pos = start;
        lineStart = start;
    }

    /// <summary>Characters examined plus tokens produced so far.</summary>
    internal long WorkCount => work;

    private YamlMark Mark => new(pos, line, column, index);

    /// <summary>The next token, without consuming it.</summary>
    internal YamlToken Peek()
    {
        if (!tokenAvailable)
        {
            FetchMoreTokens();
        }

        ref var head = ref At(0);
        if (head.MappingStartBefore)
        {
            return new YamlToken { Kind = YamlTokenKind.BlockMappingStart, Start = head.Start, End = head.Start };
        }

        if (head.KeyBefore)
        {
            return new YamlToken { Kind = YamlTokenKind.Key, Start = head.Start, End = head.Start };
        }

        return head;
    }

    /// <summary>
    /// Whether the next token opens a block mapping whose first entry has no key: a <c>:</c>
    /// with no implicit key before it on its line. Its block-mapping start and its value
    /// indicator are queued together, by the same fetch.
    /// </summary>
    internal bool NextOpensMappingWithoutKey()
    {
        var next = Peek();
        return next.Kind == YamlTokenKind.BlockMappingStart && !At(0).MappingStartBefore
            && queueCount > 1 && At(1).Kind == YamlTokenKind.Value;
    }

    /// <summary>Consumes the token <see cref="Peek"/> returned.</summary>
    internal void Skip()
    {
        if (!tokenAvailable)
        {
            FetchMoreTokens();
        }

        ref var head = ref At(0);
        if (head.MappingStartBefore)
        {
            head.MappingStartBefore = false;
            return;
        }

        if (head.KeyBefore)
        {
            head.KeyBefore = false;
            return;
        }

        head = default;
        queueHead = (queueHead + 1) % queue.Length;
        queueCount--;
        tokensParsed++;
        tokenAvailable = false;
    }

    // ---- token queue ----

    private ref YamlToken At(int relative) => ref queue[(queueHead + relative) % queue.Length];

    private void Enqueue(YamlToken token)
    {
        if (queueCount == queue.Length)
        {
            var bigger = new YamlToken[queue.Length * 2];
            for (var i = 0; i < queueCount; i++)
            {
                bigger[i] = At(i);
            }

            queue = bigger;
            queueHead = 0;
        }

        queue[(queueHead + queueCount) % queue.Length] = token;
        queueCount++;
        lastTokenIsPlainScalar = token.Kind == YamlTokenKind.Scalar && token.Style == YamlScalarStyle.Plain;
        work++;
    }

    private void Enqueue(YamlTokenKind kind, YamlMark start, YamlMark end, string? value = null, string? suffix = null, YamlScalarStyle style = YamlScalarStyle.Plain) =>
        Enqueue(new YamlToken { Kind = kind, Start = start, End = end, Value = value, Suffix = suffix, Style = style });

    private void FetchMoreTokens()
    {
        while (true)
        {
            var need = queueCount == 0;
            if (!need && !streamEndFetched)
            {
                StaleSimpleKeys();
                need = possibleLevels.Count > 0 && simpleKeys[possibleLevels.Min].TokenNumber == tokensParsed;
            }

            if (!need)
            {
                break;
            }

            FetchNextToken();
        }

        tokenAvailable = true;
    }

    private void FetchNextToken()
    {
        if (!streamStartProduced)
        {
            FetchStreamStart();
            return;
        }

        ScanToNextToken();
        StaleSimpleKeys();

        var c = Ch(0);
        if (c < 0)
        {
            FetchStreamEnd();
            return;
        }

        var firstOnLine = tokenLine != line;
        tabBeforeToken = TabBefore();
        if (firstOnLine)
        {
            var lead = LeadingSpaces();
            if (flowLevel > 0)
            {
                if (lead <= indent)
                {
                    throw Error("a line inside a flow collection must be indented more than the block collection that holds it");
                }
            }
            else if (tabBeforeToken && lead <= indent)
            {
                throw Error(TabIndentationMessage);
            }
        }

        tokenLine = line;
        var json = afterJsonNode;
        afterJsonNode = false;

        // A byte order mark after a document that '...' did not end, then comments, may only be
        // followed by '---' or by '...' (YAML 1.2.2 rule 211; §5.2).
        if (bomRequiresDocument)
        {
            bomRequiresDocument = false;
            if (!(column == 0 && flowLevel == 0 && IsDocumentIndicatorAny()))
            {
                throw Error("a byte order mark can only appear before a document; remove it");
            }
        }

        UnrollIndent(column);

        if (column == 0 && flowLevel == 0)
        {
            if (c == '%')
            {
                FetchDirective();
                return;
            }

            if (IsDocumentIndicator('-'))
            {
                FetchDocumentIndicator(YamlTokenKind.DocumentStart);
                return;
            }

            if (IsDocumentIndicator('.'))
            {
                FetchDocumentIndicator(YamlTokenKind.DocumentEnd);
                return;
            }
        }
        else if (column == 0 && IsDocumentIndicatorAny())
        {
            throw Error("a document marker cannot appear inside a flow collection; is a ']' or '}' missing?");
        }

        documentBoundary = false;
        switch (c)
        {
            case '[':
                FetchFlowCollectionStart(mapping: false);
                return;
            case '{':
                FetchFlowCollectionStart(mapping: true);
                return;
            case ']':
                FetchFlowCollectionEnd(mapping: false);
                return;
            case '}':
                FetchFlowCollectionEnd(mapping: true);
                return;
            case ',':
                FetchFlowEntry();
                return;
            case '-' when IsBlankZ(Ch(1)):
                FetchBlockEntry();
                return;
            case '?' when IsBlankZ(Ch(1)) || (flowLevel > 0 && IsFlowIndicator(Ch(1))):
                FetchKey();
                return;
            case ':' when IsBlankZ(Ch(1)) || (flowLevel > 0 && (IsFlowIndicator(Ch(1)) || json)):
                FetchValue();
                return;
            case '*':
                FetchAnchor(alias: true);
                return;
            case '&':
                FetchAnchor(alias: false);
                return;
            case '!':
                FetchTag();
                return;
            case '|' or '>' when flowLevel == 0:
                FetchBlockScalar(literal: c == '|');
                return;
            case '\'' or '"':
                FetchFlowScalar(single: c == '\'');
                return;
        }

        if (CanStartPlain())
        {
            FetchPlainScalar();
            return;
        }

        throw Error(c switch
        {
            '@' or '`' => "'@' and '`' are reserved and cannot start a plain scalar; put the value in quotes",
            '%' => "'%' cannot start a plain scalar; put the value in quotes",
            '|' or '>' => "a block scalar cannot appear inside a flow collection",
            '#' => "a comment must be separated from the content before it by white space",
            '-' or '?' or ':' => "this indicator cannot be followed by a flow indicator here; put the value in quotes",
            '\uFEFF' => "a byte order mark can only appear before a document; remove it",
            _ when !IsNbChar((char)c) => "non-printable character",
            _ => "this character cannot start a token",
        });
    }

    // ---- white space, comments, line state ----

    private void ScanToNextToken()
    {
        while (true)
        {
            if (pos == lineStart && Ch(0) == '\uFEFF' && bomLine != line)
            {
                if (flowLevel > 0)
                {
                    throw Error("a byte order mark can only appear before a document; remove it");
                }

                if (!documentBoundary)
                {
                    bomRequiresDocument = true;
                }

                bomLine = line;
                pos++;
                work++;
                lineStart = pos;
                continue;
            }

            while (IsBlank(Ch(0)))
            {
                Advance1();
            }

            if (Ch(0) == '#')
            {
                if (pos != lineStart && !IsBlank(text[pos - 1]))
                {
                    throw Error("a comment must be separated from the content before it by white space");
                }

                while (!IsBreakOrEnd(Ch(0)))
                {
                    AdvanceNb();
                }
            }

            if (IsBreak(Ch(0)))
            {
                AdvanceBreak();
                if (flowLevel == 0)
                {
                    simpleKeyAllowed = true;
                }
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>Whether the white space just before the current position, on this line, holds a tab.</summary>
    private bool TabBefore()
    {
        for (var i = pos - 1; i >= lineStart; i--)
        {
            work++;
            var c = text[i];
            if (c == '\t')
            {
                return true;
            }

            if (c != ' ')
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>The number of spaces that begin the current line (its indentation).</summary>
    private int LeadingSpaces()
    {
        if (leadingSpacesLine != line)
        {
            var i = lineStart;
            while (i < end && text[i] == ' ')
            {
                i++;
                work++;
            }

            leadingSpacesLine = line;
            leadingSpacesValue = i - lineStart;
        }

        return leadingSpacesValue;
    }

    // ---- simple keys ----

    private void SaveSimpleKey()
    {
        if (!simpleKeyAllowed)
        {
            return;
        }

        var required = flowLevel == 0 && indent == column;
        RemoveSimpleKey();
        var serial = ++keySerial;
        simpleKeys[flowLevel] = new SimpleKey
        {
            Possible = true,
            Required = required,
            TabBefore = tabBeforeToken,
            TokenNumber = tokensParsed + queueCount,
            Serial = serial,
            Mark = Mark,
        };
        possibleLevels.Add(flowLevel);

        // Implicit keys hold on one line and at most 1024 characters (YAML 1.2.2 rules 154 and
        // 155), in block context and as the single pair of a flow sequence entry; the keys of a
        // flow mapping have no such limit (rules 144 to 148).
        if (flowLevel == 0 || !flowIsMapping[flowLevel])
        {
            staleCandidates.Enqueue((flowLevel, serial));
        }
    }

    private void RemoveSimpleKey()
    {
        ref var key = ref simpleKeys[flowLevel];
        if (key.Possible)
        {
            if (key.Required)
            {
                throw Error(key.Mark, "expected ':' after a mapping key on the same line");
            }

            key.Possible = false;
            possibleLevels.Remove(flowLevel);
        }

        key.Stale = StaleReason.None;
    }

    private void StaleSimpleKeys()
    {
        while (staleCandidates.Count > 0)
        {
            work++;
            var (level, serial) = staleCandidates.Peek();
            if (level >= simpleKeys.Length || !simpleKeys[level].Possible || simpleKeys[level].Serial != serial)
            {
                staleCandidates.Dequeue();
                continue;
            }

            ref var key = ref simpleKeys[level];
            var byLine = key.Mark.Line < line;
            var byLength = index - key.Mark.Index > YamlLimits.MaxImplicitKeyLength;
            if (!byLine && !byLength)
            {
                // Later candidates were saved later, on this line: none of them is stale.
                return;
            }

            if (key.Required)
            {
                throw Error(key.Mark, byLine
                    ? "expected ':' after a mapping key on the same line"
                    : LongKeyMessage);
            }

            key.Possible = false;
            key.Stale = byLine ? StaleReason.Line : StaleReason.Length;
            possibleLevels.Remove(level);
            staleCandidates.Dequeue();
        }
    }

    private void IncreaseFlowLevel(bool mapping)
    {
        if (flowLevel >= YamlLimits.MaxNestingDepth)
        {
            throw Error(YamlLimits.NestingDepthExceededMessage);
        }

        flowLevel++;
        if (flowLevel == simpleKeys.Length)
        {
            Array.Resize(ref simpleKeys, simpleKeys.Length * 2);
            Array.Resize(ref flowIsMapping, flowIsMapping.Length * 2);
        }

        simpleKeys[flowLevel] = default;
        flowIsMapping[flowLevel] = mapping;
    }

    private void DecreaseFlowLevel()
    {
        if (flowLevel == 0)
        {
            return;
        }

        if (simpleKeys[flowLevel].Possible)
        {
            possibleLevels.Remove(flowLevel);
        }

        simpleKeys[flowLevel] = default;
        flowLevel--;
    }

    // ---- indentation ----

    private void RollIndent(int col, int tokenNumber, YamlTokenKind kind, YamlMark mark)
    {
        if (flowLevel > 0 || indent >= col)
        {
            return;
        }

        if (indents.Count >= YamlLimits.MaxNestingDepth)
        {
            throw Error(mark, YamlLimits.NestingDepthExceededMessage);
        }

        indents.Add(indent);
        explicitKeys.Add(explicitKeyOpen);
        indent = col;
        explicitKeyOpen = false;
        if (tokenNumber < 0)
        {
            Enqueue(kind, mark, mark);
        }
        else
        {
            At(tokenNumber - tokensParsed).MappingStartBefore = true;
        }
    }

    private void UnrollIndent(int col)
    {
        if (flowLevel > 0)
        {
            return;
        }

        while (indent > col)
        {
            Enqueue(YamlTokenKind.BlockEnd, Mark, Mark);
            indent = indents[^1];
            indents.RemoveAt(indents.Count - 1);
            explicitKeyOpen = explicitKeys[^1];
            explicitKeys.RemoveAt(explicitKeys.Count - 1);
        }
    }

    // ---- fetchers ----

    private void FetchStreamStart()
    {
        streamStartProduced = true;
        simpleKeyAllowed = true;
        simpleKeys[0] = default;
        Enqueue(YamlTokenKind.StreamStart, Mark, Mark);
    }

    private void FetchStreamEnd()
    {
        if (flowLevel > 0)
        {
            throw Error("a flow collection is not closed: its ']' or '}' is missing");
        }

        UnrollIndent(-1);
        RemoveSimpleKey();
        bomRequiresDocument = false;
        simpleKeyAllowed = false;
        streamEndFetched = true;
        Enqueue(YamlTokenKind.StreamEnd, Mark, Mark);
    }

    private void FetchDirective()
    {
        UnrollIndent(-1);
        RemoveSimpleKey();
        simpleKeyAllowed = false;
        ScanDirective();
    }

    private void FetchDocumentIndicator(YamlTokenKind kind)
    {
        UnrollIndent(-1);
        RemoveSimpleKey();
        simpleKeyAllowed = false;
        var start = Mark;
        Advance1();
        Advance1();
        Advance1();
        Enqueue(kind, start, Mark);
        documentBoundary = kind == YamlTokenKind.DocumentEnd;
        if (kind == YamlTokenKind.DocumentEnd)
        {
            while (IsBlank(Ch(0)))
            {
                Advance1();
            }

            if (!IsBreakOrEnd(Ch(0)) && Ch(0) != '#')
            {
                throw Error("only a comment can follow '...' on its line");
            }
        }
    }

    private void FetchFlowCollectionStart(bool mapping)
    {
        SaveSimpleKey();
        IncreaseFlowLevel(mapping);
        simpleKeyAllowed = true;
        var start = Mark;
        Advance1();
        Enqueue(mapping ? YamlTokenKind.FlowMappingStart : YamlTokenKind.FlowSequenceStart, start, Mark);
    }

    private void FetchFlowCollectionEnd(bool mapping)
    {
        if (flowLevel == 0)
        {
            throw Error(mapping
                ? "'}' without a '{' to close; put the value in quotes"
                : "']' without a '[' to close; put the value in quotes");
        }

        RemoveSimpleKey();
        DecreaseFlowLevel();
        simpleKeyAllowed = false;
        var start = Mark;
        Advance1();
        Enqueue(mapping ? YamlTokenKind.FlowMappingEnd : YamlTokenKind.FlowSequenceEnd, start, Mark);
        afterJsonNode = true;
    }

    private void FetchFlowEntry()
    {
        if (flowLevel == 0)
        {
            throw Error("',' cannot start a plain scalar; put the value in quotes");
        }

        RemoveSimpleKey();
        simpleKeyAllowed = true;
        var start = Mark;
        Advance1();
        Enqueue(YamlTokenKind.FlowEntry, start, Mark);
    }

    private void FetchBlockEntry()
    {
        if (flowLevel > 0)
        {
            throw Error("a block sequence entry cannot appear inside a flow collection");
        }

        if (!simpleKeyAllowed)
        {
            throw Error("a block sequence entry is not allowed here; start the sequence on a new line");
        }

        if (tabBeforeToken)
        {
            throw Error(TabIndentationMessage);
        }

        RollIndent(column, -1, YamlTokenKind.BlockSequenceStart, Mark);
        RemoveSimpleKey();
        simpleKeyAllowed = true;
        var start = Mark;
        Advance1();
        Enqueue(YamlTokenKind.BlockEntry, start, Mark);
    }

    private void FetchKey()
    {
        if (flowLevel == 0)
        {
            if (!simpleKeyAllowed)
            {
                throw Error("an explicit mapping key is not allowed here; start it on a new line");
            }

            if (tabBeforeToken)
            {
                throw Error(TabIndentationMessage);
            }

            RollIndent(column, -1, YamlTokenKind.BlockMappingStart, Mark);
            explicitKeyOpen = true;
        }

        RemoveSimpleKey();
        simpleKeyAllowed = flowLevel == 0;
        var start = Mark;
        Advance1();
        Enqueue(YamlTokenKind.Key, start, Mark);
    }

    private void FetchValue()
    {
        ref var key = ref simpleKeys[flowLevel];
        if (key.Possible)
        {
            if (flowLevel == 0 && key.TabBefore)
            {
                throw Error(key.Mark, TabIndentationMessage);
            }

            At(key.TokenNumber - tokensParsed).KeyBefore = true;
            RollIndent(key.Mark.Column, key.TokenNumber, YamlTokenKind.BlockMappingStart, key.Mark);
            if (flowLevel == 0)
            {
                explicitKeyOpen = false;
            }

            key.Possible = false;
            possibleLevels.Remove(flowLevel);
            simpleKeyAllowed = false;
        }
        else
        {
            // The ':' of an explicit key, or of an empty key, where one may start (libyaml's
            // "complex value"); otherwise an implicit key that stopped being one, or a value
            // that holds ': '.
            if (flowLevel == 0)
            {
                if (!simpleKeyAllowed)
                {
                    // Each message says what the input holds without quoting it: the key may
                    // already be quoted, and a value may end with ':' rather than hold ': '.
                    throw Error(key.Stale switch
                    {
                        StaleReason.Length => LongKeyMessage,
                        StaleReason.Line => "an implicit mapping key must be on a single line; write it as an explicit key after '? ', or write the key on one line",
                        // After a quoted value, a flow collection or an alias, quoting cannot help.
                        _ => Ch(1) switch
                        {
                            _ when !lastTokenIsPlainScalar => "a mapping value is not allowed here; a ':' cannot follow this value on its key's line: remove it, or start a nested mapping on a new line",
                            ' ' => "a mapping value is not allowed here; if the value holds ': ', put the value in quotes",
                            '\t' => "a mapping value is not allowed here; if the value holds ':' followed by a tab, put the value in quotes",
                            _ => "a mapping value is not allowed here; if the value ends with ':', put the value in quotes",
                        },
                    });
                }

                RollIndent(column, -1, YamlTokenKind.BlockMappingStart, Mark);

                // A compact collection may follow the ':' of an explicit key on its line, never
                // the ':' of an empty implicit key.
                simpleKeyAllowed = explicitKeyOpen && column == indent;
                explicitKeyOpen = false;
            }
            else if (key.Stale == StaleReason.Length)
            {
                throw Error(LongKeyMessage);
            }
            else if (key.Stale == StaleReason.Line)
            {
                throw Error("the key of a pair in a flow sequence must be on a single line");
            }
            else
            {
                simpleKeyAllowed = false;
            }
        }

        key.Stale = StaleReason.None;
        var start = Mark;
        Advance1();
        Enqueue(YamlTokenKind.Value, start, Mark);
    }

    private void FetchAnchor(bool alias)
    {
        SaveSimpleKey();
        simpleKeyAllowed = false;
        var start = Mark;
        Advance1();
        var nameStart = pos;
        while (!IsBlankZ(Ch(0)) && !IsFlowIndicator(Ch(0)))
        {
            AdvanceNb();
        }

        if (pos == nameStart)
        {
            throw Error(alias ? "an alias must name an anchor after '*'" : "an anchor must have a name after '&'");
        }

        var c = Ch(0);
        if (IsFlowIndicator(c) && (flowLevel == 0 || c == '[' || c == '{'))
        {
            throw Error(alias ? "an alias must be followed by white space" : "an anchor must be followed by white space");
        }

        Enqueue(alias ? YamlTokenKind.Alias : YamlTokenKind.Anchor, start, Mark, text[nameStart..pos]);
    }

    private void FetchTag()
    {
        SaveSimpleKey();
        simpleKeyAllowed = false;
        var start = Mark;
        string? handle;
        string suffix;
        if (Ch(1) == '<')
        {
            Advance1();
            Advance1();
            handle = null;
            var rawStart = pos;
            suffix = ScanUri(tagChars: false, "a verbatim tag");
            if (Ch(0) != '>' || !IsVerbatimTag(rawStart, pos))
            {
                throw Error("a verbatim tag must hold a local tag ('!' and a name) or a URI with a scheme, as in '!<tag:example.com,2000:x>'");
            }

            Advance1();
        }
        else
        {
            Advance1();
            var wordStart = pos;
            while (IsWordChar(Ch(0)))
            {
                Advance1();
            }

            if (Ch(0) == '!')
            {
                handle = "!" + text[wordStart..pos] + "!";
                Advance1();
                suffix = ScanUri(tagChars: true, "a tag");
                if (suffix.Length == 0)
                {
                    throw Error("a tag handle must be followed by a tag suffix");
                }
            }
            else
            {
                handle = "!";
                suffix = text[wordStart..pos] + ScanUri(tagChars: true, "a tag");
            }
        }

        var c = Ch(0);
        if (!IsBlankZ(c) && !(flowLevel > 0 && c is ',' or ']' or '}'))
        {
            throw Error("a tag must be followed by white space");
        }

        Enqueue(YamlTokenKind.Tag, start, Mark, handle, suffix);
    }

    private void FetchBlockScalar(bool literal)
    {
        RemoveSimpleKey();
        simpleKeyAllowed = true;
        ScanBlockScalar(literal);
    }

    private void FetchFlowScalar(bool single)
    {
        SaveSimpleKey();
        simpleKeyAllowed = false;
        ScanFlowScalar(single);
        afterJsonNode = true;
    }

    private void FetchPlainScalar()
    {
        SaveSimpleKey();
        simpleKeyAllowed = false;
        ScanPlainScalar();
    }

    // ---- directives ----

    private void ScanDirective()
    {
        var start = Mark;
        Advance1();
        var nameStart = pos;
        while (!IsBlankZ(Ch(0)))
        {
            AdvanceNb();
        }

        var name = text.AsSpan(nameStart, pos - nameStart);
        if (name.Length == 0)
        {
            throw Error("a directive must have a name after '%'");
        }

        if (name.SequenceEqual("YAML"))
        {
            if (!IsBlank(Ch(0)))
            {
                throw Error("a %YAML directive must give a version, as in '%YAML 1.2'");
            }

            SkipBlanks();
            var versionStart = pos;
            var majorDigits = ScanDigits();
            var dot = Ch(0) == '.';
            if (dot)
            {
                Advance1();
            }

            var minorDigits = ScanDigits();
            if (majorDigits == 0 || !dot || minorDigits == 0 || !IsBlankZ(Ch(0)))
            {
                throw Error(start, "a %YAML directive must give a version, as in '%YAML 1.2'");
            }

            var version = text[versionStart..pos];
            var major = version.AsSpan(0, majorDigits).TrimStart('0');
            if (!major.SequenceEqual("1"))
            {
                // The version holds only digits and a dot: quoting it reveals nothing else.
                var shown = version.Length <= 20 ? version : version[..20] + "\u2026";
                throw Error(start, $"unsupported YAML version {shown}");
            }

            EndDirectiveLine();
            Enqueue(YamlTokenKind.VersionDirective, start, Mark, version);
            return;
        }

        if (name.SequenceEqual("TAG"))
        {
            if (!IsBlank(Ch(0)))
            {
                throw Error("a %TAG directive must give a handle and a prefix");
            }

            SkipBlanks();
            if (Ch(0) != '!')
            {
                throw Error("a %TAG directive must give a handle such as '!', '!!' or '!name!'");
            }

            var handleStart = pos;
            Advance1();
            while (IsWordChar(Ch(0)))
            {
                Advance1();
            }

            if (Ch(0) == '!')
            {
                Advance1();
            }
            else if (pos - handleStart > 1)
            {
                throw Error("a named tag handle must end with '!'");
            }

            var handle = text[handleStart..pos];
            if (!IsBlank(Ch(0)))
            {
                throw Error("a %TAG directive must give a prefix after its handle");
            }

            SkipBlanks();
            var first = Ch(0);
            if (first != '!' && first != '%' && !IsTagChar(first))
            {
                throw Error("a %TAG prefix must start with '!' or a tag character");
            }

            var prefix = ScanUri(tagChars: false, "a tag prefix");
            if (!IsBlankZ(Ch(0)))
            {
                throw Error("a %TAG prefix holds a character a URI cannot hold");
            }

            EndDirectiveLine();
            Enqueue(YamlTokenKind.TagDirective, start, Mark, handle, prefix);
            return;
        }

        // A reserved directive (YAML 1.2.2 §6.8): ignored, parameters and all.
        while (true)
        {
            SkipBlanks();
            if (Ch(0) == '#' || IsBreakOrEnd(Ch(0)))
            {
                break;
            }

            while (!IsBlankZ(Ch(0)))
            {
                AdvanceNb();
            }
        }

        EndDirectiveLine();
        Enqueue(YamlTokenKind.ReservedDirective, start, Mark);
    }

    private void EndDirectiveLine()
    {
        SkipBlanks();
        if (Ch(0) == '#')
        {
            if (!IsBlank(text[pos - 1]))
            {
                throw Error("a comment must be separated from the content before it by white space");
            }

            while (!IsBreakOrEnd(Ch(0)))
            {
                AdvanceNb();
            }
        }

        if (!IsBreakOrEnd(Ch(0)))
        {
            throw Error("unexpected text after a directive");
        }
    }

    /// <summary>
    /// Whether <c>text[from..to)</c>, the inside of a verbatim tag, is a local tag (<c>!</c> then
    /// at least one character) or a global tag, a URI that starts with a scheme (RFC 3986: a
    /// letter, then letters, digits, <c>+</c>, <c>-</c> or <c>.</c>, then <c>:</c>); YAML 1.2.2
    /// §6.9.1, example 6.25.
    /// </summary>
    private bool IsVerbatimTag(int from, int to)
    {
        if (to - from < 2)
        {
            return false;
        }

        if (text[from] == '!')
        {
            return true;
        }

        if (!char.IsAsciiLetter(text[from]))
        {
            return false;
        }

        for (var i = from + 1; i < to; i++)
        {
            work++;
            var c = text[i];
            if (c == ':')
            {
                return true;
            }

            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                return false;
            }
        }

        return false;
    }

    private int ScanDigits()
    {
        var count = 0;
        while (Ch(0) is >= '0' and <= '9')
        {
            Advance1();
            count++;
        }

        return count;
    }

    private void SkipBlanks()
    {
        while (IsBlank(Ch(0)))
        {
            Advance1();
        }
    }

    /// <summary>
    /// Reads URI characters (<c>ns-uri-char</c>), or tag characters (<c>ns-tag-char</c>: no
    /// <c>!</c> and no flow indicator), decoding <c>%XX</c> escapes as UTF-8.
    /// </summary>
    private string ScanUri(bool tagChars, string what)
    {
        List<byte>? bytes = null;
        var plainStart = pos;
        while (true)
        {
            var c = Ch(0);
            if (c == '%')
            {
                bytes ??= [];
                AppendAscii(bytes, plainStart, pos);
                if (!IsHex(Ch(1)) || !IsHex(Ch(2)))
                {
                    throw Error($"a '%' escape in {what} needs two hexadecimal digits");
                }

                bytes.Add((byte)((HexValue(Ch(1)) << 4) | HexValue(Ch(2))));
                Advance1();
                Advance1();
                Advance1();
                plainStart = pos;
            }
            else if (tagChars ? IsTagChar(c) : IsUriChar(c))
            {
                Advance1();
            }
            else
            {
                break;
            }
        }

        if (bytes is null)
        {
            return text[plainStart..pos];
        }

        AppendAscii(bytes, plainStart, pos);
        try
        {
            return StrictUtf8.GetString([.. bytes]);
        }
        catch (DecoderFallbackException)
        {
            throw Error($"the '%' escapes in {what} are not valid UTF-8");
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private void AppendAscii(List<byte> bytes, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            bytes.Add((byte)text[i]);
        }
    }

    // ---- scalars ----

    private void ScanBlockScalar(bool literal)
    {
        var start = Mark;
        Advance1();
        var chomp = 0;
        var increment = 0;
        var c = Ch(0);
        if (c is '+' or '-')
        {
            chomp = c == '+' ? 1 : -1;
            Advance1();
            if (IsDigit(Ch(0)))
            {
                increment = ScanIndentationIndicator();
            }
        }
        else if (IsDigit(c))
        {
            increment = ScanIndentationIndicator();
            if (Ch(0) is '+' or '-')
            {
                chomp = Ch(0) == '+' ? 1 : -1;
                Advance1();
            }
        }

        SkipBlanks();
        if (Ch(0) == '#')
        {
            if (!IsBlank(text[pos - 1]))
            {
                throw Error("a comment must be separated from the content before it by white space");
            }

            while (!IsBreakOrEnd(Ch(0)))
            {
                AdvanceNb();
            }
        }

        if (!IsBreakOrEnd(Ch(0)))
        {
            throw Error("a block scalar indicator must end its line; write the content on the next lines");
        }

        if (IsBreak(Ch(0)))
        {
            AdvanceBreak();
        }

        var afterHeader = Mark;
        var minIndent = indent + 1;
        // Match libyaml's base of zero for an explicit indicator at the document root (#335).
        var contentIndent = increment > 0 ? Math.Max(indent, 0) + increment : -1;
        var value = buffer.Clear();
        var pendingBreaks = 0;
        var hasContent = false;
        var previousMoreIndented = false;
        var contentEnd = afterHeader;
        var emptyEnd = afterHeader;
        var atContent = false;

        if (contentIndent < 0)
        {
            // Auto-detection (YAML 1.2.2 §8.1.1.1): the first non-empty line gives the indentation.
            var maxEmpty = 0;
            while (true)
            {
                if (Ch(0) < 0 || (column == 0 && IsDocumentIndicatorAny()) || AtLineStartBom())
                {
                    break;
                }

                var s = 0;
                while (Ch(0) == ' ')
                {
                    Advance1();
                    s++;
                }

                if (IsBreak(Ch(0)) || (Ch(0) < 0 && s > 0))
                {
                    maxEmpty = Math.Max(maxEmpty, s);
                    CountEmptyLine(ref pendingBreaks, ref emptyEnd);
                    continue;
                }

                if (Ch(0) < 0)
                {
                    break;
                }

                if (s < minIndent)
                {
                    if (Ch(0) == '\t')
                    {
                        throw Error("a tab character cannot indent a block scalar's line; indent with spaces");
                    }

                    break;
                }

                if (maxEmpty > s)
                {
                    throw Error("a leading empty line of a block scalar has more spaces than its first non-empty line");
                }

                contentIndent = s;
                atContent = true;
                break;
            }
        }

        if (contentIndent >= 0)
        {
            while (true)
            {
                if (!atContent)
                {
                    if (Ch(0) < 0 || (contentIndent == 0 && column == 0 && IsDocumentIndicatorAny()) || AtLineStartBom())
                    {
                        break;
                    }

                    var s = 0;
                    while (s < contentIndent && Ch(0) == ' ')
                    {
                        Advance1();
                        s++;
                    }

                    if (IsBreak(Ch(0)) || (Ch(0) < 0 && s > 0))
                    {
                        CountEmptyLine(ref pendingBreaks, ref emptyEnd);
                        continue;
                    }

                    if (Ch(0) < 0)
                    {
                        break;
                    }

                    if (s < contentIndent)
                    {
                        if (Ch(0) == '\t')
                        {
                            throw Error("a tab character cannot indent a block scalar's line; indent with spaces");
                        }

                        break;
                    }
                }

                atContent = false;
                var moreIndented = IsBlank(Ch(0));
                if (hasContent)
                {
                    if (!literal && !previousMoreIndented && !moreIndented)
                    {
                        if (pendingBreaks == 0)
                        {
                            value.Append(' ');
                        }
                        else
                        {
                            value.Append('\n', pendingBreaks);
                        }
                    }
                    else
                    {
                        value.Append('\n', pendingBreaks + 1);
                    }
                }
                else
                {
                    value.Append('\n', pendingBreaks);
                }

                pendingBreaks = 0;
                while (!IsBreakOrEnd(Ch(0)))
                {
                    AppendNb(value);
                }

                hasContent = true;
                previousMoreIndented = moreIndented;
                if (IsBreak(Ch(0)))
                {
                    AdvanceBreak();
                }

                contentEnd = Mark;
                emptyEnd = Mark;
            }
        }

        // A last line the end of the text cuts reads as if a line break ended it, as
        // yaml-test-suite records (L24T/01, JEF9/02): clipping keeps its break.
        if (hasContent && chomp >= 0)
        {
            value.Append('\n');
        }

        if (chomp > 0)
        {
            value.Append('\n', pendingBreaks);
        }

        Enqueue(YamlTokenKind.Scalar, start, chomp > 0 ? emptyEnd : contentEnd, value.ToString(), style: literal ? YamlScalarStyle.Literal : YamlScalarStyle.Folded);
    }

    /// <summary>
    /// Counts an empty line of a block scalar: its line break, or, for a last line of spaces the
    /// end of the text cuts, the line break it is read as having.
    /// </summary>
    private void CountEmptyLine(ref int pendingBreaks, ref YamlMark emptyEnd)
    {
        pendingBreaks++;
        if (IsBreak(Ch(0)))
        {
            AdvanceBreak();
        }

        emptyEnd = Mark;
    }

    private int ScanIndentationIndicator()
    {
        var c = Ch(0);
        if (c == '0' || IsDigit(Ch(1)))
        {
            throw Error("the indentation indicator of a block scalar must be a single digit from 1 to 9");
        }

        Advance1();
        return c - '0';
    }

    private void ScanFlowScalar(bool single)
    {
        var start = Mark;
        var quote = single ? '\'' : '"';
        Advance1();
        var value = buffer.Clear();
        var spaces = whitespace.Clear();
        var minIndent = indent + 1;
        var leadingBreak = false;
        var trailingBreaks = 0;
        while (true)
        {
            if (column == 0 && IsDocumentIndicatorAny())
            {
                throw Error("a document marker cannot appear inside a quoted scalar; is a closing quote missing?");
            }

            if (Ch(0) < 0)
            {
                throw Error(start, "a quoted scalar is not closed");
            }

            var leadingBlanks = false;
            while (!IsBlank(Ch(0)) && !IsBreakOrEnd(Ch(0)))
            {
                var c = Ch(0);
                if (single && c == '\'' && Ch(1) == '\'')
                {
                    value.Append('\'');
                    Advance1();
                    Advance1();
                }
                else if (c == quote)
                {
                    break;
                }
                else if (!single && c == '\\')
                {
                    if (IsBreak(Ch(1)))
                    {
                        Advance1();
                        AdvanceBreak();
                        leadingBlanks = true;
                        break;
                    }

                    ScanEscape(value);
                }
                else
                {
                    AppendJson(value);
                }
            }

            if (Ch(0) < 0)
            {
                throw Error(start, "a quoted scalar is not closed");
            }

            if (!leadingBlanks && Ch(0) == quote)
            {
                break;
            }

            while (IsBlank(Ch(0)) || IsBreak(Ch(0)))
            {
                if (IsBlank(Ch(0)))
                {
                    if (!leadingBlanks)
                    {
                        spaces.Append((char)Ch(0));
                    }

                    Advance1();
                }
                else
                {
                    if (!leadingBlanks)
                    {
                        spaces.Clear();
                        leadingBreak = true;
                        leadingBlanks = true;
                    }
                    else
                    {
                        trailingBreaks++;
                    }

                    AdvanceBreak();
                }
            }

            if (leadingBlanks && Ch(0) >= 0 && !(column == 0 && IsDocumentIndicatorAny()))
            {
                if (LeadingSpaces() < minIndent)
                {
                    throw Error("a continuation line of a quoted scalar must be indented more than the block collection that holds it");
                }

                tokenLine = line;
            }

            if (leadingBlanks)
            {
                if (leadingBreak && trailingBreaks == 0)
                {
                    value.Append(' ');
                }
                else
                {
                    value.Append('\n', trailingBreaks);
                }

                leadingBreak = false;
                trailingBreaks = 0;
            }
            else
            {
                value.Append(spaces);
                spaces.Clear();
            }
        }

        Advance1();
        Enqueue(YamlTokenKind.Scalar, start, Mark, value.ToString(), style: single ? YamlScalarStyle.SingleQuoted : YamlScalarStyle.DoubleQuoted);
    }

    private void ScanEscape(StringBuilder value)
    {
        var e = Ch(1);
        int digits;
        switch (e)
        {
            case '0': value.Append('\0'); digits = 0; break;
            case 'a': value.Append('\a'); digits = 0; break;
            case 'b': value.Append('\b'); digits = 0; break;
            case 't' or '\t': value.Append('\t'); digits = 0; break;
            case 'n': value.Append('\n'); digits = 0; break;
            case 'v': value.Append('\v'); digits = 0; break;
            case 'f': value.Append('\f'); digits = 0; break;
            case 'r': value.Append('\r'); digits = 0; break;
            case 'e': value.Append('\u001B'); digits = 0; break;
            case ' ': value.Append(' '); digits = 0; break;
            case '"': value.Append('"'); digits = 0; break;
            case '/': value.Append('/'); digits = 0; break;
            case '\\': value.Append('\\'); digits = 0; break;
            case 'N': value.Append('\u0085'); digits = 0; break;
            case '_': value.Append('\u00A0'); digits = 0; break;
            case 'L': value.Append('\u2028'); digits = 0; break;
            case 'P': value.Append('\u2029'); digits = 0; break;
            case 'x': digits = 2; break;
            case 'u': digits = 4; break;
            case 'U': digits = 8; break;
            default:
                throw Error("unknown escape sequence in a double-quoted scalar; write '\\\\' for a backslash");
        }

        Advance1();
        Advance1();
        if (digits == 0)
        {
            return;
        }

        var code = 0;
        for (var i = 0; i < digits; i++)
        {
            var h = Ch(0);
            if (!IsHex(h))
            {
                throw Error($"this escape sequence needs {digits} hexadecimal digits");
            }

            code = (code << 4) | HexValue(h);
            Advance1();
        }

        if (code is >= 0xD800 and <= 0xDFFF || (uint)code > 0x10FFFF)
        {
            throw Error("this escape sequence does not name a Unicode character");
        }

        value.Append(char.ConvertFromUtf32(code));
    }

    private void ScanPlainScalar()
    {
        var start = Mark;
        var endMark = start;
        var value = buffer.Clear();
        var spaces = whitespace.Clear();
        var minIndent = indent + 1;
        var leadingBlanks = false;
        var trailingBreaks = 0;
        while (true)
        {
            if ((column == 0 && IsDocumentIndicatorAny()) || Ch(0) == '#')
            {
                break;
            }

            while (!IsBlankZ(Ch(0)))
            {
                var c = Ch(0);
                if (c == ':' && (IsBlankZ(Ch(1)) || (flowLevel > 0 && IsFlowIndicator(Ch(1)))))
                {
                    break;
                }

                if (flowLevel > 0 && IsFlowIndicator(c))
                {
                    break;
                }

                if (leadingBlanks)
                {
                    if (trailingBreaks == 0)
                    {
                        value.Append(' ');
                    }
                    else
                    {
                        value.Append('\n', trailingBreaks);
                    }

                    leadingBlanks = false;
                    trailingBreaks = 0;
                    tokenLine = line;
                }
                else if (spaces.Length > 0)
                {
                    value.Append(spaces);
                    spaces.Clear();
                }

                AppendNb(value);
                endMark = Mark;
            }

            if (!IsBlank(Ch(0)) && !IsBreak(Ch(0)))
            {
                break;
            }

            while (IsBlank(Ch(0)) || IsBreak(Ch(0)))
            {
                if (IsBlank(Ch(0)))
                {
                    if (!leadingBlanks)
                    {
                        spaces.Append((char)Ch(0));
                    }

                    Advance1();
                }
                else
                {
                    if (!leadingBlanks)
                    {
                        spaces.Clear();
                        leadingBlanks = true;
                    }
                    else
                    {
                        trailingBreaks++;
                    }

                    AdvanceBreak();
                }
            }

            // A continuation line cannot start with a byte order mark (it is no nb-char): such a
            // line can only start the prefix of a next document (YAML 1.2.2 rule 211).
            if (leadingBlanks && (Ch(0) < 0 || LeadingSpaces() < minIndent || AtLineStartBom()))
            {
                break;
            }
        }

        if (endMark.Offset == start.Offset)
        {
            // CanStartPlain admits only a character the loop above consumes; this guards the
            // progress of the scanner should the two ever disagree.
            throw Error(start, "this character cannot start a plain scalar");
        }

        Enqueue(YamlTokenKind.Scalar, start, endMark, value.ToString());
        if (leadingBlanks)
        {
            simpleKeyAllowed = true;
        }
    }

    private bool CanStartPlain()
    {
        var c = Ch(0);
        if (c is '-' or '?' or ':')
        {
            var next = Ch(1);
            return !IsBlankZ(next) && !(flowLevel > 0 && IsFlowIndicator(next));
        }

        if (IsBlankZ(c) || IsIndicator(c))
        {
            return false;
        }

        return IsNbChar((char)c) || char.IsHighSurrogate((char)c);
    }

    // ---- characters ----

    private int Ch(int k) => pos + k < end ? text[pos + k] : -1;

    private bool IsDocumentIndicator(char c) =>
        Ch(0) == c && Ch(1) == c && Ch(2) == c && IsBlankZ(Ch(3));

    private bool IsDocumentIndicatorAny() => IsDocumentIndicator('-') || IsDocumentIndicator('.');

    private bool AtLineStartBom() => pos == lineStart && Ch(0) == 0xFEFF;

    /// <summary>Consumes one character known not to be a line break or a surrogate.</summary>
    private void Advance1()
    {
        pos++;
        column++;
        index++;
        work++;
    }

    /// <summary>Consumes LF, CR or CRLF as one line break.</summary>
    private void AdvanceBreak()
    {
        if (text[pos] == '\r' && pos + 1 < end && text[pos + 1] == '\n')
        {
            pos++;
            work++;
        }

        pos++;
        work++;
        line++;
        column = 0;
        index++;
        lineStart = pos;
    }

    /// <summary>Consumes one <c>nb-char</c>: printable, not a line break, not a byte order mark.</summary>
    private void AdvanceNb()
    {
        var c = text[pos];
        if (char.IsHighSurrogate(c))
        {
            if (pos + 1 < end && char.IsLowSurrogate(text[pos + 1]))
            {
                pos += 2;
                column++;
                index++;
                work += 2;
                return;
            }

            throw Error("non-printable character");
        }

        if (!IsNbChar(c))
        {
            throw Error(c == '\uFEFF' ? "a byte order mark can only appear before a document; remove it" : "non-printable character");
        }

        Advance1();
    }

    private void AppendNb(StringBuilder value)
    {
        var from = pos;
        AdvanceNb();
        value.Append(text, from, pos - from);
    }

    /// <summary>Consumes one <c>nb-json</c> character of a quoted scalar: a tab, or U+0020 and up.</summary>
    private void AppendJson(StringBuilder value)
    {
        var c = text[pos];
        if (char.IsHighSurrogate(c))
        {
            if (pos + 1 < end && char.IsLowSurrogate(text[pos + 1]))
            {
                value.Append(c).Append(text[pos + 1]);
                pos += 2;
                column++;
                index++;
                work += 2;
                return;
            }

            throw Error("non-printable character");
        }

        if ((c < 0x20 && c != '\t') || char.IsLowSurrogate(c))
        {
            throw Error("non-printable character");
        }

        value.Append(c);
        Advance1();
    }

    private YamlParseException Error(string message) => new(line + 1, message);

    private static YamlParseException Error(YamlMark mark, string message) => new(mark.Line + 1, message);

    private static bool IsBreak(int c) => c is '\n' or '\r';

    private static bool IsBlank(int c) => c is ' ' or '\t';

    private static bool IsBreakOrEnd(int c) => c < 0 || c is '\n' or '\r';

    private static bool IsBlankZ(int c) => c < 0 || c is ' ' or '\t' or '\n' or '\r';

    private static bool IsFlowIndicator(int c) => c is ',' or '[' or ']' or '{' or '}';

    private static bool IsIndicator(int c) =>
        c is '-' or '?' or ':' or ',' or '[' or ']' or '{' or '}' or '#' or '&' or '*' or '!' or '|' or '>' or '\'' or '"' or '%' or '@' or '`';

    private static bool IsDigit(int c) => c is >= '0' and <= '9';

    private static bool IsHex(int c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static int HexValue(int c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    private static bool IsWordChar(int c) => c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-';

    /// <summary>A URI character other than <c>%</c> (<c>ns-uri-char</c>, YAML 1.2.2 rule 39); also the emitter's rule for a verbatim tag.</summary>
    internal static bool IsUriChar(int c) =>
        IsWordChar(c) || c is '#' or ';' or '/' or '?' or ':' or '@' or '&' or '=' or '+' or '$' or ',' or '_' or '.' or '!' or '~' or '*' or '\'' or '(' or ')' or '[' or ']';

    /// <summary>A tag character other than <c>%</c> (<c>ns-tag-char</c>, rule 40); also the emitter's rule for a tag shorthand.</summary>
    internal static bool IsTagChar(int c) => IsUriChar(c) && c != '!' && !IsFlowIndicator(c);

    /// <summary>Whether a UTF-16 unit that is not a surrogate is an <c>nb-char</c> (YAML 1.2.2 rule 27).</summary>
    private static bool IsNbChar(char c) =>
        c == '\t'
        || c is >= ' ' and <= '~'
        || c == '\u0085'
        || c is >= '\u00A0' and <= '\uD7FF'
        || (c is >= '\uE000' and <= '\uFFFD' && c != '\uFEFF');
}
