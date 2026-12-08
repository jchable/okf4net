// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text;

namespace OKF4net.Yaml;

/// <summary>
/// The key comparator of design §6.1 ("Clés en double"): two keys are equal when YAML holds them
/// equal (YAML 1.2.2 §3.2.1.3): same tag, scalars by their constructed value (a NaN equals a NaN,
/// <c>0.0</c> equals <c>-0.0</c>), sequences element by element, mappings whatever the order of
/// their entries. <see cref="YamlValue.Equals(object?)"/> does not fit: it compares mappings in
/// order and NaN unequal to itself, and its hash reads only 1 024 nodes, which lets an attacker
/// make keys collide.
/// <para>
/// Two tools share one notion of equality. <see cref="TryCanonicalForm"/> writes one key as a
/// self-contained text, to compare keys taken one by one. <see cref="YamlKeyInterner"/> gives
/// every distinct key of a whole tree an integer, at a cost linear in the tree: that is how the
/// reader finds duplicates at every depth, because a canonical text of each key would write a key
/// nested in a key once per level that holds it.
/// </para>
/// </summary>
internal static class YamlKeyComparer
{
    /// <summary>The longest text of a key or name a message shows before it is cut.</summary>
    internal const int ShownKeyLength = 40;

    private const char Backslash = (char)0x5C;

    /// <summary>
    /// Writes <paramref name="key"/> as a text of length-prefixed tokens, equal for two keys
    /// exactly when YAML holds them equal. Mapping entries are written in a canonical order, so
    /// the order of the source is ignored. Never recurses; the text is written in one pass over
    /// the key, so a key nested in keys is written once.
    /// </summary>
    /// <returns>
    /// False, with an empty <paramref name="form"/>, when the key unfolds into more than
    /// <paramref name="maxNodes"/> nodes (a node shared twice counts twice), nests collections
    /// deeper than <see cref="YamlLimits.MaxNestingDepth"/> (a value that contains itself does),
    /// or holds a value of a type the reader never builds.
    /// </returns>
    public static bool TryCanonicalForm(YamlValue key, int maxNodes, out string form)
    {
        form = "";
        var orders = new Dictionary<YamlMapping, int[]>(ReferenceEqualityComparer.Instance);
        if (!TrySortEntries(key, maxNodes, orders))
        {
            return false;
        }

        var text = new StringBuilder();
        var frames = new Stack<(YamlValue Value, int Next)>();
        if (!TryWriteHead(text, key))
        {
            return false;
        }

        if (IsCollection(key))
        {
            frames.Push((key, 0));
        }

        while (frames.TryPop(out var frame))
        {
            if (frame.Next == ChildCount(frame.Value))
            {
                continue;
            }

            frames.Push((frame.Value, frame.Next + 1));
            var child = Child(frame.Value, frame.Next, orders);
            if (!TryWriteHead(text, child))
            {
                return false;
            }

            if (IsCollection(child))
            {
                frames.Push((child, 0));
            }
        }

        form = text.ToString();
        return true;
    }

    /// <summary>
    /// The key as an error message shows it: a string in double quotes, cut at
    /// <see cref="ShownKeyLength"/> characters, its control and format characters escaped; another
    /// scalar in its canonical YAML form (<c>1</c>, <c>.nan</c>, <c>0.0</c>, <c>true</c>,
    /// <c>null</c>); <c>(a collection)</c> for a collection. A tag, when there is one, comes first.
    /// </summary>
    internal static string Display(YamlValue key)
    {
        var shown = key switch
        {
            YamlString s => "\"" + Escape(s.Value, ShownKeyLength) + "\"",
            YamlNull => "null",
            YamlBool b => b.Value ? "true" : "false",
            YamlInt i => i.Value.ToString(CultureInfo.InvariantCulture),
            YamlFloat f => YamlEmitter.FormatFloat(f.Value),
            _ => "(a collection)",
        };
        return key.Tag is null || IsCollection(key) ? shown : Escape(key.Tag, ShownKeyLength) + " " + shown;
    }

