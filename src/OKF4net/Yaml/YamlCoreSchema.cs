// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;

namespace OKF4net.Yaml;

/// <summary>
/// The YAML 1.2 core schema (YAML 1.2.2 §10.3; design §6.1, "Résolution des scalaires" and
/// "Tags"): the table that resolves a plain scalar, and the seven core tags. Every form is
/// recognised by hand in one pass over the text, never by a regular expression.
/// </summary>
internal static class YamlCoreSchema
{
    /// <summary>The prefix of the tags of the YAML schemas, which <c>!!</c> stands for by default.</summary>
    internal const string TagPrefix = "tag:yaml.org,2002:";

    /// <summary>The refusal of an integer that <see cref="long"/> cannot hold (YAML 1.2.2 §10.2.1.3).</summary>
    internal const string IntegerOutOfRangeMessage = "integer out of the signed 64-bit range; quote the value if it is an identifier";

    /// <summary>Whether <paramref name="tag"/>, resolved, is one of the seven tags of the core schema.</summary>
    internal static bool IsCoreTag(string tag) =>
        tag.StartsWith(TagPrefix, StringComparison.Ordinal)
        && tag.AsSpan(TagPrefix.Length) is "str" or "int" or "float" or "bool" or "null" or "seq" or "map";

    /// <summary>
    /// The value of an untagged plain scalar, by the table of design §6.1: null, a boolean, an
    /// integer, a float, else text.
    /// </summary>
    /// <exception cref="YamlParseException">
    /// <paramref name="text"/> has the form of an integer that <see cref="long"/> cannot hold,
    /// reported at <paramref name="line"/>.
    /// </exception>
    public static YamlValue ResolvePlain(string text, int line)
    {
        if (IsNull(text))
        {
            return YamlNull.Instance;
        }

        if (TryBool(text, out var boolean))
        {
            return new YamlBool(boolean);
        }

        if (TryInteger(text, line, out var integer))
        {
            return new YamlInt(integer);
        }

        if (TryFloat(text, out var number))
        {
            return new YamlFloat(number);
        }

        return new YamlString(text);
    }

    /// <summary>
    /// The value of a node carrying one of the seven core tags (<paramref name="coreTag"/>,
    /// resolved): the tag is applied whatever the scalar's style (design §6.1, "Tags", point 2),
    /// and the value carries no tag.
    /// </summary>
    /// <exception cref="YamlParseException">
    /// The tag cannot read the node: a scalar that is not of the tag's form (<c>!!int abc</c>), an
    /// integer <see cref="long"/> cannot hold, a collection under a scalar tag or the other
    /// collection's tag.
    /// </exception>
    public static YamlValue Apply(string coreTag, YamlNode node)
    {
        var name = coreTag[TagPrefix.Length..];
        switch (node.Kind)
        {
            case YamlNodeKind.Scalar:
                var text = node.ScalarText!;
                switch (name)
                {
                    case "str":
                        return new YamlString(text);
                    case "null" when IsNull(text):
                        return YamlNull.Instance;
                    case "bool" when TryBool(text, out var boolean):
                        return new YamlBool(boolean);
                    case "int" when TryInteger(text, node.Line, out var integer):
                        return new YamlInt(integer);
                    case "float" when TryFloat(text, out var number):
                        return new YamlFloat(number);
                }

                break;
            case YamlNodeKind.Sequence when name == "seq":
            case YamlNodeKind.Mapping when name == "map":
                return Collection(node, tag: null);
        }

        var kind = node.Kind switch
        {
            YamlNodeKind.Scalar => "this scalar",
            YamlNodeKind.Sequence => "a sequence",
            YamlNodeKind.Mapping => "a mapping",
            _ => "an alias",
        };
        // On the tag's line: a block collection, or a scalar on the next line, starts below it.
        throw new YamlParseException(node.PropertiesLine, $"the tag !!{name} cannot read {kind}; fix the value or remove the tag");
    }

    /// <summary>
    /// A sequence or a mapping built from the values its children already hold, carrying
    /// <paramref name="tag"/>. Duplicate keys are the constructor's to refuse.
    /// </summary>
    internal static YamlValue Collection(YamlNode node, string? tag)
    {
        if (node.Kind == YamlNodeKind.Sequence)
        {
            var items = new YamlValue[node.Items.Count];
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = node.Items[i].Value!;
            }

            return new YamlSequence(items) { Tag = tag };
        }

        var map = new YamlMapping(node.Entries.Count) { Tag = tag };
        foreach (var entry in node.Entries)
        {
            map.PushRaw(entry.Key.Value!, entry.Value.Value!);
        }

