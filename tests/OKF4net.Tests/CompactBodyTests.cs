// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Buffers;
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

public class CompactBodyTests
{
    internal static BundleLoadOptions Compact { get; } = new()
    {
        BodyOptions = new BundleBodyOptions { Storage = BundleBodyStorageMode.Compact },
    };

    [Theory]
    [InlineData("bundles/acme_retail")]
    [InlineData("bundles/ga4")]
    [InlineData("tests/fixtures/okf_v02")]
    [InlineData("tests/fixtures/okf_v03")]
    [InlineData(null)]
    public async Task Compact_documents_and_ordered_validation_match_the_resident_image(string? path)
    {
        var provider = Corpus(path);
        var resident = await Bundle.LoadAsync(provider);
        var compact = await Bundle.LoadAsync(provider, Compact);
        Assert.Equal(resident.NonConceptFiles.ToArray(), compact.NonConceptFiles.ToArray());
        Assert.Equal(resident.ParseProblems.ToArray(), compact.ParseProblems.ToArray());
        Assert.Equal(resident.Concepts.Count, compact.Concepts.Count);
        foreach (var (left, right) in resident.Concepts.Zip(compact.Concepts))
        {
            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.Document.Body, right.Document.Body);
            if (right.Document.Body.Length > 0)
            {
                Assert.NotSame(right.Document.Body, right.Document.Body);
            }

            Assert.Equal(left.Document, right.Document);
            Assert.Equal(right.Document, left.Document);
            Assert.Equal(left.Document.GetHashCode(), right.Document.GetHashCode());
            Assert.Equal(left.Document.Serialize(), right.Document.Serialize());
            Assert.Equal(left.Document.Links().ToArray(), right.Document.Links().ToArray());
            Assert.Equal(left.Document.Citations().ToArray(), right.Document.Citations().ToArray());
            Assert.Equal(left.Document.Sources().ToArray(), right.Document.Sources().ToArray());
            Assert.Equal(left.Document.UsesLegacyCitations(), right.Document.UsesLegacyCitations());
            Assert.Equal(left.Document.Computation(), right.Document.Computation());
            Assert.Equal(resident.LinksFrom(left.Id).ToArray(), compact.LinksFrom(right.Id).ToArray());
        }

