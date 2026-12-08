// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// The key comparator (design §6.1, "Clés en double"): two keys have the same canonical form
/// exactly when YAML holds them equal: same tag, scalars by constructed value (NaN equal to NaN,
/// 0.0 equal to -0.0), sequences element by element, mappings whatever the order of their entries.
/// </summary>
public class YamlKeyComparerTests
{
    public static TheoryData<string, string> EqualKeys => new()
    {
        { "{a: 1, b: 2}", "{b: 2, a: 1}" },
        { ".nan", ".NaN" },
        { "1", "01" },
        { "a", "\"a\"" },
        { "a", "'a'" },
        { "0.0", "-0.0" },
        { "0x1F", "31" },
        { "~", "null" },
        { "[{a: [1, {b: 2, c: 3}]}]", "[{a: [1, {c: 3, b: 2}]}]" },
        { "{[a]: {x: 1, y: 2}, b: c}", "{b: c, [a]: {y: 2, x: 1}}" },
        { "!x a", "!x 'a'" },
        { "!!str 1", "'1'" },
        { "!!float 1", "1.0" },
        { "!x {a: 1, b: 2}", "!x {b: 2, a: 1}" },
    };

    [Theory]
    [MemberData(nameof(EqualKeys))]
    public void Keys_that_yaml_holds_equal_have_the_same_form(string left, string right) =>
        Assert.Equal(Form(left), Form(right));

    public static TheoryData<string, string> DifferentKeys => new()
    {
        { "[a, b]", "[b, a]" },
        { "1", "\"1\"" },
        { "1", "1.0" },
        { "a", "!x a" },
        { "[\"ab\"]", "[\"a\", \"b\"]" },
        { "!x a", "!y a" },
        { "[a]", "{a: ~}" },
        { "[]", "{}" },
        { "~", "''" },
        { "true", "'true'" },
        { "{a: 1}", "{a: 1, b: 2}" },
        { "{a: [b, c]}", "{a: [b], c: ~}" },
        { "[[a], b]", "[[a, b]]" },
        { "!x [a]", "[a]" },
        { ".nan", ".inf" },
        { "1.5", "-1.5" },
        { "\"a\\0b\"", "\"a\"" },
    };

    [Theory]
    [MemberData(nameof(DifferentKeys))]
    public void Keys_that_yaml_holds_different_have_different_forms(string left, string right) =>
        Assert.NotEqual(Form(left), Form(right));

    [Fact]
    public void Keys_built_in_code_compare_like_keys_read()
    {
        var read = Value("{k: [1, .nan, -0.0, ~, true]}");
        var built = new YamlMapping();
        built.PushRaw(new YamlString("k"), new YamlSequence([new YamlInt(1), new YamlFloat(double.NaN), new YamlFloat(0.0), YamlNull.Instance, new YamlBool(true)]));
        Assert.Equal(Form(read), Form(built));
    }

    [Fact]
    public void A_value_past_the_node_budget_has_no_form()
    {
        var value = Value("[a, b, c, d]");
        Assert.True(YamlKeyComparer.TryCanonicalForm(value, 5, out _));
        Assert.False(YamlKeyComparer.TryCanonicalForm(value, 4, out var form));
        Assert.Equal("", form);
    }

    [Fact]
    public void A_value_nested_past_the_depth_limit_has_no_form()
    {
        YamlValue value = new YamlString("x");
        for (var i = 0; i < YamlLimits.MaxNestingDepth; i++)
        {
            value = new YamlSequence([value]);
        }

        Assert.True(YamlKeyComparer.TryCanonicalForm(value, int.MaxValue, out _));
        Assert.False(YamlKeyComparer.TryCanonicalForm(new YamlSequence([value]), int.MaxValue, out _));
    }

    [Fact]
    public void A_value_that_contains_itself_has_no_form_and_does_not_loop()
    {
        var map = new YamlMapping();
        map.PushRaw(new YamlString("self"), map);
        Assert.False(YamlKeyComparer.TryCanonicalForm(map, int.MaxValue, out _));
        Assert.False(new YamlKeyInterner(int.MaxValue).TryGetId(map, out _));
    }

    [Fact]
    public void A_shared_subtree_is_counted_once_per_occurrence()
    {
        // Each level holds the level below twice: 2^30 occurrences, a few dozen objects.
        YamlValue value = new YamlString("x");
        for (var i = 0; i < 30; i++)
        {
            value = new YamlSequence([value, value]);
        }

        Assert.False(YamlKeyComparer.TryCanonicalForm(value, 100_000, out _));
        Assert.True(new YamlKeyInterner(100).TryGetId(value, out _));
    }

    [Fact]
    public void Interned_ids_agree_with_canonical_forms()
    {
        var keys = new[]
        {
            "{a: 1, b: 2}", "{b: 2, a: 1}", ".nan", ".NaN", "1", "01", "a", "\"a\"", "[a, b]", "[b, a]",
            "\"1\"", "1.0", "!x a", "[\"ab\"]", "[\"a\", \"b\"]", "{[a]: {x: 1}}", "{[a]: {x: 1.0}}", "~", "''",
        };
        var interner = new YamlKeyInterner(int.MaxValue);
        foreach (var left in keys)
        {
            foreach (var right in keys)
            {
                Assert.True(interner.TryGetId(Value(left), out var leftId));
                Assert.True(interner.TryGetId(Value(right), out var rightId));
                Assert.Equal(Form(left) == Form(right), leftId == rightId);
            }
        }
    }

    [Fact]
    public void Forms_are_self_delimiting()
    {
        // A form is a token stream: two keys never give the same text by concatenation tricks.
        Assert.NotEqual(Form("[\"a\", \"bc\"]"), Form("[\"ab\", \"c\"]"));
        Assert.NotEqual(Form("[[a, b], c]"), Form("[[a], b, c]"));
        Assert.NotEqual(Form("{a: b, c: d}"), Form("{a: [b, c], d: ~}"));
    }

    [Fact]
    public void Building_a_form_costs_work_linear_in_a_chain_of_nested_keys()
    {
        // A mapping key holding a mapping key holding ... a long text: each level must not
        // write the level below again.
        static YamlValue Chain(int depth, int textLength)
        {
            YamlValue value = new YamlString(new string('x', textLength));
            for (var i = 0; i < depth; i++)
            {
                var map = new YamlMapping();
                map.PushRaw(value, new YamlString("v"));
                value = map;
            }

            return value;
        }

        Assert.True(YamlKeyComparer.TryCanonicalForm(Chain(900, 100_000), int.MaxValue, out var form));
        Assert.True(form.Length < 200_000, $"form of {form.Length} characters");
    }

    private static YamlValue Value(string text) => YamlReader.ReadSingle(text, 0, text.Length).Value;

    private static string Form(string text) => Form(Value(text));

    private static string Form(YamlValue value)
    {
        Assert.True(YamlKeyComparer.TryCanonicalForm(value, 10_000, out var form));
        return form;
    }
}
