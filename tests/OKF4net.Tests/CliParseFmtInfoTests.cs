// SPDX-License-Identifier: LGPL-3.0-or-later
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