    /// <summary>
    /// <paramref name="text"/> for a one-line message: cut after <paramref name="max"/> characters
    /// (never inside a surrogate pair) with <c>...</c> appended; <c>\</c> and <c>"</c> escaped;
    /// line breaks, controls, and format characters (bidi controls, zero-width characters, the
    /// byte order mark) written as <c>\n</c>, <c>\r</c>, <c>\t</c> or <c>\uXXXX</c>.
    /// </summary>
    internal static string Escape(string text, int max)
    {
        var length = text.Length;
        var cut = length > max;
        if (cut)
        {
            length = max;
            if (char.IsHighSurrogate(text[length - 1]))
            {
                length--;
            }
        }

        var escaped = new StringBuilder(length + 8);
        var i = 0;
        while (i < length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i, length - i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                // A lone surrogate.
                escaped.Append(Backslash).Append('u').Append(((int)text[i]).ToString("X4", CultureInfo.InvariantCulture));
                i++;
                continue;
            }

            i += consumed;
            var shortEscape = rune.Value switch
            {
                Backslash => Backslash,
                '"' => '"',
                '\n' => 'n',
                '\r' => 'r',
                '\t' => 't',
                _ => '\0',
            };
            if (shortEscape != '\0')
            {
                escaped.Append(Backslash).Append(shortEscape);
                continue;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                escaped.Append(Backslash).Append(rune.IsBmp ? 'u' : 'U')
                    .Append(rune.Value.ToString(rune.IsBmp ? "X4" : "X8", CultureInfo.InvariantCulture));
            }
            else
            {
                escaped.Append(rune.ToString());
            }
        }

