// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Internal;

/// <summary>
/// The estimate behind <see cref="Bundle.EstimatedMemoryBytes"/> and the memory ceiling (#151). The managed
/// size of an image is not cheaply measurable in .NET, so this is a linear model over what the load reads:
/// each concept object costs <see cref="PerObjectBytes"/> plus <see cref="PerUtf8Byte"/> times its size in
/// UTF-8 bytes (its text held as UTF-16 strings), plus its name (<see cref="OfName"/>: <see cref="PerKeyCharBytes"/>
/// per character of its key, <see cref="PerLocationCharBytes"/> per character of the provider's location), and each
/// link its body holds <see cref="PerLinkBytes"/> (the scanned link, its resolved form, its backlink entry: a
/// link-heavy bundle costs several times its text).
/// <para>
/// The other terms count what a frontmatter's values hold that its bytes do not (design 6.1), all known once it is
/// parsed (<see cref="OfFrontmatter"/>). Each node written out in the text, keys and empty values included, costs
/// <see cref="PerParsedNodeBytes"/> (a value object, its slot, the shell of its string: <c>[a,a,a]</c> holds 32 bytes
/// of objects for every two of text), each of those that is a sequence or a mapping
/// <see cref="PerParsedCollectionBytes"/> more (its list), and each mapping entry
/// <see cref="PerParsedMappingEntryBytes"/> (its pair, and its slot in the key index a lookup builds). Each node an
/// alias copied costs <see cref="PerAliasCopiedNodeBytes"/> (a kilobyte of YAML can build 100,000 of them; the text
/// of a copied scalar is shared and counted once), each of those that is a sequence or a mapping
/// <see cref="PerAliasCopiedCollectionBytes"/> more (a new object and its storage). Each tag a value keeps costs
/// <see cref="PerRetainedTagBytes"/> (its string) and <see cref="PerRetainedTagCharBytes"/> per character (a
/// <c>%TAG</c> prefix is written once and expanded into every tag that uses it; alias copies share those strings). A
/// tag written in full is counted by both its bytes and these terms, an over-count bounded by the text that wrote it.
/// </para>
/// <para>
/// The constants are calibrated by <c>SnapshotMemoryCalibrationTests</c>, which measures retained bytes over
/// reference bundles (on Windows x64; CI runs the same test on Linux) and pins the estimate within its stated
/// tolerance. A hostile document chooses its shape, so each constant of the frontmatter terms is set from the dearest
/// shape measured for it, which then reads about 1.00, a fifth above the tolerance's floor of 0.8: the cheaper shapes
/// are counted high, a list of nulls (one shared value, only its slot) up to about nine times what it retains, every
/// other shape measured at most about twice. <see cref="PerObjectBytes"/> is set between a shape without frontmatter
/// and the tiny ordinary shape, each with a margin.
/// </para>
/// <para>
/// The byte terms and the name terms are known before a concept is parsed (the name from the listing) and the
/// other terms after, so they alone are a lower bound of the whole: the refusal before any read (from the sizes and
/// the keys the listing declares) and the stop of the parallel reads use them, and never refuse what the load would
/// have accepted (a byte-order mark included: the strict decoder keeps it, so the text counts its three bytes as the
/// declared size does).
/// </para>
/// </summary>
internal static class SnapshotMemory
{
    /// <summary>
    /// The fixed cost of one concept object: the <c>Concept</c>, its document, its index entries. Set from two
    /// calibration shapes that bracket it (Windows x64, once the frontmatter terms of <see cref="OfFrontmatter"/> and the
    /// name terms of <see cref="OfName"/> are counted apart): 5,000 concepts without frontmatter retain 1,063 bytes each
    /// besides their text and names, and estimate at most 1.25 times that below 1,373; the ordinary shape of 2,000 tiny
    /// concepts (11 nodes written out, 2 collections, 4 entries each, whose frontmatter terms are set from dearer shapes)
    /// estimates at least 0.8 times its measure above 642. 1,170 keeps a margin of 13 % or more on both (1.09 and 0.96),
    /// and the other ordinary shapes read 0.97 to 1.00. It was 2,300 while the frontmatter's values were in it, 1,430
    /// and 1,330 while the names were.
    /// </summary>
    internal const long PerObjectBytes = 1_170;

    /// <summary>The cost per UTF-8 byte of the object's content (UTF-16 strings: about two).</summary>
    internal const long PerUtf8Byte = 2;

    /// <summary>The cost of one link in a concept's body.</summary>
    internal const long PerLinkBytes = 350;

