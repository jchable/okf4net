// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Runtime.CompilerServices;
using System.Text;
using OKF4net.Internal;
using OKF4net.Providers;
using Xunit.Abstractions;

namespace OKF4net.Tests.Providers;

/// <summary>
/// #151: <see cref="Bundle.EstimatedMemoryBytes"/> against the bytes an image really retains: what dropping it frees, measured with
/// <see cref="GC.GetTotalMemory(bool)"/> with the image alive and then dropped (the provider stays alive throughout, so its storage is in
/// the baseline). Four shapes — many tiny concepts, medium ones, a few large ones, link-heavy ones — so the two
/// constants of the linear model are pinned on more than one point; further shapes hold what the bytes do not,
/// the nodes the text writes out, the nodes aliases copy and the tags a <c>%TAG</c> handle expands, and the two
/// sample bundles stand for ordinary ones. The tolerance is stated, not tuned per shape:
/// the estimate must stay within a factor of <see cref="Tolerance"/> of the measurement, either way, except over
/// the many shapes a frontmatter may take, which the constants may not under-count and may over-count up to
/// <see cref="AliasOverEstimate"/> (aliases) or <see cref="WrittenOutOverEstimate"/> (nodes written out; a list of
/// nulls has its own bound).
/// The figures quoted in <see cref="SnapshotMemory"/> are this test's output on Windows x64; CI also runs it on Linux,
/// where each shape that sets a constant has the fifth of the tolerance below it as its margin.
/// Not parallel with other tests: the measure reads the whole heap.
/// </summary>
[Collection(nameof(SnapshotMemoryCalibrationCollection))]
public class SnapshotMemoryCalibrationTests(ITestOutputHelper output)
{
    /// <summary>The estimate stays within this factor of the measured retained bytes, either way.</summary>
    private const double Tolerance = 1.25;

    [SkippableTheory]
    [InlineData("filesystem assets")]
    [InlineData("long filesystem assets")]
    [InlineData("versioned assets")]
    [InlineData("markdown")]
    [InlineData("one link per concept")]
    [InlineData("link-heavy markdown")]
    [InlineData("external links")]
    [InlineData("missing resources")]
    [InlineData("pinned resources")]
    [InlineData("ga4 copies")]
    public void Publication_state_has_a_calibrated_retained_cost(string shape)
    {
        SkipOnMacOS();
        using var root = new TempDir();
        var memory = shape == "ga4 copies" ? LoadSample("ga4", includeListingVersions: true) :
            new InMemoryBundleProvider(canWrite: true) { IncludeListingVersions = true };
        IBundleProvider provider = shape switch
        {
            "filesystem assets" or "long filesystem assets" => new FileSystemBundleProvider(root.Path),
            _ => memory,
        };
        var body = shape switch
        {
            "one link per concept" => "[self](/c0000.md)\n",
            "link-heavy markdown" => string.Concat(Enumerable.Repeat("[self](/c0000.md)\n", 48)),
            "external links" => string.Concat(Enumerable.Repeat("[outside](https://example.test/resource)\n", 48)),
            _ => "Body.\n",
        };
        for (var i = 0; i < 2_000; i++)
        {
            switch (shape)
            {
                case "filesystem assets":
                    root.Write($"c{i:D4}.txt", "");
                    break;
                case "long filesystem assets":
                    root.Write($"{new string('x', 120)}{i:D4}.txt", "");
                    break;
                case "versioned assets":
                    memory.Add($"c{i:D4}.txt", "");
                    break;
                case "markdown":
                case "one link per concept":
                case "link-heavy markdown":
                case "external links":
                    memory.Add($"c{i:D4}.md", $"---\ntype: Note\n---\n{body}");
                    break;
                case "missing resources":
                case "pinned resources":
                    var prefix = shape == "pinned resources" ? "/" : "";
                    memory.Add($"notes/c{i:D4}.md",
                        $"---\ntype: Attested Computation\nruntime: bigquery\ncomputation: {prefix}q{i:D4}.sql\nattester: {{ resource: {prefix}check{i:D4}.py }}\n---\n");
                    if (shape == "pinned resources")
                    {
                        memory.Add($"q{i:D4}.sql", "select 1\n").Add($"check{i:D4}.py", "pass\n");
                    }

                    break;
            }
        }

        var (plainEstimate, plainMeasured) = Measure(provider);
        var (publicationEstimate, publicationMeasured) = Measure(provider, retainWriteState: true);
        var extraEstimate = publicationEstimate - plainEstimate;
        var extraMeasured = publicationMeasured - plainMeasured;
        output.WriteLine($"{shape}: {extraMeasured:N0} B extra retained, {extraEstimate:N0} B extra estimated (plain: {plainMeasured:N0} B, publication: {publicationMeasured:N0} B)");
        Assert.True(extraEstimate >= 1.10 * extraMeasured, $"{shape}: estimate {extraEstimate:N0} B, measured {extraMeasured:N0} B");
    }