        return cut ? escaped.Append("...").ToString() : escaped.ToString();
    }

    // ---- the canonical order of mapping entries ----

    /// <summary>
    /// Walks the unfolding of <paramref name="key"/> in post-order, counting its nodes and its
    /// depth, and sorts the entries of every mapping in it by <see cref="Compare"/>, children
    /// first so that a mapping's sort can compare mappings below it.
    /// </summary>
    private static bool TrySortEntries(YamlValue key, int maxNodes, Dictionary<YamlMapping, int[]> orders)
    {
        var nodes = 1;
        if (nodes > maxNodes)
        {
            return false;
        }

        if (!IsCollection(key))
        {
            return IsKnownScalar(key);
        }

        var frames = new Stack<(YamlValue Value, int Next)>();
        frames.Push((key, 0));
        while (frames.TryPop(out var frame))
        {
            if (frame.Next == ChildCount(frame.Value))
            {
                if (frame.Value is YamlMapping map && !orders.ContainsKey(map))
                {
                    var order = new int[map.Count];
                    for (var i = 0; i < order.Length; i++)
                    {
                        order[i] = i;
                    }

                    var entries = map.Entries;
                    Array.Sort(order, (a, b) =>
                    {
                        var byKey = Compare(entries[a].Key, entries[b].Key, orders);
                        return byKey != 0 ? byKey : Compare(entries[a].Value, entries[b].Value, orders);
                    });
                    orders[map] = order;
                }

                continue;
            }

            frames.Push((frame.Value, frame.Next + 1));
            var child = RawChild(frame.Value, frame.Next);
            if (++nodes > maxNodes)
            {
                return false;
            }

            if (!IsCollection(child))
            {
                if (!IsKnownScalar(child))
                {
                    return false;
                }

                continue;
            }

            if (frames.Count >= YamlLimits.MaxNestingDepth)
            {
                return false;
            }

            frames.Push((child, 0));
        }

        return true;
    }

    /// <summary>
    /// A total order on keys, 0 exactly for keys YAML holds equal: kind, then tag, then the scalar
    /// value or the number of children, then the children in order (a mapping's entries in their
    /// sorted order, which <paramref name="orders"/> already holds). Never recurses.
    /// </summary>
    private static int Compare(YamlValue x, YamlValue y, Dictionary<YamlMapping, int[]> orders)
    {
        var pairs = new Stack<(YamlValue X, YamlValue Y, int Next)>();
        var head = CompareHead(x, y);
        if (head != 0 || !IsCollection(x) || ReferenceEquals(x, y))
        {
            return head;
        }

        pairs.Push((x, y, 0));
        while (pairs.TryPop(out var pair))
        {
            if (pair.Next == ChildCount(pair.X))
            {
                continue;
            }

            pairs.Push((pair.X, pair.Y, pair.Next + 1));
            var childX = Child(pair.X, pair.Next, orders);
            var childY = Child(pair.Y, pair.Next, orders);
            head = CompareHead(childX, childY);
            if (head != 0)
            {
                return head;
            }

            if (IsCollection(childX) && !ReferenceEquals(childX, childY))
            {
                pairs.Push((childX, childY, 0));
            }
        }

        return 0;
    }

    /// <summary>Compares what a node says of itself: kind, tag, scalar value, number of children.</summary>
    private static int CompareHead(YamlValue x, YamlValue y)
    {
        var byKind = Rank(x).CompareTo(Rank(y));
        if (byKind != 0)
        {
            return byKind;
        }

        var byTag = string.CompareOrdinal(x.Tag, y.Tag);
        if (byTag != 0)
        {
            return byTag;
        }

        return (x, y) switch
        {
            (YamlBool a, YamlBool b) => a.Value.CompareTo(b.Value),
            (YamlInt a, YamlInt b) => a.Value.CompareTo(b.Value),
            (YamlFloat a, YamlFloat b) => CompareFloats(a.Value, b.Value),
            (YamlString a, YamlString b) => string.CompareOrdinal(a.Value, b.Value),
            (YamlSequence a, YamlSequence b) => a.Items.Count.CompareTo(b.Items.Count),
            (YamlMapping a, YamlMapping b) => a.Count.CompareTo(b.Count),
            _ => 0,
        };
    }

    /// <summary>NaN first and equal to NaN; <c>0.0</c> equal to <c>-0.0</c>; otherwise by value.</summary>
    private static int CompareFloats(double a, double b) =>
        double.IsNaN(a) ? (double.IsNaN(b) ? 0 : -1)
        : double.IsNaN(b) ? 1
        : a == b ? 0
        : a < b ? -1 : 1;

    private static int Rank(YamlValue value) => value switch
    {
        YamlNull => 0,
        YamlBool => 1,
        YamlInt => 2,
        YamlFloat => 3,
        YamlString => 4,
        YamlSequence => 5,
        YamlMapping => 6,
        _ => 7,
    };

    // ---- tokens ----

    /// <summary>
    /// Writes what a node says of itself: a kind letter, its tag (<c>-</c>, or <c>!</c> and the
    /// tag length-prefixed), then a scalar's canonical value length-prefixed, or a collection's
    /// number of children followed by <c>:</c>. Every token says where it ends, so a sequence of
    /// them reads back one way only.
    /// </summary>
    private static bool TryWriteHead(StringBuilder text, YamlValue value)
    {
        switch (value)
        {
            case YamlNull:
                WriteTag(text.Append('N'), value);
                return true;
            case YamlBool b:
                WriteTag(text.Append('B'), value).Append(b.Value ? '1' : '0');
                return true;
            case YamlInt or YamlFloat or YamlString:
                var (letter, payload) = ScalarPayload(value);
                WriteCounted(WriteTag(text.Append(letter), value), payload);
                return true;
            case YamlSequence s:
                WriteTag(text.Append('Q'), value).Append(s.Items.Count).Append(':');
                return true;
            case YamlMapping m:
                WriteTag(text.Append('M'), value).Append(m.Count).Append(':');
                return true;
            default:
                return false;
        }
    }

    /// <summary>The letter and the canonical text of an integer, a float or a string.</summary>
    internal static (char Letter, string Payload) ScalarPayload(YamlValue value) => value switch
    {
        YamlInt i => ('I', i.Value.ToString(CultureInfo.InvariantCulture)),
        YamlFloat f => ('F', CanonicalFloat(f.Value)),
        YamlString s => ('S', s.Value),
        _ => throw new ArgumentException("not an integer, a float or a string", nameof(value)),
    };

    private static string CanonicalFloat(double f) =>
        double.IsNaN(f) ? "nan"
        : double.IsPositiveInfinity(f) ? "inf"
        : double.IsNegativeInfinity(f) ? "-inf"
        : f == 0 ? "0"
        : f.ToString("R", CultureInfo.InvariantCulture);

    internal static StringBuilder WriteTag(StringBuilder text, YamlValue value) =>
        value.Tag is null ? text.Append('-') : WriteCounted(text.Append('!'), value.Tag);

    internal static StringBuilder WriteCounted(StringBuilder text, string payload) =>
        text.Append(payload.Length).Append(':').Append(payload);

    internal static bool IsKnownScalar(YamlValue value) => value is YamlNull or YamlBool or YamlInt or YamlFloat or YamlString;

    internal static bool IsCollection(YamlValue value) => value is YamlSequence or YamlMapping;

    // ---- children ----

    /// <summary>A collection's children: its items, or a key and a value per entry.</summary>
    private static int ChildCount(YamlValue collection) =>
        collection is YamlSequence s ? s.Items.Count : 2 * ((YamlMapping)collection).Count;

    /// <summary>Child <paramref name="index"/> in source order.</summary>
    private static YamlValue RawChild(YamlValue collection, int index)
    {
        if (collection is YamlSequence s)
        {
            return s.Items[index];
        }

        var entry = ((YamlMapping)collection).Entries[index / 2];
        return index % 2 == 0 ? entry.Key : entry.Value;
    }

    /// <summary>Child <paramref name="index"/> in canonical order: a mapping's entries as sorted.</summary>
    private static YamlValue Child(YamlValue collection, int index, Dictionary<YamlMapping, int[]> orders)
    {
        if (collection is YamlSequence s)
        {
            return s.Items[index];
        }

        var map = (YamlMapping)collection;
        var entry = map.Entries[orders[map][index / 2]];
        return index % 2 == 0 ? entry.Key : entry.Value;
    }
}

