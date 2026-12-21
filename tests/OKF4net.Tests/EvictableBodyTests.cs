// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

public class EvictableBodyTests
{
    internal static BundleLoadOptions Options(long? cacheBytes = 0) => new()
    {
        MemoryCeilingBytes = 1_000_000,
        BodyOptions = new BundleBodyOptions { Storage = BundleBodyStorageMode.Evictable, MaxCacheBytes = cacheBytes },
    };

    [Fact]
    public async Task Equality_uses_key_value_and_version_across_images_and_never_fetches()
    {
        const string text = "---\ntype: Note\n---\n\nbody";
        var provider = new InMemoryBundleProvider().Add("a.md", text).Add("b.md", text);
        var cold = await Bundle.LoadAsync(provider, Options());
        var warm = await Bundle.LoadAsync(provider, Options(null));
        provider.ClearCalls();
        var first = cold.Concepts[0].Document;
        var same = warm.Concepts[0].Document;
        Assert.Equal(first, same);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(first, warm.Concepts[1].Document);
        Assert.Empty(provider.Calls);
        var materialized = await first.MaterializeAsync();
        Assert.Equal(OkfDocument.Parse(text), materialized);
        Assert.NotEqual(first, materialized);
    }

    [Fact]
    public async Task Evictable_load_requires_a_ceiling_and_refuses_sync_access_even_when_warm()
    {
        var provider = new InMemoryBundleProvider().Add("a.md", "---\ntype: Note\n---\n\nbody");
        var options = new BundleLoadOptions
        {
            BodyOptions = new BundleBodyOptions { Storage = BundleBodyStorageMode.Evictable },
        };
        Assert.Throws<ArgumentException>(() => new BundleHandle(provider, options));
        Assert.Empty(provider.Calls);

        var bundle = await Bundle.LoadAsync(provider, options with { MemoryCeilingBytes = 1_000_000 });
        var document = Assert.Single(bundle.Concepts).Document;
        var error = Assert.Throws<InvalidOperationException>(() => document.Body);
        Assert.Equal("The concept body is not resident. Use GetBodyAsync.", error.Message);
        Assert.False(document.TryGetBody(out var body));
        Assert.Null(body);
        provider.ClearCalls();
        Assert.Equal("body", await document.GetBodyAsync());
        Assert.Equal("body", (await document.MaterializeAsync()).Body);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public async Task Zero_cache_reads_at_the_loaded_version_and_remembers_mismatches()
    {
        var provider = new InMemoryBundleProvider().Add("a.md", "---\r\ntype: Note\r\n---\r\n\r\nold\r\n");
        var bundle = await Bundle.LoadAsync(provider, Options());
        var document = Assert.Single(bundle.Concepts).Document;
        var estimate = bundle.EstimatedMemoryBytes;
        provider.ClearCalls();
        Assert.Equal("old", await document.GetBodyAsync());
        Assert.Equal("old", await document.GetBodyAsync());
        Assert.Equal(2, provider.Calls.Count);
        Assert.Equal(estimate, bundle.EstimatedMemoryBytes);

        provider.Add("a.md", "---\r\ntype: Note\r\n---\r\n\r\nnew\r\n");
        var mismatch = await Assert.ThrowsAsync<BundleVersionMismatchException>(async () => await document.GetBodyAsync());
        Assert.Equal("The object changed since the bundle was loaded. Refresh required.", mismatch.Message);
        provider.ClearCalls();
        await Assert.ThrowsAsync<BundleVersionMismatchException>(async () => await document.GetBodyAsync());
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public async Task A_returned_version_different_from_expected_is_rejected()
    {
        var provider = new InMemoryBundleProvider().Add("a.md", "---\ntype: Note\n---\n\nold");
        var decorator = new GatedProvider(provider);
        decorator.Gate.SetResult();
        var image = await Bundle.LoadAsync(decorator, Options());
        var expected = image.ObjectVersions[BundleKey.Parse("a.md")];
        decorator.PinnedRead = (key, version, ct) =>
        {
            Assert.Equal(expected, version);
            return provider.ReadAsync(key, null, ct);
        };

        provider.Add("a.md", "---\ntype: Note\n---\n\nnew");
        await Assert.ThrowsAsync<BundleVersionMismatchException>(async () => await image.Concepts[0].Document.GetBodyAsync());
    }

    [Fact]
    public async Task The_core_trusts_the_provider_to_report_the_version_of_the_bytes_it_delivers()
    {
        var storage = new InMemoryBundleProvider().Add("a.md", "---\ntype: Note\n---\n\nold");
        var provider = new GatedProvider(storage);
        provider.Gate.SetResult();
        var image = await Bundle.LoadAsync(provider, Options());
        storage.Add("a.md", "---\ntype: Note\n---\n\nnew");
        provider.PinnedRead = async (key, expected, ct) =>
        {
            var actual = await storage.ReadAsync(key, null, ct);
            return new BundleObject(actual.Content, expected, actual.Length);
        };

        Assert.Equal("new", await image.Concepts[0].Document.GetBodyAsync());
    }

    [Fact]
    public async Task Filesystem_same_size_and_timestamp_edit_and_disappearance_are_mismatches()
    {
        using var dir = new TempDir();
        dir.Write("a.md", "---\ntype: Note\n---\n\nold");
        dir.Write("b.md", "---\ntype: Note\n---\n\nold");
        var image = await Bundle.LoadAsync(new FileSystemBundleProvider(dir.Path), Options());
        var path = Path.Combine(dir.Path, "a.md");
        var mtime = File.GetLastWriteTimeUtc(path);
        dir.Write("a.md", "---\ntype: Note\n---\n\nnew");
        File.SetLastWriteTimeUtc(path, mtime);
        File.Delete(Path.Combine(dir.Path, "b.md"));
        foreach (var concept in image.Concepts)
        {
            await Assert.ThrowsAsync<BundleVersionMismatchException>(async () => await concept.Document.GetBodyAsync());
        }
    }

    [Fact]
    public async Task Matching_provider_token_still_requires_bounded_strict_utf8_and_failed_reads_can_retry()
    {
        var provider = new InMemoryBundleProvider().Add("a.md", "---\ntype: Note\n---\n\nbody");
        var decorator = new GatedProvider(provider);
        decorator.Gate.SetResult();
        var image = await Bundle.LoadAsync(decorator, Options() with
        {
            Limits = BundleLimits.Default with { MaxObjectBytes = 128 },
        });
        var document = image.Concepts[0].Document;
        decorator.PinnedRead = (_, version, _) => ValueTask.FromResult(new BundleObject(new MemoryStream([0xff]), version, null));
        await Assert.ThrowsAsync<System.Text.DecoderFallbackException>(async () => await document.GetBodyAsync());
        decorator.PinnedRead = (_, version, _) => ValueTask.FromResult(new BundleObject(new MemoryStream(new byte[129]), version, null));
        await Assert.ThrowsAsync<BundleObjectTooLargeException>(async () => await document.GetBodyAsync());
        var failed = await ConceptSearch.SearchAsync(image, "body");
        Assert.Empty(failed.Hits);
        Assert.Equal(ConceptBodySearchIssueKind.Unavailable, Assert.Single(failed.Coverage.Issues).Kind);
        decorator.PinnedRead = null;
        var first = await document.GetBodyAsync();
        Assert.NotSame(first, await document.GetBodyAsync());
        Assert.Equal("body", first);
    }

    [Fact]
    public async Task Admission_and_promotion_follow_concept_order_and_the_byte_limit()
    {
        var provider = new InMemoryBundleProvider()
            .Add("a.md", "---\ntype: Note\n---\n\na")
            .Add("b.md", "---\ntype: Note\n---\n\nb")
            .Add("c.md", "---\ntype: Note\n---\n\nc")
            .Add("d.md", "---\ntype: Note\n---\n\n" + new string('d', 200));
        var bundle = await Bundle.LoadAsync(provider, Options(80));
        var skeleton = (await Bundle.LoadAsync(provider, Options())).EstimatedMemoryBytes;
        Assert.Equal(skeleton + 80, bundle.EstimatedMemoryBytes);
        var a = bundle.Concepts[0].Document;
        var b = bundle.Concepts[1].Document;
        var c = bundle.Concepts[2].Document;
        var d = bundle.Concepts[3].Document;
        provider.ClearCalls();
        Assert.Equal("b", await b.GetBodyAsync());
        Assert.Equal("a", await a.GetBodyAsync());
        Assert.Equal(200, (await d.GetBodyAsync()).Length);
        Assert.Equal("b", await b.GetBodyAsync());
        Assert.Equal("c", await c.GetBodyAsync());
        Assert.Equal(200, (await d.GetBodyAsync()).Length);
        Assert.Equal(["read a.md", "read d.md", "read c.md", "read d.md"], provider.Calls);
        Assert.Equal(skeleton + 80, bundle.EstimatedMemoryBytes);
    }

    [Fact]
    public async Task Eviction_fits_the_residual_ceiling_and_refuses_an_oversized_skeleton()
    {
        var storage = new InMemoryBundleProvider()
            .Add("a.md", "---\ntype: Note\n---\n\n" + new string('a', 100_000))
            .Add("b.md", "---\ntype: Note\n---\n\n" + new string('b', 60_000))
            .Add("c.md", "---\ntype: Note\n---\n\n" + new string('c', 35_000));
        var skeleton = (await Bundle.LoadAsync(storage, Options())).EstimatedMemoryBytes;
        var limit = skeleton + 100_032;
        var image = await Bundle.LoadAsync(storage, Options(long.MaxValue) with { MemoryCeilingBytes = limit });
        Assert.Equal(skeleton + 95_064, image.EstimatedMemoryBytes);
        Assert.Equal(100_000, (await image.Concepts[0].Document.GetBodyAsync()).Length);
        Assert.Equal(limit, image.EstimatedMemoryBytes);
        Assert.Equal(35_000, (await image.Concepts[2].Document.GetBodyAsync()).Length);
        Assert.Equal(skeleton + 35_032, image.EstimatedMemoryBytes);
        var compactFailure = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(storage, CompactBodyTests.Compact with { MemoryCeilingBytes = limit }));
        Assert.IsType<BundleMemoryCeilingExceededException>(compactFailure.InnerException);
        var skeletonFailure = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(storage, Options() with { MemoryCeilingBytes = skeleton - 1 }));
        Assert.IsType<BundleMemoryCeilingExceededException>(skeletonFailure.InnerException);
    }

