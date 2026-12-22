// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>One document read by <see cref="YamlReader"/>.</summary>
/// <param name="Root">The root node, with its positions; null when the stream holds no document.</param>
/// <param name="Value">The constructed value; <see cref="YamlNull.Instance"/> when there is no document.</param>
/// <param name="AliasCopiedNodes">
/// The nodes the document's aliases copied, descendants included (a mapping's keys are nodes too),
/// at most <see cref="YamlLimits.MaxAliasCopiedNodes"/>.
/// </param>
/// <param name="AliasCopiedCollections">
/// How many of those copied nodes are sequences or mappings: each is a new object, where a copied
/// scalar is the anchored value shared.
/// </param>
/// <param name="RetainedTagChars">
/// The characters of the tags the values keep (<see cref="YamlValue.Tag"/>), each tag written in the
/// source once: an alias copy shares the string of the value it copies, and a core tag or <c>!</c> is
/// applied and dropped. A tag expanded from a handle may be far longer than the text that wrote it.
/// </param>
/// <param name="VersionDirective">The version the document's <c>%YAML</c> directive declares, or null.</param>
/// <param name="ParsedNodes">
/// The nodes written out in the text, as opposed to copied by an alias: every scalar (keys and
/// empty values included) and every sequence or mapping.
/// </param>
/// <param name="ParsedCollections">How many of <paramref name="ParsedNodes"/> are sequences or mappings.</param>
/// <param name="ParsedMappingEntries">The entries of those mappings, each a key/value pair in its mapping's list.</param>
/// <param name="RetainedTags">
/// How many of <paramref name="ParsedNodes"/> keep a tag: each holds its own tag string (an alias
/// copy shares its original's), whose characters <paramref name="RetainedTagChars"/> counts.
/// </param>
internal sealed record YamlDocumentRead(
    YamlNode? Root,
    YamlValue Value,
    int AliasCopiedNodes,
    int AliasCopiedCollections,
    long RetainedTagChars,
    string? VersionDirective,
    long ParsedNodes = 0,
    long ParsedCollections = 0,
    long ParsedMappingEntries = 0,
    long RetainedTags = 0);

/// <summary>Counted work of one read, for the tests that prove it linear (counted, never timed).</summary>
internal sealed class YamlReadCounters
{
    /// <summary>The event reader's <see cref="YamlEventReader.WorkCount"/> when the read ended or failed.</summary>
    public long EventWork { get; set; }

    /// <summary>The key comparator's work: characters of identifying text built, hashed and compared, and the comparisons of each mapping key's sort of its entries.</summary>
    public long KeyWork { get; set; }

    /// <summary>Values the constructor built or shared, alias copies included.</summary>
    public long ConstructedValues { get; set; }
}

/// <summary>
/// The YAML 1.2 reader (design §6.1): characters → events (<see cref="YamlEventReader"/>) →
/// nodes (<see cref="YamlComposer"/>) → values by the core schema (<see cref="YamlCoreSchema"/>),
/// with duplicate keys refused (<see cref="YamlKeyComparer"/>). Nothing recurses. Every refusal is
/// a <see cref="YamlParseException"/> whose line is relative to the start of the range read.
/// </summary>
internal static class YamlReader
{
    /// <summary>The refusal of <see cref="ReadSingle(string, int, int)"/> when a second document follows the first.</summary>
    internal const string MoreThanOneDocumentMessage = "more than one YAML document";

    /// <summary>Every document of <c>text[start..end)</c>, in order; <paramref name="start"/> begins a line.</summary>
    /// <exception cref="YamlParseException">The text is not valid YAML, or a document breaks a rule of design §6.1.</exception>
    public static IReadOnlyList<YamlDocumentRead> ReadDocuments(string text, int start, int end) =>
        ReadDocuments(text, start, end, counters: null);

    /// <inheritdoc cref="ReadDocuments(string, int, int)"/>
    internal static IReadOnlyList<YamlDocumentRead> ReadDocuments(string text, int start, int end, YamlReadCounters? counters)
    {
        var composer = new YamlComposer(text, start, end);
        var documents = new List<YamlDocumentRead>();
        try
        {
            while (composer.Next() is { } document)
            {
                documents.Add(Construct(document, counters));
            }
        }
        finally
        {
            counters?.EventWork = composer.EventWork;
        }

        return documents;
    }

