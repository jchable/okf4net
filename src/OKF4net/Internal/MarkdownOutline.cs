// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>Headings and fenced code blocks in Markdown source order within each list.</summary>
internal sealed class MarkdownOutline(
    IReadOnlyList<OutlineHeading> headings, IReadOnlyList<OutlineFence> fences,
    IReadOnlyList<OutlineEntry>? entries = null, bool containerLimitReached = false)
{
    /// <summary>Headings in document order.</summary>
    public IReadOnlyList<OutlineHeading> Headings { get; } = headings;

    /// <summary>Fenced code blocks in document order.</summary>
    public IReadOnlyList<OutlineFence> Fences { get; } = fences;

    /// <summary>Whether the block pass encountered a container beyond its supported depth.</summary>
    internal bool ContainerLimitReached { get; } = containerLimitReached;

    /// <summary>Source ranges of top-level paragraphs and list items, when requested.</summary>
    internal IReadOnlyList<OutlineEntry> Entries { get; } = entries ?? [];
}

/// <summary>A heading's line is its one-based first source line. Each enclosing quote or list item adds one to the depth.</summary>
internal sealed record OutlineHeading(int Level, bool IsAtx, int ContainerDepth, string VisibleText, int Line)
{
    /// <summary>For the prose outline, the source text without the heading delimiters.</summary>
    internal string SourceText { get; init; } = string.Empty;
}

/// <summary>A fence's line is its one-based opening line. Content uses CommonMark's LF-terminated code lines.</summary>
internal sealed record OutlineFence(string Info, string Content, int ContainerDepth, int Line);

/// <summary>One-based first line, source offsets after any list marker, and the item's continuation indent in columns.</summary>
internal readonly record struct OutlineEntry(int Line, int Start, int End, int ListIndent = 0);
