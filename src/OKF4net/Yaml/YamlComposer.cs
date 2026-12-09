// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>One document composed by <see cref="YamlComposer"/>, not yet constructed.</summary>
internal sealed class YamlComposedDocument
{
    /// <summary>The root node. A document always has one: an empty document has an empty scalar.</summary>
    public required YamlNode Root { get; init; }

    /// <summary>Every node of the document in the order the composer completed it: each node after its children.</summary>
    public required IReadOnlyList<YamlNode> PostOrder { get; init; }

    /// <summary>The nodes copied by the document's aliases, descendants included.</summary>
    public required long AliasCopiedNodes { get; init; }

    /// <summary>The version the document's <c>%YAML</c> directive declares, or null.</summary>
    public required string? VersionDirective { get; init; }
}

/// <summary>
/// The events → nodes stage of the YAML reader (YAML 1.2.2 §3.1.2, "Compose"): pulls events
/// from a <see cref="YamlEventReader"/> onto an explicit stack, never recursing, and builds the
/// node tree of each document with its anchors, tags and positions. It resolves aliases to their
/// anchored node and applies the alias bounds of design §6.1 before anything is copied: each
/// node records the size of its expansion when it completes, so an alias is checked in constant
/// time against what the document has already copied, and against the nesting bound, which an
/// alias could otherwise pass by placing a deep node deep.
/// </summary>
internal sealed class YamlComposer
{
    /// <summary>The longest anchor name a message shows.</summary>
    private const int ShownNameLength = 40;

    private readonly string text;
    private readonly YamlEventReader reader;
    private readonly Dictionary<string, YamlNode> anchors = new(StringComparer.Ordinal);
    private YamlEvent? pending;
    private bool ended;
    private bool failed;

    /// <summary>Composes <c>text[start..end)</c>; <paramref name="start"/> begins a line.</summary>
    public YamlComposer(string text, int start, int end)
    {
        this.text = text;
        reader = new YamlEventReader(text, start, end);
        Read(); // StreamStart
    }

    /// <summary>The event reader's counted work so far.</summary>
    public long EventWork => reader.WorkCount;

    /// <summary>
    /// Whether another document follows, without composing it; <paramref name="line"/> is then
    /// the line where it starts.
    /// </summary>
    public bool HasNextDocument(out int line)
    {
        var next = Peek();
        line = next.Line;
        return next.Kind == YamlEventKind.DocumentStart;
    }

