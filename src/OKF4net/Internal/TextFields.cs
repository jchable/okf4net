// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Internal;

/// <summary>
/// The frontmatter values the library reads as text: the paths a typed getter
/// coerces with <see cref="YamlValue.AsDisplayString"/> or
/// <see cref="YamlValue.AsStringList"/> (<see cref="Frontmatter"/>,
/// <see cref="Trust"/>, <see cref="Provenance"/>,
/// <see cref="AttestedComputation"/>). A number or a boolean written there is
/// read as another text than the file may show (<c>007</c> as <c>7</c>), which
/// is what <see cref="DiagnosticCode.ScalarNotText"/> reports (design
/// 2026-11-30 lot 2 §6.7). A getter that starts reading a new path as text adds
/// it here. Fields read as their own type (<c>sources[].usage_count</c>,
/// <c>parameters[].required</c>) are not listed.
///
/// <para>Each walk follows the getter that reads the path: a value the getter
/// does not look into (a <c>tags</c> that is not a list, a <c>generated</c>
/// that is not a mapping) yields nothing. Only fixed paths are followed, so
/// nothing recurses.</para>
/// </summary>
internal static class TextFields
{
    /// <summary>
    /// Every value of a concept's frontmatter that is read as text and is a
    /// <see cref="YamlInt"/>, a <see cref="YamlFloat"/> or a
    /// <see cref="YamlBool"/>, with the dotted name of its field (no list
    /// index), in the order the walk below visits the fields (<c>type</c>,
    /// <c>title</c>, <c>description</c>, <c>resource</c>, the <c>tags</c> items,
    /// … the <c>attester.resource</c> last), a list's items in their own order.
    /// </summary>
    internal static IEnumerable<(string Field, YamlValue Value)> NonTextScalars(YamlMapping frontmatter) =>
        Concept(frontmatter).Where(f => IsNonText(f.Value));

    /// <summary>
    /// The same for the bundle-root <c>index.md</c>, where the one value read
    /// as text is <c>okf_version</c> (<see cref="Bundle.OkfVersion"/>); a
    /// concept's <c>okf_version</c> is a producer's own key.
    /// </summary>
    internal static IEnumerable<(string Field, YamlValue Value)> NonTextRootIndexScalars(YamlMapping frontmatter)
    {
        if (frontmatter.Get("okf_version") is { } version && IsNonText(version))
        {
            yield return ("okf_version", version);
        }
    }

    private static bool IsNonText(YamlValue? value) => value is YamlInt or YamlFloat or YamlBool;

    /// <summary>Every present value on a path read as text, whatever its type.</summary>
    private static IEnumerable<(string Field, YamlValue Value)> Concept(YamlMapping map) =>
        Scalars(map, string.Empty, "type", "title", "description", "resource")
            .Concat(Items(map, "tags", "tags"))
            .Concat(Scalars(map, string.Empty, "timestamp", "status", "stale_after"))
            .Concat(Under(map.Get("generated"), "generated.", "by", "at"))
            // §5.2: a bare `verified` mapping is a one-element list.
            .Concat(Under(map.Get("verified"), "verified.", "by", "at"))
            .Concat(Entries(map.Get("verified")).SelectMany(stamp => Under(stamp, "verified.", "by", "at")))
            .Concat(Entries(map.Get("sources")).SelectMany(Source))
            .Concat(Under(map.Get("usage_window"), "usage_window.", "from", "to"))
            .Concat(Scalars(map, string.Empty, "runtime"))
            .Concat(Entries(map.Get("parameters")).SelectMany(p => Under(p, "parameters.", "name", "type")))
            .Concat(Scalars(map, string.Empty, "computation"))
            .Concat(Executor(map.Get("executor")))
            .Concat(Under(map.Get("attester"), "attester.", "resource"));

    private static IEnumerable<(string Field, YamlValue Value)> Source(YamlValue entry) =>
        entry is YamlMapping source
            ? Under(source, "sources.", "id", "resource", "title", "author", "last_modified")
                .Concat(Under(source.Get("usage_window"), "sources.usage_window.", "from", "to"))
            : [];

    private static IEnumerable<(string Field, YamlValue Value)> Executor(YamlValue? value) =>
        value is YamlMapping executor
            ? Under(executor, "executor.", "resource").Concat(Items(executor, "receipt", "executor.receipt"))
            : [];

    /// <summary>The values of <paramref name="keys"/> in <paramref name="value"/>, if it is a mapping.</summary>
    private static IEnumerable<(string Field, YamlValue Value)> Under(YamlValue? value, string prefix, params string[] keys) =>
        value is YamlMapping map ? Scalars(map, prefix, keys) : [];

    private static IEnumerable<(string Field, YamlValue Value)> Scalars(YamlMapping map, string prefix, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (map.Get(key) is { } value)
            {
                yield return (prefix + key, value);
            }
        }
    }

    /// <summary>The items of the list at <paramref name="key"/>, each under <paramref name="field"/>.</summary>
    private static IEnumerable<(string Field, YamlValue Value)> Items(YamlMapping map, string key, string field) =>
        Entries(map.Get(key)).Select(item => (field, item));

    private static IReadOnlyList<YamlValue> Entries(YamlValue? value) => value?.AsSequence() ?? [];
}