    /// <summary>
    /// The one document of <c>text[start..end)</c>: <see cref="YamlDocumentRead.Root"/> null and
    /// <see cref="YamlNull.Instance"/> when there is none (no text, or only blanks and comments).
    /// </summary>
    /// <exception cref="YamlParseException">
    /// As <see cref="ReadDocuments(string, int, int)"/>; or a second document follows, refused on
    /// the line where it starts.
    /// </exception>
    public static YamlDocumentRead ReadSingle(string text, int start, int end) =>
        ReadSingle(text, start, end, counters: null);

    /// <inheritdoc cref="ReadSingle(string, int, int)"/>
    internal static YamlDocumentRead ReadSingle(string text, int start, int end, YamlReadCounters? counters)
    {
        var composer = new YamlComposer(text, start, end);
        try
        {
            if (composer.Next() is not { } document)
            {
                return new YamlDocumentRead(null, YamlNull.Instance, 0, 0, 0, null);
            }

            if (composer.HasNextDocument(out var line))
            {
                throw new YamlParseException(line, MoreThanOneDocumentMessage);
            }

            return Construct(document, counters);
        }
        finally
        {
            counters?.EventWork = composer.EventWork;
        }
    }

    // ---- the constructor ----

    /// <summary>
    /// Builds the value of every node of <paramref name="document"/>, in the order the composer
    /// completed them, so each node's children hold their values before it: a flat loop, never
    /// a recursion. Every alias has been checked against the bounds of design §6.1 already.
    /// </summary>
    private static YamlDocumentRead Construct(YamlComposedDocument document, YamlReadCounters? counters)
    {
        var interner = new YamlKeyInterner(int.MaxValue);
        long retainedTagChars = 0;
        long retainedTags = 0;
        long parsedNodes = 0;
        long parsedCollections = 0;
        long parsedEntries = 0;
        var copiedCollections = 0;
        try
        {
            foreach (var node in document.PostOrder)
            {
                node.Value = Build(node, interner, counters, ref copiedCollections);

                // An alias shares the tag strings of what it copies; every other node's tag is its own.
                if (node.Kind != YamlNodeKind.Alias)
                {
                    parsedNodes++;
                    if (node.Kind != YamlNodeKind.Scalar)
                    {
                        parsedCollections++;
                        parsedEntries += node.Entries.Count;
                    }

                    if (node.Value.Tag is { } tag)
                    {
                        retainedTags++;
                        retainedTagChars += tag.Length;
                    }
                }
            }
        }
        finally
        {
            counters?.KeyWork += interner.Work;
        }

        return new YamlDocumentRead(document.Root, document.Root.Value!, (int)document.AliasCopiedNodes, copiedCollections, retainedTagChars, document.VersionDirective, parsedNodes, parsedCollections, parsedEntries, retainedTags);
    }

    private static YamlValue Build(YamlNode node, YamlKeyInterner interner, YamlReadCounters? counters, ref int copiedCollections)
    {
        switch (node.Kind)
        {
            case YamlNodeKind.Alias:
                // A scalar is immutable: the alias shares it. A collection is mutable: a new copy.
                var target = node.AliasTarget!.Value!;
                return YamlKeyComparer.IsCollection(target) ? Copy(target, counters, ref copiedCollections) : Counted(target, counters);
            case YamlNodeKind.Scalar:
                return Counted(Scalar(node), counters);
            default:
                if (node.Kind == YamlNodeKind.Mapping)
                {
                    RefuseDuplicateKeys(node, interner);
                }

                var tag = node.Tag;
                var value = tag is not null && YamlCoreSchema.IsCoreTag(tag)
                    ? YamlCoreSchema.Apply(tag, node)
                    : YamlCoreSchema.Collection(node, tag is null or "!" ? null : tag);
                return Counted(value, counters);
        }
    }

    /// <summary>The order of design §6.1, "Tags", points 2 to 5 (point 1, resolving the tag, is the event reader's).</summary>
    private static YamlValue Scalar(YamlNode node)
    {
        var tag = node.Tag;
        var text = node.ScalarText!;
        if (tag is null)
        {
            return node.Style == YamlScalarStyle.Plain ? YamlCoreSchema.ResolvePlain(text, node.Line) : new YamlString(text);
        }

        if (tag == "!")
        {
            return new YamlString(text);
        }

        return YamlCoreSchema.IsCoreTag(tag) ? YamlCoreSchema.Apply(tag, node) : new YamlString(text) { Tag = tag };
    }

