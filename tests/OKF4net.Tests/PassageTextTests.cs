// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using OKF4net.Internal;

namespace OKF4net.Tests;

public class PassageTextTests
{
    [Theory]
    [InlineData("a\r\nb\rc", "a\nb\rc")]
    [InlineData("a\U0001F600b", "a\U0001F600b")]
    public void Normalize_replaces_crlf_and_preserves_other_valid_text(string body, string expected)
    {
        Assert.Equal(expected, PassageText.Normalize(body));
    }

    [Fact]
    public void Normalize_replaces_isolated_high_and_low_surrogates()
    {
        Assert.Equal("a\uFFFDb", PassageText.Normalize("a\uD800b"));
        Assert.Equal("a\uFFFDb", PassageText.Normalize("a\uDC00b"));
    }

    [Fact]
    public void Default_measure_counts_code_points()
    {
        Assert.Equal(2, PassageText.CountCodePoints("\U0001F600a"));
    }

    [Theory]
    [InlineData("**A** &amp; B", "a-amp-b")]
    [InlineData("[A](x)", "ax")]
    [InlineData("!!!", "section")]
    [InlineData("#", "section")]
    [InlineData("a#b", "ab")]
    [InlineData("Été 2026", "été-2026")]
    [InlineData("Ωmega", "ωmega")]
    [InlineData("Ωmega İstanbul", "ωmega-istanbul")]
    public void Slug_filters_full_unicode_lowercase_from_the_raw_heading(string heading, string expected)
    {
        Assert.Equal(expected, PassageText.Slug(heading));
    }

    [Fact]
    public void Slug_keeps_at_most_sixty_four_code_points()
    {
        Assert.Equal(new string('a', 64), PassageText.Slug(new string('a', 100)));
        Assert.Equal(new string('a', 63) + "\U00020000", PassageText.Slug(new string('a', 63) + "\U00020000b"));
    }

    [Fact]
    public void Slug_can_keep_text_past_the_display_limit()
    {
        Assert.Equal("abc", PassageText.Slug(new string('!', 199) + "abc"));
    }

    [Fact]
    public void Slug_uses_the_entire_heading_to_determine_final_sigma()
    {
        Assert.Equal(new string('a', 63) + "σ", PassageText.Slug(new string('a', 63) + "ΣA"));
    }

    [Fact]
    public void Slug_never_includes_id_separators()
    {
        var random = new Random(282);
        for (var sample = 0; sample < 1000; sample++)
        {
            var chars = new char[random.Next(80)];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)random.Next(char.MaxValue + 1);
            }

            Assert.DoesNotContain(PassageText.Slug(".~/#" + new string(chars)), c => c is '.' or '~' or '/' or '#');
        }
    }

    [Fact]
    public void Header_joins_and_truncates_its_elements()
    {
        Assert.Equal("Orders > Schema > Partitioning", PassageText.Header("Orders", ["Schema", "Partitioning"]));
        Assert.Equal("T", PassageText.Header("T", []));
        Assert.Equal("T > " + new string('h', 199) + "\u2026", PassageText.Header("T", [new string('h', 300)]));
    }

    [Fact]
    public void Embed_text_and_hash_use_the_prefix_with_its_blank_line()
    {
        const string expected = "T\n\nx";
        Assert.Equal("T\n\n", PassageText.Prefix("T"));
        Assert.Equal(expected, PassageText.EmbedText("T", "x"));
        Assert.Equal("sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(expected))),
            PassageText.EmbedHash(expected));
    }
}