    /// <summary>
    /// A retained non-concept classification and its list slot, besides the key already charged by
    /// <see cref="OfName"/>. The calibration isolates the actual list with keys kept alive separately:
    /// 5,000 files retain 265,240 bytes on Windows x64, 53.05 per file, rounded up to 54.
    /// The text/name lower bound remains charged; discarded documents deliberately make it conservative.
    /// </summary>
    internal const long PerNonConceptFileBytes = 54;

    /// <summary>
    /// The cost of one node written out in the frontmatter's text, besides its bytes: a value object, its slot in the
    /// collection that holds it, a string's header. Set from the dearest scalar measured, a list of two-character
    /// strings (<c>[ab,ab,...]</c>, three bytes each): 65.76 bytes per node once the other terms are taken out, so 66.
    /// One-character strings retain less (the string's header is rounded up the same), integers and booleans less again,
    /// and a null, which is one shared value, only its slot: counted as a node, a list of nulls is over-estimated.
    /// </summary>
    internal const long PerParsedNodeBytes = 66;

    /// <summary>
    /// What a sequence or mapping written out costs besides <see cref="PerParsedNodeBytes"/>: its list. Set from the
    /// dearest collection measured, the empty mapping (<c>{}</c>, whose object is the largest): 23.72 bytes, so 24.
    /// </summary>
    internal const long PerParsedCollectionBytes = 24;

    /// <summary>
    /// What one entry of a mapping written out costs besides its key and value nodes: its pair in the mapping's list
    /// (sized to the entries read) and, for a mapping a lookup has indexed (the root, on every load), its slot in that
    /// index. Set from the dearest mapping measured, a root mapping of 1,025 keys with two-character values: 24.0
    /// bytes per entry (23.95 to 24.03 from run to run), so 24.
    /// </summary>
    internal const long PerParsedMappingEntryBytes = 24;

    /// <summary>
    /// What one tag string a value keeps costs besides <see cref="PerRetainedTagCharBytes"/> for its characters: the
    /// string's header. Set from the dearest tag measured, the shortest a value keeps (<c>!a ab</c>): 21.77 bytes, so 22.
    /// </summary>
    internal const long PerRetainedTagBytes = 22;

    /// <summary>
    /// The cost of one node an alias copied, descendants and mapping keys included: its slot in the collection that
    /// holds it, a copied mapping's list being sized to its entries. Set from the dearest shape measured: per copied
    /// node, a copied mapping of 17 entries retains 7.17 bytes, of 50 entries 7.44, of 65 entries 7.47, of 129 entries
    /// 7.51, once the other terms are taken out, so 8. Each figure is a reading of the whole shape (what the other terms
    /// miss for its concepts is spread over its nodes), not of a slot alone.
    /// </summary>
    internal const long PerAliasCopiedNodeBytes = 8;

    /// <summary>
    /// What a copied sequence or mapping costs besides <see cref="PerAliasCopiedNodeBytes"/>: a new object and its
    /// storage. Set from the dearest shape measured, a one-entry mapping used as a key (<c>{{a: b}: v}</c>): 112.08
    /// bytes per copied collection, so 113.
    /// </summary>
    internal const long PerAliasCopiedCollectionBytes = 113;

    /// <summary>The cost per character of a tag a value keeps (a UTF-16 string).</summary>
    internal const long PerRetainedTagCharBytes = 2;

    /// <summary>The estimate for the nodes one concept's aliases copied.</summary>
    internal static long OfAliasCopies(int nodes) => PerAliasCopiedNodeBytes * nodes;

    /// <summary>The estimate for the collections among the nodes one concept's aliases copied.</summary>
    internal static long OfAliasCopiedCollections(int collections) => PerAliasCopiedCollectionBytes * collections;

    /// <summary>The estimate for the characters of the tags one concept's frontmatter keeps, <paramref name="chars"/> together.</summary>
    internal static long OfRetainedTags(long chars) => PerRetainedTagCharBytes * chars;

    /// <summary>The estimate for the tag strings one concept's frontmatter keeps.</summary>
    internal static long OfRetainedTagStrings(long tags) => PerRetainedTagBytes * tags;

    /// <summary>The estimate for the nodes written out in one concept's frontmatter.</summary>
    internal static long OfParsedNodes(long nodes) => PerParsedNodeBytes * nodes;

    /// <summary>The estimate for the collections among the nodes written out in one concept's frontmatter.</summary>
    internal static long OfParsedCollections(long collections) => PerParsedCollectionBytes * collections;

    /// <summary>The estimate for the entries of the mappings written out in one concept's frontmatter.</summary>
    internal static long OfParsedMappingEntries(long entries) => PerParsedMappingEntryBytes * entries;