    /// <summary>
    /// Refuses two keys of <paramref name="mapping"/> that YAML holds equal (design §5, decision 2),
    /// on the line of the second. Untagged string keys, the usual case, are compared as text;
    /// every other key by its interned integer, so the work stays linear at any depth of keys
    /// nested in keys.
    /// </summary>
    private static void RefuseDuplicateKeys(YamlNode mapping, YamlKeyInterner interner)
    {
        var entries = mapping.Entries;
        Dictionary<string, YamlNode>? strings = null;
        Dictionary<int, YamlNode>? others = null;
        foreach (var entry in entries)
        {
            var key = entry.Key.Value!;
            YamlNode? first;
            if (key is YamlString { Tag: null } s)
            {
                interner.AddWork(s.Value.Length);
                if ((strings ??= new Dictionary<string, YamlNode>(entries.Count, StringComparer.Ordinal)).TryAdd(s.Value, entry.Key))
                {
                    continue;
                }

                first = strings[s.Value];
            }
            else
            {
                if (!interner.TryGetId(key, out var id))
                {
                    // Cannot happen on a value the reader builds, kept as a guard: the interner
                    // here has no node budget (int.MaxValue), every value is nested at most
                    // YamlLimits.MaxNestingDepth deep (aliases included, ruling R13), holds no
                    // cycle (an alias copies its collection) and only the types the reader
                    // builds. Those are the only reasons TryGetId gives up.
                    throw new YamlParseException(entry.Key.Line, "mapping key too large to compare");
                }

                if ((others ??= []).TryAdd(id, entry.Key))
                {
                    continue;
                }

                first = others[id];
            }

            throw new YamlParseException(entry.Key.Line, $"duplicate mapping key {YamlKeyComparer.Display(key)} (first at line {first.Line})");
        }
    }

    /// <summary>Copies a parsed mapping for a public snapshot reader.</summary>
    internal static YamlMapping CopyMapping(YamlMapping source)
    {
        var copiedCollections = 0;
        return (YamlMapping)Copy(source, null, ref copiedCollections);
    }

    /// <summary>
    /// A new copy of the collection <paramref name="source"/>, its collections new, its scalars
    /// shared, every tag kept (design §6.2). Builds children before their parent on an explicit
    /// stack. Its size was checked against the alias bounds before construction began.
    /// Adds each collection it makes to <paramref name="copiedCollections"/>, which the
    /// node bound of the aliases keeps far below <see cref="int.MaxValue"/>.
    /// </summary>
    private static YamlValue Copy(YamlValue source, YamlReadCounters? counters, ref int copiedCollections)
    {
        var frames = new Stack<(YamlValue Source, List<YamlValue> Children, int Next)>();
        frames.Push((source, [], 0));
        while (true)
        {
            var (from, children, next) = frames.Pop();
            var count = from is YamlSequence s ? s.Items.Count : 2 * ((YamlMapping)from).Count;
            if (next < count)
            {
                frames.Push((from, children, next + 1));
                YamlValue child;
                if (from is YamlSequence seq)
                {
                    child = seq.Items[next];
                }
                else
                {
                    var (key, value) = ((YamlMapping)from).EntryAt(next / 2);
                    child = next % 2 == 0 ? key : value;
                }

                if (YamlKeyComparer.IsCollection(child))
                {
                    frames.Push((child, [], 0));
                }
                else
                {
                    children.Add(Counted(child, counters));
                }

                continue;
            }

            YamlValue copy;
            if (from is YamlSequence)
            {
                copy = new YamlSequence(children) { Tag = from.Tag };
            }
            else
            {
                var map = new YamlMapping(children.Count / 2) { Tag = from.Tag };
                for (var i = 0; i < children.Count; i += 2)
                {
                    map.PushRaw(children[i], children[i + 1]);
                }

                copy = map;
            }

            Counted(copy, counters);
            copiedCollections++;
            if (frames.Count == 0)
            {
                return copy;
            }

            frames.Peek().Children.Add(copy);
        }
    }

    private static YamlValue Counted(YamlValue value, YamlReadCounters? counters)
    {
        if (counters is not null)
        {
            counters.ConstructedValues++;
        }

        return value;
    }
}
