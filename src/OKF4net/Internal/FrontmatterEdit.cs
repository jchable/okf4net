// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Yaml;

namespace OKF4net.Internal;

/// <summary>
/// The grains of the targeted edit (design §6.5, point 3), from the finest to the coarsest; an
/// edit's grain is the coarsest of the replacements it made.
/// </summary>
internal enum EditGrain
{
    /// <summary>The frontmatter is unchanged (the body may have changed).</summary>
    None,

    /// <summary>A scalar written on one line replaced by another, in place.</summary>
    ScalarInPlace,

    /// <summary>The value of a block mapping entry or of a block sequence item rewritten.</summary>
    EntryValue,

    /// <summary>Entries inserted at the end of a block collection.</summary>
    EntryAdded,

    /// <summary>The whole lines of removed entries deleted.</summary>
    EntryRemoved,

    /// <summary>Everything between the two fences emitted again.</summary>
    WholeFrontmatter,

    /// <summary>The existing text gave no base (no frontmatter block, or one that does not read): the whole document emitted.</summary>
    NoBase,
}

/// <summary>What <see cref="FrontmatterEdit.Apply"/> wrote.</summary>
/// <param name="Text">The new text of the file.</param>
/// <param name="Coarsest">The coarsest grain the edit used.</param>
/// <param name="UnannouncedEscalations">
/// How many times the re-read check (design §6.5, points 7 and 8) discarded a candidate and the
/// edit was made again at a coarser grain: an escalation no rule of point 4 announced. The rules
/// must make it 0; a test that sees another count has found a missing rule.
/// </param>
internal sealed record FrontmatterEditResult(string Text, EditGrain Coarsest, int UnannouncedEscalations);

/// <summary>
/// The targeted edit of a document's frontmatter and body (design §6.5): from an existing text
/// and the wanted document, a text that reads back as the expected document, in which every byte
/// outside the replaced zones is the existing text's.
/// <list type="number">
/// <item>The expected document is fixed first (point 2): the wanted values in the file's key
/// order (keys matched by the key comparator of design §6.1, a new key last in its mapping, sequence
/// items matched by position), and the wanted body as <see cref="OkfDocument.Parse"/> reads it
/// after <see cref="OkfDocument.Serialize"/>; in a document whose opening fence ends with a lone
/// CR, every CR or CRLF of the wanted body is first taken for a line break, as the reader takes
/// those of the file.</item>
/// <item>One walk over the node tree and the wanted value, never recursive, finds each difference
/// at its finest place and gives it the smallest grain the table allows; a change that fits no
/// grain where it is climbs to the value of the nearest enclosing block entry, and to the whole
/// frontmatter when none can take it, or at once when an alias ties it to what does not change
/// (point 4).</item>
/// <item>The candidate is read back and compared with the expected document under
/// <see cref="YamlValue.EqualsTreatingNaNAsEqual"/> (point 7). A candidate that fails is discarded
/// and the edit made again on a bounded ladder: every change raised to its root entry's value,
/// then the whole frontmatter (point 8); each discarded candidate is counted in
/// <see cref="FrontmatterEditResult.UnannouncedEscalations"/>. When even the whole frontmatter
/// does not read back, nothing is returned: <see cref="DocumentValidationException"/>.</item>
/// </list>
/// The work is linear in the document plus the change: one read of the existing text, one walk,
/// fragments emitted only for the replacements kept, and at most three re-reads.
/// </summary>
internal static class FrontmatterEdit
{
    /// <summary>The refusal when not even the whole frontmatter reads back as the expected document.</summary>
    internal const string CannotEditMessage = "the document could not be edited without changing a value";

    /// <summary>
    /// The text of <paramref name="existingText"/> edited into the document of frontmatter
    /// <paramref name="wanted"/> and body <paramref name="wantedBody"/> (design §6.5). A text with
    /// no frontmatter block, or one <see cref="OkfDocument.Parse"/> refuses, has no base: the result
    /// is the wanted document's <see cref="OkfDocument.Serialize"/> (<see cref="EditGrain.NoBase"/>).
    /// The optional preparation runs only when creating or changing the document (OKF v0.3 §5.2).
    /// </summary>
    /// <exception cref="DocumentValidationException">Even the whole frontmatter emitted again does not read back as the expected document.</exception>
    /// <exception cref="YamlEmitException">The emitter refuses a value of <paramref name="wanted"/> (two equal keys in one mapping among them), as <see cref="OkfDocument.Serialize"/> would.</exception>
    internal static FrontmatterEditResult Apply(string existingText, YamlMapping wanted, string wantedBody,
        Func<YamlMapping, YamlMapping>? prepareChangedFrontmatter = null)
    {
        ArgumentNullException.ThrowIfNull(existingText);
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(wantedBody);

        if (!OkfDocument.TryParse(existingText, out var current, out _)
            || !current.HasFrontmatterBlock
            || FrontmatterEnvelope.Find(existingText, out var envelope, out _) != FrontmatterEnvelopeKind.Found)
        {
            wanted = prepareChangedFrontmatter?.Invoke(wanted) ?? wanted;
            return new FrontmatterEditResult(new OkfDocument(Frontmatter.FromMapping(wanted), wantedBody).Serialize(), EditGrain.NoBase, 0);
        }

        // After an opening fence ending with a lone CR the reader takes every CR of a body for
        // a line break (design §6.5, point 6), so the wanted body is read the same way. After
        // an LF or CRLF fence a lone CR is content and stays.
        if (envelope.OpenTerminator == "\r")
        {
            wantedBody = wantedBody.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }

        // R27, R29: a body equal to the one read is unchanged and keeps every byte (a final blank
        // line, a CRLF, a content CR). The body read is compared as read, never normalised again:
        // normalising it twice would take a content CR before a line break for part of it.
        var bodyUnchanged = BodyMatches(current.Body, wantedBody);
        if (prepareChangedFrontmatter is not null)
        {
            if (bodyUnchanged && YamlValue.EqualsTreatingNaNAsEqual(current.Frontmatter.AsMapping(), wanted))
            {
                return new FrontmatterEditResult(existingText, EditGrain.None, 0);
            }

            wanted = prepareChangedFrontmatter(wanted);
        }

        // The same read Parse made, kept this time for its node positions.
        var read = YamlReader.ReadSingle(existingText, envelope.BlockStart, envelope.BlockEnd);
        var keys = new YamlKeyInterner(int.MaxValue);
        var expected = (YamlMapping)Merge(read.Value, wanted, keys);
        var edit = new Edit(existingText, envelope, read.Root, keys, expected,
            bodyUnchanged ? null : NormalisedBody(wantedBody), current.Body);

        var escalations = 0;
        var first = edit.Plan(wanted, int.MaxValue);
        if (first is not null)
        {
            if (edit.TryWrite(first) is { } text)
            {
                return new FrontmatterEditResult(text, Coarsest(first), escalations);
            }

            escalations++;

            // Every change raised to the value of the root entry that holds it.
            var raised = edit.Plan(wanted, 1);
            if (raised is not null && !SameZones(first, raised))
            {
                if (edit.TryWrite(raised) is { } raisedText)
                {
                    return new FrontmatterEditResult(raisedText, Coarsest(raised), escalations);
                }

                escalations++;
            }
        }

        return edit.TryWriteWhole() is { } whole
            ? new FrontmatterEditResult(whole, EditGrain.WholeFrontmatter, escalations)
            : throw new DocumentValidationException(CannotEditMessage, []);
    }