        return map;
    }

    /// <summary><c>null</c>, <c>Null</c>, <c>NULL</c>, <c>~</c> or nothing.</summary>
    private static bool IsNull(string text) => text is "" or "~" or "null" or "Null" or "NULL";

    /// <summary><c>true</c>, <c>True</c>, <c>TRUE</c>, <c>false</c>, <c>False</c> or <c>FALSE</c>.</summary>
    private static bool TryBool(string text, out bool value)
    {
        value = text is "true" or "True" or "TRUE";
        return value || text is "false" or "False" or "FALSE";
    }

    /// <summary>
    /// <c>[-+]?[0-9]+</c>, <c>0o[0-7]+</c> or <c>0x[0-9a-fA-F]+</c>. False when the text has none of
    /// these forms; throws when it has one and <see cref="long"/> cannot hold it. Linear in the
    /// text: the form is checked in one pass, and the value stops at the first digit past the range.
    /// </summary>
    private static bool TryInteger(string text, int line, out long value)
    {
        value = 0;
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            var radix = text[1] == 'o' ? 8 : 16;
            for (var i = 2; i < text.Length; i++)
            {
                if (Digit(text[i], radix) < 0)
                {
                    return false;
                }
            }

            ulong magnitude = 0;
            for (var i = 2; i < text.Length; i++)
            {
                var digit = (ulong)Digit(text[i], radix);
                if (magnitude > ((ulong)long.MaxValue - digit) / (ulong)radix)
                {
                    throw new YamlParseException(line, IntegerOutOfRangeMessage);
                }

                magnitude = (magnitude * (ulong)radix) + digit;
            }

            value = (long)magnitude;
            return true;
        }

        var start = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        if (start == text.Length)
        {
            return false;
        }

        for (var i = start; i < text.Length; i++)
        {
            if (text[i] is < '0' or > '9')
            {
                return false;
            }
        }

        // The magnitude may reach 2^63 for a negative value; past it, nothing fits.
        const ulong NegativeLimit = (ulong)long.MaxValue + 1;
        ulong decimalMagnitude = 0;
        for (var i = start; i < text.Length; i++)
        {
            var digit = (ulong)(text[i] - '0');
            if (decimalMagnitude > (NegativeLimit - digit) / 10)
            {
                throw new YamlParseException(line, IntegerOutOfRangeMessage);
            }

            decimalMagnitude = (decimalMagnitude * 10) + digit;
        }

        if (text[0] == '-')
        {
            value = decimalMagnitude == NegativeLimit ? long.MinValue : -(long)decimalMagnitude;
            return true;
        }

        if (decimalMagnitude > long.MaxValue)
        {
            throw new YamlParseException(line, IntegerOutOfRangeMessage);
        }

        value = (long)decimalMagnitude;
        return true;
    }

    private static int Digit(char c, int radix) => c switch
    {
        >= '0' and <= '7' => c - '0',
        '8' or '9' when radix == 16 => c - '0',
        >= 'a' and <= 'f' when radix == 16 => c - 'a' + 10,
        >= 'A' and <= 'F' when radix == 16 => c - 'A' + 10,
        _ => -1,
    };

    /// <summary>
    /// <c>[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?</c>, <c>[-+]?(\.inf|\.Inf|\.INF)</c>,
    /// or <c>\.nan|\.NaN|\.NAN</c>. A value too large for a double rounds to an infinity, as
    /// IEEE 754 rounds it.
    /// </summary>
    private static bool TryFloat(string text, out double value)
    {
        value = 0;
        if (text is ".nan" or ".NaN" or ".NAN")
        {
            value = double.NaN;
            return true;
        }

        var i = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        if (text.AsSpan(i) is ".inf" or ".Inf" or ".INF")
        {
            value = text[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
            return true;
        }

        if (i < text.Length && text[i] == '.')
        {
            i++;
            if (!Digits(text, ref i))
            {
                return false;
            }
        }
        else
        {
            if (!Digits(text, ref i))
            {
                return false;
            }

            if (i < text.Length && text[i] == '.')
            {
                i++;
                Digits(text, ref i);
            }
        }

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '-' or '+')
            {
                i++;
            }

            if (!Digits(text, ref i))
            {
                return false;
            }
        }

        if (i != text.Length)
        {
            return false;
        }

        value = double.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
        return true;

        static bool Digits(string text, ref int i)
        {
            var from = i;
            while (i < text.Length && text[i] is >= '0' and <= '9')
            {
                i++;
            }

            return i > from;
        }
    }
}
