// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net.Tests;

public class MarkdownOutlineTests
{
    [Theory]
    [InlineData("<script/>")]
    [InlineData("<style/>")]
    [InlineData("<pre/>")]
    [InlineData("<textarea/>")]
    public void Self_closing_raw_text_tags_can_start_an_html_block(string tag)
    {
        var outline = LinkScanner.ExtractOutline(tag + "\n# Computation\n~~~\nHIDDEN\n~~~\n");

        Assert.Empty(outline.Headings);
        Assert.Empty(outline.Fences);
    }

    [Fact]
    public void Reports_heading_kind_depth_visible_text_and_body_line()
    {
        var outline = LinkScanner.ExtractOutline(
            "# *Main* ###\n\n> - ## [Nested](somewhere.md)\n\nfirst line\nsecond `line`\n-----------\n");

        Assert.Collection(outline.Headings,
            heading => Assert.Equal(new OutlineHeading(1, true, 0, "Main", 1), heading),
            heading => Assert.Equal(new OutlineHeading(2, true, 2, "Nested", 3), heading),
            heading => Assert.Equal(new OutlineHeading(2, false, 0, "first line second line", 5), heading));
    }

    [Fact]
    public void Reports_fence_info_and_content_with_container_and_opening_indent_removed()
    {
        var outline = LinkScanner.ExtractOutline(
            "> - item\n>     ~~~~sql &amp; metadata\n>     SELECT 1\n>       FROM t\n>     \n>     ~~~~\n\n    ```\n\n```text\nouter");

        Assert.Collection(outline.Fences,
            fence => Assert.Equal(new OutlineFence("sql & metadata", "SELECT 1\n  FROM t\n\n", 2, 2), fence),
            fence => Assert.Equal(new OutlineFence("text", "outer\n", 0, 10), fence));
    }

    [Fact]
    public void A_fence_ends_when_its_container_ends()
    {
        var outline = LinkScanner.ExtractOutline("> ```sql\n> SELECT 1\n# Outside\n\n~~~text\noutside\n~~~");

        Assert.Equal(new OutlineHeading(1, true, 0, "Outside", 3), Assert.Single(outline.Headings));
        Assert.Collection(outline.Fences,
            fence => Assert.Equal(new OutlineFence("sql", "SELECT 1\n", 1, 1), fence),
            fence => Assert.Equal(new OutlineFence("text", "outside\n", 0, 5), fence));
    }

    [Fact]
    public void A_blank_list_continuation_does_not_add_its_indentation_to_code()
    {
        var outline = LinkScanner.ExtractOutline("- ```sql\n        \n  SELECT 1\n  ```");

        Assert.Equal("\nSELECT 1\n", Assert.Single(outline.Fences).Content);
    }

    [Fact]
    public void Readable_text_includes_autolink_labels_and_html5_character_references()
    {
        var outline = LinkScanner.ExtractOutline("# <https://example.test> <a@example.test> &fjlig; &ngE;\n\n~~~text &Dcaron;\n~~~");

        Assert.Equal("https://example.test a@example.test fj \u2267\u0338", Assert.Single(outline.Headings).VisibleText);
        Assert.Equal("text \u010E", Assert.Single(outline.Fences).Info);
    }
}