/// <summary>
/// Gives every key of a tree an integer, equal for two keys exactly when YAML holds them equal
/// (the equality of <see cref="YamlKeyComparer"/>). A collection is identified by the integers of
/// its children, never by their text, so each node's identifying text is as long as its own
/// content and the whole tree is interned in linear work, at any depth of keys nested in keys.
/// A mapping's entries are sorted by their integers, which is enough for equality and the only
/// term in n log n. Values are remembered by reference: a node met again costs nothing. Never
/// recurses.
/// <para>
/// A tag is written as an integer too (ruling R21 a): alias copies are new objects that share
/// the string of the tag they copy, so writing the tag's text into each copy's identifying text
/// would cost its length once per copy. A tag string is found by reference, else by text, which
/// is then hashed once per distinct string, however many keys hold it.
/// </para>
/// </summary>
internal sealed class YamlKeyInterner
{
    private readonly int maxNodes;
    private readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
    private readonly Dictionary<YamlValue, int> known = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> tagsByReference = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> tagsByText = new(StringComparer.Ordinal);
    private readonly StringBuilder form = new();

    /// <summary>
    /// Creates an interner that gives up once it holds <paramref name="maxNodes"/> distinct keys
    /// (distinct up to equality: two equal nodes count once, wherever they are).
    /// </summary>
    public YamlKeyInterner(int maxNodes) => this.maxNodes = maxNodes;

    /// <summary>Characters of identifying text built, hashed and compared so far, plus the comparisons of each mapping's sort of its entries: the counted work.</summary>
    public long Work { get; private set; }

    /// <summary>Adds work done on behalf of the interner's user (a string key compared without interning).</summary>
    internal void AddWork(long work) => Work += work;

