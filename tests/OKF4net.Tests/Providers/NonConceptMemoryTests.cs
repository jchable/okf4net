// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Providers;

namespace OKF4net.Tests.Providers;

/// <summary>Lot 3 §8.5: classification storage counts in both the estimate and ceiling.</summary>
public class NonConceptMemoryTests
{
    [Theory]
    [InlineData("plain", 1)]
    [InlineData("plain", 4)]
    [InlineData("no-type", 1)]
    [InlineData("no-type", 4)]
    [InlineData("not-utf8", 1)]
    [InlineData("not-utf8", 4)]
    public async Task Classification_cost_can_cross_the_ceiling(string kind, int degree)
    {
        var provider = new InMemoryBundleProvider();
        byte[] bytes = kind switch
        {
            "plain" => "Read me."u8.ToArray(),
            "no-type" => "---\ntype: null\n---\n"u8.ToArray(),
            _ => [0xff],
        };
        provider.Add("a.md", bytes);
        var lowerBound = SnapshotMemory.OfObject(bytes.Length) + SnapshotMemory.OfName(BundleKey.Parse("a.md"), provider.Location)
            + SnapshotMemory.OfListing(provider.Enumerate(null, BundleLimits.Default).ToArray(), 1);
        var options = new BundleLoadOptions { Limits = BundleLimits.Default with { MaxConcurrentRequests = degree } };
        var bundle = await Bundle.LoadAsync(provider, options);
        Assert.True(bundle.EstimatedMemoryBytes > lowerBound, "the retained classification needs its own charge");
        var failure = await Assert.ThrowsAsync<BundleLoadException>(() => Bundle.LoadAsync(provider,
            options with { MemoryCeilingBytes = lowerBound }).AsTask());
        var ceiling = Assert.IsType<BundleMemoryCeilingExceededException>(failure.InnerException);
        Assert.Equal(bundle.EstimatedMemoryBytes, ceiling.EstimatedBytes);
        Assert.Equal(bundle.EstimatedMemoryBytes, (await Bundle.LoadAsync(provider,
            options with { MemoryCeilingBytes = bundle.EstimatedMemoryBytes })).EstimatedMemoryBytes);
    }
}
