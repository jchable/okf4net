// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

public class EvictableValidationTests
{
    [Theory]
    [InlineData("bundles/acme_retail")]
    [InlineData("bundles/ga4")]
    [InlineData("tests/fixtures/okf_v03")]
    [InlineData(null)]
    public async Task Live_validation_matches_the_resident_findings(string? path)
    {
        var provider = CompactBodyTests.Corpus(path);
        var resident = await Bundle.LoadAsync(provider);
        var evictable = await Bundle.LoadAsync(provider, EvictableBodyTests.Options());
        var clock = new FixedClock(new DateOnly(2026, 12, 21));
        var expected = BundleValidator.Validate(resident, clock);
        provider.ClearCalls();
        var actual = await BundleValidator.ValidateAsync(evictable, clock);
        Assert.Equal(expected.Diagnostics.ToArray(), actual.Diagnostics.ToArray());
        foreach (var concept in evictable.Concepts)
        {
            Assert.Single(provider.Calls, call => call == $"read {concept.Key}");
            Assert.Equal(resident.LinksFrom(concept.Id).ToArray(), evictable.LinksFrom(concept.Id).ToArray());
            Assert.Equal(resident.Backlinks(concept.Id).ToArray(), evictable.Backlinks(concept.Id).ToArray());
        }

        Assert.Equal("The concept body is not resident. Use ValidateAsync.",
            Assert.Throws<InvalidOperationException>(() => BundleValidator.Validate(evictable, clock)).Message);
    }

    [Fact]
    public async Task Validation_uses_the_current_clock_and_reads_the_reserved_files_live()
    {
        var storage = new InMemoryBundleProvider()
            .Add("index.md", "# Contents\n")
            .Add("a.md", "---\ntype: Note\nstale_after: 2026-12-20\n---\n\nBody");
        var resident = await Bundle.LoadAsync(storage);
        var evictable = await Bundle.LoadAsync(storage, EvictableBodyTests.Options());
        var earlier = new FixedClock(new DateOnly(2026, 12, 19));
        var later = new FixedClock(new DateOnly(2026, 12, 21));
        var before = await BundleValidator.ValidateAsync(evictable, earlier);
        Assert.DoesNotContain(before.Diagnostics, d => d.Code == DiagnosticCode.ConceptStale);
        storage.Add("index.md", "---\nunterminated");
        var actual = await BundleValidator.ValidateAsync(evictable, later);
        Assert.Contains(actual.Diagnostics, d => d.Code == DiagnosticCode.ConceptStale);
        var indexKey = BundleKey.Parse("index.md");
        Assert.Contains(actual.Diagnostics, d => indexKey.Equals(d.Key));
        Assert.Equal((await BundleValidator.ValidateAsync(resident, later)).Diagnostics.ToArray(), actual.Diagnostics.ToArray());
    }
}