    [Fact]
    public async Task Exact_search_uses_each_eligible_body_and_returns_typed_failure()
    {
        var provider = new InMemoryBundleProvider()
            .Add("a.md", "---\ntype: Note\ntags: [sales]\n---\n\nrevenue")
            .Add("b.md", "---\ntype: Note\ntags: [sales]\ntitle: Revenue\n---\n\nunrelated")
            .Add("c.md", "---\ntype: Note\n---\n\nrevenue");
        var bundle = await Bundle.LoadAsync(provider, Options());
        provider.ClearCalls();
        var result = await ConceptSearch.SearchAsync(bundle, "rev rev", "sales", includeExcerpts: true);
        Assert.True(result.Coverage.UsesEvictableBodies);
        Assert.Equal(0, result.Coverage.ScoredWithoutBody);
        Assert.Equal([(ConceptId.Parse("b"), 6), (ConceptId.Parse("a"), 2)], result.Hits.Select(hit => (hit.Match.Concept.Id, hit.Match.Score)));
        Assert.Equal("revenue", result.Hits[1].Excerpt);
        Assert.Equal(["read a.md", "read b.md"], provider.Calls);
        var error = Assert.Throws<InvalidOperationException>(() => ConceptSearch.Search(bundle.Concepts, " "));
        Assert.Contains("SearchAsync", error.Message);

        provider.Add("b.md", "---\ntype: Note\ntags: [sales]\n---\n\nrevised");
        var failed = await ConceptSearch.SearchAsync(bundle, "rev", "sales");
        Assert.Empty(failed.Hits);
        Assert.Equal(new ConceptBodySearchIssue(ConceptId.Parse("b"), ConceptBodySearchIssueKind.RefreshNeeded), Assert.Single(failed.Coverage.Issues));
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(4, 3)]
    public async Task Exact_search_reads_a_bounded_window_and_ranks_like_the_sequential_scan(int candidates, int window)
    {
        var storage = new InMemoryBundleProvider();
        var keys = Enumerable.Range(0, candidates).Select(i => BundleKey.Parse($"note-{i}.md")).ToArray();
        for (var i = 0; i < keys.Length; i++)
        {
            storage.Add(keys[i].ToString(), $"---\ntype: Note\n---\n\n{(i % 2 == 0 ? "needle" : "needle and pin")}");
        }

        var provider = new GatedProvider(storage);
        provider.Gate.SetResult();
        var sequential = await Bundle.LoadAsync(storage, Options() with
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = 1 },
        });
        var expected = await ConceptSearch.SearchAsync(sequential, "needle pin", includeExcerpts: true);
        var image = await Bundle.LoadAsync(provider, Options() with
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = window },
        });
        var gates = keys.ToDictionary(key => key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var initial = provider.Calls;
        var active = 0;
        var concurrency = new System.Collections.Concurrent.ConcurrentQueue<int>();
        provider.PinnedRead = async (key, version, ct) =>
        {
            concurrency.Enqueue(Interlocked.Increment(ref active));
            try
            {
                await gates[key].Task;
                return await storage.ReadAsync(key, version, ct);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        };

        var scan = ConceptSearch.SearchAsync(image, "needle pin", includeExcerpts: true).AsTask();
        try
        {
            Assert.Equal(Math.Min(window, candidates), provider.Calls - initial);
            Assert.False(scan.IsCompleted);
        }
        finally
        {
            foreach (var key in keys.Reverse())
            {
                gates[key].SetResult();
            }
        }

        var actual = await scan;
        Assert.Equal(Math.Min(window, candidates), concurrency.Max());
        Assert.Equal(candidates, provider.Calls - initial);
        Assert.Equal(expected.Hits.Select(Projection), actual.Hits.Select(Projection));

        static (ConceptId, int, string?) Projection(ConceptSearchHit hit) =>
            (hit.Match.Concept.Id, hit.Match.Score, hit.Excerpt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exact_search_stops_at_the_first_required_failure_or_cancellation_without_waiting_for_other_flights(bool cancel)
    {
        const string text = "---\ntype: Note\n---\n\nneedle";
        var storage = new InMemoryBundleProvider().Add("a.md", text).Add("b.md", text).Add("c.md", text).Add("d.md", text);
        var provider = new GatedProvider(storage);
        provider.Gate.SetResult();
        var sequential = await Bundle.LoadAsync(provider, Options() with
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = 1 },
        });
        var image = await Bundle.LoadAsync(provider, Options() with
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = 3 },
        });
        provider.PinnedRead = (key, _, _) => key.ToString() == "a.md"
            ? throw new IOException("first")
            : throw new InvalidOperationException("unexpected read");
        var expected = await ConceptSearch.SearchAsync(sequential, "needle");
        Assert.Equal(new ConceptBodySearchIssue(ConceptId.Parse("a"), ConceptBodySearchIssueKind.Unavailable), Assert.Single(expected.Coverage.Issues));

        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.PinnedRead = async (key, version, ct) =>
        {
            if (key.ToString() == "a.md")
            {
                await first.Task;
                throw new IOException("first");
            }

            if (key.ToString() == "b.md")
            {
                throw BundleVersionMismatchException.ForLoadedVersion(key);
            }

            await third.Task;
            return await storage.ReadAsync(key, version, ct);
        };
        var timeout = TimeSpan.FromSeconds(10);
        using var cts = new CancellationTokenSource();
        var initial = provider.Calls;
        var scan = ConceptSearch.SearchAsync(image, "needle", ct: cts.Token).AsTask();
        try
        {
            Assert.Equal(3, provider.Calls - initial);
            var shared = image.Get(ConceptId.Parse("c"))!.Document.GetBodyAsync().AsTask();
            Assert.False(scan.IsCompleted);
            if (cancel)
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.WaitAsync(timeout));
            }
            else
            {
                first.SetResult();
                var failure = await scan.WaitAsync(timeout);
                Assert.Empty(failure.Hits);
                Assert.Equal(expected.Coverage.Issues, failure.Coverage.Issues);
            }

            Assert.False(shared.IsCompleted);
            third.SetResult();
            Assert.Equal("needle", await shared.WaitAsync(timeout));
            Assert.Equal(3, provider.Calls - initial);
        }
        finally
        {
            first.TrySetResult();
            third.TrySetResult();
        }
    }
}
