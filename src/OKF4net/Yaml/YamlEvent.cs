// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>The kinds of event of the YAML serialization tree (YAML 1.2.2 §3.1.2).</summary>
internal enum YamlEventKind
{
    /// <summary>The start of the stream; the first event.</summary>
    StreamStart,

    /// <summary>The end of the stream; the last event.</summary>
    StreamEnd,

    /// <summary>The start of a document.</summary>
    DocumentStart,

    /// <summary>The end of a document.</summary>
    DocumentEnd,

    /// <summary>The start of a mapping.</summary>
    MappingStart,

    /// <summary>The end of a mapping.</summary>
    MappingEnd,

    /// <summary>The start of a sequence.</summary>
    SequenceStart,

    /// <summary>The end of a sequence.</summary>
    SequenceEnd,

    /// <summary>A scalar.</summary>
    Scalar,

    /// <summary>An alias node.</summary>
    Alias,
}

/// <summary>The presentation style of a scalar.</summary>
internal enum YamlScalarStyle
{
    /// <summary>Plain, without quotes.</summary>
    Plain,

    /// <summary>Between single quotes.</summary>
    SingleQuoted,

    /// <summary>Between double quotes.</summary>
    DoubleQuoted,

    /// <summary>A literal block scalar (<c>|</c>).</summary>
    Literal,

    /// <summary>A folded block scalar (<c>&gt;</c>).</summary>
    Folded,
}

/// <summary>
/// One event read by <see cref="YamlEventReader"/>, with its position in the text the reader was
/// given. Offsets index that whole text (not the range the reader reads); <see cref="Line"/> is
/// relative to the start of the range.
/// </summary>
internal readonly record struct YamlEvent
{
    /// <summary>The kind of event.</summary>
    public YamlEventKind Kind { get; init; }

    /// <summary>
    /// The offset of the node's content: the first character of a scalar (its quote or its block
    /// indicator included), of an alias, of a flow collection's bracket, of a block collection's
    /// first key (properties excluded) or first <c>-</c>, of the key of a flow sequence's single
    /// pair, of a document marker. An empty node is read just after the indicator that introduces
    /// it, else just after its properties, else at the next token. A flow collection's end event
    /// starts at its closing bracket; a block collection's, at <see cref="End"/>.
    /// </summary>
    public int Start { get; init; }

    /// <summary>
    /// The offset just after the node's content: after a scalar's last character (its closing
    /// quote included; trailing white space excluded from a plain scalar), after a flow
    /// collection's closing bracket, after the last token of a block collection (on its end
    /// event), after the line break that ends a block scalar's last line, kept trailing empty
    /// lines included. Equal to <see cref="Start"/> on the start events of collections and on
    /// empty nodes.
    /// </summary>
    public int End { get; init; }

    /// <summary>The 1-based line of <see cref="Start"/>, relative to the start of the range read.</summary>
    public int Line { get; init; }

    /// <summary>The offset of the node's first anchor or tag; <see cref="Start"/> without either.</summary>
    public int PropertiesStart { get; init; }

    /// <summary>The 1-based line of <see cref="PropertiesStart"/>, relative to the start of the range read.</summary>
    public int PropertiesLine { get; init; }

    /// <summary>
    /// The offset just after the <c>:</c>, <c>-</c> or <c>?</c> indicator that introduces the
    /// node, or -1 when none does (an implicit key, a flow sequence entry, a document's root).
    /// </summary>
    public int IntroducerEnd { get; init; }

    /// <summary>The node's anchor name, or null.</summary>
    public string? Anchor { get; init; }

    /// <summary>
    /// The node's tag, resolved through the document's tag handles; <c>"!"</c> is the
    /// non-specific tag; null without a tag.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>A scalar's decoded content, or an alias's anchor name; null otherwise.</summary>
    public string? Value { get; init; }

    /// <summary>A scalar's style.</summary>
    public YamlScalarStyle Style { get; init; }

    /// <summary>Whether a collection is written in flow style.</summary>
    public bool Flow { get; init; }

    /// <summary>
    /// Whether a document starts with <c>---</c> (on <see cref="YamlEventKind.DocumentStart"/>) or
    /// ends with <c>...</c> (on <see cref="YamlEventKind.DocumentEnd"/>).
    /// </summary>
    public bool Explicit { get; init; }

    /// <summary>The version a document's <c>%YAML</c> directive declares, or null.</summary>
    public string? Version { get; init; }
}
