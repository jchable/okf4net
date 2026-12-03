// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>
/// The estimate behind <see cref="Bundle.EstimatedMemoryBytes"/> and the memory ceiling (#151). The managed
/// size of an image is not cheaply measurable in .NET, so this is a linear model over what the load reads:
/// each concept object costs <see cref="PerObjectBytes"/> plus <see cref="PerUtf8Byte"/> times its size in
/// UTF-8 bytes (its text held as UTF-16 strings, the frontmatter tree), and each link its body holds
/// <see cref="PerLinkBytes"/> (the scanned link, its resolved form, its backlink entry: a link-heavy bundle
/// costs several times its text). Three more terms count what a frontmatter holds that its bytes do not (design
/// 6.1): each node its aliases copied costs <see cref="PerAliasCopiedNodeBytes"/> (a kilobyte of YAML can build
/// 100,000 of them; the text of a copied scalar is shared and counted once), each of those that is a sequence or a
/// mapping costs <see cref="PerAliasCopiedCollectionBytes"/> more (a new object and its storage), and each character
/// of a tag its values keep costs <see cref="PerRetainedTagCharBytes"/> (a <c>%TAG</c> prefix is written once and
/// expanded into every tag that uses it; alias copies share those strings). A tag written in full is counted by both
/// its bytes and this term, an over-count bounded by the text that wrote it.
/// <para>
/// The constants are calibrated by <c>SnapshotMemoryCalibrationTests</c>, which measures retained bytes over
/// reference bundles and pins the estimate within its stated tolerance. A hostile document chooses the shape its
/// aliases copy, so the collection constant is set from the dearest one measured, the one-entry mapping (a list with
/// room for four entries holding one): the cheaper containers are counted high, an empty sequence about two and a
/// half times what it retains. These terms cover what aliases copy; a collection written out in the text is
/// counted by its bytes only, which for the smallest ones is well below what it retains.
/// </para>
/// <para>
/// The byte terms are known before a concept is parsed and the other terms after, so the byte terms alone are a
/// lower bound of the whole: the refusal before any read (from the sizes the listing declares) and the stop of
/// the parallel reads use them, and never refuse what the load would have accepted (beyond a byte-order mark,
/// which a declared size counts and the decoded text does not).
/// </para>
/// </summary>
internal static class SnapshotMemory
{
    /// <summary>The fixed cost of one concept object: the <c>Concept</c>, its document, frontmatter mapping, index entries.</summary>
    internal const long PerObjectBytes = 2_300;

    /// <summary>The cost per UTF-8 byte of the object's content (UTF-16 strings: about two).</summary>
    internal const long PerUtf8Byte = 2;

    /// <summary>The cost of one link in a concept's body.</summary>
    internal const long PerLinkBytes = 350;

    /// <summary>
    /// The cost of one node an alias copied, descendants and mapping keys included: its slot in the collection that
    /// holds it. Between the 12 bytes measured per node of a copied 50-entry mapping and the 17.7 of a mapping just
    /// past a doubling of its entry list.
    /// </summary>
    internal const long PerAliasCopiedNodeBytes = 15;

    /// <summary>
    /// What a copied sequence or mapping costs besides <see cref="PerAliasCopiedNodeBytes"/>: a new object and its
    /// storage. Set from the dearest shape, a one-entry mapping.
    /// </summary>
    internal const long PerAliasCopiedCollectionBytes = 149;

    /// <summary>The estimate for the collections among the nodes one concept's aliases copied.</summary>
    internal static long OfAliasCopiedCollections(int collections) => PerAliasCopiedCollectionBytes * collections;

    /// <summary>The cost per character of a tag a value keeps (a UTF-16 string).</summary>
    internal const long PerRetainedTagCharBytes = 2;

    /// <summary>The estimate for the nodes one concept's aliases copied.</summary>
    internal static long OfAliasCopies(int nodes) => PerAliasCopiedNodeBytes * nodes;

    /// <summary>The estimate for the tags one concept's frontmatter keeps, of <paramref name="chars"/> characters together.</summary>
    internal static long OfRetainedTags(long chars) => PerRetainedTagCharBytes * chars;

    /// <summary>The estimate for the links of one concept.</summary>
    internal static long OfLinks(int count) => PerLinkBytes * count;

    /// <summary>The estimate for one concept object of <paramref name="utf8Bytes"/> bytes.</summary>
    internal static long OfObject(long utf8Bytes) => PerObjectBytes + (PerUtf8Byte * Math.Max(0, utf8Bytes));

    /// <summary>The estimate for one concept object whose decoded text is <paramref name="text"/>.</summary>
    internal static long OfText(string text) => OfObject(System.Text.Encoding.UTF8.GetByteCount(text));
}