    /// <summary>A body as <see cref="OkfDocument.Parse"/> reads it after <see cref="OkfDocument.Serialize"/> (design §6.5, point 2): a final line break does not count.</summary>
    private static string NormalisedBody(string body) =>
        OkfDocument.Parse(new OkfDocument(new Frontmatter(), body).Serialize()).Body;

    /// <summary>
    /// Whether a body <paramref name="read"/> in <see cref="OkfDocument.Body"/> form is the body
    /// <paramref name="wanted"/> (R29): the same string, or the wanted body normalised once, the way
    /// the reader reads it, equal to the body read but for trailing line breaks. The body read is
    /// never normalised again.
    /// </summary>
    private static bool BodyMatches(string read, string wanted) =>
        string.Equals(read, wanted, StringComparison.Ordinal)
        || string.Equals(NormalisedBody(wanted).TrimEnd('\n'), read.TrimEnd('\n'), StringComparison.Ordinal);

    private static EditGrain Coarsest(List<Op> ops) => ops.Count == 0 ? EditGrain.None : ops.Max(o => o.Grain);

    private static bool SameZones(List<Op> a, List<Op> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Start != b[i].Start || a[i].End != b[i].End || a[i].Grain != b[i].Grain)
            {
                return false;
            }
        }

        return true;
    }

    // ---- the expected value (point 2) ----

    /// <summary>
    /// The expected value at a place where <paramref name="existing"/> stands and the caller wants
    /// <paramref name="wanted"/>: the wanted value, with each mapping that is a mapping on both
    /// sides listing the existing keys it keeps in the existing order (each written as the file
    /// writes it) and then its new keys in the wanted order, and each sequence that is a sequence
    /// on both sides merged item by item. The tag is the wanted one. Walks only the places where
    /// both sides have a collection, on an explicit stack: linear in the existing value.
    /// </summary>
    private static YamlValue Merge(YamlValue existing, YamlValue wanted, YamlKeyInterner keys)
    {
        if (!BothCollections(existing, wanted))
        {
            return wanted;
        }

        var stack = new Stack<MergeFrame>();
        stack.Push(new MergeFrame(existing, wanted, keys));
        while (true)
        {
            var frame = stack.Peek();
            if (frame.Next < frame.Slots.Count)
            {
                var (e, w) = frame.Slots[frame.Next];
                if (e is not null && BothCollections(e, w))
                {
                    stack.Push(new MergeFrame(e, w, keys));
                    continue;
                }

                frame.Results[frame.Next++] = w;
                continue;
            }

            stack.Pop();
            var built = frame.Build();
            if (stack.Count == 0)
            {
                return built;
            }

            var parent = stack.Peek();
            parent.Results[parent.Next++] = built;
        }
    }

    private static bool BothCollections(YamlValue a, YamlValue b) =>
        (a is YamlMapping && b is YamlMapping) || (a is YamlSequence && b is YamlSequence);

    /// <summary>One collection being merged: its output slots, each an (existing, wanted) pair or a wanted value alone.</summary>
    private sealed class MergeFrame
    {
        private readonly YamlValue wanted;
        private readonly List<YamlValue>? outputKeys;

        public MergeFrame(YamlValue existing, YamlValue wanted, YamlKeyInterner keys)
        {
            this.wanted = wanted;
            Slots = [];
            if (existing is YamlMapping em)
            {
                var wm = (YamlMapping)wanted;
                var index = KeyIndex.Of(wm, keys);
                var matched = new bool[wm.Count];
                outputKeys = [];
                foreach (var (key, value) in em.Entries)
                {
                    var j = index.Find(key, keys);
                    if (j >= 0)
                    {
                        matched[j] = true;
                        outputKeys.Add(key);
                        Slots.Add((value, wm.Entries[j].Value));
                    }
                }

                for (var j = 0; j < wm.Count; j++)
                {
                    if (!matched[j])
                    {
                        outputKeys.Add(wm.Entries[j].Key);
                        Slots.Add((null, wm.Entries[j].Value));
                    }
                }
            }
            else
            {
                var es = ((YamlSequence)existing).Items;
                var ws = ((YamlSequence)wanted).Items;
                for (var i = 0; i < ws.Count; i++)
                {
                    Slots.Add((i < es.Count ? es[i] : null, ws[i]));
                }
            }

            Results = new YamlValue[Slots.Count];
        }

        public List<(YamlValue? Existing, YamlValue Wanted)> Slots { get; }

        public YamlValue[] Results { get; }

        public int Next { get; set; }

        public YamlValue Build()
        {
            if (outputKeys is null)
            {
                return new YamlSequence(Results) { Tag = wanted.Tag };
            }

            var map = new YamlMapping { Tag = wanted.Tag };
            for (var i = 0; i < Results.Length; i++)
            {
                map.PushRaw(outputKeys[i], Results[i]);
            }

            return map;
        }
    }

    /// <summary>
    /// The keys of one mapping by the key comparator's equality (design §6.1): an untagged string
    /// by its text, any other key by its integer from the edit's <see cref="YamlKeyInterner"/>.
    /// </summary>
    private sealed class KeyIndex
    {
        private Dictionary<string, int>? strings;
        private Dictionary<int, int>? others;

        /// <exception cref="YamlEmitException">Two keys of <paramref name="map"/> are equal, or one cannot be compared: the emitter's own refusals.</exception>
        public static KeyIndex Of(YamlMapping map, YamlKeyInterner keys)
        {
            var index = new KeyIndex();
            for (var j = 0; j < map.Count; j++)
            {
                var key = map.Entries[j].Key;
                var added = key is YamlString { Tag: null } s
                    ? (index.strings ??= new(StringComparer.Ordinal)).TryAdd(s.Value, j)
                    : (index.others ??= []).TryAdd(IdOf(key, keys), j);
                if (!added)
                {
                    throw new YamlEmitException(YamlEmitter.DuplicateKeysMessage + YamlKeyComparer.Display(key));
                }
            }

            return index;
        }

        /// <summary>The position of the key equal to <paramref name="key"/>, or -1.</summary>
        public int Find(YamlValue key, YamlKeyInterner keys)
        {
            if (key is YamlString { Tag: null } s)
            {
                return strings is not null && strings.TryGetValue(s.Value, out var i) ? i : -1;
            }

            return others is not null && others.TryGetValue(IdOf(key, keys), out var j) ? j : -1;
        }

        private static int IdOf(YamlValue key, YamlKeyInterner keys) =>
            keys.TryGetId(key, out var id) ? id : throw new YamlEmitException(YamlEmitter.KeyTooLargeMessage);
    }

    // ---- the replacements ----

    /// <summary>One replacement of the existing text: <c>[Start, End)</c> becomes the op's text (an insertion when they are equal).</summary>
    private sealed class Op
    {
        public int Start { get; init; }

        public int End { get; init; }

        public EditGrain Grain { get; init; }

        /// <summary>The order the walk recorded it in: insertions at one point keep it (a nested key before its parent's).</summary>
        public int Order { get; set; }

        /// <summary>The replacement of a <see cref="EditGrain.ScalarInPlace"/>.</summary>
        public string? Text { get; init; }

        /// <summary>The node whose value an <see cref="EditGrain.EntryValue"/> rewrites.</summary>
        public YamlNode? Node { get; init; }

        /// <summary>The wanted value of an <see cref="EditGrain.EntryValue"/>, or the new entries of an <see cref="EditGrain.EntryAdded"/>.</summary>
        public YamlValue? Wanted { get; init; }

        /// <summary>Whether an <see cref="EditGrain.EntryValue"/> rewrites a sequence item (after <c>-</c>) rather than a mapping value (after <c>:</c>).</summary>
        public bool SequenceItem { get; init; }

        /// <summary>The column of the entry (<see cref="EditGrain.EntryValue"/>) or of the collection's entries (<see cref="EditGrain.EntryAdded"/>).</summary>
        public int Indent { get; init; }

        /// <summary>The line break the written lines take (design §6.5, point 5).</summary>
        public string Terminator { get; init; } = "\n";
    }

    /// <summary>Where a node sits in its parent: what may take a change the node cannot.</summary>
    private enum Slot
    {
        Root,

        /// <summary>The value of a block mapping entry with an implicit key: it can take an <see cref="EditGrain.EntryValue"/>.</summary>
        BlockValue,

        /// <summary>An item of a block sequence: it can take an <see cref="EditGrain.EntryValue"/>.</summary>
        BlockItem,

        /// <summary>The value of an entry written with <c>?</c>: any change to it climbs (point 4).</summary>
        ExplicitValue,

        /// <summary>A value or item of a flow collection: only a scalar for a scalar stays there (point 4).</summary>
        FlowChild,
    }

    /// <summary>One node of the walk, paired with the value the caller wants there.</summary>
    private sealed class Visit
    {
        public required YamlNode Node { get; init; }

        public required YamlValue Wanted { get; init; }

        public Visit? Parent { get; init; }

        public Slot Slot { get; init; }

        /// <summary>The column of the entry this node is the value of (a block slot only).</summary>
        public int EntryIndent { get; init; }

        /// <summary>The block entries from the root down to this node's (1 for a root entry's value).</summary>
        public int EntryDepth { get; init; }

        /// <summary>Whether this node or one of its ancestors carries an anchor an alias uses.</summary>
        public bool AnchorAbove { get; init; }

        /// <summary>How many ops were recorded before this node: the ones after it are its subtree's.</summary>
        public int OpsStart { get; set; }

        /// <summary>A change in this node's subtree that this node cannot take: its slot must.</summary>
        public bool Escalate { get; set; }

        public bool IsCollection { get; set; }

        /// <summary>The indices of the mapping entries the expected value drops.</summary>
        public List<int>? RemovedEntries { get; set; }

        /// <summary>The first sequence item the expected value drops (the rest go too), or -1.</summary>
        public int RemovedFrom { get; set; } = -1;

        /// <summary>The new entries (a mapping) or items (a sequence) the expected value adds at the end.</summary>
        public YamlValue? Added { get; set; }

        /// <summary>How many entries or items the expected value has.</summary>
        public int ExpectedCount { get; set; }
    }

    /// <summary>The lines of the frontmatter block: where each starts, where its content and its line break end.</summary>
    private sealed class LineIndex
    {
        private readonly List<int> starts = [];
        private readonly List<int> contentEnds = [];
        private readonly List<int> terminatorEnds = [];

        public LineIndex(string text, int start, int end)
        {
            var p = start;
            while (p < end)
            {
                var line = TextLines.Next(text, p);
                starts.Add(line.Start);
                contentEnds.Add(line.ContentEnd);
                terminatorEnds.Add(line.TerminatorEnd);
                p = line.TerminatorEnd;
            }
        }

        /// <summary>The line holding <paramref name="pos"/> (a line break belongs to the line it ends).</summary>
        public int LineOf(int pos)
        {
            var i = starts.BinarySearch(pos);
            return i >= 0 ? i : ~i - 1;
        }

        public int Start(int line) => starts[line];

        public int ContentEnd(int line) => contentEnds[line];

        public int TerminatorEnd(int line) => terminatorEnds[line];

        public int Column(int pos) => pos - starts[LineOf(pos)];
    }

    /// <summary>The existing text, read, and what it is edited into.</summary>
    private sealed class Edit
    {
        private readonly string text;
        private readonly FrontmatterEnvelope envelope;
        private readonly YamlNode? root;
        private readonly YamlKeyInterner keys;
        private readonly YamlMapping expected;

        /// <summary>The body to write, in <see cref="OkfDocument.Body"/> form; null when the body is unchanged (R27).</summary>
        private readonly string? newBody;
        private readonly string currentBody;
        private readonly LineIndex lines;
        private readonly HashSet<YamlNode> holdsUsedAnchor = new(ReferenceEqualityComparer.Instance);

        /// <summary>The block scalars (<c>|</c>, <c>&gt;</c>, any chomping) by the offset just after them (a line start): their start.</summary>
        private readonly Dictionary<int, int> blockScalars = [];

        public Edit(string text, FrontmatterEnvelope envelope, YamlNode? root, YamlKeyInterner keys, YamlMapping expected, string? newBody, string currentBody)
        {
            this.text = text;
            this.envelope = envelope;
            this.root = root;
            this.keys = keys;
            this.expected = expected;
            this.newBody = newBody;
            this.currentBody = currentBody;
            lines = new LineIndex(text, envelope.BlockStart, envelope.BlockEnd);
            Survey();
        }

        // ---- the plan (points 3 and 4) ----

        /// <summary>
        /// The replacements that turn the frontmatter into the expected one, each at the finest
        /// grain its place allows; null when a rule of point 4 sends the edit to the whole
        /// frontmatter. With <paramref name="maxEntryDepth"/> 1, every change is taken at the value
        /// of its root entry (the ladder's middle rung).
        /// </summary>
        public List<Op>? Plan(YamlMapping wanted, int maxEntryDepth)
        {
            var ops = new List<Op>();
            if (root is null)
            {
                // An empty block: new keys go just before the closing fence.
                if (wanted.Count == 0)
                {
                    return ops;
                }

                if (wanted.Tag is not null)
                {
                    return null;
                }

                Add(ops, new Op
                {
                    Start = envelope.BlockEnd,
                    End = envelope.BlockEnd,
                    Grain = EditGrain.EntryAdded,
                    Wanted = expected,
                    Indent = 0,
                    Terminator = TerminatorBefore(envelope.BlockEnd),
                });
                return ops;
            }

            // A root written in flow, or whose tag changes, has no grain but the whole frontmatter.
            if (root.Kind != YamlNodeKind.Mapping || root.Flow || root.Value!.Tag != wanted.Tag)
            {
                return YamlValue.EqualsTreatingNaNAsEqual(root.Value!, expected) ? ops : null;
            }

            var walk = new Walk(this, ops, maxEntryDepth);
            return walk.Run(new Visit { Node = root, Wanted = wanted, Slot = Slot.Root, AnchorAbove = root.AnchorIsUsed }) ? ops : null;
        }

        private static void Add(List<Op> ops, Op op)
        {
            op.Order = ops.Count;
            ops.Add(op);
        }

        /// <summary>One walk over the node tree; <see cref="Run"/> is false when the edit must be the whole frontmatter.</summary>
        private sealed class Walk(Edit edit, List<Op> ops, int maxEntryDepth)
        {
            private bool whole;

            public bool Run(Visit rootVisit)
            {
                var stack = new Stack<(Visit Visit, bool Done)>();
                stack.Push((rootVisit, false));
                while (!whole && stack.TryPop(out var item))
                {
                    if (item.Done)
                    {
                        Complete(item.Visit);
                        continue;
                    }

                    item.Visit.OpsStart = ops.Count;
                    if (!Open(item.Visit, stack))
                    {
                        Complete(item.Visit);
                    }
                }

                return !whole;
            }

            /// <summary>
            /// Pairs a collection's children with the wanted value's and pushes them (true), or
            /// decides a node that has none to walk (false).
            /// </summary>
            private bool Open(Visit v, Stack<(Visit, bool)> stack)
            {
                var n = v.Node;
                var opaque = n.Kind == YamlNodeKind.Alias
                    || (v.Slot is Slot.BlockValue or Slot.BlockItem or Slot.ExplicitValue && v.EntryDepth >= maxEntryDepth);
                if (opaque)
                {
                    // An alias (or, on the ladder's middle rung, a root entry's value): compared whole.
                    if (!YamlValue.EqualsTreatingNaNAsEqual(n.Value!, Merge(n.Value!, v.Wanted, edit.keys)))
                    {
                        Changed(v, inPlace: false);
                    }

                    return false;
                }

                if (n.Kind == YamlNodeKind.Mapping && v.Wanted is YamlMapping wm && n.Value!.Tag == wm.Tag)
                {
                    OpenMapping(v, wm, stack);
                    return true;
                }

                if (n.Kind == YamlNodeKind.Sequence && v.Wanted is YamlSequence ws && n.Value!.Tag == ws.Tag)
                {
                    OpenSequence(v, ws, stack);
                    return true;
                }

                if (n.Kind != YamlNodeKind.Scalar || !YamlValue.EqualsTreatingNaNAsEqual(n.Value!, v.Wanted))
                {
                    Changed(v, inPlace: true);
                }

                return false;
            }

            private void OpenMapping(Visit v, YamlMapping wanted, Stack<(Visit, bool)> stack)
            {
                var n = v.Node;
                var index = KeyIndex.Of(wanted, edit.keys);
                var matched = new bool[wanted.Count];
                var children = new List<Visit>();
                for (var i = 0; i < n.Entries.Count; i++)
                {
                    var entry = n.Entries[i];
                    var j = index.Find(entry.Key.Value!, edit.keys);
                    if (j < 0)
                    {
                        (v.RemovedEntries ??= []).Add(i);
                        continue;
                    }

                    matched[j] = true;
                    children.Add(new Visit
                    {
                        Node = entry.Value,
                        Wanted = wanted.Entries[j].Value,
                        Parent = v,
                        Slot = n.Flow ? Slot.FlowChild : entry.ExplicitKey ? Slot.ExplicitValue : Slot.BlockValue,
                        EntryIndent = n.Flow ? 0 : edit.lines.Column(EntryStart(entry)),
                        EntryDepth = n.Flow ? v.EntryDepth : v.EntryDepth + 1,
                        AnchorAbove = v.AnchorAbove || entry.Value.AnchorIsUsed,
                    });
                }

                YamlMapping? added = null;
                for (var j = 0; j < wanted.Count; j++)
                {
                    if (!matched[j])
                    {
                        (added ??= new YamlMapping()).PushRaw(wanted.Entries[j].Key, wanted.Entries[j].Value);
                    }
                }

                v.Added = added;
                v.ExpectedCount = wanted.Count;
                v.IsCollection = true;
                Push(v, children, stack);
            }

            private void OpenSequence(Visit v, YamlSequence wanted, Stack<(Visit, bool)> stack)
            {
                var n = v.Node;
                var items = n.Items;
                var common = Math.Min(items.Count, wanted.Items.Count);
                var children = new List<Visit>(common);
                for (var i = 0; i < common; i++)
                {
                    children.Add(new Visit
                    {
                        Node = items[i],
                        Wanted = wanted.Items[i],
                        Parent = v,
                        Slot = n.Flow ? Slot.FlowChild : Slot.BlockItem,
                        EntryIndent = n.Flow || items[i].IntroducerEnd < 1 ? 0 : edit.lines.Column(items[i].IntroducerEnd - 1),
                        EntryDepth = n.Flow ? v.EntryDepth : v.EntryDepth + 1,
                        AnchorAbove = v.AnchorAbove || items[i].AnchorIsUsed,
                    });
                }

                if (items.Count > common)
                {
                    v.RemovedFrom = common;
                }

                if (wanted.Items.Count > common)
                {
                    v.Added = new YamlSequence([.. wanted.Items.Skip(common)]);
                }

                v.ExpectedCount = wanted.Items.Count;
                v.IsCollection = true;
                Push(v, children, stack);
            }

            private static void Push(Visit v, List<Visit> children, Stack<(Visit, bool)> stack)
            {
                stack.Push((v, true));
                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push((children[i], false));
                }
            }

            /// <summary>
            /// A node whose value changes, with nothing below it to walk: in place when it is a
            /// scalar the table allows to be (<paramref name="inPlace"/>), else its slot takes it.
            /// A used anchor on it or above it sends the edit to the whole frontmatter.
            /// </summary>
            private void Changed(Visit v, bool inPlace)
            {
                if (v.AnchorAbove)
                {
                    whole = true;
                    return;
                }

                if (inPlace && edit.InPlace(v) is { } scalar)
                {
                    Add(ops, new Op { Start = v.Node.ContentStart, End = v.Node.ContentEnd, Grain = EditGrain.ScalarInPlace, Text = scalar });
                    return;
                }

                v.Escalate = true;
            }

            /// <summary>
            /// After a node's subtree: a collection's own additions and removals, then what its
            /// slot does with a change it could not take (an entry value, or a climb to the parent).
            /// </summary>
            private void Complete(Visit v)
            {
                if (v.IsCollection && !v.Escalate)
                {
                    Structural(v);
                }

                if (whole)
                {
                    return;
                }

                switch (v.Slot)
                {
                    case Slot.Root:
                        whole |= v.Escalate;
                        break;
                    case Slot.BlockValue or Slot.BlockItem when v.Escalate:
                        Truncate(v.OpsStart);
                        if (v.Node.IntroducerEnd < 1)
                        {
                            v.Parent!.Escalate = true;
                        }
                        else if (edit.holdsUsedAnchor.Contains(v.Node))
                        {
                            whole = true;
                        }
                        else
                        {
                            Add(ops, edit.EntryValue(v));
                        }

                        break;
                    case Slot.ExplicitValue when v.Escalate || ops.Count > v.OpsStart:
                        Truncate(v.OpsStart);
                        v.Parent!.Escalate = true;
                        break;
                    case Slot.FlowChild when v.Escalate:
                        v.Parent!.Escalate = true;
                        break;
                }
            }

            /// <summary>Entries the expected value drops or adds: whole lines of a block collection, else a climb.</summary>
            private void Structural(Visit v)
            {
                var hasRemoved = v.RemovedEntries is not null || v.RemovedFrom >= 0;
                if (!hasRemoved && v.Added is null)
                {
                    return;
                }

                var n = v.Node;
                if (v.AnchorAbove)
                {
                    whole = true;
                    return;
                }

                // A flow collection, or a block one left empty: its lines gone, it would be no
                // collection any more (a null value; at the root, an empty document once a `--- `
                // marker or a property stays in the block).
                if (n.Flow || v.ExpectedCount == 0)
                {
                    v.Escalate = true;
                    return;
                }

                if (hasRemoved && !RemoveLines(v))
                {
                    return;
                }

                if (v.Added is not null)
                {
                    var lastLine = n.Kind == YamlNodeKind.Mapping
                        ? Math.Max(edit.LastLine(n.Entries[^1].Key), edit.LastLine(n.Entries[^1].Value))
                        : edit.LastLine(n.Items[^1]);
                    var at = edit.lines.TerminatorEnd(lastLine);
                    var indent = n.Kind == YamlNodeKind.Mapping
                        ? edit.lines.Column(EntryStart(n.Entries[0]))
                        : edit.lines.Column(n.ContentStart);
                    Add(ops, new Op
                    {
                        Start = at,
                        End = at,
                        Grain = EditGrain.EntryAdded,
                        Wanted = v.Added,
                        Indent = indent,
                        Terminator = edit.TerminatorBefore(at),
                    });
                }
            }

            /// <summary>Records the removal of whole lines; false after a climb or a decision for the whole frontmatter.</summary>
            private bool RemoveLines(Visit v)
            {
                var n = v.Node;
                if (v.RemovedEntries is { } removed)
                {
                    foreach (var i in removed)
                    {
                        var entry = n.Entries[i];
                        var start = entry.Key.PropertiesStart;
                        if (entry.ExplicitKey || !edit.StartsItsLine(start))
                        {
                            v.Escalate = true;
                            return false;
                        }

                        if (edit.holdsUsedAnchor.Contains(entry.Key) || edit.holdsUsedAnchor.Contains(entry.Value))
                        {
                            whole = true;
                            return false;
                        }

                        var last = Math.Max(edit.LastLine(entry.Key), edit.LastLine(entry.Value));
                        AddRemoval(edit.lines.Start(edit.lines.LineOf(start)), edit.lines.TerminatorEnd(last));
                    }

                    return true;
                }

                // One zone per item, as for mapping keys: a comment or blank line between two
                // removed items belongs to neither and stays.
                for (var i = v.RemovedFrom; i < n.Items.Count; i++)
                {
                    var item = n.Items[i];
                    if (item.IntroducerEnd < 1 || !edit.StartsItsLine(item.IntroducerEnd - 1))
                    {
                        v.Escalate = true;
                        return false;
                    }

                    if (edit.holdsUsedAnchor.Contains(item))
                    {
                        whole = true;
                        return false;
                    }

                    AddRemoval(edit.lines.Start(edit.lines.LineOf(item.IntroducerEnd - 1)), edit.lines.TerminatorEnd(edit.LastLine(item)));
                }

                return true;
            }

            private void AddRemoval(int start, int end) =>
                Add(ops, new Op { Start = start, End = end, Grain = EditGrain.EntryRemoved });

            private void Truncate(int count) => ops.RemoveRange(count, ops.Count - count);
        }

        /// <summary>Where a mapping entry starts: its key's properties, or the <c>?</c> of an explicit key.</summary>
        private static int EntryStart(YamlNodeEntry entry) =>
            entry.ExplicitKey && entry.Key.IntroducerEnd > 0 ? entry.Key.IntroducerEnd - 1 : entry.Key.PropertiesStart;

        /// <summary>Whether only spaces precede <paramref name="pos"/> on its line.</summary>
        private bool StartsItsLine(int pos)
        {
            var start = lines.Start(lines.LineOf(pos));
            return text.AsSpan(start, pos - start).IndexOfAnyExcept(' ') < 0;
        }

        /// <summary>The line of a node's last character (its own empty position when it has none).</summary>
        private int LastLine(YamlNode node) =>
            lines.LineOf(node.ContentEnd > node.ContentStart ? node.ContentEnd - 1 : node.ContentStart);

        /// <summary>The line break that ends just before <paramref name="pos"/>: the opening fence's at the start of the block.</summary>
        private string TerminatorBefore(int pos)
        {
            if (pos <= envelope.BlockStart)
            {
                return envelope.OpenTerminator;
            }

            var line = lines.LineOf(pos - 1);
            return text[lines.ContentEnd(line)..lines.TerminatorEnd(line)];
        }

        /// <summary>
        /// The scalar written in place of <paramref name="v"/>'s, or null when the table does not
        /// allow it: a scalar on one line with its indicator, not empty, without anchor, replaced
        /// by a scalar with the same tag (a node with a tag keeps it only for text tagged alike).
        /// In a flow collection, a text holding a flow indicator is double-quoted.
        /// </summary>
        private string? InPlace(Visit v)
        {
            var n = v.Node;
            var w = v.Wanted;
            if (n.Kind != YamlNodeKind.Scalar || w is YamlMapping or YamlSequence || v.Slot is Slot.ExplicitValue or Slot.Root
                || n.Anchor is not null || n.ContentEnd <= n.ContentStart)
            {
                return null;
            }

            var from = n.IntroducerEnd >= 0 ? n.IntroducerEnd : n.PropertiesStart;
            if (text.AsSpan(from, n.ContentEnd - from).IndexOfAny('\r', '\n') >= 0)
            {
                return null;
            }

            YamlValue written;
            if (n.Tag is null)
            {
                if (w.Tag is not null)
                {
                    return null;
                }

                written = w;
            }
            else if (w is YamlString ws && ws.Tag == n.Tag && n.Value!.Tag == n.Tag)
            {
                written = new YamlString(ws.Value);
            }
            else
            {
                return null;
            }

            var scalar = YamlEmitter.Emit(written)[..^1];
            if (scalar.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                return null;
            }

            if (v.Slot == Slot.FlowChild && scalar[0] != '"' && scalar.AsSpan().IndexOfAny(",[]{}") >= 0)
            {
                // A plain scalar holds only printable characters: `\` and `"` are all that need escaping.
                scalar = "\"" + scalar.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            }

            return scalar;
        }

        /// <summary>
        /// The <see cref="EditGrain.EntryValue"/> of a block entry: from the end of its indicator to
        /// the end of the last line its value occupies, written with the line break of the
        /// indicator's line.
        /// </summary>
        private Op EntryValue(Visit v)
        {
            var n = v.Node;
            var indicatorLine = lines.LineOf(n.IntroducerEnd - 1);
            return new Op
            {
                Start = n.IntroducerEnd,
                End = lines.ContentEnd(LastLine(n)),
                Grain = EditGrain.EntryValue,
                Node = n,
                Wanted = v.Wanted,
                SequenceItem = v.Slot == Slot.BlockItem,
                Indent = v.EntryIndent,
                Terminator = text[lines.ContentEnd(indicatorLine)..lines.TerminatorEnd(indicatorLine)],
            };
        }

        // ---- writing and the re-read (points 5 to 8) ----

        /// <summary>The text the ops give, or null when it does not read back as the expected document.</summary>
        public string? TryWrite(List<Op> ops)
        {
            var sorted = ops.ToList();
            sorted.Sort(static (a, b) =>
            {
                var c = a.Start.CompareTo(b.Start);
                if (c != 0)
                {
                    return c;
                }

                // At one point, insertions go before a zone that starts there.
                c = (a.End > a.Start).CompareTo(b.End > b.Start);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });

            var sb = new StringBuilder(text.Length + 64);
            var cursor = 0;

            // Whether the output ends with a block scalar the source wrote, followed only by
            // whitespace-only lines and removed lines: what follows would be read as its content.
            var afterScalar = false;
            for (var i = 0; i < sorted.Count; i++)
            {
                var op = sorted[i];
                if (op.Start < cursor)
                {
                    return null;
                }

                if (op.Start > cursor)
                {
                    afterScalar = FollowsBlockScalar(op.Start, cursor);
                }

                sb.Append(text, cursor, op.Start - cursor);
                var next = i + 1 < sorted.Count ? sorted[i + 1].Start : envelope.BlockEnd;
                var end = op.End;
                if (op.Grain == EditGrain.EntryRemoved)
                {
                    if (afterScalar)
                    {
                        end = AfterTrailingLines(sb, op.Start, end, next, ref afterScalar);
                    }

                    // A line ending with a lone CR, then an empty LF line: they would join into one
                    // CRLF. The CR stays the previous line's, and the empty line stays one.
                    if (sb.Length > 0 && sb[^1] == '\r' && end < envelope.BlockEnd && text[end] == '\n' && next != end)
                    {
                        sb.Append('\r');
                    }
                }
                else
                {
                    sb.Append(Replacement(op));
                    afterScalar = false;
                }

                cursor = end;
            }

            sb.Append(text, cursor, envelope.BodyStart - cursor);
            return Checked(sb);
        }

        /// <summary>
        /// Whether the source text just before <paramref name="pos"/> (a line start) is a block
        /// scalar, after whitespace-only lines at most, all of it at or after
        /// <paramref name="cursor"/>, so copied unchanged.
        /// </summary>
        private bool FollowsBlockScalar(int pos, int cursor)
        {
            var p = pos;
            while (true)
            {
                if (blockScalars.TryGetValue(p, out var start))
                {
                    return start >= cursor;
                }

                if (p <= cursor || p <= envelope.BlockStart)
                {
                    return false;
                }

                var line = lines.LineOf(p - 1);
                if (lines.Start(line) < cursor || !IsWhitespaceLine(line))
                {
                    return false;
                }

                p = lines.Start(line);
            }
        }

        /// <summary>
        /// The lines after a removal that directly follows a block scalar (design §6.5, review
        /// round 2): once the removed lines are gone, the scalar would take in what follows. The
        /// whitespace-only lines up to the first other line go (for <c>|+</c>, the blank lines that
        /// already belonged to its value are before the removal and stay). When that line is a
        /// comment, it is written at the removed entry's column, which is below the scalar's content
        /// indentation, so it reads as the scalar's trail comment, and every line after it stays as
        /// it is (YAML reads them as comments too). Returns the new end of the removal.
        /// </summary>
        private int AfterTrailingLines(StringBuilder sb, int removedStart, int end, int limit, ref bool afterScalar)
        {
            while (end < limit && IsWhitespaceLine(lines.LineOf(end)))
            {
                end = lines.TerminatorEnd(lines.LineOf(end));
            }

            if (end >= limit)
            {
                return Math.Min(end, limit);
            }

            var line = lines.LineOf(end);
            var content = text.AsSpan(end, lines.ContentEnd(line) - end);
            var first = content.IndexOfAnyExcept(' ', '\t');
            if (first < 0 || content[first] != '#' || lines.TerminatorEnd(line) > limit)
            {
                return end;
            }

            afterScalar = false;
            var removedLine = lines.LineOf(removedStart);
            var column = text.AsSpan(removedStart, lines.ContentEnd(removedLine) - removedStart).IndexOfAnyExcept(' ');
            if (content[..first].IndexOf('\t') < 0 && first <= column)
            {
                // Already below the content indentation: kept as it is.
                return end;
            }

            sb.Append(' ', column).Append(text, end + first, lines.TerminatorEnd(line) - end - first);
            return lines.TerminatorEnd(line);
        }

        private bool IsWhitespaceLine(int line)
        {
            var start = lines.Start(line);
            return text.AsSpan(start, lines.ContentEnd(line) - start).IndexOfAnyExcept(' ', '\t') < 0;
        }

        /// <summary>The whole frontmatter emitted again between the fences, or null when even that does not read back.</summary>
        public string? TryWriteWhole()
        {
            var sb = new StringBuilder(text.Length + 64);
            sb.Append(text, 0, envelope.BlockStart);
            AppendLines(sb, YamlEmitter.Emit(expected), 0, envelope.OpenTerminator, firstLinePrefixed: true);
            sb.Append(text, envelope.BlockEnd, envelope.BodyStart - envelope.BlockEnd);
            return Checked(sb);
        }

        /// <summary>
        /// The frontmatter written in <paramref name="sb"/>, the body appended, then read back. The body
        /// read back must be exactly the one expected: the body read when it matched the wanted one
        /// (R29), else the wanted one normalised; either matches the wanted body, so no second check
        /// is needed.
        /// </summary>
        private string? Checked(StringBuilder sb)
        {
            AppendBody(sb);
            var candidate = sb.ToString();
            return OkfDocument.TryParse(candidate, out var doc, out _)
                && doc.HasFrontmatterBlock
                && YamlValue.EqualsTreatingNaNAsEqual(doc.Frontmatter.AsMapping(), expected)
                && string.Equals(doc.Body, newBody ?? currentBody, StringComparison.Ordinal)
                ? candidate
                : null;
        }

        private string Replacement(Op op)
        {
            switch (op.Grain)
            {
                case EditGrain.ScalarInPlace:
                    return op.Text!;
                case EditGrain.EntryRemoved:
                    return "";
                case EditGrain.EntryValue:
                    {
                        // The value as the emitter writes it after a key or a dash (design §6.5, the
                        // table): the one-entry mapping or one-item sequence, its indicator removed.
                        var value = Merge(op.Node!.Value!, op.Wanted!, keys);
                        string emitted;
                        if (op.SequenceItem)
                        {
                            emitted = YamlEmitter.Emit(new YamlSequence([value]))[1..];
                        }
                        else
                        {
                            var holder = new YamlMapping();
                            holder.PushRaw(new YamlString("k"), value);
                            emitted = YamlEmitter.Emit(holder)[2..];
                        }

                        var sb = new StringBuilder(emitted.Length + 16);
                        AppendLines(sb, emitted, op.Indent, op.Terminator, firstLinePrefixed: false);
                        return sb.ToString(0, sb.Length - op.Terminator.Length);
                    }

                case EditGrain.EntryAdded:
                    {
                        var sb = new StringBuilder();
                        AppendLines(sb, YamlEmitter.Emit(op.Wanted!), op.Indent, op.Terminator, firstLinePrefixed: true);
                        return sb.ToString();
                    }

                default:
                    throw new InvalidOperationException($"no replacement for {op.Grain}");
            }
        }

        /// <summary>
        /// Appends the emitter's <paramref name="emitted"/> (LF-terminated lines) with each line
        /// after the first (each line when <paramref name="firstLinePrefixed"/>) indented by
        /// <paramref name="indent"/> spaces and every LF written as <paramref name="terminator"/>.
        /// </summary>
        private static void AppendLines(StringBuilder sb, string emitted, int indent, string terminator, bool firstLinePrefixed)
        {
            var start = 0;
            var first = true;
            while (start < emitted.Length)
            {
                var end = emitted.IndexOf('\n', start);
                if (end < 0)
                {
                    end = emitted.Length;
                }

                if (!first || firstLinePrefixed)
                {
                    sb.Append(' ', indent);
                }

                sb.Append(emitted, start, end - start).Append(terminator);
                first = false;
                start = end + 1;
            }
        }

        /// <summary>
        /// The body (design §6.5, point 6), compared in the form <see cref="OkfDocument.Body"/>
        /// gives and written on the original text: unchanged (R27, R29: the body read equal to the
        /// wanted one, or to the wanted one normalised once, but for trailing line breaks), every
        /// byte kept; prolonged, the original text kept but for its last
        /// line break; or replaced after the closing fence by a blank line and the expected body.
        /// </summary>
        private void AppendBody(StringBuilder sb)
        {
            var raw = text.AsSpan(envelope.BodyStart);
            if (newBody is null)
            {
                sb.Append(raw);
                return;
            }

            if (currentBody.Length > 0 && newBody.StartsWith(currentBody, StringComparison.Ordinal))
            {
                var kept = raw.Length - FinalTerminatorLength(raw);
                var last = kept < raw.Length ? raw[kept..].ToString() : BodyTerminator();
                sb.Append(raw[..kept]);
                AppendBodyText(sb, newBody.AsSpan(currentBody.Length), last, kept > 0 ? raw[kept - 1] : '\n');
                return;
            }

            // The closing fence's own line break is rewritten when it is none (the fence ends the
            // text) or one the body does not read as one (a lone CR after an LF or CRLF opening
            // fence: written before an LF, it would join it into a CRLF).
            var terminator = BodyTerminator();
            if (!string.Equals(terminator, envelope.CloseTerminator, StringComparison.Ordinal))
            {
                sb.Length -= envelope.CloseTerminator.Length;
                sb.Append(terminator);
            }

            sb.Append(terminator);
            AppendBodyText(sb, newBody, terminator, '\n');
        }

        /// <summary>
        /// The line break the body's lines take: the closing fence's, unless it has none or it is
        /// a lone CR in a document whose opening fence does not end with one (the body then reads
        /// a lone CR as content, not as a line break): the opening fence's.
        /// </summary>
        private string BodyTerminator() =>
            envelope.CloseTerminator.Length == 0 || (envelope.CloseTerminator == "\r" && envelope.OpenTerminator != "\r")
                ? envelope.OpenTerminator
                : envelope.CloseTerminator;

        /// <summary>
        /// The length of the line break that ends <paramref name="raw"/>, by the rule of the body:
        /// LF or CRLF, and a lone CR too in a document whose opening fence ends with one.
        /// </summary>
        private int FinalTerminatorLength(ReadOnlySpan<char> raw)
        {
            if (raw.EndsWith("\r\n"))
            {
                return 2;
            }

            if (raw.EndsWith("\n") || (envelope.OpenTerminator == "\r" && raw.EndsWith("\r")))
            {
                return 1;
            }

            return 0;
        }

        /// <summary>
        /// Appends body text in its <see cref="OkfDocument.Body"/> form, each LF written as
        /// <paramref name="terminator"/>, then a final line break. After a CR that is content (an LF
        /// file), an LF is written CRLF: the reader takes one CR before an LF as part of the line
        /// break, so the content's CR is kept that way, as <see cref="OkfDocument.Serialize"/> does
        /// for a final one.
        /// </summary>
        private static void AppendBodyText(StringBuilder sb, ReadOnlySpan<char> body, string terminator, char previous)
        {
            foreach (var c in body)
            {
                if (c == '\n')
                {
                    AppendBreak(sb, terminator, previous);
                }
                else
                {
                    sb.Append(c);
                }

                previous = c;
            }

            AppendBreak(sb, terminator, previous);
        }

        private static void AppendBreak(StringBuilder sb, string terminator, char previous) =>
            sb.Append(terminator == "\n" && previous == '\r' ? "\r\n" : terminator);

        /// <summary>
        /// One pass over the node tree, no recursion: the nodes whose subtree (keys included,
        /// aliases not followed) holds an anchor an alias uses, since a replaced or removed zone
        /// holding one goes to the whole frontmatter (point 4); and the block scalars, which take in
        /// what directly follows them.
        /// </summary>
        private void Survey()
        {
            if (root is null)
            {
                return;
            }

            var order = new List<(YamlNode Node, int Parent)>();
            var stack = new Stack<(YamlNode Node, int Parent)>();
            stack.Push((root, -1));
            var any = false;
            while (stack.TryPop(out var item))
            {
                var index = order.Count;
                order.Add(item);
                any |= item.Node.AnchorIsUsed;
                if (item.Node.Kind == YamlNodeKind.Scalar && item.Node.Style is YamlScalarStyle.Literal or YamlScalarStyle.Folded)
                {
                    blockScalars[item.Node.ContentEnd] = item.Node.ContentStart;
                }

                foreach (var child in item.Node.Items)
                {
                    stack.Push((child, index));
                }

                foreach (var entry in item.Node.Entries)
                {
                    stack.Push((entry.Key, index));
                    stack.Push((entry.Value, index));
                }
            }

            if (!any)
            {
                return;
            }

            // Children come after their parent in the pre-order list: a backward pass carries each up.
            var holds = new bool[order.Count];
            for (var i = order.Count - 1; i >= 0; i--)
            {
                var (node, parent) = order[i];
                holds[i] |= node.AnchorIsUsed;
                if (holds[i])
                {
                    holdsUsedAnchor.Add(node);
                    if (parent >= 0)
                    {
                        holds[parent] = true;
                    }
                }
            }
        }
    }
}
