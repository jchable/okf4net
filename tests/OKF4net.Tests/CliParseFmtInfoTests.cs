// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Cli;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// #173: the arms of <c>okf parse</c>, <c>fmt</c>, <c>info</c> and <c>index</c> no other test ran --
/// the refusals above all, since what <c>fmt -w</c> does to a file it cannot handle is the part that
/// can cost somebody their content.
/// </summary>
public class CliParseFmtInfoTests
{
    private static (int Code, string Out, string Err) Run(params string[] args) => TestPaths.Run(args);

    [Fact]
    public void Parse_lists_the_links_and_the_citations_of_a_document()
    {
        using var tmp = new TempDir();
        var file = tmp.Write(
            "doc.md",
            "---\ntype: Note\n---\nSee [orders](tables/orders.md).\n\n# Citations\n\n[1] https://example.com/a\n");

        var result = Run("parse", file);

        Assert.Equal(0, result.Code);
        Assert.Contains("\nlinks (", result.Out, StringComparison.Ordinal);
        Assert.Contains("orders -> tables/orders.md", result.Out, StringComparison.Ordinal);
        Assert.Contains("\ncitations (1):\n", result.Out, StringComparison.Ordinal);
        Assert.Contains("  [1] ", result.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_exits_one_on_a_document_with_no_type_and_still_prints_it()
    {
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", "---\ntitle: Untyped\n---\nBody.\n");

        var result = Run("parse", file);

        Assert.Equal(1, result.Code);
        Assert.Contains("has non-empty `type`: false\n", result.Out, StringComparison.Ordinal);
        Assert.Contains("frontmatter (1 key(s)):\n", result.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("parse")]
    [InlineData("fmt")]
    [InlineData("fmt", "-w")]
    public void A_document_that_does_not_parse_is_refused_and_left_as_it_is(string verb, string? flag = null)
    {
        using var tmp = new TempDir();
        const string Unterminated = "---\ntype: Note\nno closing fence\n";
        var file = tmp.Write("doc.md", Unterminated);

        var result = flag is null ? Run(verb, file) : Run(verb, flag, file);

        Assert.Equal(1, result.Code);
        Assert.StartsWith("error: ", result.Err, StringComparison.Ordinal);
        Assert.Equal(string.Empty, result.Out);
        Assert.Equal(Unterminated, File.ReadAllText(file));
    }

    [Theory]
    [InlineData("parse")]
    [InlineData("fmt")]
    [InlineData("fmt", "-w")]
    public void A_file_that_is_not_utf8_is_refused_and_its_bytes_are_not_rewritten(string verb, string? flag = null)
    {
        // A decoder that substitutes U+FFFD would let `fmt -w` write the substitutions back.
        using var tmp = new TempDir();
        var file = Path.Combine(tmp.Path, "doc.md");
        byte[] latin1 = [.. "---\ntype: Note\n---\ncaf"u8, 0xE9, (byte)'\n'];
        File.WriteAllBytes(file, latin1);

        var result = flag is null ? Run(verb, file) : Run(verb, flag, file);

        Assert.Equal(1, result.Code);
        Assert.Contains("stream did not contain valid UTF-8", result.Err, StringComparison.Ordinal);
        Assert.Equal(latin1, File.ReadAllBytes(file));
    }

    [SkippableFact]
    public void Fmt_write_over_a_read_only_file_is_an_error_and_not_a_crash()
    {
        using var tmp = new TempDir();
        const string Unformatted = "---\ntype:    Note\n---\nBody.\n";
        var file = tmp.Write("doc.md", Unformatted);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            Skip.If(CanOpenForWriting(file), "this user writes through the read-only attribute (running as root).");

            var result = Run("fmt", "-w", file);

            Assert.Equal(1, result.Code);
            Assert.StartsWith("error: ", result.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("formatted ", result.Out, StringComparison.Ordinal);
            Assert.Equal(Unformatted, File.ReadAllText(file));
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Info_prints_okf_version_only_when_the_bundle_declares_one()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nBody.\n");

        var without = Run("info", tmp.Path);
        tmp.Write("index.md", "---\nokf_version: \"0.2\"\n---\n# Index\n");
        var with = Run("info", tmp.Path);

        Assert.Equal(0, without.Code);
        Assert.DoesNotContain("okf_version", without.Out, StringComparison.Ordinal);
        Assert.Equal(0, with.Code);
        Assert.Contains("\nokf_version: 0.2\n", with.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Index_over_an_empty_bundle_says_it_wrote_nothing()
    {
        using var tmp = new TempDir();

        var result = Run("index", tmp.Path);

        Assert.Equal(0, result.Code);
        Assert.Equal("no index files written (empty bundle?)\n", result.Out);
        Assert.Empty(Directory.EnumerateFileSystemEntries(tmp.Path));
    }

    /// <summary>
    /// Final review: when the only index is a root <c>index.md</c> left as it is because its line 1
    /// only looks like a fence, <c>okf index</c> says so and names the cause on one line, never
    /// the file's content, rather than suggesting an empty bundle; the exit code is unchanged.
    /// </summary>
    [Theory]
    [InlineData("--- \n", "has spaces or tabs after `---`")]
    [InlineData("  ---\n", "is not at column 0")]
    [InlineData("﻿---\n", "starts with a byte-order mark")]
    public void Index_that_leaves_a_root_whose_line_1_only_looks_like_a_fence_says_why_it_wrote_nothing(string firstLine, string cause)
    {
        using var tmp = new TempDir();
        var root = firstLine + "okf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var rootPath = tmp.Write("index.md", root);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n");

        var result = Run("index", tmp.Path);

        Assert.Equal(0, result.Code);
        Assert.Equal($"no index files written: the existing index.md was left as it is: line 1 {cause}, so it opens no frontmatter; fix line 1 first\n", result.Out);
        Assert.DoesNotContain("okf_version", result.Out, StringComparison.Ordinal);
        // The bytes, a leading byte-order mark included (ReadAllText drops one).
        Assert.Equal(new System.Text.UTF8Encoding(false).GetBytes(root), File.ReadAllBytes(rootPath));
    }

    /// <summary>Ruling R33: a <c>---</c> after a blank line is reported the same way, naming its line.</summary>
    [Fact]
    public void Index_that_leaves_a_root_whose_first_non_blank_line_only_looks_like_a_fence_says_why()
    {
        using var tmp = new TempDir();
        const string Root = "\n---\nokf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var rootPath = tmp.Write("index.md", Root);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n");

        var result = Run("index", tmp.Path);

        Assert.Equal(0, result.Code);
        Assert.Equal("no index files written: the existing index.md was left as it is: line 2 is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`\n", result.Out);
        Assert.Equal(Root, File.ReadAllText(rootPath));
    }

    /// <summary>Final review (M1): a root the frontmatter edit refuses is left as it is, and <c>okf index</c> says why, naming index.md.</summary>
    [Fact]
    public void Index_that_leaves_a_root_the_edit_refuses_says_why()
    {
        using var tmp = new TempDir();
        const string Root = "---\n%TAG !e! foo\n--- !e!bar\n{okf_version: \"0.3\", extra: 1}\n---\n";
        var rootPath = tmp.Write("index.md", Root);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n");

        var result = Run("index", tmp.Path);

        Assert.Equal(0, result.Code);
        Assert.Equal("no index files written: the existing index.md was left as it is: its frontmatter could not be edited to keep okf_version alone (YamlEmitException)\n", result.Out);
        Assert.Equal(Root, File.ReadAllText(rootPath));
    }

    /// <summary>OKF v0.3 §4 and lot 3 §4.6: a refused root is named even when other indexes are written.</summary>
    [Theory]
    [InlineData("empty", false)]
    [InlineData("empty", true)]
    [InlineData("comments", false)]
    [InlineData("comments", true)]
    [InlineData("yaml", false)]
    [InlineData("yaml", true)]
    [InlineData("utf8", false)]
    [InlineData("utf8", true)]
    [InlineData("locked", false)]
    [InlineData("locked", true)]
    [InlineData("fence", false)]
    [InlineData("fence", true)]
    [InlineData("edit", false)]
    [InlineData("edit", true)]
    public void Index_reports_every_refused_root_also_when_a_subdirectory_is_written(string kind, bool withSubdirectory)
    {
        using var tmp = new TempDir();
        var root = kind switch
        {
            "comments" => "---\n# private comment\n---\n# Old\n",
            "yaml" => "---\nokf_version: [broken\n---\n# Old\n",
            "fence" => "--- \nokf_version: \"0.2\"\n---\n# Old\n",
            "edit" => "---\n%TAG !e! foo\n--- !e!bar\n{okf_version: \"0.3\", extra: 1}\n---\n",
            _ => "---\n---\n# Old\n",
        };
        var rootPath = tmp.Write("index.md", root);
        if (kind == "utf8")
        {
            File.WriteAllBytes(rootPath, [.. "---\nokf_version: "u8, 0xFF, .. "\n---\n# Old\n"u8]);
        }

        var original = File.ReadAllBytes(rootPath);
        const string Concept = "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n";
        tmp.Write("a.md", Concept);
        if (withSubdirectory)
        {
            tmp.Write("sub/b.md", Concept);
        }

        (int Code, string Out, string Err) result;
        using (var locked = kind == "locked" ? new FileStream(rootPath, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            result = Run("index", tmp.Path);
        }

        var reason = kind switch
        {
            "fence" => "the existing index.md was left as it is: line 1 has spaces or tabs after `---`, so it opens no frontmatter; fix line 1 first",
            "edit" => "the existing index.md was left as it is: its frontmatter could not be edited to keep okf_version alone (YamlEmitException)",
            _ => "the existing index.md could not be read or parsed, so it was left as it is",
        };
        var expected = withSubdirectory
            ? $"wrote {Path.Combine(tmp.Path, "sub", "index.md")}\n\n1 index file(s) regenerated.\n{reason}\n"
            : $"no index files written: {reason}\n";
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Err);
        Assert.Equal(expected, result.Out);
        Assert.Equal(original, File.ReadAllBytes(rootPath));
        Assert.Equal(withSubdirectory, File.Exists(Path.Combine(tmp.Path, "sub", "index.md")));
    }

    [Fact]
    public void Fmt_normalises_spelling_and_keeps_values()
    {
        using var tmp = new TempDir();
        const string Original =
            "---\r\n# a comment\r\ntype: Note\r\nratio: 0.30\r\nnothing: .NaN\r\nflag: TRUE\r\ncode: \"007\"\r\n" +
            "a: &x [1]\r\nb: *x\r\nt: !x v\r\n---\r\n\r\nfirst\r\nsecond\r\n";
        const string Formatted =
            "---\ntype: Note\nratio: 0.3\nnothing: .nan\nflag: true\ncode: \"007\"\n" +
            "a:\n  - 1\nb:\n  - 1\nt: !x v\n---\n\nfirst\nsecond\n";
        var file = tmp.Write("doc.md", Original);

        var result = Run("fmt", "-w", file);

        Assert.Equal(0, result.Code);
        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(Formatted, File.ReadAllText(file));
        var before = OkfDocument.Parse(Original);
        var after = OkfDocument.Parse(File.ReadAllText(file));
        Assert.True(YamlValue.EqualsTreatingNaNAsEqual(before.Frontmatter.AsMapping(), after.Frontmatter.AsMapping()));
        Assert.Equal(before.Body, after.Body);
    }

    [Theory]
    [InlineData("a dropped key")]
    [InlineData("a changed value")]
    [InlineData("a changed tag")]
    [InlineData("a changed body")]
    [InlineData("a blank line inside the body gone")]
    [InlineData("a final lone carriage return gone")]
    [InlineData("a text that does not parse")]
    public void Fmt_refuses_to_write_a_changed_value(string damage)
    {
        var body = damage switch
        {
            "a blank line inside the body gone" => "bo\n\ndy",
            "a final lone carriage return gone" => "body\r",
            _ => "body",
        };
        var document = new OkfDocument(OkfDocument.Parse("---\ntype: Note\nt: !x v\n---\n").Frontmatter, body);
        string Serialize(OkfDocument d) => damage switch
        {
            "a dropped key" => "---\ntype: Note\n---\n\nbody\n",
            "a changed value" => "---\ntype: Other\nt: !x v\n---\n\nbody\n",
            "a changed tag" => "---\ntype: Note\nt: v\n---\n\nbody\n",
            "a changed body" => "---\ntype: Note\nt: !x v\n---\n\nbody \n",
            "a blank line inside the body gone" => "---\ntype: Note\nt: !x v\n---\n\nbo\ndy\n",
            "a final lone carriage return gone" => "---\ntype: Note\nt: !x v\n---\n\nbody\n",
            _ => "---\ntype: Note\n",
        };

        var refusal = Assert.Throws<OkfCli.CliOperationException>(() => OkfCli.FormatChecked(document, Serialize));

        Assert.Equal("fmt would change a value; nothing was written", refusal.Message);
    }

    [Fact]
    public void Fmt_accepts_the_text_Serialize_writes_and_returns_it()
    {
        var document = new OkfDocument(OkfDocument.Parse("---\ntype: Note\nn: .nan\n---\n").Frontmatter, "body\n");

        var text = OkfCli.FormatChecked(document, d => d.Serialize());

        Assert.Equal(document.Serialize(), text);
    }

    /// <summary>
    /// Line endings and the line breaks ending the body are spelling, not values (design
    /// §6.6): a difference in those alone is not a refusal.
    /// </summary>
    [Theory]
    // No frontmatter: Parse keeps such a body raw, CRLF included.
    [InlineData("# Index\r\n\r\n- a\r\n", "---\n{}\n---\n\n# Index\r\n\r\n- a\r\n")]
    [InlineData("a\r\n\r\n\r\n", "---\n{}\n---\n\na\r\n\r\n\r\n")]
    // A body ending in two or more blank lines.
    [InlineData("---\ntype: Note\n---\n\nbody\n\n\n", "---\ntype: Note\n---\n\nbody\n\n")]
    [InlineData("---\r\ntype: Note\r\n---\r\n\r\nbody\r\n\r\n\r\n\r\n\r\n", "---\ntype: Note\n---\n\nbody\n\n\n\n")]
    // Fences ending in a lone CR: every line break of the file is one.
    [InlineData("---\rtype: Note\r---\r\rfirst\rsecond\r\r\r", "---\ntype: Note\n---\n\nfirst\nsecond\n\n")]
    public void Fmt_formats_a_file_whose_line_breaks_alone_would_differ(string original, string formatted)
    {
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", original);

        var result = Run("fmt", "-w", file);

        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(0, result.Code);
        Assert.Equal(formatted, File.ReadAllText(file));
    }

    /// <summary>
    /// A first line that only looks like a fence opens no frontmatter, so formatting would put
    /// an empty one in front and turn the author's frontmatter into body text.
    /// </summary>
    [Theory]
    [InlineData("bom", "starts with a byte-order mark")]
    [InlineData("indented", "is not at column 0")]
    [InlineData("bom and indented", "starts with a byte-order mark and is not at column 0")]
    [InlineData("trailing space", "has spaces or tabs after `---`")]
    [InlineData("trailing tab, CRLF", "has spaces or tabs after `---`")]
    [InlineData("bom and trailing space", "starts with a byte-order mark")]
    public void Fmt_refuses_a_file_whose_first_line_only_looks_like_a_fence(string shape, string cause)
    {
        var bom = ((char)0xFEFF).ToString();
        var first = shape switch
        {
            "bom" => bom + "---\n",
            "indented" => "  ---\n",
            "bom and indented" => bom + "  ---\n",
            "trailing space" => "--- \n",
            "trailing tab, CRLF" => "---\t\r\n",
            _ => bom + "--- \n",
        };
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", first + "type: Secret\n---\nBody.\n");
        var before = File.ReadAllBytes(file);

        foreach (var args in new string[][] { ["fmt", file], ["fmt", "-w", file] })
        {
            var result = Run(args);

            Assert.Equal(1, result.Code);
            Assert.Equal(
                $"error: line 1 {cause}, so it opens no frontmatter; fix line 1 first (nothing was written)\n",
                result.Err);
            Assert.Equal(string.Empty, result.Out);
            Assert.Equal(before, File.ReadAllBytes(file));
        }
    }

    /// <summary>
    /// Rulings R34 and R39: the lookalike is the first non-blank line, so a frontmatter demoted by a leading
    /// blank line, by a line holding only a byte-order mark, by a YAML comment after <c>---</c> or
    /// by a non-breaking space is refused too, rather than put under an added <c>{}</c> block: after
    /// blank lines, when a closing fence follows and a line between is shaped like a YAML key.
    /// </summary>
    [Theory]
    [InlineData("blank line", "line 2 is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    [InlineData("lone bom line", "line 2 is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    [InlineData("comment", "line 1 has a comment after `---`, so it opens no frontmatter; fix line 1 first")]
    [InlineData("nbsp", "line 1 has blank characters other than spaces or tabs after `---`, so it opens no frontmatter; fix line 1 first")]
    [InlineData("blank lines and indented, CRLF", "line 3 is not at column 0 and comes after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    public void Fmt_refuses_a_file_whose_first_non_blank_line_only_looks_like_a_fence(string shape, string problem)
    {
        var first = shape switch
        {
            "blank line" => "\n---\n",
            "lone bom line" => (char)0xFEFF + "\n---\n",
            "comment" => "--- # c\n",
            "nbsp" => "---" + (char)0xA0 + "\n",
            _ => "\r\n \t\r\n  ---\r\n",
        };
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", first + "type: Secret\n---\nBody.\n");
        var before = File.ReadAllBytes(file);

        foreach (var args in new string[][] { ["fmt", file], ["fmt", "-w", file] })
        {
            var result = Run(args);

            Assert.Equal(1, result.Code);
            Assert.Equal($"error: {problem} (nothing was written)\n", result.Err);
            Assert.Equal(string.Empty, result.Out);
            Assert.Equal(before, File.ReadAllBytes(file));
        }
    }

    /// <summary>
    /// Ruling R39 (task 20B review): after blank lines, a <c>---</c> is a Markdown thematic break
    /// unless a closing fence follows with a YAML-key-shaped line between. Such files are formatted
    /// like any file without frontmatter, every line of text kept (two horizontal rules around
    /// prose above all, which "removing the lines before it" would have turned into a frontmatter
    /// and lost); an opening never closed, or prose without a key shape between two rules, too.
    /// </summary>
    [Theory]
    [InlineData("\n---\nfoo\n")]
    [InlineData("\n---\n")]
    [InlineData("\t\n---\n\ntext\n")]
    [InlineData("\n\n---\n\ntext\n\n---\n\nmore\n")]
    [InlineData("\n---\ntype: T\n")]
    [InlineData("\n---\nfoo\n---\nbar\n")]
    [InlineData("\n---\n- item: one\n---\n")]
    public void Fmt_formats_markdown_whose_rule_after_blank_lines_opens_no_demoted_frontmatter(string original)
    {
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", original);

        var result = Run("fmt", file);

        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(0, result.Code);
        Assert.Equal("---\n{}\n---\n\n" + original, result.Out);
        Assert.Equal(original, File.ReadAllText(file));
    }

    /// <summary>
    /// Ruling R39: what is still refused after blank lines, a demoted frontmatter: a closing fence
    /// (or a line that only looks like one) with a YAML-key-shaped line between.
    /// </summary>
    [Theory]
    [InlineData("\n---\ntype: T\n---\n", 2)]
    [InlineData("\n\n---\ntitle: T\n\"q\": v\n--- \nBody.\n", 3)]
    [InlineData("\n---\n# comment\nlast key:\n---\n", 2)]
    public void Fmt_refuses_a_frontmatter_demoted_by_blank_lines(string original, int line)
    {
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", original);

        var result = Run("fmt", "-w", file);

        Assert.Equal(1, result.Code);
        Assert.Equal($"error: line {line} is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---` (nothing was written)\n", result.Err);
        Assert.Equal(original, File.ReadAllText(file));
    }

    /// <summary>
    /// Ruling R34: a byte-order mark leading a file without frontmatter is an encoding mark, like
    /// line endings: fmt drops it rather than move it after the added <c>{}</c> block, into the
    /// middle of the file.
    /// </summary>
    [Theory]
    [InlineData]
    [InlineData("-w")]
    public void Fmt_drops_the_byte_order_mark_of_a_file_without_frontmatter(params string[] flags)
    {
        using var tmp = new TempDir();
        var file = tmp.Write("doc.md", (char)0xFEFF + "# Title\n\nText.\n");
        const string Formatted = "---\n{}\n---\n\n# Title\n\nText.\n";

        var result = Run(["fmt", .. flags, file]);

        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(0, result.Code);
        if (flags.Length == 0)
        {
            Assert.Equal(Formatted, result.Out);
        }
        else
        {
            Assert.Equal(new System.Text.UTF8Encoding(false).GetBytes(Formatted), File.ReadAllBytes(file));
        }
    }

    /// <summary>
    /// A document <c>Serialize</c> cannot give back: a lone CR before a CRLF inside an LF body
    /// is a character of the body, and writing it before the body's LF makes a CRLF. Folding
    /// the parsed body's line endings a second time would accept that loss.
    /// </summary>
    [Theory]
    [InlineData]
    [InlineData("-w")]
    public void Fmt_leaves_a_file_it_would_change_untouched(params string[] flags)
    {
        using var tmp = new TempDir();
        const string Original = "---\ntype:    Note\n---\n\nfirst\r\r\nsecond\n";
        var file = tmp.Write("doc.md", Original);

        var result = Run(["fmt", .. flags, file]);

        Assert.Equal(1, result.Code);
        Assert.Equal("error: fmt would change a value; nothing was written\n", result.Err);
        Assert.Equal(string.Empty, result.Out);
        Assert.Equal(Original, File.ReadAllText(file));
    }

    [Fact]
    public void Fmt_help_says_what_is_lost()
    {
        var result = Run("fmt", "--help");

        Assert.Equal(0, result.Code);
        foreach (var lost in new[]
        {
            "comments", "aliases", "line endings", "number spellings", "%YAML and %TAG directives",
            "digits a double cannot hold", "one trailing blank line per run", "an empty {} frontmatter",
            "a leading byte-order mark", "after blank lines",
        })
        {
            Assert.Contains(lost, result.Out, StringComparison.Ordinal);
        }
    }

    private static bool CanOpenForWriting(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Write);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
