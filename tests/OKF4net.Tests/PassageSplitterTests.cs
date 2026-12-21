// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net.Tests;

public class PassageSplitterTests
{
    [Fact]
    public void Sections_partition_all_sample_and_fixture_concepts()
    {
        var root = TestPaths.RepoRoot();
        var directories = Directory.EnumerateDirectories(Path.Combine(root, "bundles"))
            .Concat(Directory.EnumerateDirectories(Path.Combine(root, "tests", "fixtures"))
                .Where(path => Path.GetFileName(path) != "golden"));
        foreach (var directory in directories)
        {
            foreach (var concept in Bundle.Load(directory).Concepts)
            {
                var body = concept.Document.Body;
                var sections = PassageSplitter.Split(body, concept.Document.Frontmatter.Title ?? concept.Id.ToString());
                Assert.Equal(PassageText.Normalize(body), string.Concat(sections.Select(section => section.Text)));
            }
        }
    }

    [Theory]
    [InlineData("a\nb\n")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    public void Sections_preserve_final_terminators_and_lone_cr(string body)
    {
        AssertSections(body, ([], body));
    }

    [Fact]
    public void Sections_replace_an_isolated_surrogate()
    {
        AssertSections("a\uD800b", ([], "a\uFFFDb"));
    }

    [Fact]
    public void Lone_cr_uses_the_outline_line_boundaries_and_stays_in_the_text()
    {
        AssertSections("preamble\r# A\rbody\r# B\rtail", ([], "preamble\r"), (["A"], "# A\rbody\r"), (["B"], "# B\rtail"));
    }

    [Fact]
    public void Crlf_and_lf_have_the_same_sections()
    {
        const string lf = "preamble\n\n# A\none\n## B\ntwo\n";
        (string[] Headings, string Text)[] expected = [([], "preamble\n\n"), (["A"], "# A\none\n"), (["A", "B"], "## B\ntwo\n")];
        AssertSections(lf, expected);
        AssertSections(lf.Replace("\n", "\r\n", StringComparison.Ordinal), expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("  ")]
    [InlineData("   ")]
    public void Top_level_atx_cuts_at_up_to_three_spaces(string indent)
    {
        var body = indent + "# A\nx\n";
        AssertSections(body, ([], ""), (["A"], body));
    }

    [Theory]
    [InlineData("    # A\nx\n")]
    [InlineData("#x\nx\n")]
    [InlineData("> # A\n> x\n")]
    [InlineData("- # A\n  x\n")]
    [InlineData("<pre>\n# A\n\nx\n</pre>\n")]
    [InlineData("~~~\n# A\nx\n")]
    [InlineData("~~~\n~~~\u00A0\n# A\nx\n~~~\n")]
    [InlineData("Title\n===\nx\n")]
    [InlineData("```\n    ```\n# H\nx\n")]
    public void Non_atx_or_non_top_level_lines_do_not_split(string body)
    {
        AssertSections(body, ([], body));
    }

    [Theory]
    [InlineData("\u00A0")]
    [InlineData("\u3000")]
    public void Type_seven_html_hides_headings_until_a_blank_line(string trailingWhitespace)
    {
        // The passage splitter follows the shared outline.
        var preamble = "<span>" + trailingWhitespace + "\n# Hidden\nx\n\n";
        const string section = "# H\nbody\n";
        AssertSections(preamble + section, ([], preamble), (["H"], section));
    }

    [Theory]
    [InlineData("    ```\n")]
    [InlineData("```a`b\n")]
    [InlineData("- ~~~\n  # hidden\n\n  ~~~\n")]
    public void Only_real_fences_hide_headings(string preamble)
    {
        const string section = "# H\nx\n";
        AssertSections(preamble + section, ([], preamble), (["H"], section));
    }

    [Fact]
    public void Empty_atx_heading_is_a_cut()
    {
        AssertSections("#\nx\n", ([], ""), ([""], "#\nx\n"));
    }

    [Fact]
    public void Closing_run_after_tab_is_not_heading_content()
    {
        AssertSections("# A\t##\t\nx\n", ([], ""), (["A"], "# A\t##\t\nx\n"));
    }

    [Fact]
    public void A_level_jump_adds_one_heading_and_a_shallower_heading_pops()
    {
        const string body = "# A\none\n### C\ntwo\n## B\nthree\n# Z\nfour";
        AssertSections(body, ([], ""), (["A"], "# A\none\n"), (["A", "C"], "### C\ntwo\n"),
            (["A", "B"], "## B\nthree\n"), (["Z"], "# Z\nfour"));
    }

    [Theory]
    [InlineData("**A** &amp; B")]
    [InlineData("[A](x)")]
    public void Heading_content_includes_inline_markdown(string heading)
    {
        var body = "# " + heading + "\nx\n";
        AssertSections(body, ([], ""), ([heading], body));
    }

    [Fact]
    public void Heading_content_is_full_length()
    {
        var heading = new string('A', 300);
        var body = "# " + heading + "\nx";
        AssertSections(body, ([], ""), ([heading], body));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_budget_is_rejected(int maxSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PassageSplitter.Split("x", "T", new PassageBudget(maxSize)));
    }

    [Fact]
    public void A_section_at_the_budget_keeps_part_zero()
    {
        var section = Assert.Single(PassageSplitter.Split("ab", "T", new PassageBudget(5)));
        Assert.Equal(("ab", 0, false), (section.Text, section.Part, section.Oversize));
    }

    [Fact]
    public void Budget_includes_both_prefix_newlines()
    {
        AssertPieces("a\n\nb", 5, ("a\n\n", 1, true), ("b", 2, false));
    }

    [Theory]
    [InlineData("\U0001F600")]
    [InlineData("\U00020000")]
    public void Budget_counts_points_instead_of_utf16_units(string scalar)
    {
        var body = string.Concat(Enumerable.Repeat(scalar, 10));
        AssertPieces(body, 13, (body, 0, false));
    }

    [Theory]
    [InlineData("    a\n\n    b\n")]
    [InlineData("~~~\na\n\nb\n~~~\n")]
    [InlineData("<pre>\na\n\nb\n</pre>\n")]
    public void Atomic_blocks_keep_their_internal_blank_lines(string block)
    {
        AssertPieces(block + "\nx", 7, (block + "\n", 1, true), ("x", 2, false));
    }

    [Fact]
    public void Leading_blank_lines_stay_with_the_first_content_block()
    {
        AssertPieces("\n\nfirst\n\nsecond", 12, ("\n\nfirst\n\n", 1, false), ("second", 2, false));
    }

    [Fact]
    public void The_heading_and_its_blank_lines_stay_with_the_first_content_block()
    {
        const string body = "# A\n\nfirst\n\nsecond";
        var sections = PassageSplitter.Split(body, "T", new PassageBudget(19));
        Assert.Equal([("", 0, false), ("# A\n\nfirst\n\n", 1, false), ("second", 2, false)],
            sections.Select(section => (section.Text, section.Part, section.Oversize)));
        Assert.Empty(sections[0].Headings);
        Assert.All(sections.Skip(1), section => Assert.Equal(["A"], section.Headings));
        Assert.Equal(body, string.Concat(sections.Select(section => section.Text)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t\n")]
    public void An_oversized_preamble_without_content_keeps_part_zero(string body)
    {
        AssertPieces(body, 1, (body, 0, true));
    }

    [Fact]
    public void An_oversized_heading_without_content_keeps_part_zero()
    {
        AssertPieces("# A\n \n", 1, ("", 0, true), ("# A\n \n", 0, true));
    }

    [Fact]
    public void Measure_receives_the_complete_text_then_prefix_blocks_and_groups()
    {
        var calls = new List<string>();
        int Measure(string text)
        {
            calls.Add(text);
            return text.Length;
        }

        const string body = "a\n\nb\n\nc";
        var sections = PassageSplitter.Split(body, "T", new PassageBudget(7, Measure));
        Assert.Equal([("a\n\n", 1, false), ("b\n\nc", 2, false)],
            sections.Select(section => (section.Text, section.Part, section.Oversize)));
        Assert.Equal(["T\n\na\n\nb\n\nc", "T\n\n", "a\n\n", "b\n\n", "c", "T\n\na\n\n", "T\n\nb\n\nc"], calls);
        Assert.Equal(body, string.Concat(sections.Select(section => section.Text)));
    }

    [Fact]
    public void Non_additive_measure_splits_an_odd_group_at_its_floor_midpoint()
    {
        var calls = new List<string>();
        int Measure(string text)
        {
            calls.Add(text);
            return text.Count(c => c is >= 'a' and <= 'e') > 1 ? 10 : 1;
        }

        const string body = "a\n\nb\n\nc\n\nd\n\ne";
        var sections = PassageSplitter.Split(body, "T", new PassageBudget(6, Measure));
        Assert.Equal([("a\n\n", 1, false), ("b\n\n", 2, false), ("c\n\n", 3, false), ("d\n\n", 4, false), ("e", 5, false)],
            sections.Select(section => (section.Text, section.Part, section.Oversize)));
        Assert.Equal(
            ["T\n\na\n\nb\n\nc\n\nd\n\ne", "T\n\n", "a\n\n", "b\n\n", "c\n\n", "d\n\n", "e",
                "T\n\na\n\nb\n\nc\n\nd\n\ne", "T\n\na\n\nb\n\n", "T\n\na\n\n", "T\n\nb\n\n",
                "T\n\nc\n\nd\n\ne", "T\n\nc\n\n", "T\n\nd\n\ne", "T\n\nd\n\n", "T\n\ne"],
            calls);
        Assert.Equal(body, string.Concat(sections.Select(section => section.Text)));
    }

    private static void AssertSections(string body, params (string[] Headings, string Text)[] expected)
    {
        var sections = PassageSplitter.Split(body, "T");
        Assert.Equal(expected.Length, sections.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Headings, sections[i].Headings);
            Assert.Equal(expected[i].Text, sections[i].Text);
            Assert.Equal(0, sections[i].Part);
            Assert.False(sections[i].Oversize);
        }

        Assert.Equal(PassageText.Normalize(body), string.Concat(sections.Select(section => section.Text)));
    }

    private static void AssertPieces(string body, int maxSize, params (string Text, int Part, bool Oversize)[] expected)
    {
        var sections = PassageSplitter.Split(body, "T", new PassageBudget(maxSize));
        Assert.Equal(expected, sections.Select(section => (section.Text, section.Part, section.Oversize)));
        Assert.Equal(body, string.Concat(sections.Select(section => section.Text)));
    }
}
