// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// Design §6.4, point 1: the emitter quotes a text the YAML 1.2 reader would not
/// read back as the same text, and also one a YAML 1.1 reader would read as a
/// boolean, an integer or a float (plan decision 3: PyYAML's implicit resolvers,
/// plus <c>y</c>, <c>Y</c>, <c>n</c>, <c>N</c>). Dates and ordinary text stay plain.
/// Quoted text escapes every character YAML 1.2 does not allow raw in a stream.
/// </summary>
public class YamlEmitterQuotingTests
{
    private static string EmitValue(string s)
    {
        var map = new YamlMapping();
        map.Insert("k", new YamlString(s));
        return YamlEmitter.Emit(map);
    }

    [Theory]
    [InlineData("y")]
    [InlineData("Y")]
    [InlineData("n")]
    [InlineData("N")]
    [InlineData("yes")]
    [InlineData("No")]
    [InlineData("ON")]
    [InlineData("off")]
    [InlineData("0b101")]
    [InlineData("1_000")]
    [InlineData("1:30")]
    [InlineData("190:20:30")]
    [InlineData("1_0.5")]
    public void A_yaml_1_1_look_alike_is_quoted(string s)
    {
        var text = EmitValue(s);
        Assert.Equal("k: \"" + s + "\"\n", text);
        Assert.Equal(s, YamlValue.Parse(text).AsMapping()!.Get("k")!.AsString());
    }

    [Theory]
    [InlineData("2026-07-02")]
    [InlineData("2026-07-02T00:00:00Z")]
    [InlineData("1.2.3")]
    [InlineData("n/a")]
    [InlineData("yes please")]
    [InlineData("N1")]
    [InlineData("process:nightly")]
    public void Ordinary_text_stays_plain(string s)
    {
        Assert.Equal("k: " + s + "\n", EmitValue(s));
    }

    [Theory]
    [InlineData("007")]
    [InlineData("0x1F")]
    [InlineData("1e3")]
    [InlineData(".5")]
    [InlineData("TRUE")]
    [InlineData("~")]
    public void A_core_schema_look_alike_is_quoted(string s)
    {
        Assert.Equal("k: \"" + s + "\"\n", EmitValue(s));
    }

    /// <summary>
    /// The look-alike is quoted as a key too: a YAML 1.1 reader would read the key
    /// <c>yes</c> as the boolean true.
    /// </summary>
    [Fact]
    public void A_look_alike_key_is_quoted()
    {
        var map = new YamlMapping();
        map.Insert("yes", new YamlString("v"));
        var text = YamlEmitter.Emit(map);
        Assert.Equal("\"yes\": v\n", text);
        Assert.Equal(map, YamlValue.Parse(text));
    }

    /// <summary>
    /// The predicate, row by row of the PyYAML resolvers it mirrors (each
    /// alternative, and the near misses that must stay plain).
    /// </summary>
    [Theory]
    // bool
    [InlineData("yes", true)]
    [InlineData("Yes", true)]
    [InlineData("YES", true)]
    [InlineData("no", true)]
    [InlineData("NO", true)]
    [InlineData("on", true)]
    [InlineData("On", true)]
    [InlineData("Off", true)]
    [InlineData("OFF", true)]
    [InlineData("true", true)]
    [InlineData("False", true)]
    [InlineData("yEs", false)]
    [InlineData("oN", false)]
    [InlineData("nO", false)]
    [InlineData("o", false)]
    [InlineData("t", false)]
    [InlineData("", false)]
    // int: binary, octal, decimal, hexadecimal, sexagesimal
    [InlineData("0b1_0", true)]
    [InlineData("-0b1", true)]
    [InlineData("0b", false)]
    [InlineData("0b102", false)]
    [InlineData("017", true)]
    [InlineData("0_", true)]
    [InlineData("+0", true)]
    [InlineData("08", false)]
    [InlineData("1__", true)]
    [InlineData("-12_3", true)]
    [InlineData("0x_", true)]
    [InlineData("0xFG", false)]
    [InlineData("+1:59", true)]
    [InlineData("1:5", true)]
    [InlineData("1:60", false)]
    [InlineData("1:123", false)]
    [InlineData("0:30", false)]
    [InlineData("1:", false)]
    [InlineData("1::30", false)]
    // float
    [InlineData("1.", true)]
    [InlineData("1_0.", true)]
    [InlineData("-1.5e+3", true)]
    [InlineData("1.5e3", false)]
    [InlineData("1.5e+", false)]
    [InlineData(".5_", true)]
    [InlineData(".5e-1", true)]
    [InlineData("-.5", false)]
    [InlineData("._5", false)]
    [InlineData("0:30.5", true)]
    [InlineData("1:30.", true)]
    [InlineData("1:30.5x", false)]
    [InlineData(".inf", true)]
    [InlineData("-.Inf", true)]
    [InlineData("+.INF", true)]
    [InlineData(".iNf", false)]
    [InlineData(".NaN", true)]
    [InlineData("-.nan", false)]
    [InlineData("1.2.3", false)]
    [InlineData("1e3", false)]
    [InlineData("2026-07-02", false)]
    [InlineData("1_000x", false)]
    public void The_look_alike_predicate_follows_the_pyyaml_resolvers(string s, bool lookAlike)
    {
        Assert.Equal(lookAlike, YamlEmitter.IsYaml11LookAlike(s));
    }

    /// <summary>
    /// Inside double quotes the emitter escapes every character YAML 1.2 does not
    /// allow raw in a stream (YAML 1.2.2 rule 1, <c>c-printable</c>): DEL, the C1
    /// controls (NEL included, which a YAML 1.1 reader would fold into a space),
    /// U+FFFE and U+FFFF. A raw one makes libyaml and PyYAML refuse the file.
    /// </summary>
    [Theory]
    [InlineData((char)0x7F, "\\u007f")]
    [InlineData((char)0x80, "\\u0080")]
    [InlineData((char)0x85, "\\u0085")]
    [InlineData((char)0x9F, "\\u009f")]
    [InlineData((char)0xFFFE, "\\ufffe")]
    [InlineData((char)0xFFFF, "\\uffff")]
    public void A_character_yaml_does_not_allow_raw_is_escaped_inside_quotes(char c, string escape)
    {
        var s = "\"a" + c + "b";
        var text = EmitValue(s);
        Assert.Equal("k: \"\\\"a" + escape + "b\"\n", text);
        Assert.DoesNotContain(c, text);
        Assert.Equal(s, YamlValue.Parse(text).AsMapping()!.Get("k")!.AsString());
    }

    /// <summary>
    /// A lone surrogate has no YAML form: YAML text is a sequence of Unicode
    /// scalar values, and <c>\uD800</c> does not name one. The emitter writes it
    /// raw, as it always has, and the reader refuses the text; on disk the
    /// writer's UTF-8 encoder turns it into U+FFFD. This pins that known gap so a
    /// ruling that changes it is visible.
    /// </summary>
    [Fact]
    public void A_lone_surrogate_is_written_raw_and_does_not_read_back()
    {
        var text = EmitValue("a\uD800b");
        Assert.Contains('\uD800', text);
        Assert.Throws<YamlParseException>(() => YamlValue.Parse(text));
    }
}
