// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>The kinds of node of the YAML representation (YAML 1.2.2 §3.2.1), plus the alias.</summary>
internal enum YamlNodeKind
{
    /// <summary>A scalar.</summary>
    Scalar,

    /// <summary>A sequence.</summary>
    Sequence,

    /// <summary>A mapping.</summary>
    Mapping,

    /// <summary>An alias: the node is <see cref="YamlNode.AliasTarget"/>.</summary>
    Alias,
}

/// <summary>One entry of a mapping node, in source order.</summary>
/// <param name="Key">The key node.</param>
/// <param name="Value">The value node (an empty scalar when the source writes none).</param>
/// <param name="ExplicitKey">Whether the key is introduced by <c>?</c>.</param>
internal readonly record struct YamlNodeEntry(YamlNode Key, YamlNode Value, bool ExplicitKey);

/// <summary>
/// A node of a composed YAML document, with its anchor, its tag and its position in the text the
/// reader was given (design §6.1, "Chaîne"). Offsets index that whole text; <see cref="Line"/> is
/// relative to the start of the range read. The tree is internal: it is what the targeted edit
/// (design §6.5) works from.
/// </summary>
internal sealed class YamlNode
{
    private static readonly YamlNode[] NoItems = [];
    private static readonly YamlNodeEntry[] NoEntries = [];

    private List<YamlNode>? items;
    private List<YamlNodeEntry>? entries;

    /// <summary>The kind of node.</summary>
    public YamlNodeKind Kind { get; init; }

    /// <summary>A scalar's presentation style; <see cref="YamlScalarStyle.Plain"/> for any other kind.</summary>
    public YamlScalarStyle Style { get; init; }

    /// <summary>Whether a collection is written in flow style.</summary>
    public bool Flow { get; init; }

    /// <summary>The node's anchor name, or null. An alias has none.</summary>
    public string? Anchor { get; init; }

    /// <summary>
    /// The node's tag as written, resolved through the document's tag handles (<c>"!"</c> is the
    /// non-specific tag), or null. Not the tag the constructed value carries: see the value's
    /// <see cref="YamlValue.Tag"/>.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>The offset of the node's first anchor or tag; <see cref="ContentStart"/> without either.</summary>
    public int PropertiesStart { get; init; }

    /// <summary>The 1-based line of <see cref="PropertiesStart"/>, relative to the start of the range read: where a tag refused on the node is reported.</summary>
    public int PropertiesLine { get; init; }

    /// <summary>
    /// The offset of the node's content: a scalar's first character (its quote or block indicator
    /// included), a flow collection's bracket, a block mapping's first key (its properties
    /// excluded), a block sequence's first <c>-</c>, an alias's <c>*</c>. An empty scalar sits just
    /// after its introducer, else just after its properties, else at the end of what precedes it.
    /// </summary>
    public int ContentStart { get; init; }

    /// <summary>
    /// The offset just after the node's content: after a scalar's last character (closing quote
    /// included, a plain scalar's trailing white space excluded), after a block scalar's last
    /// line break (kept trailing empty lines included), after a flow collection's closing bracket,
    /// after the last token of a block collection, after an alias's name.
    /// </summary>
    public int ContentEnd { get; internal set; }

    /// <summary>
    /// The offset just after the <c>:</c>, <c>-</c> or <c>?</c> that introduces the node, or -1 when
    /// none does (an implicit key, a flow sequence entry, a document's root, the first key of a
    /// block mapping that is itself introduced).
    /// </summary>
    public int IntroducerEnd { get; init; }

    /// <summary>The 1-based line of <see cref="ContentStart"/>, relative to the start of the range read.</summary>
    public int Line { get; init; }

    /// <summary>A scalar's decoded content, as the source writes it before any resolution; null for any other kind.</summary>
    public string? ScalarText { get; init; }

    /// <summary>A sequence's items, in source order; empty for any other kind.</summary>
    public IReadOnlyList<YamlNode> Items => (IReadOnlyList<YamlNode>?)items ?? NoItems;

    /// <summary>A mapping's entries, in source order; empty for any other kind.</summary>
    public IReadOnlyList<YamlNodeEntry> Entries => (IReadOnlyList<YamlNodeEntry>?)entries ?? NoEntries;

    /// <summary>The anchored node an alias refers to; null for any other kind.</summary>
    public YamlNode? AliasTarget { get; init; }

    /// <summary>Whether an alias of the document refers to this node's anchor.</summary>
    public bool AnchorIsUsed { get; internal set; }

    /// <summary>
    /// The value constructed for this node, set once the document is constructed: the same
    /// instance as its target's for an alias of a scalar, a copy for an alias of a collection.
    /// </summary>
    public YamlValue? Value { get; internal set; }

    /// <summary>The nodes of this node's expansion, aliases expanded, descendants and itself included.</summary>
    internal long ExpandedNodes { get; set; }

    /// <summary>
    /// The characters of this node's expansion, aliases expanded: the scalars' text and the
    /// tags the values keep (neither a core tag nor <c>!</c>).
    /// </summary>
    internal long ExpandedChars { get; set; }

    /// <summary>
    /// The sum, over the nodes of this node's expansion (aliases expanded), of each node's depth
    /// below this one: 0 for a scalar, the number of items for a sequence of scalars. Copied to
    /// depth d, the expansion's nodes stand at d plus their own depth, which makes the
    /// indentation bound of an alias a constant-time check.
    /// </summary>
    internal long ExpandedDepthSum { get; set; }

    /// <summary>
    /// The collections nested in this node's expansion, aliases expanded, itself included: 0 for a
    /// scalar, 1 for a sequence of scalars.
    /// </summary>
    internal int ExpandedDepth { get; set; }

    /// <summary>Whether the composer has read the whole node (an alias to a node not complete is refused).</summary>
    internal bool IsComplete { get; set; }

    internal void AddItem(YamlNode item) => (items ??= []).Add(item);

    internal void AddEntry(YamlNodeEntry entry) => (entries ??= []).Add(entry);
}