    [SkippableFact]
    public void Non_concept_classifications_have_a_calibrated_retained_cost()
    {
        SkipOnMacOS();
        const int Count = 5_000;
        var provider = new InMemoryBundleProvider();
        var baseline = 0L;
        for (var i = 0; i < Count; i++)
        {
            var name = $"area{i % 20:D2}/c{i:D5}.md";
            provider.Add(name, "Body.\n");
            baseline += SnapshotMemory.OfText("Body.\n") + SnapshotMemory.OfName(BundleKey.Parse(name), provider.Location);
        }

        _ = LoadClassificationsHeld(provider, out _, out _, out _);
        var smallest = long.MaxValue;
        var estimate = 0L;
        for (var i = 0; i < Repetitions; i++)
        {
            var image = LoadClassificationsHeld(provider, out var keys, out estimate, out var held);
            var released = GC.GetTotalMemory(forceFullCollection: true);
            Assert.False(image.IsAlive);
            smallest = Math.Min(smallest, held - released);
            GC.KeepAlive(keys); // keys already charged by OfName: isolate records and their list storage
        }

        output.WriteLine($"non-concept classifications: {smallest:N0} B, {(double)smallest / Count:F2} B per file; extra estimate {estimate - baseline:N0} B");
        Assert.InRange((double)(estimate - baseline) / smallest, 1 / Tolerance, Tolerance);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadClassificationsHeld(InMemoryBundleProvider provider, out BundleKey[] keys, out long estimate, out long held)
    {
        var files = LoadClassifications(provider, out estimate);
        keys = files.Select(f => f.Key).ToArray();
        held = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(files);
        return new WeakReference(files);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IReadOnlyList<NonConceptFile> LoadClassifications(InMemoryBundleProvider provider, out long estimate)
    {
        var bundle = Bundle.Load(provider);
        estimate = bundle.EstimatedMemoryBytes;
        return bundle.NonConceptFiles;
    }

    public static TheoryData<string, int, int, int> Shapes => new()
    {
        { "tiny", 2_000, 120, 1 },
        { "medium", 400, 4_000, 4 },
        { "large", 40, 64_000, 8 },
        { "link-heavy", 600, 1_500, 40 },
    };

    [SkippableTheory]
    [MemberData(nameof(Shapes))]
    public void The_estimate_stays_within_its_tolerance_of_the_retained_bytes(string shape, int count, int bodyBytes, int linksPerConcept)
    {
        SkipOnMacOS();

        AssertWithinTolerance(shape, Build(count, bodyBytes, linksPerConcept));
    }

    /// <summary>
    /// Non-concepts keep only their classification (OKF v0.3 §3.2, lot 3 design §4.1).
    /// The load charges their text, names and classifications, but retains no document: this estimate is
    /// deliberately conservative and no longer calibrates the fixed cost of a concept.
    /// </summary>
    [SkippableFact]
    public void Non_concepts_charge_text_names_and_classifications_and_do_not_underestimate_retained_bytes()
    {
        SkipOnMacOS();

        var provider = new InMemoryBundleProvider();
        var expected = 0L;
        for (var i = 0; i < 5_000; i++)
        {
            var key = BundleKey.Parse($"area{i % 20:D2}/c{i:D5}.md");
            var text = $"Body {i}.\n";
            provider.Add(key.ToString(), text);
            expected += SnapshotMemory.OfText(text) + SnapshotMemory.OfName(key, provider.Location) + SnapshotMemory.OfNonConceptFiles(1);
        }

        var bundle = Bundle.Load(provider);
        Assert.Empty(bundle.Concepts);
        Assert.Equal(5_000, bundle.NonConceptFiles.Count);
        Assert.Equal(expected, bundle.EstimatedMemoryBytes);
        Assert.True(Ratio("non-concepts", provider, null) >= 1 / Tolerance);
    }

    /// <summary>
    /// What a concept's name costs (ruling R38): its key is held in several forms (the key, the concept id's
    /// segments, the display path, the image's indexes) and its display path also holds the provider's location.
    /// Shapes against a reference with short names: keys of 205 characters, locations of 209 and 2,009 (the last pins
    /// <see cref="SnapshotMemory.PerLocationCharBytes"/>: 1 or 3 would take it outside the tolerance). Each constant
    /// is set from the difference between its shape's measure and the reference's, per extra character (8.00 bytes
    /// per key character, 2.02 per location character on Windows); the per-unit figure the output gives is lower,
    /// since it also carries the reference's own over-estimate (1.07).
    /// </summary>
    [SkippableTheory]
    [InlineData("short names", 6, 6, null)]
    [InlineData("long keys", 190, 6, "key character")]
    [InlineData("long location", 6, 200, "location character")]
    [InlineData("very long location", 6, 2_000, "location character")]
    public void The_estimate_counts_what_names_hold(string shape, int keyFiller, int idChars, string? unit)
    {
        SkipOnMacOS();

        var provider = new InMemoryBundleProvider(id: new string('i', idChars));
        var filler = new string('k', keyFiller);
        for (var i = 0; i < 2_000; i++)
        {
            provider.Add($"area{i % 20:D2}/{filler}{i:D5}.md", $"---\ntype: Metric\ntitle: Concept {i}\ndescription: D.\n---\n\nBody.\n");
        }

        (string, long, Func<long, long>)? term = unit switch
        {
            "key character" => (unit, Bundle.Load(provider).Concepts.Sum(c => (long)c.Key!.ToString().Length), n => n * SnapshotMemory.PerKeyCharBytes),
            "location character" => (unit, 2_000L * provider.Location.Length, n => n * SnapshotMemory.PerLocationCharBytes),
            _ => null,
        };

        AssertWithinTolerance(shape, provider, term);
    }

    /// <summary>Concepts whose frontmatter anchors a mapping and aliases it: a small text, a large tree.</summary>
    [SkippableFact]
    public void The_estimate_counts_the_nodes_aliases_copy()
    {
        SkipOnMacOS();

        var provider = BuildAliases(count: 200, entries: 50, aliases: 40);

        AssertWithinTolerance("aliases", provider, ("copied node", Total(provider, d => d.AliasCopiedNodes), n => SnapshotMemory.OfAliasCopies((int)n)));
    }

    /// <summary>
    /// What aliases copy, shape by shape: a copied collection is a new object, a copied scalar is shared. None may be
    /// counted below the tolerance, since a hostile document picks its shape; the constant of a copied collection is set
    /// from the worst of them, a one-entry mapping used as a key, so the cheaper containers are over-counted, up to
    /// <see cref="AliasOverEstimate"/>.
    /// </summary>
    [SkippableTheory]
    [InlineData("one-entry mappings", "{a: b}")]
    [InlineData("two-entry mappings", "{a: b, c: d}")]
    [InlineData("five-entry mappings", "{a: 1, b: 2, c: 3, d: 4, e: 5}")]
    [InlineData("empty mappings", "{}")]
    [InlineData("empty sequences", "[]")]
    [InlineData("one-item sequences", "[a]")]
    [InlineData("empty-sequence keys", "{[]: v}")]
    [InlineData("empty-mapping keys", "{{}: v}")]
    [InlineData("one-entry-mapping keys", "{{a: b}: v}")]
    [InlineData("scalars", "v")]
    public void No_shape_aliases_copy_is_under_estimated(string shape, string item)
    {
        SkipOnMacOS();
        var provider = BuildAliasedItems(count: 100, item, items: 100, aliases: 40);

        // Over scalars the only copied collections are the anchored sequences themselves, so what is left per
        // collection once the other terms are taken out is the node term's error, not a collection's cost (it
        // reads negative): no per-collection figure is written for that shape.
        (string, long, Func<long, long>)? term = item[0] is '[' or '{'
            ? ("copied collection", Total(provider, d => d.AliasCopiedCollections), n => SnapshotMemory.OfAliasCopiedCollections((int)n))
            : null;
        var ratio = Ratio(shape, provider, term);

        Assert.InRange(ratio, 1 / Tolerance, AliasOverEstimate);
    }

    /// <summary>
    /// A mapping's entry list doubles its room as it grows, so a mapping one entry past a power of two would hold the
    /// most unused room (it did, and a copied node of a 129-entry mapping retained 1.46 times one of the 50 entries of
    /// <see cref="The_estimate_counts_the_nodes_aliases_copy"/>). The reader now sizes the list of a mapping it copies
    /// to its entries, so the figures per copied node of these shapes stay close (7.17 to 7.51 bytes on Windows), and
    /// <see cref="SnapshotMemory.PerAliasCopiedNodeBytes"/> is set from the dearest of them.
    /// </summary>
    [SkippableTheory]
    [InlineData(17)]
    [InlineData(65)]
    [InlineData(129)]
    public void A_mapping_just_past_a_doubling_stays_within_the_tolerance(int entries)
    {
        SkipOnMacOS();

        var provider = BuildAliases(count: 100, entries, aliases: 40);

        AssertWithinTolerance($"{entries}-entry aliased mapping", provider, ("copied node", Total(provider, d => d.AliasCopiedNodes), n => SnapshotMemory.OfAliasCopies((int)n)));
    }

    /// <summary>How far above the retained bytes the estimate of an alias shape may be.</summary>
    private const double AliasOverEstimate = 3;

    /// <summary>
    /// What the text writes out, shape by shape, without any alias: each node is a value object and a slot, which a few
    /// bytes of text do not pay for (1,000 <c>{}</c> in a list retained 0.09 of their estimate, 1,000 <c>!a b</c> 0.17,
    /// before the nodes were counted). None may be counted below the tolerance, since a hostile document picks its
    /// shape: each constant is set from the dearest shape of its kind (<paramref name="unit"/> names it, and the output
    /// gives what one unit retains once the other terms are taken out), so the others are over-counted, up to
    /// <see cref="WrittenOutOverEstimate"/>. Two-character strings are the dearest scalars (a string's header is rounded
    /// up the same for one or two characters), the empty mapping the dearest collection, a root mapping (indexed by the
    /// load's lookups) the dearest entries, the shortest tag the dearest tag.
    /// </summary>
    [SkippableTheory]
    [InlineData("two-character strings", "ab", 1_000, "node")]
    [InlineData("one-character strings", "a", 1_000, null)]
    [InlineData("six-character strings", "abcdef", 1_000, null)]
    [InlineData("words", "revenue", 1_000, null)]
    [InlineData("integers", "1", 1_000, null)]
    [InlineData("booleans", "true", 1_000, null)]
    [InlineData("tagged strings", "!a ab", 1_000, "tag")]
    [InlineData("empty mappings", "{}", 1_000, "collection")]
    [InlineData("empty sequences", "[]", 1_000, null)]
    [InlineData("tagged empty sequences", "!a []", 1_000, null)]
    [InlineData("nested empty sequences", "[[]]", 1_000, null)]
    [InlineData("one-item sequences", "[a]", 1_000, null)]
    [InlineData("one-key mappings", "{a}", 1_000, null)]
    [InlineData("one-entry mappings", "{a: b}", 1_000, null)]
    [InlineData("17-item sequences", "[ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab,ab]", 100, null)]
    [InlineData("17-entry mappings", "{a: ab, b: ab, c: ab, d: ab, e: ab, f: ab, g: ab, h: ab, i: ab, j: ab, k: ab, l: ab, m: ab, n: ab, o: ab, p: ab, q: ab}", 100, null)]
    public void No_shape_written_out_is_under_estimated(string shape, string item, int items, string? unit)
    {
        SkipOnMacOS();

        var provider = BuildWrittenOutItems(count: 100, item, items);
        var ratio = Ratio(shape, provider, Term(provider, unit));

        Assert.InRange(ratio, 1 / Tolerance, WrittenOutOverEstimate);
    }

    /// <summary>
    /// A root mapping of 1,025 keys, one past a doubling: its entries are counted as well as its nodes, its list being
    /// sized to them and its key index built by the load's lookups. With two-character values it is the dearest
    /// mapping measured, which sets <see cref="SnapshotMemory.PerParsedMappingEntryBytes"/>.
    /// </summary>
    [SkippableTheory]
    [InlineData("root keys with values", "ab", "entry")]
    [InlineData("root keys with empty values", null, null)]
    public void No_root_mapping_is_under_estimated(string shape, string? value, string? unit)
    {
        SkipOnMacOS();

        var provider = BuildRootKeys(count: 100, keys: 1_025, value);
        var ratio = Ratio(shape, provider, Term(provider, unit));

        Assert.InRange(ratio, 1 / Tolerance, WrittenOutOverEstimate);
    }

    /// <summary>
    /// A null is one shared value: in a list it retains only its slot, and is counted as any node, so a list of nulls is
    /// the most over-estimated shape (about 7.3 here, 70 bytes counted for 8 as the list grows: 8.75 at most).
    /// Over-counting refuses earlier, never later, and no frontmatter is built of nulls to load more.
    /// </summary>
    [SkippableFact]
    public void A_list_of_nulls_is_over_estimated_within_its_bound()
    {
        SkipOnMacOS();

        var ratio = Ratio("nulls", BuildWrittenOutItems(count: 100, "~", 1_000), term: null);

        Assert.InRange(ratio, 1 / Tolerance, 9);
    }

    /// <summary>
    /// The upstream sample bundles, read whole: ordinary frontmatter, many keys and lists per concept. Before the nodes
    /// written out were counted their estimates read 0.70 and 0.84 of what they retain (on Windows), the frontmatter
    /// beyond the calibration shapes' own being uncounted. Each is loaded 100 times over, under <c>copyNN/</c>, so that
    /// the measure (a few megabytes) is not at the mercy of a stray allocation, as one copy (about 100 KB) was.
    /// </summary>
    [SkippableTheory]
    [InlineData("acme_retail")]
    [InlineData("ga4")]
    public void The_estimate_of_a_sample_bundle_stays_within_its_tolerance(string name)
    {
        SkipOnMacOS();

        AssertWithinTolerance(name, LoadSample(name));
    }

    private static InMemoryBundleProvider LoadSample(string name, bool includeListingVersions = false)
    {
        var directory = Path.Combine(RepositoryRoot(), "bundles", name);
        var provider = new InMemoryBundleProvider { IncludeListingVersions = includeListingVersions };
        foreach (var copy in Enumerable.Range(0, 100))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                provider.Add($"copy{copy:D2}/" + Path.GetRelativePath(directory, file).Replace('\\', '/'), File.ReadAllBytes(file));
            }
        }

        return provider;
    }

