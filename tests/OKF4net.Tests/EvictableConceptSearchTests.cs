// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using Xunit.Abstractions;

namespace OKF4net.Tests;

public class EvictableConceptSearchTests(ITestOutputHelper output)
{
    internal static BundleLoadOptions FastOptions(long? cap = 0)
    {
        var options = EvictableBodyTests.Options(cap);
        return options with { BodyOptions = options.BodyOptions! with { Search = BundleBodySearchMode.Fast } };
    }

    [Theory]
    [InlineData(BundleBodyStorageMode.Compact, BundleBodySearchMode.Fast, typeof(ArgumentException))]
    [InlineData(BundleBodyStorageMode.Evictable, (BundleBodySearchMode)42, typeof(ArgumentOutOfRangeException))]
    public async Task Invalid_fast_options_are_rejected_before_provider_io(
        BundleBodyStorageMode storage, BundleBodySearchMode search, Type exception)
    {
        var provider = new InMemoryBundleProvider().Add("a.md", "---\ntype: Note\n---\n\nrevenue");
        var options = new BundleLoadOptions
        {
            MemoryCeilingBytes = 1_000_000,
            BodyOptions = new BundleBodyOptions { Storage = storage, Search = search },
        };
        Assert.Throws(exception, () => new BundleHandle(provider, options));
        Assert.Throws(exception, () => Bundle.Load(provider, options));
        await Assert.ThrowsAsync(exception, async () => await Bundle.LoadAsync(provider, options));
        Assert.Empty(provider.Calls);
    }

    [Theory]
    [InlineData(0, 5, "a:3,c:3,b:2")]
    [InlineData(1, 4, "a:3,c:3,b:2,z:1")]
    [InlineData(6, 0, "a:4,c:4,b:3,z:1")]
    public async Task Fast_scores_one_view_and_counts_even_zero_score_misses(int bodyCapacity, int omitted, string ranking)
    {
        var storage = SearchCorpus();
        var image = await Bundle.LoadAsync(storage, FastOptions(bodyCapacity * SnapshotMemory.OfBodyArray("revenue".Length)));
        storage.ClearCalls();
        var result = await ConceptSearch.SearchAsync(image, "rev", "SCOPE", includeExcerpts: true);
        Assert.Equal(ranking.Split(','), Rank(result));
        Assert.Equal(omitted, result.Coverage.ScoredWithoutBody);
        Assert.True(result.Coverage.UsesEvictableBodies);
        Assert.Empty(result.Coverage.Issues);
        Assert.Equal(bodyCapacity == 6 ? "revenue" : null, result.Hits[0].Excerpt);
        if (bodyCapacity > 0)
        {
            Assert.Equal("revenue", result.Hits[^1].Excerpt);
        }
        Assert.Empty(storage.Calls);

        var blank = await ConceptSearch.SearchAsync(image, " \t ", "scope");
        Assert.Empty(blank.Hits);
        Assert.Equal(0, blank.Coverage.ScoredWithoutBody);
        var noMatch = await ConceptSearch.SearchAsync(image, "unknown", "scope");
        Assert.Empty(noMatch.Hits);
        Assert.Equal(omitted, noMatch.Coverage.ScoredWithoutBody);
        var noCandidates = await ConceptSearch.SearchAsync(image, "rev", "unknown");
        Assert.Empty(noCandidates.Hits);
        Assert.Equal(0, noCandidates.Coverage.ScoredWithoutBody);
        Assert.Empty(storage.Calls);
    }