        var clock = new FixedClock(new DateOnly(2026, 12, 21));
        Assert.Equal(BundleValidator.Validate(resident, clock).Diagnostics.ToArray(), BundleValidator.Validate(compact, clock).Diagnostics.ToArray());
    }

    [Fact]
    public async Task Invalid_storage_is_rejected_before_provider_access()
    {
        var provider = new InMemoryBundleProvider();
        var options = new BundleLoadOptions
        {
            BodyOptions = new BundleBodyOptions { Storage = (BundleBodyStorageMode)42 },
        };
        Assert.Throws<ArgumentOutOfRangeException>(() => new BundleHandle(provider, options));
        Assert.Throws<ArgumentOutOfRangeException>(() => Bundle.Load(provider, options));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await Bundle.LoadAsync(provider, options));
        Assert.Empty(provider.Calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Retained_body_charge_can_fit_where_legacy_preflight_refuses(int degree)
    {
        var provider = new InMemoryBundleProvider();
        for (var i = 0; i < 4; i++)
        {
            provider.Add($"c{i}.md", "---\ntype: Note\n---\n\n" + new string('x', 64_000));
        }

        var options = Compact with
        {
            MemoryCeilingBytes = 350_000,
            Limits = BundleLimits.Default with { MaxConcurrentRequests = degree },
        };
        var error = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(provider, options with { BodyOptions = null }));
        Assert.IsType<BundleMemoryCeilingExceededException>(error.InnerException);
        var image = await Bundle.LoadAsync(provider, options);
        Assert.Equal(4, image.Concepts.Count);
        Assert.InRange(image.EstimatedMemoryBytes, 256_000, options.MemoryCeilingBytes!.Value);
    }

    [Fact]
    public async Task Skeleton_alone_can_exceed_the_ceiling()
    {
        var provider = new InMemoryBundleProvider();
        provider.Add("a.md", "---\ntype: Note\n---\n");
        var error = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(provider, Compact with { MemoryCeilingBytes = 1_000 }));
        Assert.IsType<BundleMemoryCeilingExceededException>(error.InnerException);
    }

    [Fact]
    public async Task Link_text_crosses_the_ceiling_before_all_concepts_are_read()
    {
        const int documents = 50;
        var provider = new InMemoryBundleProvider();
        var link = $"[{new string('x', 500)}]({new string('y', 500)}.md)\n";
        var text = "---\ntype: Note\n---\n\n" + string.Concat(Enumerable.Repeat(link, 50));
        for (var i = 0; i < documents; i++)
        {
            provider.Add($"c{i:D2}.md", text);
        }

        var image = await Bundle.LoadAsync(provider, Compact);
        provider.ClearCalls();
        var error = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(provider, Compact with { MemoryCeilingBytes = image.EstimatedMemoryBytes / 2 }));
        Assert.IsType<BundleMemoryCeilingExceededException>(error.InnerException);
        Assert.InRange(provider.Calls.Count(call => call.StartsWith("read ", StringComparison.Ordinal)), 1, documents - 1);
    }

    [Theory]
    [InlineData(1 << 10, '\0')]
    [InlineData((1 << 20) + 1, 'p')]
    public void Body_decode_clears_rentals_and_leaves_large_pool_buffers_untouched(int length, char expected)
    {
        var document = OkfDocument.Parse(new string('x', length));
        document.CompactBody();
        var pool = ArrayPool<char>.Shared;
        var probe = pool.Rent(length);
        probe[0] = 'p';
        pool.Return(probe);

        using (var body = document.ReadBody())
        {
            Assert.Equal(length, body.Text.Length);
            Assert.Equal('x', body.Text[0]);
        }

        var next = pool.Rent(length);
        try
        {
            Assert.Same(probe, next);
            Assert.Equal(expected, next[0]);
        }
        finally
        {
            pool.Return(next, clearArray: true);
        }
    }

    [Fact]
    public async Task Final_ceiling_check_counts_field_links()
    {
        var provider = new InMemoryBundleProvider();
        provider.Add("a.md", "---\ntype: Note\nstatus: deprecated\nsuperseded_by: b.md\n---\n");
        provider.Add("b.md", "---\ntype: Note\n---\n");
        var image = await Bundle.LoadAsync(provider, Compact);
        Assert.Equal("superseded_by", Assert.Single(image.LinksFrom(ConceptId.Parse("a"))).Field);

        var error = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(provider, Compact with { MemoryCeilingBytes = image.EstimatedMemoryBytes - 1 }));
        var refusal = Assert.IsType<BundleMemoryCeilingExceededException>(error.InnerException);
        Assert.Equal(image.EstimatedMemoryBytes, refusal.EstimatedBytes);
    }

    [Fact]
    public async Task Async_search_omits_unrequested_excerpts_and_observes_cancellation()
    {
        var bundle = await Bundle.LoadAsync(Corpus(null), Compact);
        var result = await ConceptSearch.SearchAsync(bundle, "rev");
        Assert.Equal(2, result.Hits.Count);
        Assert.All(result.Hits, hit => Assert.Null(hit.Excerpt));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ConceptSearch.SearchAsync(bundle, "", ct: new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData("bundles/acme_retail", "rev margin", null, "computations/gross-margin-period:7|metrics/gross-margin:7|metrics/gross-margin-legacy:7|policies/revenue-recognition:7|computations/revenue-ytd:6|metrics/revenue:6|policies/margin-standard:6|tables/orders:3")]
    [InlineData("bundles/ga4", "active purchasers", null, "references/metrics/frequently_active_users:6|references/metrics/highly_active_users:6|references/metrics/n_day_active_users:6|references/metrics/n_day_inactive_users:6|references/metrics/purchasers:6|tables/events_:2")]
    [InlineData("tests/fixtures/okf_v02", "legacy daily", null, "metrics/legacy:5|metrics/dau:4")]
    [InlineData("tests/fixtures/okf_v03", "café sales", null, "metrics/Café Sales:11|metrics/legacy:6|metrics/old:6|pending:2")]
    [InlineData(null, " rev\tREV  ", " fILTER", "")]
    [InlineData(null, " rev\tREV  ", "fILTER", "a:12|b:2")]
    [InlineData(null, " rev\tREV  ", " ", "a:12|b:2")]
    [InlineData(null, "𐐨 café 中", null, "b:3")]
    [InlineData(null, "\t\u2003", null, "")]
    [InlineData(null, "no-hit", null, "")]
    public async Task Both_search_APIs_preserve_pinned_scores(string? path, string query, string? tag, string expected)
    {
        var provider = Corpus(path);
        foreach (var options in new[] { BundleLoadOptions.Default, Compact })
        {
            var bundle = await Bundle.LoadAsync(provider, options);
            var sync = ConceptSearch.Search(bundle.Concepts, query, tag);
            Assert.Equal(expected, string.Join('|', sync.Select(h => $"{h.Concept.Id}:{h.Score}")));
            var result = await ConceptSearch.SearchAsync(bundle, query, tag, includeExcerpts: true);
            Assert.Equal(sync, result.Hits.Select(h => h.Match).ToArray());
            Assert.False(result.Coverage.UsesEvictableBodies);
            Assert.Equal(0, result.Coverage.ScoredWithoutBody);
            Assert.Empty(result.Coverage.Issues);
            Assert.All(result.Hits, h =>
                Assert.Equal(ConceptSearch.Excerpt(h.Match.Concept.Document.Body, query), h.Excerpt));
        }
    }

    internal static InMemoryBundleProvider Corpus(string? path, int copies = 1, bool ascii = false)
    {
        var provider = new InMemoryBundleProvider();
        if (path is null)
        {
            provider.Add("a.md", "---\r\ntype: Note\r\ntitle: REV\r\ntags: [filter, rev]\r\n---\r\n\r\n# Purpose\r\n\r\nRevenue [^missing] and [B](b.md).\r\n\r\n# Citations\r\n1. [label](https://example.org)\r\n");
            provider.Add("b.md", "---\rtype: Attested Computation\rruntime: sql\rtags: filter\r---\r\rRevenue 𐐀 CAFÉ 中\r\r> # Description\r\r# Computation\r```sql\rSELECT 1;\r```\r");
            provider.Add("empty.md", "---\ntype: Note\n---");
            provider.Add("bom.md", "\uFEFF---\ntype: Note\n---\n");
            provider.Add("bad.md", "---\ntype: [\n---\n");
            return provider;
        }

        var directory = Path.Combine(TestPaths.RepoRoot(), path);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            var content = File.ReadAllBytes(file);
            if (ascii && relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                content = System.Text.Encoding.ASCII.GetBytes(System.Text.Encoding.UTF8.GetString(content));
            }

            for (var copy = 0; copy < copies; copy++)
            {
                provider.Add(copies == 1 ? relative : $"copy{copy:D4}/{relative}", content);
            }
        }

        return provider;
    }
}
