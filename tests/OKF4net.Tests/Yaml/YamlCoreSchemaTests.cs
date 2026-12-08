// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// The core schema's resolution of plain scalars (design §6.1, the table of YAML 1.2.2 §10.3.2),
/// derived by hand from the specification, edge cases included. Every expectation is written as
/// <c>kind:value</c> (<see cref="Describe"/>).
/// </summary>
public class YamlCoreSchemaTests
{
    public static TheoryData<string, string> Rows => new()
    {
        // null
        { "null", "null" }, { "Null", "null" }, { "NULL", "null" }, { "~", "null" }, { "", "null" },
        { "nULL", "str:nULL" },

        // bool
        { "true", "bool:true" }, { "True", "bool:true" }, { "TRUE", "bool:true" },
        { "false", "bool:false" }, { "False", "bool:false" }, { "FALSE", "bool:false" },
        { "tRUE", "str:tRUE" }, { "yes", "str:yes" }, { "no", "str:no" }, { "on", "str:on" },
        { "off", "str:off" }, { "y", "str:y" }, { "n", "str:n" },

        // int
        { "0", "int:0" }, { "-0", "int:0" }, { "+12", "int:12" }, { "007", "int:7" }, { "-01", "int:-1" },
        { "0o17", "int:15" }, { "0x1F", "int:31" },
        { "9223372036854775807", "int:9223372036854775807" },
        { "-9223372036854775808", "int:-9223372036854775808" },
        { "0x7FFFFFFFFFFFFFFF", "int:9223372036854775807" },
        { "0o8", "str:0o8" }, { "0x", "str:0x" }, { "0o", "str:0o" }, { "1_000", "str:1_000" },
        { "0b101", "str:0b101" }, { "1:30", "str:1:30" }, { "0X1F", "str:0X1F" }, { "-0x1", "str:-0x1" },
        { "+0o7", "str:+0o7" },

        // float
        { "12.", "float:12" }, { ".5", "float:0.5" }, { "1e3", "float:1000" }, { "-2E+05", "float:-200000" },
        { "0.30", "float:0.3" }, { "1e400", "float:inf" }, { "-1e400", "float:-inf" }, { "1e-400", "float:0" },
        { "1e99999999999999999999", "float:inf" }, { "1e-99999999999999999999", "float:0" },
        { "-.5", "float:-0.5" }, { "+1.5e-3", "float:0.0015" }, { "-0.0", "float:-0" },
        { ".inf", "float:inf" }, { ".Inf", "float:inf" }, { ".INF", "float:inf" },
        { "+.Inf", "float:inf" }, { "-.INF", "float:-inf" }, { "-.inf", "float:-inf" },
        { ".nan", "float:nan" }, { ".NaN", "float:nan" }, { ".NAN", "float:nan" },
        { ".iNf", "str:.iNf" }, { ".", "str:." }, { ".e3", "str:.e3" }, { "1.2.3", "str:1.2.3" },
        { "2026-07-02T00:00:00Z", "str:2026-07-02T00:00:00Z" }, { "-.nan", "str:-.nan" },
        { "1e", "str:1e" }, { "1e+", "str:1e+" }, { "e3", "str:e3" }, { "+", "str:+" }, { "-", "str:-" },
        { "1.5x", "str:1.5x" }, { "Infinity", "str:Infinity" }, { "NaN", "str:NaN" },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void A_plain_scalar_resolves_as_the_table_says(string text, string expected) =>
        Assert.Equal(expected, Describe(YamlCoreSchema.ResolvePlain(text, 1)));

    public static TheoryData<string> OutOfRange => new()
    {
        "9223372036854775808", "-9223372036854775809", "0x8000000000000000", "0xFFFFFFFFFFFFFFFF",
        "0o1000000000000000000000", new string('9', 10_000), "-" + new string('1', 10_000),
        "0x" + new string('F', 10_000),
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void An_integer_outside_the_signed_64_bit_range_is_refused(string text)
    {
        var ex = Assert.Throws<YamlParseException>(() => YamlCoreSchema.ResolvePlain(text, 7));
        Assert.Equal(7, ex.Line);
        Assert.Contains("integer out of the signed 64-bit range; quote the value if it is an identifier", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Leading_zeros_do_not_count_against_the_range() =>
        Assert.Equal("int:1", Describe(YamlCoreSchema.ResolvePlain(new string('0', 10_000) + "1", 1)));

    [Theory]
    [MemberData(nameof(Rows))]
    public void Quoted_and_block_scalars_are_text(string text, string expected)
    {
        _ = expected;
        Assert.Equal("str:" + text, Describe(Root("'" + text + "'\n")));
        Assert.Equal("str:" + text, Describe(Root("\"" + text + "\"\n")));
        var block = text.Length == 0 ? "" : text + "\n";
        Assert.Equal("str:" + block, Describe(Root("--- |\n " + text + "\n")));
        Assert.Equal("str:" + block, Describe(Root("--- >\n " + text + "\n")));
    }

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_quoted_integer_outside_the_range_is_text(string text) =>
        Assert.Equal("str:" + text, Describe(Root("\"" + text + "\"\n")));

    private static YamlValue Root(string text) => YamlReader.ReadSingle(text, 0, text.Length).Value;

    /// <summary><c>null</c>, <c>bool:true</c>, <c>int:7</c>, <c>float:0.5</c> (<c>nan</c>, <c>inf</c>, <c>-inf</c>, <c>-0</c>), <c>str:text</c>.</summary>
    internal static string Describe(YamlValue value) => value switch
    {
        YamlNull => "null",
        YamlBool b => b.Value ? "bool:true" : "bool:false",
        YamlInt i => "int:" + i.Value.ToString(CultureInfo.InvariantCulture),
        YamlFloat f when double.IsNaN(f.Value) => "float:nan",
        YamlFloat f when double.IsPositiveInfinity(f.Value) => "float:inf",
        YamlFloat f when double.IsNegativeInfinity(f.Value) => "float:-inf",
        YamlFloat f when f.Value == 0 && double.IsNegative(f.Value) => "float:-0",
        YamlFloat f => "float:" + f.Value.ToString("R", CultureInfo.InvariantCulture),
        YamlString s => "str:" + s.Value,
        _ => value.GetType().Name,
    };
}