    /// <summary>
    /// Every term of <paramref name="document"/>'s frontmatter, known once it is parsed: the nodes written out and
    /// those aliases copied, their collections and entries, the tags kept. Zero for a document without a block.
    /// </summary>
    internal static long OfFrontmatter(OkfDocument document) =>
        OfParsedNodes(document.ParsedNodes)
        + OfParsedCollections(document.ParsedCollections)
        + OfParsedMappingEntries(document.ParsedMappingEntries)
        + OfAliasCopies(document.AliasCopiedNodes)
        + OfAliasCopiedCollections(document.AliasCopiedCollections)
        + OfRetainedTagStrings(document.RetainedTags)
        + OfRetainedTags(document.RetainedTagChars);

    /// <summary>
    /// The cost of one character of a concept's key (ruling R38): the image holds the key in several forms (the key,
    /// the concept id, the display path <c>Concept.Path</c>, the image's version index). Set from the calibration's
    /// long-key shape against its short-name reference (2,000 concepts, keys of 205 characters against 21): 8.00 bytes
    /// per key character. Before it was counted, file names of a few hundred characters took the ratio to 0.31.
    /// </summary>
    internal const long PerKeyCharBytes = 8;

    /// <summary>
    /// The cost of one character of the provider's <see cref="IBundleProvider.Location"/>, per concept (ruling R38): its
    /// display path holds it, in UTF-16. Set from the calibration's long-location shape against its short-name
    /// reference (locations of 209 and 2,009 characters against 15): 2.02 and 2.00 bytes per extra character, so 2;
    /// on the 2,009-character shape 1 or 3 would take the ratio outside the tolerance (0.69, 1.36).
    /// </summary>
    internal const long PerLocationCharBytes = 2;

    /// <summary>
    /// The estimate for one object's name: its key and the provider's location. Known from the listing, before any
    /// read, and added with the object's byte terms wherever those are (the refusal before any read, the stop of the
    /// parallel reads, the load loop), for exactly the objects whose bytes are counted: the byte terms with this one stay
    /// a lower bound of the whole.
    /// </summary>
    internal static long OfName(BundleKey key, string location) =>
        (PerKeyCharBytes * key.ToString().Length) + (PerLocationCharBytes * location.Length);

    /// <summary>The estimate for the links of one concept.</summary>
    internal static long OfLinks(int count) => PerLinkBytes * count;

    // The empty-body shape adds 24 bytes per document for the array header.
    // The short and long link shapes add up to 500 bytes per link after the
    // array payload and the scanned and resolved UTF-16 strings are taken out.
    // The deep missing-target shape adds about 37 bytes per extra segment after
    // those same terms and the shallow link cost. Round up with at least 10% spare.
    private const long CompactBodySlotBytes = 32;
    private const long CompactLinkBytes = 552;
    private const long CompactLinkExtraSegmentBytes = 41;

    /// <summary>Compact storage replaces the full-source UTF-16 charge with its retained text and body array.</summary>
    internal static long OfCompactDocument(OkfDocument document) =>
        OfBodyArray(document.CompactBodyByteCount)
        + OfUtf16(document.FrontmatterTextLength);

    internal static long OfBodyArray(int byteCount) =>
        CompactBodySlotBytes + ((byteCount + 7L) & ~7L);

    internal const long EvictableCacheBytes = 512;

    // The slot includes its recency links and its shared-flight reference.
    private const long EvictableBodySlotBytes = 112;

    internal static long OfEvictableDocument(OkfDocument document, EvictableBodyCache.Slot slot) =>
        EvictableBodySlotBytes + OfUtf16(document.FrontmatterTextLength)
        + (slot.Version.Token is null ? OfBodyArray(slot.ByteCount) : 0);

    // PerObjectBytes already covers the ordinary SHA-256 token in the object's version entry.
    internal static long OfExtraVersionToken(BundleObjectVersion version) =>
        OfUtf16(Math.Max(0, (version.Token?.Length ?? 0) - 64));

    internal static long OfVersionToken(BundleObjectVersion? version) =>
        version?.Token is { } token ? 24 + OfUtf16(token.Length) : 0;

    internal static long OfExecutableSurvey(ExecutableResourceSurvey survey) =>
        384 + OfResource(survey.Computation) + OfResource(survey.Attester);

    private static long OfResource(ExecutableResource resource) =>
        (resource.Key is { } key ? OfName(key, string.Empty) : 0)
        + OfVersionToken(resource.Version);

    // Charge scanned §6 link text before reading further concepts.
    internal static long OfCompactScannedLinks(IReadOnlyList<ConceptLink> links) =>
        (CompactLinkBytes * links.Count) + links.Sum(link => OfLinkText(link.Text, link.Target));

