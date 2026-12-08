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
    /// holds it. Not one reading but the value two calibration shapes admit together (measured on Windows x64).
    /// <c>SnapshotMemoryCalibrationTests</c> reports, per copied node, 12.15 bytes for a copied 50-entry mapping and
    /// 17.70 for a mapping just past a doubling of its entry list (17, 65, 129 entries), whose list has the most unused
    /// room. Each figure is what the shape retains once the other terms are taken out, so it also carries what those
    /// terms miss for its concepts (the root mapping, the anchored original) spread over its nodes: a reading of the
    /// whole shape, not of a slot alone. The estimate of the first shape must stay at most 1.25 times its measure (a
    /// constant above 15.83 takes it past), that of the second at least 0.8 times (a constant below 13.92 takes the
    /// 129-entry mapping under), so only 14 and 15 satisfy both. 15 is taken: it
    /// reads 1.19 and 0.86, a margin on both sides, where 14 would read 0.80 on the 129-entry mapping, no margin at all.
    /// </summary>
    internal const long PerAliasCopiedNodeBytes = 15;

    /// <summary>The estimate for the nodes one concept's aliases copied.</summary>
    internal static long OfAliasCopies(int nodes) => PerAliasCopiedNodeBytes * nodes;

    /// <summary>
    /// What a copied sequence or mapping costs besides <see cref="PerAliasCopiedNodeBytes"/>: a new object and its
    /// storage. Set from the dearest shape, a one-entry mapping.
    /// </summary>
    internal const long PerAliasCopiedCollectionBytes = 149;

    /// <summary>The estimate for the collections among the nodes one concept's aliases copied.</summary>
    internal static long OfAliasCopiedCollections(int collections) => PerAliasCopiedCollectionBytes * collections;

    /// <summary>The cost per character of a tag a value keeps (a UTF-16 string).</summary>
    internal const long PerRetainedTagCharBytes = 2;

    /// <summary>The estimate for the tags one concept's frontmatter keeps, of <paramref name="chars"/> characters together.</summary>
    internal static long OfRetainedTags(long chars) => PerRetainedTagCharBytes * chars;

    /// <summary>The estimate for the links of one concept.</summary>
    internal static long OfLinks(int count) => PerLinkBytes * count;

    /// <summary>The estimate for one concept object of <paramref name="utf8Bytes"/> bytes.</summary>
    internal static long OfObject(long utf8Bytes) => PerObjectBytes + (PerUtf8Byte * Math.Max(0, utf8Bytes));

    /// <summary>The estimate for one concept object whose decoded text is <paramref name="text"/>.</summary>
    internal static long OfText(string text) => OfObject(System.Text.Encoding.UTF8.GetByteCount(text));
}
