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
/// the nodes aliases copy and the tags a <c>%TAG</c> handle expands. The tolerance is stated, not tuned per shape:
/// the estimate must stay within a factor of <see cref="Tolerance"/> of the measurement, either way, except over
/// the many shapes aliases may copy, which one pair of constants may not under-count and may over-count up to
/// <see cref="AliasOverEstimate"/>.
/// Not parallel with other tests: the measure reads the whole heap.
/// </summary>
[Collection(nameof(SnapshotMemoryCalibrationCollection))]
public class SnapshotMemoryCalibrationTests(ITestOutputHelper output)
{
    /// <summary>The estimate stays within this factor of the measured retained bytes, either way.</summary>
    private const double Tolerance = 1.25;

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
    /// from the worst of them, the one-entry mapping (a list with room for four entries holding one), so the cheaper
    /// containers are over-counted, up to <see cref="AliasOverEstimate"/>.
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
    /// A mapping's entry list doubles its room, so a mapping one entry past a power of two holds the most unused
    /// room, and a copied node of it retains more than one of a fuller mapping (the 50 entries of
    /// <see cref="The_estimate_counts_the_nodes_aliases_copy"/>). Its estimate is below its measure (about 0.86 on
    /// Windows), within the tolerance: the node constant sits between the two figures the tests report, so that both
    /// ends stay within it (<see cref="SnapshotMemory.PerAliasCopiedNodeBytes"/> says how it was set).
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
    private static (long Estimate, long Measured) Measure(InMemoryBundleProvider provider)
    {
        _ = LoadHeld(provider, out _, out _); // warm-up: first-use allocations happen here, not in the measure
        var estimate = 0L;
        var smallest = long.MaxValue;
        for (var i = 0; i < Repetitions; i++)
        {
            var image = LoadHeld(provider, out estimate, out var held);
            var released = GC.GetTotalMemory(forceFullCollection: true);
            Assert.False(image.IsAlive, "the image was still reachable when its release was measured");
            smallest = Math.Min(smallest, held - released);
        }

        return (estimate, smallest);
    }

    /// <summary>How many times each shape is measured; the smallest measure is kept.</summary>
    private const int Repetitions = 3;

    /// <summary>Loads an image, measures the heap while it is alive, and returns it only weakly, so that it is unreachable once this returns.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadHeld(InMemoryBundleProvider provider, out long estimate, out long held)
    {
        var bundle = Bundle.Load(provider);
        estimate = bundle.EstimatedMemoryBytes;
        held = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(bundle);
        return new WeakReference(bundle);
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
