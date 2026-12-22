// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net.Tests;

public class PassageSplitterHostileTests
{
    [Theory]
    [InlineData(1000)]
    [InlineData(100000)]
    public void Many_headings_stay_within_the_work_bound(int count)
    {
        var body = string.Concat(Enumerable.Range(0, count).Select(i => $"# H{i}\nx\n"));
        var sections = AssertBoundedWork(body, "T", new PassageBudget(10));
        Assert.Equal(count + 1, sections.Count);
    }

    [Fact]
    public void Many_identical_siblings_stay_within_the_work_bound()
    {
        var body = string.Concat(Enumerable.Repeat("# A\nx\n", 10000));
        var sections = AssertBoundedWork(body, "T", new PassageBudget(10));
        Assert.Equal(10001, sections.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void A_long_line_is_a_single_block(int mebibytes)
    {
        var body = new string('x', mebibytes * 1024 * 1024);
        var section = Assert.Single(AssertBoundedWork(body, "T", new PassageBudget(20)));
        Assert.Equal((1, true), (section.Part, section.Oversize));
    }

    [Fact]
    public void A_long_ancestor_heading_does_not_multiply_the_measurement_size()
    {
        var parent = new string('H', 1024 * 1024);
        var body = "# " + parent + "\nx\n" + string.Concat(Enumerable.Repeat("## A\nx\n", 10000));
        var sections = AssertBoundedWork(body, "T", new PassageBudget(220));
        Assert.Equal(10002, sections.Count);
        Assert.All(sections.Skip(2), section =>
        {
            Assert.Equal(parent.Length, section.Headings[0].Length);
            Assert.True(PassageText.CountCodePoints(PassageText.Prefix(PassageText.Header("T", section.Headings))) <= 1420);
        });
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(10000)]
    public void Greedy_grouping_does_not_remeasure_growing_groups(int count)
    {
        var body = string.Concat(Enumerable.Repeat("x\n\n", count));
        var sections = AssertBoundedWork(body, "T", new PassageBudget(3 * count / 2 + 3));
        Assert.Equal(2, sections.Count);
        Assert.All(sections, section =>
        {
            Assert.False(section.Oversize);
            Assert.Equal(3 * count / 2, section.Text.Length);
        });
    }

    [Theory]
    [InlineData(65)]
    [InlineData(1025)]
    public void Non_additive_measure_can_bisect_every_group_to_singletons(int count)
    {
        var body = string.Concat(Enumerable.Repeat("x\n\n", count));
        var maxSize = count + 1;
        int Measure(string text) => text.Contains("x\n\nx", StringComparison.Ordinal) ? maxSize + 1 : 1;

        var sections = AssertBoundedWork(body, "T", new PassageBudget(maxSize, Measure));
        Assert.Equal(count, sections.Count);
        Assert.Equal(Enumerable.Range(1, count), sections.Select(section => section.Part));
        Assert.All(sections, section =>
        {
            Assert.False(section.Oversize);
            Assert.Equal("x\n\n", section.Text);
        });
    }

    [Fact]
    public void Closed_and_unclosed_fences_do_not_split_at_their_internal_blanks()
    {
        var blocks = string.Concat(Enumerable.Repeat("~~~\na\n\nb\n~~~\n\n```\nc\n\nd\n```\n\n", 2000));
        const string unclosed = "~~~\na\n\nb\n\n# Hidden\n";
        var sections = AssertBoundedWork(blocks + unclosed, "T", new PassageBudget(8));
        Assert.Equal(4001, sections.Count);
        Assert.Equal(unclosed, sections[^1].Text);
        Assert.All(sections, section => Assert.True(section.Oversize));
    }

    [Fact]
    public void Control_bidi_and_surrogate_characters_in_titles_keep_work_bounded()
    {
        const string unusual = "\u0000\u001F\u0085\u009F\u202E\u2066\uD800";
        var title = string.Concat(Enumerable.Repeat(unusual, 1024));
        var sections = AssertBoundedWork("# " + unusual + "\nx\n\nb\n", title, new PassageBudget(12));
        Assert.Contains("\uFFFD", sections[1].Headings[0], StringComparison.Ordinal);
    }

    private static IReadOnlyList<PassageSection> AssertBoundedWork(string body, string title, PassageBudget budget)
    {
        var work = new PassageWork();
        var sections = PassageSplitter.Split(body, title, budget, work);
        var normalized = PassageText.Normalize(body);
        Assert.Equal(normalized, string.Concat(sections.Select(section => section.Text)));

        var lineCount = TextLines.SplitSpans(normalized).Count;
        Assert.InRange(work.VisitedLines, lineCount, 2L * lineCount);

        var inputSize = (long)PassageText.CountCodePoints(normalized);
        var foldedTitle = PassageText.FoldHeaderTitle(title);
        var outputSize = sections.Sum(section =>
            (long)PassageText.CountCodePoints(PassageText.EmbedText(PassageText.Header(foldedTitle, section.Headings), section.Text)));
        var maximum = budget.Measure is null
            ? 2 * inputSize + 3 * outputSize
            : 4 * (inputSize + outputSize) * (1 + Math.Log2(Math.Max(1, lineCount)));
        Assert.True(work.MeasuredCodePoints > 0 && work.MeasuredCodePoints <= maximum,
            $"Measured {work.MeasuredCodePoints} code points, expected at most {maximum}.");
        return sections;
    }
}
