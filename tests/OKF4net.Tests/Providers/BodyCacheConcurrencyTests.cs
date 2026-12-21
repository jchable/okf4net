// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Tests.Providers;

public class BodyCacheConcurrencyTests
{
    [Fact]
    public async Task Cancelling_the_only_queued_waiter_skips_its_provider_read()
    {
        var storage = new InMemoryBundleProvider()
            .Add("a.md", "---\ntype: Note\n---\n\na")
            .Add("b.md", "---\ntype: Note\n---\n\nb")
            .Add("c.md", "---\ntype: Note\n---\n\nc");
        var gated = new GatedProvider(storage);
        gated.Gate.SetResult();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gated.PinnedRead = async (key, version, ct) =>
        {
            if (key.Name == "a.md")
            {
                entered.SetResult();
                await release.Task;
            }

            return await storage.ReadAsync(key, version, ct);
        };
        var image = await Bundle.LoadAsync(gated, EvictableBodyTests.Options() with
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = 1 },
        });
        storage.ClearCalls();
        var first = image.Concepts[0].Document.GetBodyAsync().AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource();
        var abandoned = image.Concepts[1].Document.GetBodyAsync(cancel.Token).AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        var last = image.Concepts[2].Document.GetBodyAsync().AsTask();
        release.SetResult();
        Assert.Equal("a", await first);
        Assert.Equal("c", await last);
        Assert.Equal(["read a.md", "read c.md"], storage.Calls);
    }

    [Fact]
    public async Task Key_flights_share_reads_isolate_failure_and_honor_the_degree_and_waiter_tokens()
    {
        var storage = new InMemoryBundleProvider();
        foreach (var id in new[] { "a", "b", "c" })
        {
            storage.Add(id + ".md", $"---\ntype: Note\n---\n\n{id}");
        }

        var gated = new GatedProvider(storage);
        gated.Gate.SetResult();
        var entered = new Dictionary<string, TaskCompletionSource>
        {
            ["a.md"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["b.md"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["c.md"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var release = entered.ToDictionary(pair => pair.Key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var reads = 0;
        var failA = true;
        gated.PinnedRead = async (key, expected, ct) =>
        {
            Interlocked.Increment(ref reads);
            Assert.False(ct.CanBeCanceled);
            entered[key.ToString()].TrySetResult();
            await release[key.ToString()].Task;
            if (key.Name == "a.md" && failA)
            {
                throw new IOException("transient");
            }

            return await storage.ReadAsync(key, expected, ct);
        };

        var image = await Bundle.LoadAsync(gated, EvictableBodyTests.Options() with
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = 2 },
        });
        var a = image.Concepts[0].Document;
        var b = image.Concepts[1].Document;
        var c = image.Concepts[2].Document;
        var waitA = a.GetBodyAsync().AsTask();
        await entered["a.md"].Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource();
        var cancelled = a.GetBodyAsync(cancel.Token).AsTask();
        var alsoA = a.GetBodyAsync().AsTask();
        var waitB = b.GetBodyAsync().AsTask();
        await entered["b.md"].Task.WaitAsync(TimeSpan.FromSeconds(10));
        var waitC = c.GetBodyAsync().AsTask();
        Assert.False(entered["c.md"].Task.IsCompleted);
        Assert.Equal(2, Volatile.Read(ref reads));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        release["a.md"].SetResult();
        await Assert.ThrowsAsync<IOException>(() => waitA);
        await Assert.ThrowsAsync<IOException>(() => alsoA);
        await entered["c.md"].Task.WaitAsync(TimeSpan.FromSeconds(10));
        release["c.md"].SetResult();
        release["b.md"].SetResult();
        Assert.Equal("b", await waitB);
        Assert.Equal("c", await waitC);
        Assert.Equal(3, Volatile.Read(ref reads));
        failA = false;
        Assert.Equal("a", await a.GetBodyAsync());
        Assert.Equal(4, Volatile.Read(ref reads));
    }
}