    /// <summary>The next document, or null at the end of the stream.</summary>
    /// <exception cref="YamlParseException">The text is not valid YAML, or a bound of design §6.1 is passed.</exception>
    public YamlComposedDocument? Next()
    {
        var start = Peek();
        pending = null;
        if (start.Kind == YamlEventKind.StreamEnd)
        {
            ended = true;
            return null;
        }

        anchors.Clear();
        var postOrder = new List<YamlNode>();
        var open = new Stack<Frame>();
        YamlNode? root = null;
        long copiedNodes = 0;
        long copiedChars = 0;
        long copiedIndentation = 0;
        while (true)
        {
            var e = Read();
            YamlNode node;
            switch (e.Kind)
            {
                case YamlEventKind.Scalar:
                    node = new YamlNode
                    {
                        Kind = YamlNodeKind.Scalar,
                        Style = e.Style,
                        Anchor = e.Anchor,
                        Tag = e.Tag,
                        PropertiesStart = e.PropertiesStart,
                        PropertiesLine = e.PropertiesLine,
                        ContentStart = e.Start,
                        ContentEnd = e.End,
                        IntroducerEnd = e.IntroducerEnd,
                        Line = e.Line,
                        ScalarText = e.Value,
                        ExpandedNodes = 1,
                        ExpandedChars = e.Value!.Length + RetainedTagLength(e.Tag),
                    };
                    Register(node);
                    break;
                case YamlEventKind.Alias:
                    var target = Target(e);

                    // The event reader bounds the nesting of the text; an alias puts its
                    // target's nesting where it stands, so the bound is checked again here.
                    if (open.Count + target.ExpandedDepth > YamlLimits.MaxNestingDepth)
                    {
                        throw new YamlParseException(e.Line, $"{YamlLimits.NestingDepthExceededMessage}: this alias would nest the value more than {YamlLimits.MaxNestingDepth} collections deep");
                    }

                    if (copiedNodes + target.ExpandedNodes > YamlLimits.MaxAliasCopiedNodes)
                    {
                        throw new YamlParseException(e.Line, $"alias expansion limit exceeded: more than {YamlLimits.MaxAliasCopiedNodes} nodes copied by aliases");
                    }

                    if (copiedChars + target.ExpandedChars > YamlLimits.MaxAliasCopiedChars)
                    {
                        throw new YamlParseException(e.Line, $"alias expansion limit exceeded: more than {YamlLimits.MaxAliasCopiedChars} characters copied by aliases");
                    }

                    // Each copied node stands at the alias's depth plus its own depth below
                    // the target, and a block writer indents it by 2 per level.
                    var indentation = 2 * ((open.Count * target.ExpandedNodes) + target.ExpandedDepthSum);
                    if (copiedIndentation + indentation > YamlLimits.MaxAliasCopiedIndentation)
                    {
                        throw new YamlParseException(e.Line, $"alias expansion limit exceeded: more than {YamlLimits.MaxAliasCopiedIndentation} characters of indentation copied by aliases");
                    }

                    copiedNodes += target.ExpandedNodes;
                    copiedChars += target.ExpandedChars;
                    copiedIndentation += indentation;
                    target.AnchorIsUsed = true;
                    node = new YamlNode
                    {
                        Kind = YamlNodeKind.Alias,
                        PropertiesStart = e.PropertiesStart,
                        PropertiesLine = e.PropertiesLine,
                        ContentStart = e.Start,
                        ContentEnd = e.End,
                        IntroducerEnd = e.IntroducerEnd,
                        Line = e.Line,
                        AliasTarget = target,
                        ExpandedNodes = target.ExpandedNodes,
                        ExpandedChars = target.ExpandedChars,
                        ExpandedDepth = target.ExpandedDepth,
                        ExpandedDepthSum = target.ExpandedDepthSum,
                    };
                    break;
                case YamlEventKind.SequenceStart or YamlEventKind.MappingStart:
                    var collection = new YamlNode
                    {
                        Kind = e.Kind == YamlEventKind.SequenceStart ? YamlNodeKind.Sequence : YamlNodeKind.Mapping,
                        Flow = e.Flow,
                        Anchor = e.Anchor,
                        Tag = e.Tag,
                        PropertiesStart = e.PropertiesStart,
                        PropertiesLine = e.PropertiesLine,
                        ContentStart = e.Start,
                        ContentEnd = e.End,
                        IntroducerEnd = e.IntroducerEnd,
                        Line = e.Line,
                        ExpandedNodes = 1,
                        ExpandedChars = RetainedTagLength(e.Tag),
                        ExpandedDepth = 1,
                    };

                    // Registered at its start, so an alias inside it finds it, incomplete.
                    Register(collection);
                    open.Push(new Frame(collection));
                    continue;
                case YamlEventKind.SequenceEnd or YamlEventKind.MappingEnd:
                    node = open.Pop().Node;
                    node.ContentEnd = e.End;
                    break;
                case YamlEventKind.DocumentEnd:
                    return new YamlComposedDocument
                    {
                        Root = root!,
                        PostOrder = postOrder,
                        AliasCopiedNodes = copiedNodes,
                        VersionDirective = start.Version,
                    };
                default:
                    throw new InvalidOperationException($"unexpected {e.Kind} event inside a document");
            }

            node.IsComplete = true;
            postOrder.Add(node);
            if (open.Count == 0)
            {
                root = node;
                continue;
            }

            var parent = open.Peek();
            parent.Node.ExpandedNodes += node.ExpandedNodes;
            parent.Node.ExpandedChars += node.ExpandedChars;
            parent.Node.ExpandedDepthSum += node.ExpandedDepthSum + node.ExpandedNodes;
            parent.Node.ExpandedDepth = Math.Max(parent.Node.ExpandedDepth, node.ExpandedDepth + 1);
            if (parent.Node.Kind == YamlNodeKind.Sequence)
            {
                parent.Node.AddItem(node);
            }
            else if (parent.PendingKey is null)
            {
                parent.PendingKey = node;
            }
            else
            {
                parent.Node.AddEntry(new YamlNodeEntry(parent.PendingKey, node, IsExplicitKey(parent.PendingKey)));
                parent.PendingKey = null;
            }
        }
    }

    /// <summary>
    /// The length of a node's tag when its value keeps it (neither a core tag, applied and
    /// dropped, nor <c>!</c>), else 0: what a copy carries and every writer writes with it.
    /// </summary>
    private static int RetainedTagLength(string? tag) =>
        tag is null or "!" || YamlCoreSchema.IsCoreTag(tag) ? 0 : tag.Length;

    /// <summary>A key is explicit when the indicator that introduces it is <c>?</c>.</summary>
    private bool IsExplicitKey(YamlNode key) => key.IntroducerEnd > 0 && text[key.IntroducerEnd - 1] == '?';

    private void Register(YamlNode node)
    {
        if (node.Anchor is not null)
        {
            anchors[node.Anchor] = node;
        }
    }

    /// <summary>The node an alias refers to: the most recent node anchored with its name, complete.</summary>
    private YamlNode Target(YamlEvent alias)
    {
        var name = alias.Value!;
        if (!anchors.TryGetValue(name, out var target))
        {
            throw new YamlParseException(alias.Line, $"alias *{YamlKeyComparer.Escape(name, ShownNameLength)} has no anchor");
        }

        if (!target.IsComplete)
        {
            throw new YamlParseException(alias.Line, $"alias *{YamlKeyComparer.Escape(name, ShownNameLength)} refers to the node that contains it");
        }

        return target;
    }

    private YamlEvent Peek() => pending ??= Read();

    /// <summary>
    /// The next event. The event reader is not latched after an error, so the composer is: once a
    /// read has thrown, or the stream has ended, it reads no more.
    /// </summary>
    private YamlEvent Read()
    {
        if (pending is { } buffered)
        {
            pending = null;
            return buffered;
        }

        if (failed || ended)
        {
            throw new InvalidOperationException(failed ? "the composer has already failed" : "the stream has ended");
        }

        try
        {
            var e = reader.Next();
            if (e.Kind == YamlEventKind.StreamEnd)
            {
                // Kept for Peek; the reader itself is never asked again.
                ended = true;
            }

            return e;
        }
        catch
        {
            failed = true;
            throw;
        }
    }

    /// <summary>A collection being read, and the key whose value it waits for when it is a mapping.</summary>
    private sealed class Frame(YamlNode node)
    {
        public YamlNode Node { get; } = node;

        public YamlNode? PendingKey { get; set; }
    }
}