    [Fact]
    public async Task Fast_keeps_its_view_while_a_fill_evicts_the_body_being_decoded()
    {
        var storage = SearchCorpus();
        var provider = new GatedProvider(storage);
        provider.Gate.SetResult();
        var image = await Bundle.LoadAsync(provider, FastOptions(SnapshotMemory.OfBodyArray("revenue".Length)));
        var timeout = TimeSpan.FromSeconds(10);
        var fillEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFill = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decodeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseDecode = new ManualResetEventSlim();
        provider.PinnedRead = async (key, version, ct) =>
        {
            fillEntered.TrySetResult();
            await releaseFill.Task;
            return await storage.ReadAsync(key, version, ct);
        };

        var calls = provider.Calls;
        var warming = image.Concepts[0].Document.GetBodyAsync().AsTask();
        var first = Task.Run(async () => await ConceptSearch.SearchAsyncCore(image, "rev", "scope", true, default, BeforeDecode));
        ConceptSearchResult duringFill;
        ConceptSearchResult afterFill;
        try
        {
            await fillEntered.Task.WaitAsync(timeout);
            await decodeEntered.Task.WaitAsync(timeout);
            duringFill = await Task.Run(async () => await ConceptSearch.SearchAsync(image, "rev", "scope", includeExcerpts: true))
                .WaitAsync(timeout);
            releaseFill.SetResult();
            Assert.Equal("revenue", await warming.WaitAsync(timeout));
            afterFill = await Task.Run(async () => await ConceptSearch.SearchAsync(image, "rev", "scope", includeExcerpts: true))
                .WaitAsync(timeout);
        }
        finally
        {
            releaseFill.TrySetResult();
            releaseDecode.Set();
        }

        var original = await first.WaitAsync(timeout);
        Assert.Equal(["a:3", "c:3", "b:2", "z:1"], Rank(original));
        Assert.Equal(Rank(original), Rank(duringFill));
        Assert.Equal(4, original.Coverage.ScoredWithoutBody);
        Assert.Equal("revenue", original.Hits[^1].Excerpt);
        Assert.Equal(["a:4", "c:3", "b:2"], Rank(afterFill));
        Assert.Equal(4, afterFill.Coverage.ScoredWithoutBody);
        Assert.Equal("revenue", afterFill.Hits[0].Excerpt);
        Assert.Equal(calls + 1, provider.Calls);

        void BeforeDecode()
        {
            decodeEntered.TrySetResult();
            Assert.True(releaseDecode.Wait(timeout));
        }
    }

    [Fact]
    public async Task Fast_reports_changed_misses_in_candidate_order_and_keeps_metadata_hits()
    {
        var storage = SearchCorpus();
        var image = await Bundle.LoadAsync(storage, FastOptions());
        foreach (var id in new[] { "z", "a" })
        {
            storage.Add(id + ".md", "---\ntype: Note\n---\n\nchanged");
            var document = image.Concepts.Single(c => c.Id.ToString() == id).Document;
            await Assert.ThrowsAsync<BundleVersionMismatchException>(async () => await document.GetBodyAsync());
        }

        storage.ClearCalls();
        var result = await ConceptSearch.SearchAsync(image, "rev", "scope");
        Assert.Equal(["a:3", "c:3", "b:2"], Rank(result));
        Assert.Equal(5, result.Coverage.ScoredWithoutBody);
        Assert.Equal(["a", "z"], result.Coverage.Issues.Select(issue => issue.ConceptId.ToString()));
        Assert.All(result.Coverage.Issues, issue => Assert.Equal(ConceptBodySearchIssueKind.RefreshNeeded, issue.Kind));
        Assert.Empty(storage.Calls);
    }

    private static string[] Rank(ConceptSearchResult result) =>
        result.Hits.Select(hit => $"{hit.Match.Concept.Id}:{hit.Match.Score}").ToArray();

    private static InMemoryBundleProvider SearchCorpus() => new InMemoryBundleProvider()
        .Add("a.md", "---\ntype: Note\ntitle: Revenue\ntags: [scope]\n---\n\nrevenue")
        .Add("b.md", "---\ntype: Note\ndescription: Revenue\ntags: [scope, reviews]\n---\n\nrevenue")
        .Add("c.md", "---\ntype: Note\ntitle: Revenue\ntags: [scope]\n---\n\nrevenue")
        .Add("d.md", "---\ntype: Note\ntags: [scope]\n---\n\nsilence")
        .Add("x.md", "---\ntype: Note\ntitle: Revenue\ntags: [outside]\n---\n\nrevenue")
        .Add("z.md", "---\ntype: Note\ntags: [scope]\n---\n\nrevenue");

