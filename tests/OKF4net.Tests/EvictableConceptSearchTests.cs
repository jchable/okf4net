// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using Xunit.Abstractions;

namespace OKF4net.Tests;

public class EvictableConceptSearchTests(ITestOutputHelper output)
{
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

    [Fact]
    public async Task Matching_a_long_line_clips_after_matching_and_keeps_surrogate_pairs_whole()
    {
        var storage = new InMemoryBundleProvider().Add("a.md",
            "---\ntype: Note\n---\n\n" + new string('a', 510) + "🙂needle");
        var image = await Bundle.LoadAsync(storage, EvictableBodyTests.Options());
        var result = await ConceptSearch.SearchAsync(image, "needle", includeExcerpts: true);
        Assert.Equal(new string('a', 510) + "…", Assert.Single(result.Hits).Excerpt);

        storage.ClearCalls();
        var blank = await ConceptSearch.SearchAsync(image, "   ");
        Assert.Empty(blank.Hits);
        Assert.True(blank.Coverage.UsesEvictableBodies);
        Assert.Empty(storage.Calls);
    }

    [Fact]
    public async Task Measure_exact_search_with_simulated_read_latency()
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
            var image = await Bundle.LoadAsync(provider, options with { BodyOptions = options.BodyOptions! with { MaxCacheBytes = cap } });
            for (var pass = 1; pass <= 2; pass++)
            {
                reads = 0;
                var elapsed = Stopwatch.StartNew();
                var result = await ConceptSearch.SearchAsync(image, "revenue", includeExcerpts: true);
                elapsed.Stop();
                Assert.NotEmpty(result.Hits);
                Assert.Empty(result.Coverage.Issues);
                output.WriteLine($"Cap {cap?.ToString() ?? "residual"}, pass {pass}: {elapsed.Elapsed.TotalMilliseconds:F3} ms, {reads}/{image.Count} provider reads, {image.EstimatedMemoryBytes} B estimated");
            }
        }
    }
}
