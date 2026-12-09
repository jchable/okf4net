// SPDX-License-Identifier: LGPL-3.0-or-later
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Agents.Internal;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests.Agents;

/// <summary>
/// Ruling R37, review round 3: the stored text of an object that is no concept is shown only within the 4 MiB
/// display limit, and deciding that it is not costs little. Every control character is shown as a six-character
/// escape or more, so building the shown text before comparing its length allocated about 67 bytes per stored
/// byte (8 MiB of NUL bytes: 563 MB; 64 MiB: 4.3 GiB). The length is counted without building the text, stopping
/// past the limit, and the core stops copying an object larger than any text that could fit (its provider may
/// still read it whole: the in-memory one here holds it already). Measured in allocated bytes, never in time;
/// alone, since the count is the whole process's.
/// </summary>
[Collection(nameof(AllocationMeasureCollection))]
public class StoredTextAllocationTests
{
    [Theory]
    [InlineData(8)] // read whole (under three times the limit in bytes), counted only until past the limit
    [InlineData(40)] // larger than any text that could fit: the core's copy stops at three times the limit
    public async Task A_control_filled_file_too_long_to_show_costs_a_bounded_allocation(int mebibytes)
    {
        var bytes = new byte[mebibytes * 1024 * 1024];
        "---\nkeep: SECRET-UNSEEN-VALUE\n"u8.CopyTo(bytes);
        var storage = new InMemoryBundleProvider(canWrite: true).Add("notes/broken.md", bytes);
        var tools = new OkfBundleTools(new BundleHandle(storage));
        _ = await tools.Handle.GetCurrentAsync(CancellationToken.None);
        var read = tools.GetTools().Cast<AIFunction>().Single(f => f.Name == "okf_read_concept");
        var arguments = new AIFunctionArguments { ["conceptId"] = "notes/broken" };

        var before = GC.GetTotalAllocatedBytes(precise: true);
        var shown = (await read.InvokeAsync(arguments))!.ToString()!;
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        Assert.EndsWith($"Its text cannot be shown: it is longer than {YamlEmitter.MaxDisplayChars} characters. It cannot be rewritten through this tool.", shown, StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count);
        Assert.True(allocated < 64L * 1024 * 1024, $"the read of a {mebibytes} MiB control-filled file allocated {allocated:N0} bytes");
    }

    /// <summary>The count and the builder share one classification: they agree on every kind of character, up to the limit.</summary>
    [Fact]
    public void The_shown_length_is_the_length_of_the_shown_text()
    {
        char[] controls = [(char)0x0D, (char)0x0A, 'b', (char)0x0D, 'c', (char)0x00, (char)0x202E, (char)0x200B, (char)0x09, (char)0x2028];
        var text = "a" + new string(controls) + char.ConvertFromUtf32(0xE0041) + char.ConvertFromUtf32(0x1F600) + (char)0x00E9 + (char)0x0A;
        var shown = ModelTextBuilder.ShownStoredText(text);

        Assert.Equal(shown.Length, ModelTextBuilder.ShownStoredTextLength(text, long.MaxValue));
        Assert.Equal(8, ModelTextBuilder.ShownStoredTextLength(new string('\0', 1_000), 5)); // stops at the first character past the bound, one \u{0000}
    }
}

/// <summary>Runs the allocation measures alone: the process-wide count includes every thread's allocations.</summary>
[CollectionDefinition(nameof(AllocationMeasureCollection), DisableParallelization = true)]
public sealed class AllocationMeasureCollection;
