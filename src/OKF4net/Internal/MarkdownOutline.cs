// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>Headings and fenced code blocks in Markdown source order within each list.</summary>
internal sealed class MarkdownOutline(
    IReadOnlyList<OutlineHeading> headings, IReadOnlyList<OutlineFence> fences)
{
    /// <summary>Headings in document order.</summary>
    public IReadOnlyList<OutlineHeading> Headings { get; } = headings;

    /// <summary>Fenced code blocks in document order.</summary>
    public IReadOnlyList<OutlineFence> Fences { get; } = fences;
}

/// <summary>A heading's line is its one-based first source line. Each enclosing quote or list item adds one to the depth.</summary>
internal sealed record OutlineHeading(int Level, bool IsAtx, int ContainerDepth, string VisibleText, int Line);

/// <summary>A fence's line is its one-based opening line. Content uses CommonMark's LF-terminated code lines.</summary>
internal sealed record OutlineFence(string Info, string Content, int ContainerDepth, int Line);
