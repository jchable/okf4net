// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using Xunit.Abstractions;

namespace OKF4net.Tests;

[Collection(nameof(Providers.SnapshotMemoryCalibrationCollection))]
public class CompactBodyMeasurements(ITestOutputHelper output)
{
    [SkippableTheory]
    [InlineData("bundles/acme_retail", "rev margin", 200, false)]
    [InlineData("bundles/acme_retail", "rev margin", 200, true)]
    [InlineData("bundles/ga4", "active purchasers", 200, false)]
    [InlineData("tests/fixtures/okf_v02", "legacy daily", 1_000, false)]
    [InlineData("tests/fixtures/okf_v03", "café sales", 500, false)]
    public void Measure_resident_and_compact_search_and_validation(string path, string query, int copies, bool ascii)
    {
        Skip.If(Environment.GetEnvironmentVariable("OKF_MEASURE_COMPACT") != "1", "opt-in performance measurement");

        var provider = CompactBodyTests.Corpus(path, copies, ascii);
        var resident = Bundle.Load(provider);
        var compact = Bundle.Load(provider, CompactBodyTests.Compact);
        var clock = new FixedClock(new DateOnly(2026, 12, 21));

        var search = Measure(
            () => ConceptSearch.Search(resident.Concepts, query),
            () => ConceptSearch.Search(compact.Concepts, query), 30);
        var validation = Measure(
            () => BundleValidator.Validate(resident, clock),
            () => BundleValidator.Validate(compact, clock), 2);

        output.WriteLine($"{path}, ASCII projection: {ascii}, concepts: {resident.Concepts.Count}");
        output.WriteLine("mode | search ms | search B | validate ms | validate B | estimated B");
        Write("resident", search.Resident, validation.Resident, resident.EstimatedMemoryBytes);
        Write("compact", search.Compact, validation.Compact, compact.EstimatedMemoryBytes);
    }

    private void Write(string mode, Reading search, Reading validation, long estimate) =>
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{mode} | {search.Milliseconds:F3} | {search.Bytes} | {validation.Milliseconds:F3} | {validation.Bytes} | {estimate}"));

    private static (Reading Resident, Reading Compact) Measure(Action resident, Action compact, int repetitions)
    {
        // Warm both paths and their pooled buffers before measuring. Alternate which
        // mode runs first and report the median of seven batches.
        Sample(resident, repetitions);
        Sample(compact, repetitions);
        var residentSamples = new Reading[7];
        var compactSamples = new Reading[7];
        for (var i = 0; i < residentSamples.Length; i++)
        {
            if (i % 2 == 0)
            {
                residentSamples[i] = Sample(resident, repetitions);
                compactSamples[i] = Sample(compact, repetitions);
            }
            else
            {
                compactSamples[i] = Sample(compact, repetitions);
                residentSamples[i] = Sample(resident, repetitions);
            }
        }

        return (Median(residentSamples), Median(compactSamples));
    }

    private static Reading Median(Reading[] samples) => new(
        samples.OrderBy(sample => sample.Milliseconds).ElementAt(samples.Length / 2).Milliseconds,
        samples.OrderBy(sample => sample.Bytes).ElementAt(samples.Length / 2).Bytes);

    private static Reading Sample(Action action, int repetitions)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < repetitions; i++)
        {
            action();
        }

        return new Reading(Stopwatch.GetElapsedTime(started).TotalMilliseconds / repetitions,
            (GC.GetAllocatedBytesForCurrentThread() - before) / repetitions);
    }

    private readonly record struct Reading(double Milliseconds, long Bytes);
}
