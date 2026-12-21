// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net;

/// <summary>Sets the maximum size of a passage's embedding text and how to measure it.</summary>
/// <param name="MaxSize">A positive limit in the unit returned by <paramref name="Measure"/>.</param>
/// <param name="Measure">
/// A pure, non-throwing function that returns a non-negative size, or <see langword="null"/>
/// to count Unicode code points.
/// </param>
public sealed record PassageBudget(int MaxSize, Func<string, int>? Measure = null);

/// <summary>A section or budgeted piece of a normalized Markdown body.</summary>
/// <param name="Headings">The raw ATX contents of the ancestors and the section, empty for the preamble.</param>
/// <param name="Text">The slice of the normalized body.</param>
/// <param name="Part">Zero for a whole section, or the one-based piece number in a split section.</param>
/// <param name="Oversize">Whether the piece exceeds the budget and cannot be split further.</param>
public sealed record PassageSection(IReadOnlyList<string> Headings, string Text, int Part, bool Oversize);

/// <summary>Partitions an OKF v0.3 §4.2 Markdown body at top-level ATX headings and optionally at block boundaries.</summary>
public static class PassageSplitter
{
    /// <summary>Returns the preamble and each section in document order, including empty sections.</summary>
    /// <param name="body">The body. CRLF becomes LF and isolated UTF-16 surrogates become U+FFFD.</param>
    /// <param name="contextTitle">The concept title or id used in the embedding prefix.</param>
    /// <param name="budget">An optional maximum size that includes the embedding prefix.</param>
    /// <returns>Sections whose text concatenates to the normalized body.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The budget maximum is zero or negative.</exception>
    public static IReadOnlyList<PassageSection> Split(string body, string contextTitle, PassageBudget? budget = null) =>
        SplitCore(body, contextTitle, budget, null);

    internal static IReadOnlyList<PassageSection> Split(string body, string contextTitle, PassageBudget? budget, PassageWork work) =>
        SplitCore(body, contextTitle, budget, work);

    private static IReadOnlyList<PassageSection> SplitCore(string body, string contextTitle, PassageBudget? budget, PassageWork? work)
    {
        if (budget is { MaxSize: <= 0 })
        {
            throw new ArgumentOutOfRangeException(nameof(budget), budget.MaxSize, "The maximum passage size must be positive.");
        }

        var normalized = PassageText.Normalize(body);
        var lines = TextLines.SplitSpans(normalized);
        var outline = LinkScanner.ExtractOutline(normalized, includeAtomicBlocks: true);
        var sections = new List<PassageSection>();
        var headingStack = new List<(int Level, string Content)>();
        var nextHeading = 0;
        var nextAtomicBlock = 0;
        var firstLine = 0;
        var foldedTitle = budget is null ? string.Empty : PassageText.FoldHeaderTitle(contextTitle);

        for (var i = 0; i < lines.Count; i++)
        {
            work?.VisitedLines += 1;
            if (nextHeading >= outline.Headings.Count || outline.Headings[nextHeading].Line != i + 1)
            {
                continue;
            }

            var heading = outline.Headings[nextHeading++];
            if (!heading.IsAtx || heading.ContainerDepth != 0)
            {
                continue;
            }

            AddSection(i);
            firstLine = i;
            while (headingStack.Count > 0 && headingStack[^1].Level >= heading.Level)
            {
                headingStack.RemoveAt(headingStack.Count - 1);
            }

            headingStack.Add((heading.Level, heading.SourceText));
        }

        AddSection(lines.Count);
        return sections;

        void AddSection(int endLine)
        {
            var headings = headingStack.Select(heading => heading.Content).ToArray();
            var start = Offset(firstLine);
            var end = Offset(endLine);
            var text = normalized[start..end];
            if (budget is null)
            {
                sections.Add(new PassageSection(headings, text, 0, false));
                return;
            }

            var prefix = PassageText.Prefix(PassageText.Header(foldedTitle, headings));
            if (Measure(prefix + text) <= budget.MaxSize)
            {
                sections.Add(new PassageSection(headings, text, 0, false));
                return;
            }

            var blocks = FindBlocks(firstLine, endLine, headings.Length > 0);
            if (blocks.Count == 0)
            {
                sections.Add(new PassageSection(headings, text, 0, true));
                return;
            }

            var prefixSize = Measure(prefix);
            var blockSizes = new int[blocks.Count];
            for (var i = 0; i < blocks.Count; i++)
            {
                var (from, to) = blocks[i];
                blockSizes[i] = Measure(normalized[from..to]);
            }

            var part = 1;
            var first = 0;
            while (first < blocks.Count)
            {
                var afterLast = first + 1;
                var size = (long)prefixSize + blockSizes[first];
                while (afterLast < blocks.Count && size + blockSizes[afterLast] <= budget.MaxSize)
                {
                    size += blockSizes[afterLast++];
                }

                AddVerifiedGroup(first, afterLast, budget.MaxSize);
                first = afterLast;
            }

            void AddVerifiedGroup(int from, int to, int maxSize)
            {
                var piece = normalized[blocks[from].Start..blocks[to - 1].End];
                var oversize = Measure(prefix + piece) > maxSize;
                if (oversize && to - from > 1)
                {
                    var middle = from + (to - from) / 2;
                    AddVerifiedGroup(from, middle, maxSize);
                    AddVerifiedGroup(middle, to, maxSize);
                    return;
                }

                sections.Add(new PassageSection(headings, piece, part++, oversize));
            }
        }

        // Compute each block once from the lines it spans. Grouping uses its text offsets.
        List<(int Start, int End)> FindBlocks(int startLine, int endLine, bool hasHeading)
        {
            var blocks = new List<(int Start, int End)>();
            var blockStart = startLine;
            var hasContent = false;
            var afterSeparator = false;
            for (var i = startLine; i < endLine; i++)
            {
                work?.VisitedLines += 1;
                if (hasHeading && i == startLine)
                {
                    continue;
                }

                while (nextAtomicBlock < outline.AtomicBlocks.Count && outline.AtomicBlocks[nextAtomicBlock].LastLine <= i)
                {
                    nextAtomicBlock++;
                }

                var insideAtomicBlock = nextAtomicBlock < outline.AtomicBlocks.Count
                    && outline.AtomicBlocks[nextAtomicBlock].FirstLine <= i + 1;
                var line = lines[i];
                if (!insideAtomicBlock && PassageText.IsBlankLine(normalized.AsSpan(line.Start, line.ContentEnd - line.Start)))
                {
                    afterSeparator = hasContent;
                    continue;
                }

                if (afterSeparator)
                {
                    blocks.Add((Offset(blockStart), line.Start));
                    blockStart = i;
                    afterSeparator = false;
                }

                hasContent = true;
            }

            if (hasContent)
            {
                blocks.Add((Offset(blockStart), Offset(endLine)));
            }

            return blocks;
        }

        int Offset(int line) => line < lines.Count ? lines[line].Start : normalized.Length;

        int Measure(string text)
        {
            if (budget?.Measure is { } custom)
            {
                work?.MeasuredCodePoints += PassageText.CountCodePoints(text);
                return custom(text);
            }

            var size = PassageText.CountCodePoints(text);
            work?.MeasuredCodePoints += size;
            return size;
        }
    }
}

internal sealed class PassageWork
{
    public long MeasuredCodePoints;
    public long VisitedLines;
}