    /// <summary>
    /// The integer of <paramref name="value"/>. False when interning it would pass the budget of
    /// distinct keys or nest collections deeper than <see cref="YamlLimits.MaxNestingDepth"/>,
    /// when it contains itself, or when it holds a value of a type the reader never builds.
    /// </summary>
    public bool TryGetId(YamlValue value, out int id)
    {
        if (known.TryGetValue(value, out id))
        {
            return true;
        }

        if (!YamlKeyComparer.IsCollection(value))
        {
            return TryInternScalar(value, out id);
        }

        var open = new HashSet<YamlValue>(ReferenceEqualityComparer.Instance) { value };
        var frames = new Stack<(YamlValue Value, int Next)>();
        frames.Push((value, 0));
        while (frames.TryPop(out var frame))
        {
            var count = frame.Value is YamlSequence s ? s.Items.Count : 2 * ((YamlMapping)frame.Value).Count;
            if (frame.Next == count)
            {
                open.Remove(frame.Value);
                if (!TryInternCollection(frame.Value, out id))
                {
                    return false;
                }

                continue;
            }

            frames.Push((frame.Value, frame.Next + 1));
            var child = frame.Value is YamlSequence seq
                ? seq.Items[frame.Next]
                : frame.Next % 2 == 0 ? ((YamlMapping)frame.Value).Entries[frame.Next / 2].Key : ((YamlMapping)frame.Value).Entries[frame.Next / 2].Value;
            if (known.ContainsKey(child))
            {
                continue;
            }

            if (!YamlKeyComparer.IsCollection(child))
            {
                if (!TryInternScalar(child, out _))
                {
                    return false;
                }

                continue;
            }

            if (frames.Count >= YamlLimits.MaxNestingDepth || !open.Add(child))
            {
                return false;
            }

            frames.Push((child, 0));
        }

        return known.TryGetValue(value, out id);
    }

    private bool TryInternScalar(YamlValue value, out int id)
    {
        id = 0;
        form.Clear();
        switch (value)
        {
            case YamlNull:
                WriteTag(form.Append('N'), value);
                break;
            case YamlBool b:
                WriteTag(form.Append('B'), value).Append(b.Value ? '1' : '0');
                break;
            case YamlInt or YamlFloat or YamlString:
                var (letter, payload) = YamlKeyComparer.ScalarPayload(value);
                YamlKeyComparer.WriteCounted(WriteTag(form.Append(letter), value), payload);
                break;
            default:
                return false;
        }

        return TryIntern(value, out id);
    }

    private bool TryInternCollection(YamlValue value, out int id)
    {
        form.Clear();
        if (value is YamlSequence s)
        {
            WriteTag(form.Append('Q'), value).Append(s.Items.Count).Append(':');
            foreach (var item in s.Items)
            {
                form.Append(known[item]).Append(',');
            }
        }
        else
        {
            var map = (YamlMapping)value;
            var pairs = new long[map.Count];
            for (var i = 0; i < pairs.Length; i++)
            {
                var (key, entryValue) = map.Entries[i];
                pairs[i] = ((long)known[key] << 32) | (uint)known[entryValue];
            }

            Array.Sort(pairs);
            WriteTag(form.Append('M'), value).Append(pairs.Length).Append(':');
            foreach (var pair in pairs)
            {
                form.Append(pair >> 32).Append('=').Append((int)pair).Append(',');
            }

            // The sort: n (1 + floor(log2 n)) comparisons at most, counted as such (n for one entry).
            Work += (long)pairs.Length * (1 + BitOperations.Log2((uint)pairs.Length));
        }

        return TryIntern(value, out id);
    }

    private bool TryIntern(YamlValue value, out int id)
    {
        var text = form.ToString();

        // Hashing reads the text once; a hit compares it once more.
        Work += text.Length;
        if (!ids.TryGetValue(text, out id))
        {
            if (ids.Count >= maxNodes)
            {
                return false;
            }

            id = ids.Count;
            ids.Add(text, id);
        }
        else
        {
            Work += text.Length;
        }

        known[value] = id;
        return true;
    }

    /// <summary>
    /// Writes the tag of <paramref name="value"/>: <c>-</c> for none, else <c>!</c>, the tag's
    /// integer and <c>;</c>, so the token says where it ends.
    /// </summary>
    private StringBuilder WriteTag(StringBuilder text, YamlValue value)
    {
        if (value.Tag is not { } tag)
        {
            return text.Append('-');
        }

        if (!tagsByReference.TryGetValue(tag, out var id))
        {
            // Hashing reads the tag once; a hit compares it once more.
            Work += tag.Length;
            if (tagsByText.TryGetValue(tag, out id))
            {
                Work += tag.Length;
            }
            else
            {
                id = tagsByText.Count;
                tagsByText.Add(tag, id);
            }

            tagsByReference.Add(tag, id);
        }

        return text.Append('!').Append(id).Append(';');
    }
}
