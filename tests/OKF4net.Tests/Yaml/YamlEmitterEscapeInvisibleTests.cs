// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// <see cref="YamlEmitter.EmitEscapingInvisible"/> (#256): the reader-facing
/// emit behind <c>okf_read_concept</c>'s frontmatter block. A key or value
/// holding an invisible, bidi, separator or control character is quoted, never
/// plain, with that character escaped; the round trip stays exact; and
/// <see cref="YamlEmitter.Emit"/>, what is written to disk, is unchanged.
/// </summary>
public class YamlEmitterEscapeInvisibleTests
{
    public static TheoryData<string, char> Categories() => new()
    {
        // Copilot review of #270: a NUL written literally is refused by okf_write_concept, so the shown YAML must escape it.
        { "C0 NUL", '\u0000' },
        { "C0 VT", '\u000B' },
        { "C0 FF", '\u000C' },
        { "C0 SOH", '\u0001' },
        { "C1 first", '\u0080' },
        { "C1 NEL", '\u0085' },
        { "C1 last", '\u009F' },
        { "soft hyphen", (char)0x00AD },
        { "bidi ALM", (char)0x061C },
        { "bidi LRM", (char)0x200E },
        { "bidi RLM", (char)0x200F },
        { "bidi LRE", (char)0x202A },
        { "bidi RLO", (char)0x202E },
        { "bidi LRI", (char)0x2066 },
        { "bidi PDI", (char)0x2069 },
        { "zero-width space", (char)0x200B },
        { "ZWNJ", (char)0x200C },
        { "ZWJ", (char)0x200D },
        { "word joiner", (char)0x2060 },
        { "invisible plus", (char)0x2064 },
        { "BOM", (char)0xFEFF },
        { "Mongolian vowel separator", (char)0x180E },
        { "line separator", (char)0x2028 },
        { "paragraph separator", (char)0x2029 },
    };

    [Theory]
    [MemberData(nameof(Categories))]
    public void A_key_or_value_holding_the_character_is_quoted_with_it_escaped(string category, char c)
    {
        Assert.True(YamlEmitter.IsInvisibleOrBreaking(c), category);
        var map = new YamlMapping();
        map.Insert("plain", new YamlString("a" + c + "b"));
        map.Insert("k" + c, new YamlString("v"));
        map.Insert("list", new YamlSequence([new YamlString(c + "lead"), new YamlString("trail" + c)]));

        var shown = YamlEmitter.EmitEscapingInvisible(map);

        Assert.DoesNotContain(c, shown);
        Assert.DoesNotContain(shown, ch => ch != '\n' && YamlEmitter.IsInvisibleOrBreaking(ch));
        Assert.Contains("plain: \"a", shown, StringComparison.Ordinal);
        Assert.Contains("\"k", shown, StringComparison.Ordinal);
        Assert.True(map.Equals(YamlValue.Parse(shown)), category + ":\n" + shown);
    }

