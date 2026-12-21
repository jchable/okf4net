// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net.Tests;

public class BlockStructureTests
{
    [Fact]
    public void Top_level_heading_has_depth_zero()
    {
        var structure = LinkScanner.ExtractOutline("# A\nx\n", includeAtomicBlocks: true);
        var heading = Assert.Single(structure.Headings);
        Assert.Equal((1, 1, 0, true), (heading.Line, heading.Level, heading.ContainerDepth, heading.IsAtx));
    }

    [Fact]
    public void Heading_in_block_quote_has_depth_one()
    {
        var structure = LinkScanner.ExtractOutline("> # A\n", includeAtomicBlocks: true);
        var heading = Assert.Single(structure.Headings);
        Assert.Equal((1, 1, 1, true), (heading.Line, heading.Level, heading.ContainerDepth, heading.IsAtx));
    }

    [Fact]
    public void Heading_in_list_item_has_depth_one()
    {
        var structure = LinkScanner.ExtractOutline("- # A\n", includeAtomicBlocks: true);
        var heading = Assert.Single(structure.Headings);
        Assert.Equal((1, 1, 1, true), (heading.Line, heading.Level, heading.ContainerDepth, heading.IsAtx));
    }

    [Fact]
    public void Fenced_block_spans_its_fences()
    {
        var structure = LinkScanner.ExtractOutline("~~~\n# H\n~~~\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 3, AtomicBlockKind.FencedCode)], structure.AtomicBlocks);
        Assert.Empty(structure.Headings);
    }

    [Fact]
    public void Unclosed_fence_runs_to_end()
    {
        var structure = LinkScanner.ExtractOutline("```\na\n\nb\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 4, AtomicBlockKind.FencedCode)], structure.AtomicBlocks);
    }

    [Fact]
    public void Fence_closed_by_container_exit()
    {
        var structure = LinkScanner.ExtractOutline("- ~~~\n  a\n\n  b\nx\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 4, AtomicBlockKind.FencedCode)], structure.AtomicBlocks);
    }

    [Fact]
    public void Fence_in_list_then_heading()
    {
        var structure = LinkScanner.ExtractOutline("- ~~~\n  x\n# H\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 2, AtomicBlockKind.FencedCode)], structure.AtomicBlocks);
        var heading = Assert.Single(structure.Headings);
        Assert.Equal((3, 1, 0, true), (heading.Line, heading.Level, heading.ContainerDepth, heading.IsAtx));
    }

    [Fact]
    public void Indented_code_keeps_inner_blank_not_trailing()
    {
        var structure = LinkScanner.ExtractOutline("    a\n\n    b\n\np\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 3, AtomicBlockKind.IndentedCode)], structure.AtomicBlocks);
    }

    [Fact]
    public void Indented_code_at_end_excludes_trailing_blanks()
    {
        var structure = LinkScanner.ExtractOutline("    a\n\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 1, AtomicBlockKind.IndentedCode)], structure.AtomicBlocks);
    }

    [Fact]
    public void Two_list_items_give_two_indented_blocks()
    {
        var structure = LinkScanner.ExtractOutline("-     a\n\n-     b\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 1, AtomicBlockKind.IndentedCode), new OutlineAtomicBlock(3, 3, AtomicBlockKind.IndentedCode)], structure.AtomicBlocks);
    }

    [Fact]
    public void Html_pre_block_ends_at_marker()
    {
        var structure = LinkScanner.ExtractOutline("<pre>\n# H\n\nx\n</pre>\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 5, AtomicBlockKind.Html)], structure.AtomicBlocks);
        Assert.Empty(structure.Headings);
    }

    [Fact]
    public void Html_div_block_ends_before_blank()
    {
        var structure = LinkScanner.ExtractOutline("<div>\na\n\n# H\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 2, AtomicBlockKind.Html)], structure.AtomicBlocks);
        var heading = Assert.Single(structure.Headings);
        Assert.Equal((4, 1, 0, true), (heading.Line, heading.Level, heading.ContainerDepth, heading.IsAtx));
    }

    [Fact]
    public void Html_comment_closed_on_its_line()
    {
        var structure = LinkScanner.ExtractOutline("<!-- x -->\n# H\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 1, AtomicBlockKind.Html)], structure.AtomicBlocks);
        var heading = Assert.Single(structure.Headings);
        Assert.Equal((2, 1, 0, true), (heading.Line, heading.Level, heading.ContainerDepth, heading.IsAtx));
    }

    [Fact]
    public void Html_closed_by_container_exit()
    {
        var structure = LinkScanner.ExtractOutline("> <pre>\n> a\nx\n", includeAtomicBlocks: true);
        Assert.Equal([new OutlineAtomicBlock(1, 2, AtomicBlockKind.Html)], structure.AtomicBlocks);
    }

    [Theory]
    [InlineData("# foo ### b", "foo ### b")]
    [InlineData("# foo \\###", "foo \\###")]
    [InlineData("# foo#", "foo#")]
    [InlineData("# foo\t###\t", "foo")]
    [InlineData("### ###", "")]
    [InlineData("# A  B", "A  B")]
    public void Atx_outline_exposes_source_content(string line, string expected)
    {
        var heading = Assert.Single(LinkScanner.ExtractOutline(line, includeAtomicBlocks: true).Headings);
        Assert.Equal(expected, heading.SourceText);
    }
}