    // Graph construction adds §6.2 field links and the resolved paths of both link kinds.
    // The §6.1 body links already paid their fixed and scanned-text charges.
    internal static long OfCompactGraphLinks(IReadOnlyList<ResolvedLink> links) =>
        links.Sum(link => OfCompactResolvedPath(link)
            + (link.Field is null ? 0 : CompactLinkBytes + OfLinkText(link.Text, link.Raw)));

    private static long OfLinkText(string text, string target) =>
        OfUtf16(text.Length) + OfUtf16(target.Length);

    private static long OfCompactResolvedPath(ResolvedLink link)
    {
        if (link.Key is not { } key)
        {
            return 0;
        }

        var estimate = OfUtf16(key.ToString().Length) + (CompactLinkExtraSegmentBytes * (key.Segments.Count - 1));
        var target = link.Target;
        for (var i = 0; i < key.Segments.Count; i++)
        {
            var segment = key.Segments[i];
            estimate += OfUtf16(segment.Length);
            // A target id uses the same segment positions. It can share the directories
            // with its key, or retain its own copies when the graph uses a listed key.
            if (target is not null && !ReferenceEquals(segment, target.Segments[i]))
            {
                estimate += OfUtf16(target.Segments[i].Length);
            }
        }

        return estimate;
    }

    internal static long OfParseProblem(BundleParseError problem, string location) =>
        PerObjectBytes + (PerKeyCharBytes * problem.RawName.Length) + OfUtf16(location.Length)
        + OfUtf16(problem.Error.Length);

    internal static long OfCompactLoadSkeleton(
        IEnumerable<BundleKey> reserved, IEnumerable<BundleParseError> problems, IEnumerable<BundleKey> rejected,
        IEnumerable<BundleKey> rejectedPrefixes, IEnumerable<BundlePortabilityIssue> portability, string location) =>
        reserved.Sum(key => PerObjectBytes + OfName(key, location))
        + problems.Sum(problem => OfParseProblem(problem, location))
        + rejected.Concat(rejectedPrefixes).Sum(key => PerObjectBytes + OfName(key, location))
        + portability.Sum(issue => PerObjectBytes + OfName(issue.Key, location) + OfUtf16(issue.Reason.Length));

    private static long OfUtf16(int characters) => 2L * characters;

    /// <summary>The retained classifications of non-concepts (lot 3 design §8.5).</summary>
    internal static long OfNonConceptFiles(int count) => PerNonConceptFileBytes * count;

    /// <summary>The estimate for one concept object of <paramref name="utf8Bytes"/> bytes.</summary>
    internal static long OfObject(long utf8Bytes) => PerObjectBytes + (PerUtf8Byte * Math.Max(0, utf8Bytes));

    /// <summary>The estimate for one concept object whose decoded text is <paramref name="text"/>.</summary>
    internal static long OfText(string text) => OfObject(System.Text.Encoding.UTF8.GetByteCount(text));

    /// <summary>
    /// The listing records and slots (up to 115.4 bytes excluding name characters in the short filesystem shape),
    /// version headers (21.2 bytes), and retained Markdown state (181.5 bytes per object after the listing).
    /// Each charge rounds up from the measurement with at least 10% margin.
    /// </summary>
    internal static long OfListing(IReadOnlyList<BundleListing> listing, int markdownCount) =>
        listing.Sum(entry => 128L + OfRetainedCharacters(entry.RawName.Length)
            + (entry.Version?.Token is { } token ? 24L + OfRetainedCharacters(token.Length) : 0))
        + 200L * markdownCount;

    /// <summary>
    /// The scanned body links available for re-resolution in a derived graph. A non-empty array adds 24 bytes.
    /// The external-link shape retains about 96 bytes per link besides its characters, including the two
    /// string headers. Other links can share those strings with the graph.
    /// </summary>
    internal static long OfScannedLinks(IReadOnlyList<ConceptLink> links) =>
        links.Count == 0 ? 0 : 27 + links.Sum(link => 108L + OfRetainedCharacters(link.Text.Length + link.Target.Length));

    // The short and long filesystem shapes differ by up to 2.03 bytes per character. Charge 2.25 for the margin.
    private static long OfRetainedCharacters(int length) => ((9L * length) + 3) / 4;

    /// <summary>
    /// Retained executable resource evidence. After the listing and Markdown state, the missing-resource
    /// shape adds 30–32 bytes per probe. The pinned shape adds about 98 bytes per probe/read pair,
    /// leaving about 68 bytes per read.
    /// </summary>
    internal static long OfExecutableSurvey(int probes, int reads) => 40L * probes + 80L * reads;
}