    /// <summary>How far above the retained bytes the estimate of a shape written out may be (a list of nulls aside).</summary>
    private const double WrittenOutOverEstimate = 2.5;

    private static string RepositoryRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "OKF4net.sln")))
        {
            directory = Path.GetDirectoryName(directory) ?? throw new InvalidOperationException("OKF4net.sln not found above the test assembly");
        }

        return directory;
    }

    /// <summary>
    /// Concepts whose root mapping holds <paramref name="keys"/> keys besides <c>type</c> and <c>title</c>, each with
    /// <paramref name="value"/> or an empty value.
    /// </summary>
    internal static InMemoryBundleProvider BuildRootKeys(int count, int keys, string? value)
    {
        var provider = new InMemoryBundleProvider();
        var text = string.Concat(Enumerable.Range(0, keys).Select(k => value is null ? $"k{k}:\n" : $"k{k}: {value}\n"));
        for (var i = 0; i < count; i++)
        {
            provider.Add($"area{i % 20:D2}/c{i:D5}.md", $"---\ntype: Metric\ntitle: Concept {i}\n{text}---\n\nBody.\n");
        }

        return provider;
    }

    /// <summary>
    /// Concepts whose frontmatter holds a flow sequence of <paramref name="items"/> copies of <paramref name="item"/>,
    /// separated by a bare comma: the fewest bytes per node.
    /// </summary>
    internal static InMemoryBundleProvider BuildWrittenOutItems(int count, string item, int items)
    {
        var provider = new InMemoryBundleProvider();
        var sequence = string.Join(",", Enumerable.Repeat(item, items));
        for (var i = 0; i < count; i++)
        {
            provider.Add($"area{i % 20:D2}/c{i:D5}.md", $"---\ntype: Metric\ntitle: Concept {i}\nbase: [{sequence}]\n---\n\nBody.\n");
        }

        return provider;
    }

    /// <summary>Concepts whose tags are expanded from a long <c>%TAG</c> prefix: a small text, long strings.</summary>
    [SkippableFact]
    public void The_estimate_counts_the_tags_a_handle_expands()
    {
        SkipOnMacOS();

        var provider = BuildResolvedTags(count: 200, prefixChars: 1_000, tags: 40);

        AssertWithinTolerance("resolved tags", provider, ("tag character", Total(provider, d => d.RetainedTagChars), SnapshotMemory.OfRetainedTags));
    }

    // Skipped on macOS by decision (2026-11-16): on the macOS CI runner GC.GetTotalMemory read one shape or
    // another two to four times too high on each run, even keeping the smallest of three measures, while
    // Windows and Linux read 0.98-1.04. The heap reading is what is unreliable there, not the model, which
    // these two platforms pin; the ceiling's behaviour tests (MemoryCeilingTests) run everywhere.
    private static void SkipOnMacOS() =>
        Skip.If(OperatingSystem.IsMacOS(), "the heap measure is unreliable on macOS; the model is pinned on Windows and Linux");

    /// <summary>
    /// Measures <paramref name="provider"/>'s image and checks the estimate. <paramref name="term"/> names the one
    /// term a shape is built to calibrate, with the units it counts over the bundle: the output then gives what one
    /// unit retains once the other terms are taken out, the figure its constant is set from.
    /// </summary>
    private void AssertWithinTolerance(string shape, InMemoryBundleProvider provider, (string Unit, long Units, Func<long, long> Of)? term = null) =>
        Assert.InRange(Ratio(shape, provider, term), 1 / Tolerance, Tolerance);

    /// <summary>The estimate over the retained bytes, written to the output with what <see cref="AssertWithinTolerance"/> says of <paramref name="term"/>.</summary>
    private double Ratio(string shape, InMemoryBundleProvider provider, (string Unit, long Units, Func<long, long> Of)? term)
    {
        var (estimate, measured) = Measure(provider);
        var ratio = (double)estimate / measured;
        output.WriteLine($"{shape}: estimate {estimate:N0} B, measured {measured:N0} B, ratio {ratio:F2}");
        if (term is var (unit, units, of) && units > 0)
        {
            var perUnit = (double)(measured - (estimate - of(units))) / units;
            output.WriteLine($"{shape}: {units:N0} units, {perUnit:F2} B measured per {unit}");
        }

        return ratio;
    }

    /// <summary>The term of the frontmatter estimate named <paramref name="unit"/>, with its units over <paramref name="provider"/>'s bundle; null for none.</summary>
    private static (string Unit, long Units, Func<long, long> Of)? Term(InMemoryBundleProvider provider, string? unit) => unit switch
    {
        null => null,
        "node" => ("written-out node", Total(provider, d => d.ParsedNodes), SnapshotMemory.OfParsedNodes),
        "collection" => ("written-out collection", Total(provider, d => d.ParsedCollections), SnapshotMemory.OfParsedCollections),
        "entry" => ("written-out mapping entry", Total(provider, d => d.ParsedMappingEntries), SnapshotMemory.OfParsedMappingEntries),
        "tag" => ("kept tag string", Total(provider, d => d.RetainedTags), SnapshotMemory.OfRetainedTagStrings),
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "no such term"),
    };

    /// <summary>The sum of <paramref name="count"/> over the concepts of a load that is unreachable once this returns.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Total(InMemoryBundleProvider provider, Func<OkfDocument, long> count) =>
        Bundle.Load(provider).Concepts.Sum(c => count(c.Document));

    /// <summary>
    /// The bytes the image retains: the heap with the image alive minus the heap once it is dropped. Measuring
    /// what dropping it frees, rather than what loading it added, keeps out anything the load allocates that
    /// outlives it without belonging to it (lazily built statics, a runtime's own caches, the provider's call
    /// log), which the "after minus before" form counted and which differed between runtimes (macOS read about
    /// twice the Windows and Linux figure). A warm-up load runs first for the same reason, and the smallest of
    /// <see cref="Repetitions"/> measures is kept: outside noise can only add to a measure (one macOS run read
    /// 24.6 MB for an image the other runs and platforms put at 6.2 MB), never take from it.
    /// </summary>
    private static (long Estimate, long Measured) Measure(IBundleProvider provider, BundleLoadOptions? options = null, bool retainWriteState = false)
    {
        _ = LoadHeld(provider, options, retainWriteState, out _, out _); // warm-up: first-use allocations happen here, not in the measure
        var estimate = 0L;
        var smallest = long.MaxValue;
        for (var i = 0; i < Repetitions; i++)
        {
            var image = LoadHeld(provider, options, retainWriteState, out estimate, out var held);
            var released = GC.GetTotalMemory(forceFullCollection: true);
            Assert.False(image.IsAlive, "the image was still reachable when its release was measured");
            smallest = Math.Min(smallest, held - released);
        }

        GC.KeepAlive(provider);
        return (estimate, smallest);
    }

    /// <summary>How many times each shape is measured; the smallest measure is kept.</summary>
    private const int Repetitions = 3;

    [SkippableTheory]
    [InlineData("ASCII", "revenue ", 0)]
    [InlineData("ASCII", "revenue ", 4_016_000)]
    [InlineData("ASCII", "revenue ", 9_000_000)]
    [InlineData("Unicode", "売上高🙂 ", 0)]
    [InlineData("Unicode", "売上高🙂 ", 16_000_000)]
    [InlineData("empty, deep keys", "", 0)]
    public void The_evictable_estimate_covers_slots_and_retained_arrays(string shape, string unit, long cacheBytes)
    {
        SkipOnMacOS();
        const int documents = 1_000;
        var provider = new InMemoryBundleProvider();
        var body = string.Concat(Enumerable.Repeat(unit, 1_000));
        var prefix = unit.Length == 0 ? new string('k', 180) + "/nested/" : string.Empty;
        for (var i = 0; i < documents; i++)
        {
            provider.Add($"{prefix}c{i:D4}.md", "---\ntype: Note\n---\n\n" + body + "\n");
        }

        var options = EvictableBodyTests.Options(cacheBytes) with { MemoryCeilingBytes = 20_000_000 };
        var (estimate, measured) = Measure(provider, options);
        var (_, compactMeasured) = Measure(provider, CompactBodyTests.Compact);
        var payload = OkfEncodings.Strict.GetByteCount(body);
        var actualArrayBytes = ((payload + 7L) & ~7L) + 24;
        var bodyCharge = SnapshotMemory.OfBodyArray(payload);
        var resident = Math.Min(documents, cacheBytes / bodyCharge);
        var slotDelta = (double)(measured - compactMeasured + ((documents - resident) * actualArrayBytes)) / documents;
        output.WriteLine($"Evictable {shape}, cap {cacheBytes}: estimate {estimate} B, measured {measured} B, extra slot {slotDelta:F2} B/document");
        Assert.InRange(estimate, measured, options.MemoryCeilingBytes!.Value);
        Assert.InRange((double)estimate / measured, 1, Tolerance);
    }

    [SkippableFact]
    public void The_evictable_estimate_covers_resolved_links_reserved_files_and_executable_surveys()
    {
        SkipOnMacOS();
        const int documents = 500;
        var provider = new InMemoryBundleProvider();
        provider.Add("index.md", "---\nokf_version: '0.3'\ntitle: Index\n---\n\n# Index");
        provider.Add("log.md", "## Bad date\n");
        const string frontmatter = "---\ntype: Attested Computation\nruntime: sql\ncomputation: /query.sql\nattester: {resource: /attest.txt}\nstatus: archived\nstale_after: next week\n---\n\n";
        provider.Add("query.sql", "select 1");
        provider.Add("attest.txt", "configuration");
        for (var i = 0; i < documents; i++)
        {
            provider.Add($"area/c{i:D4}.md", frontmatter + $"[next](c{(i + 1) % documents:D4}.md)\n\n[missing](missing.md)");
        }

        var options = EvictableBodyTests.Options() with { MemoryCeilingBytes = 20_000_000 };
        var (estimate, measured) = Measure(provider, options);
        output.WriteLine($"Evictable surveys and links: estimate {estimate} B, measured {measured} B");
        Assert.InRange(estimate, measured, options.MemoryCeilingBytes!.Value);
    }

    /// <summary>Loads an image, measures the heap while it is alive, and returns it only weakly, so that it is unreachable once this returns.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadHeld(IBundleProvider provider, BundleLoadOptions? options, bool retainWriteState, out long estimate, out long held)
    {
        var bundle = retainWriteState
            ? SyncBridge.RunCancellable(ct => Bundle.LoadAsync(provider, options, ct, retainWriteState: true))
            : Bundle.Load(provider, options);
        estimate = bundle.EstimatedMemoryBytes;
        held = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(bundle);
        return new WeakReference(bundle);
    }

    [SkippableTheory]
    [InlineData("short", "", 0)]
    [InlineData("ASCII", "revenue ", 0)]
    [InlineData("CJK", "売上高 ", 0)]
    [InlineData("supplementary", "𐐀🙂 ", 0)]
    [InlineData("short links", "", 2)]
    [InlineData("long links", "", 2_000)]
    public void The_compact_estimate_covers_retained_bodies_and_links(string shape, string unit, int linkLength)
    {
        SkipOnMacOS();
        const int documents = 1_000;
        var provider = new InMemoryBundleProvider();
        var body = linkLength > 0
            ? $"[{new string('x', linkLength)}](target.md#{new string('y', linkLength)})"
            : string.Concat(Enumerable.Repeat(unit, 1_000));
        for (var i = 0; i < documents; i++)
        {
            provider.Add($"c{i:D4}.md", "---\ntype: Note\n---\n\n" + body + "\n");
        }

        var (estimate, measured) = Measure(provider, CompactBodyTests.Compact);
        var (_, legacyMeasured) = Measure(provider);
        output.WriteLine($"Compact {shape}: estimate {estimate} B, measured {measured} B, legacy measured {legacyMeasured} B, delta/document {(double)(measured - estimate) / documents:F2} B");
        Assert.InRange((double)estimate / measured, 1, Tolerance);
    }

    [SkippableFact]
    public void The_compact_estimate_covers_deep_missing_targets()
    {
        SkipOnMacOS();
        const int documents = 100;
        const int linksPerDocument = 400;
        var provider = new InMemoryBundleProvider();
        var directory = string.Join('/', Enumerable.Repeat(new string('d', 40), 20));
        var body = string.Concat(Enumerable.Range(0, linksPerDocument).Select(i => $"[a](m{i}.md)\n"));
        for (var i = 0; i < documents; i++)
        {
            provider.Add($"{directory}/c{i:D2}.md", "---\ntype: Note\n---\n\n" + body);
        }

        var (estimate, measured) = Measure(provider, CompactBodyTests.Compact);
        output.WriteLine($"Compact deep missing targets: estimate {estimate} B, measured {measured} B, delta/link {(double)(measured - estimate) / (documents * linksPerDocument):F2} B");
        Assert.InRange((double)estimate / measured, 1, Tolerance);
    }

    internal static InMemoryBundleProvider Build(int count, int bodyBytes, int linksPerConcept)
    {
        var provider = new InMemoryBundleProvider();
        var filler = new StringBuilder();
        while (filler.Length < bodyBytes)
        {
            filler.Append("Revenue is recognised when the order ships; refunds reduce it on the day they are issued. ");
        }

        var body = filler.ToString(0, bodyBytes);
        for (var i = 0; i < count; i++)
        {
            var links = new StringBuilder();
            for (var l = 1; l <= linksPerConcept; l++)
            {
                links.Append(CultureInfo(i, l, count));
            }

            provider.Add(
                $"area{i % 20:D2}/c{i:D5}.md",
                $"---\ntype: Metric\ntitle: Concept {i}\ndescription: The concept number {i} of the calibration bundle.\ntags: [calibration, shape]\n---\n\n{body}\n\n{links}");
        }

        return provider;
    }

    /// <summary>
    /// Concepts whose frontmatter anchors a mapping of <paramref name="entries"/> entries and aliases it
    /// <paramref name="aliases"/> times: each alias copies <c>1 + 2 * entries</c> nodes.
    /// </summary>
    internal static InMemoryBundleProvider BuildAliases(int count, int entries, int aliases)
    {
        var provider = new InMemoryBundleProvider();
        for (var i = 0; i < count; i++)
        {
            var text = new StringBuilder($"---\ntype: Metric\ntitle: Concept {i}\nbase: &base\n");
            for (var e = 0; e < entries; e++)
            {
                text.Append($"  k{e:D2}: v{e:D2}\n");
            }

            for (var a = 0; a < aliases; a++)
            {
                text.Append($"c{a:D2}: *base\n");
            }

            provider.Add($"area{i % 20:D2}/c{i:D5}.md", text.Append("---\n\nBody.\n").ToString());
        }

        return provider;
    }

    /// <summary>
    /// Concepts whose frontmatter anchors a sequence of <paramref name="items"/> copies of <paramref name="item"/>
    /// and aliases it <paramref name="aliases"/> times.
    /// </summary>
    internal static InMemoryBundleProvider BuildAliasedItems(int count, string item, int items, int aliases)
    {
        var provider = new InMemoryBundleProvider();
        var sequence = string.Join(", ", Enumerable.Repeat(item, items));
        for (var i = 0; i < count; i++)
        {
            var text = new StringBuilder($"---\ntype: Metric\ntitle: Concept {i}\nbase: &base [{sequence}]\n");
            for (var a = 0; a < aliases; a++)
            {
                text.Append($"c{a:D2}: *base\n");
            }

            provider.Add($"area{i % 20:D2}/c{i:D5}.md", text.Append("---\n\nBody.\n").ToString());
        }

        return provider;
    }

    /// <summary>
    /// Concepts whose frontmatter declares a <c>%TAG</c> prefix of about <paramref name="prefixChars"/> characters
    /// and tags <paramref name="tags"/> scalars through it. The document marker carries the root's tag, since a
    /// line of exactly <c>---</c> would close the frontmatter.
    /// </summary>
    internal static InMemoryBundleProvider BuildResolvedTags(int count, int prefixChars, int tags)
    {
        var provider = new InMemoryBundleProvider();
        var prefix = "tag:example.com,2000:" + new string('p', prefixChars) + "/";
        for (var i = 0; i < count; i++)
        {
            var text = new StringBuilder($"---\n%TAG !e! {prefix}\n--- !!map\ntype: Metric\ntitle: Concept {i}\n");
            for (var t = 0; t < tags; t++)
            {
                text.Append($"c{t:D2}: !e!t v\n");
            }

            provider.Add($"area{i % 20:D2}/c{i:D5}.md", text.Append("---\n\nBody.\n").ToString());
        }

        return provider;
    }

    private static string CultureInfo(int i, int l, int count)
    {
        var target = (i + l) % count;
        return $"- [link {l}](/area{target % 20:D2}/c{target:D5}.md)\n";
    }
}

/// <summary>Runs the calibration alone: a heap measurement is meaningless while other tests allocate.</summary>
[CollectionDefinition(nameof(SnapshotMemoryCalibrationCollection), DisableParallelization = true)]
public sealed class SnapshotMemoryCalibrationCollection;