    [Theory]
    [InlineData("bundles/acme_retail", "rev rev")]
    [InlineData("bundles/ga4", "event sessions")]
    [InlineData("tests/fixtures/okf_v03", "concept é")]
    public async Task Zero_cache_exact_matches_resident_and_compact_scores_and_order(string corpus, string query)
    {
        var storage = CompactBodyTests.Corpus(corpus);
        var resident = await Bundle.LoadAsync(storage);
        var compact = await Bundle.LoadAsync(storage, CompactBodyTests.Compact);
        var image = await Bundle.LoadAsync(storage, EvictableBodyTests.Options());
        var expected = ConceptSearch.Search(resident.Concepts, query).Select(hit => (hit.Concept.Id, hit.Score)).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, ConceptSearch.Search(compact.Concepts, query).Select(hit => (hit.Concept.Id, hit.Score)));
        storage.ClearCalls();
        var result = await ConceptSearch.SearchAsync(image, query, includeExcerpts: true);
        Assert.Equal(expected, result.Hits.Select(hit => (hit.Match.Concept.Id, hit.Match.Score)));
        Assert.Equal(image.Count, storage.Calls.Count);
        Assert.Empty(result.Coverage.Issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Matching_a_long_line_clips_after_matching_and_keeps_surrogate_pairs_whole(bool fast)
    {
        var storage = new InMemoryBundleProvider().Add("a.md",
            "---\ntype: Note\n---\n\n" + new string('a', 510) + "🙂needle");
        var image = await Bundle.LoadAsync(storage, fast ? FastOptions(null) : EvictableBodyTests.Options());
        var result = await ConceptSearch.SearchAsync(image, "needle", includeExcerpts: true);
        Assert.Equal(new string('a', 510) + "…", Assert.Single(result.Hits).Excerpt);

        storage.ClearCalls();
        var blank = await ConceptSearch.SearchAsync(image, "   ");
        Assert.Empty(blank.Hits);
        Assert.True(blank.Coverage.UsesEvictableBodies);
        Assert.Empty(storage.Calls);
    }

    [Fact]
    public Task Measure_exact_search_with_simulated_read_latency() =>
        MeasureSearchAsync(BundleBodySearchMode.Exact);

    [Fact]
    public Task Measure_fast_search_with_simulated_read_latency() =>
        MeasureSearchAsync(BundleBodySearchMode.Fast);

    private async Task MeasureSearchAsync(BundleBodySearchMode mode)
    {
        if (Environment.GetEnvironmentVariable("OKF_MEASURE_EVICTABLE") != "1")
        {
            return;
        }

        var storage = CompactBodyTests.Corpus("bundles/acme_retail", copies: 4);
        var provider = new GatedProvider(storage);
        provider.Gate.SetResult();
        var reads = 0;
        provider.PinnedRead = async (key, version, ct) =>
        {
            reads++;
            await Task.Delay(TimeSpan.FromMilliseconds(2), ct);
            return await storage.ReadAsync(key, version, ct);
        };
        var options = EvictableBodyTests.Options() with { MemoryCeilingBytes = 20_000_000 };
        foreach (var cap in new long?[] { 0, 32_000, null })
        {
            var image = await Bundle.LoadAsync(provider, options with
            {
                BodyOptions = options.BodyOptions! with { MaxCacheBytes = cap, Search = mode },
            });
            for (var pass = 1; pass <= 2; pass++)
            {
                reads = 0;
                var elapsed = Stopwatch.StartNew();
                var result = await ConceptSearch.SearchAsync(image, "revenue", includeExcerpts: true);
                elapsed.Stop();
                Assert.NotEmpty(result.Hits);
                Assert.Empty(result.Coverage.Issues);
                if (mode == BundleBodySearchMode.Fast)
                {
                    Assert.Equal(0, reads);
                }

                output.WriteLine($"{mode}, cap {cap?.ToString() ?? "residual"}, pass {pass}: {elapsed.Elapsed.TotalMilliseconds:F3} ms, {reads}/{image.Count} provider reads, {result.Coverage.ScoredWithoutBody} omissions, {image.EstimatedMemoryBytes} B estimated");
            }
        }
    }
}
