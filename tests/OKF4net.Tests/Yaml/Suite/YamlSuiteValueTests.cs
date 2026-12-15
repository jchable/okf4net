// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using OKF4net.Yaml;

namespace OKF4net.Tests.Yaml.Suite;

/// <summary>
/// The constructed values judged by <c>yaml-test-suite</c> (design §6.8, "Valeurs"): every valid
/// case builds, or is refused for a rule of design §5 or §6.1 that this list names; a valid case
/// that has an <c>in.json</c> (279 of the 282 that hold one; the other three are <c>error</c>
/// cases, refused) builds, document by document, the values it records.
/// </summary>
public class YamlSuiteValueTests
{
    /// <summary>
    /// Valid cases this design refuses to construct, id → the exact message fragment of the rule
    /// that refuses them. Each one stays tested at the event level (<see cref="YamlSuiteEventTests"/>).
    /// </summary>
    internal static readonly Dictionary<string, string> ConstructionRefusals = new(StringComparer.Ordinal)
    {
        // Design §5, decision 2, and §6.1 "Clés en double": two empty keys, both null.
        ["2JQS"] = "duplicate mapping key null (first at line 1)",

        // Design §5, decision 2, and §6.1 "Clés en double": the key [a, b] and the alias *a of it.
        ["X38W"] = "duplicate mapping key (a collection) (first at line 1)",
    };

    private static readonly Lazy<Dictionary<string, SuiteCase>> Cases =
        new(() => YamlTestSuite.All().ToDictionary(c => c.Id, StringComparer.Ordinal));

    public static TheoryData<string> ValidCases => Ids(c => !c.IsError);

    public static TheoryData<string> ErrorCases => Ids(c => c.IsError);

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void Every_valid_case_builds_or_is_refused_for_a_listed_rule(string id)
    {
        var suiteCase = Cases.Value[id];
        var text = suiteCase.InYaml;
        if (ConstructionRefusals.TryGetValue(id, out var rule))
        {
            var ex = Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(text, 0, text.Length));
            Assert.Contains(rule, ex.Message, StringComparison.Ordinal);
            return;
        }

        var documents = YamlReader.ReadDocuments(text, 0, text.Length);
        if (suiteCase.InJson is null)
        {
            return;
        }

        var expected = JsonValues(suiteCase.InJson);
        Assert.Equal(expected.Count, documents.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            AssertProjectsTo(expected[i], documents[i].Root, documents[i].Value, $"document {i}");
        }
    }

    [Theory]
    [MemberData(nameof(ErrorCases))]
    public void Every_error_case_is_refused_by_the_full_read(string id)
    {
        var text = Cases.Value[id].InYaml;
        Assert.Throws<YamlParseException>(() => YamlReader.ReadDocuments(text, 0, text.Length));
    }

    [Fact]
    public void The_construction_refusals_still_refuse()
    {
        foreach (var (id, rule) in ConstructionRefusals)
        {
            var suiteCase = Cases.Value[id];
            Assert.False(suiteCase.IsError, $"{id} is an error case");
            var text = suiteCase.InYaml;
            string? refusal = null;
            try
            {
                YamlReader.ReadDocuments(text, 0, text.Length);
            }
            catch (YamlParseException ex)
            {
                refusal = ex.Message;
            }

            Assert.True(refusal is not null, $"{id} is listed ({rule}) but now builds: remove it from the list");
            Assert.Contains(rule, refusal, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_suite_has_the_cases_the_lists_name() =>
        Assert.All(ConstructionRefusals.Keys, id => Assert.True(Cases.Value.ContainsKey(id), id));

    private static List<JsonElement> JsonValues(string json)
    {
        var values = new List<JsonElement>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { AllowMultipleValues = true });
        while (reader.Read())
        {
            using var document = JsonDocument.ParseValue(ref reader);
            values.Add(document.RootElement.Clone());
        }

        return values;
    }

    /// <summary>
    /// The constructed value, projected to JSON, equals <paramref name="expected"/>: tags dropped,
    /// numbers compared numerically whatever their YAML type, mapping keys projected to text (a
    /// string as is, another scalar by its source text, null as the empty string). The node is
    /// walked beside the value so that a key's source text is at hand; an alias is followed to
    /// its anchored node.
    /// </summary>
    private static void AssertProjectsTo(JsonElement expected, YamlNode? node, YamlValue value, string path)
    {
        while (node is { Kind: YamlNodeKind.Alias })
        {
            node = node.AliasTarget;
        }

        switch (expected.ValueKind)
        {
            case JsonValueKind.Null:
                Assert.True(value is YamlNull, $"{path}: expected null, built {value.GetType().Name}");
                break;
            case JsonValueKind.True or JsonValueKind.False:
                Assert.True(value is YamlBool b && b.Value == (expected.ValueKind == JsonValueKind.True), $"{path}: expected {expected}, built {value.GetType().Name}");
                break;
            case JsonValueKind.Number:
                var number = value switch
                {
                    YamlInt i => (double?)i.Value,
                    YamlFloat f => f.Value,
                    _ => null,
                };
                Assert.True(number is not null, $"{path}: expected the number {expected}, built {value.GetType().Name}");
                Assert.Equal(expected.GetDouble(), number!.Value);
                break;
            case JsonValueKind.String:
                Assert.True(value is YamlString, $"{path}: expected a string, built {value.GetType().Name}");
                Assert.Equal(expected.GetString(), ((YamlString)value).Value);
                break;
            case JsonValueKind.Array:
                var sequence = Assert.IsType<YamlSequence>(value);
                var items = expected.EnumerateArray().ToList();
                Assert.Equal(items.Count, sequence.Items.Count);
                for (var i = 0; i < items.Count; i++)
                {
                    AssertProjectsTo(items[i], node?.Items[i], sequence.Items[i], $"{path}[{i}]");
                }

                break;
            case JsonValueKind.Object:
                var mapping = Assert.IsType<YamlMapping>(value);
                var properties = expected.EnumerateObject().ToList();
                Assert.Equal(properties.Count, mapping.Count);
                for (var i = 0; i < mapping.Count; i++)
                {
                    var (key, entryValue) = mapping.Entries[i];
                    var keyNode = node?.Entries[i].Key;
                    while (keyNode is { Kind: YamlNodeKind.Alias })
                    {
                        keyNode = keyNode.AliasTarget;
                    }

                    var keyText = key switch
                    {
                        YamlString s => s.Value,
                        YamlNull => "",
                        _ when keyNode?.Kind == YamlNodeKind.Scalar => keyNode.ScalarText!,
                        _ => throw new InvalidOperationException($"{path}: a collection key has no JSON projection"),
                    };
                    var property = properties.Where(p => p.Name == keyText).ToList();
                    Assert.True(property.Count == 1, $"{path}: no JSON property named {keyText}");
                    AssertProjectsTo(property[0].Value, node?.Entries[i].Value, entryValue, $"{path}.{keyText}");
                }

                break;
            default:
                throw new InvalidOperationException($"{path}: JSON value kind {expected.ValueKind}");
        }
    }

    private static TheoryData<string> Ids(Func<SuiteCase, bool> predicate)
    {
        var data = new TheoryData<string>();
        foreach (var suiteCase in Cases.Value.Values.Where(predicate).OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            data.Add(suiteCase.Id);
        }

        return data;
    }
}