    [Fact]
    public void Every_character_the_predicate_accepts_round_trips_escaped()
    {
        for (var code = 0; code <= 0xFFFF; code++)
        {
            var c = (char)code;
            if (char.IsSurrogate(c) || !YamlEmitter.IsInvisibleOrBreaking(c))
            {
                continue;
            }

            var map = new YamlMapping();
            map.Insert("v", new YamlString("x" + c + "y"));
            var shown = YamlEmitter.EmitEscapingInvisible(map);
            Assert.DoesNotContain(shown, ch => ch != '\n' && YamlEmitter.IsInvisibleOrBreaking(ch));
            Assert.True(map.Equals(YamlValue.Parse(shown)), "U+" + code.ToString("X4", CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData((char)0x0020)]
    [InlineData((char)0x007F)]
    [InlineData((char)0x00A0)]
    [InlineData((char)0x200A)]
    [InlineData((char)0x2065)]
    [InlineData((char)0x206A)]
    [InlineData((char)0x00E9)]
    public void Neighbouring_characters_are_not_escaped(char c)
    {
        Assert.False(YamlEmitter.IsInvisibleOrBreaking(c));
    }

    [Theory]
    [MemberData(nameof(Categories))]
    public void What_is_written_to_disk_is_unchanged(string category, char c)
    {
        var map = new YamlMapping();
        map.Insert("v", new YamlString("a" + c + "b"));

        // Outside C0 (whose handling on disk is whatever it always was), each of
        // these characters stays raw on disk: the option is for shown text only.
        // It stays a plain scalar unless YAML 1.2 forbids it there: a C1 control
        // other than NEL, and the BOM, are not printable outside quotes (YAML
        // 1.2.2 rules 1 and 27), so the reader would refuse the plain form and
        // the emitter double-quotes it (design §6.4, point 1; porting rule (v)):
        // the BOM raw, a C1 control as a \u00XX escape, since YAML 1.2 does not
        // allow it raw even inside quotes (rule 1) and libyaml and PyYAML refuse it
        // there (task 7, porting rule (v)).
        var disk = YamlEmitter.Emit(map);
        if (c >= ' ')
        {
            var inQuotes = c is >= (char)0x80 and <= (char)0x9F ? "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture) : c.ToString();
            var plain = c is not ((>= '\u0080' and <= '\u009F' and not '\u0085') or '\uFEFF');
            Assert.Equal(plain ? "v: a" + c + "b\n" : "v: \"a" + inQuotes + "b\"\n", disk);
        }

        Assert.True(map.Equals(YamlValue.Parse(disk)), category);
    }

    /// <summary>
    /// Ruling R32: a tag character U+E0000–U+E007F (a surrogate pair, invisible, read by a model as the ASCII it
    /// mirrors) is written as a <c>\UXXXXXXXX</c> escape in a double-quoted key or value, never raw, and the text
    /// reads back equal.
    /// </summary>
    [Fact]
    public void Every_astral_tag_character_is_quoted_and_escaped()
    {
        for (var code = 0xE0000; code <= 0xE007F; code++)
        {
            var tag = char.ConvertFromUtf32(code);
            var map = new YamlMapping();
            map.Insert("v", new YamlString("a" + tag + "b"));
            map.Insert("k" + tag, new YamlString(tag));
            map.Insert("list", new YamlSequence([new YamlString(tag + tag)]));

            var shown = YamlEmitter.EmitEscapingInvisible(map);

            var escape = "\\U" + code.ToString("X8", CultureInfo.InvariantCulture);
            Assert.DoesNotContain(tag, shown, StringComparison.Ordinal);
            Assert.DoesNotContain(shown, char.IsSurrogate);
            Assert.Contains("v: \"a" + escape + "b\"", shown, StringComparison.Ordinal);
            Assert.Contains("\"k" + escape + "\": \"" + escape + "\"", shown, StringComparison.Ordinal);
            Assert.Contains("- \"" + escape + escape + "\"", shown, StringComparison.Ordinal);
            Assert.True(map.Equals(YamlValue.Parse(shown)), "U+" + code.ToString("X5", CultureInfo.InvariantCulture) + ":\n" + shown);
        }
    }

    /// <summary>
    /// Only the tag block is escaped: other astral characters (an emoji, the first and last code points around
    /// the block) and a lone surrogate the emitter has no escape for keep their form, and the disk emit leaves
    /// a tag character raw (the option is for shown text only).
    /// </summary>
    [Fact]
    public void Other_astral_characters_and_the_disk_emit_are_unchanged()
    {
        foreach (var code in new[] { 0x1F600, 0xDFFFF, 0xE0080, 0x10FFFF })
        {
            var other = char.ConvertFromUtf32(code);
            var map = new YamlMapping();
            map.Insert("v", new YamlString("a" + other + "b"));

            Assert.Equal(YamlEmitter.Emit(map), YamlEmitter.EmitEscapingInvisible(map));
        }

        var tag = char.ConvertFromUtf32(0xE0041); // TAG LATIN CAPITAL LETTER A
        var disk = new YamlMapping();
        disk.Insert("v", new YamlString("a" + tag + "b"));
        Assert.Equal("v: a" + tag + "b\n", YamlEmitter.Emit(disk));
    }
}
