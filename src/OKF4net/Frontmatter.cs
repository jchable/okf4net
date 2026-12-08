// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>
/// Typed, order-preserving access to a concept's YAML frontmatter.
///
/// OKF frontmatter is an open mapping: a few well-known keys (§4.1 of the
/// spec) plus arbitrary producer-defined extensions that consumers MUST
/// preserve when round-tripping. <see cref="Frontmatter"/> therefore stores
/// the full <see cref="YamlMapping"/> verbatim and layers typed accessors on
/// top, rather than deserializing into a fixed shape that would drop unknown
/// keys.
/// </summary>
public sealed class Frontmatter : IEquatable<Frontmatter>
{
    /// <summary>
    /// Frontmatter keys a producer's enrichment workflow requires before a
    /// document is considered publishable. Note this is *stricter* than spec
    /// conformance (§11), which requires only <c>type</c>.
    /// </summary>
    public static IReadOnlyList<string> RequiredKeys { get; } = Array.AsReadOnly(["type", "title", "description"]);

    /// <summary>The §4.1 recommended keys a well-formed concept is expected to carry, before <see cref="RecommendedFieldsFor"/>'s per-document carve-out.</summary>
    public static IReadOnlyList<string> RecommendedFields { get; } = Array.AsReadOnly(["title", "description", "resource", "tags"]);

    /// <summary>
    /// The §4.1 recommended keys <paramref name="frontmatter"/> is expected to
    /// carry: <see cref="RecommendedFields"/>, minus <c>resource</c> for an
    /// Attested Computation that declares no <c>resource</c> key at all.
    ///
    /// §4.1 recommends <c>resource</c> but qualifies it in the same breath:
    /// "Absent for concepts that describe abstract ideas rather than physical
    /// resources." A §10 Attested Computation is the one concept the spec both
    /// names normatively (§10.1) and shows without a <c>resource</c> in every
    /// example it gives (§10.2, Appendix A), so warning there would call a
    /// well-formed concept deficient. Keyed on that type alone: §4.1 leaves the
    /// type vocabulary open (S4.1-2), so nothing syntactic decides "abstract"
    /// in general -- see S4.1-8.
    ///
    /// Keyed on the key being genuinely ABSENT, and deliberately read via
    /// <see cref="Get"/> rather than a value check, so the exemption covers
    /// only the form §4.1 licenses. A declared <c>resource</c> whose value is
    /// unusable (<c>resource: ""</c>, <c>resource:</c>, <c>resource: null</c>,
    /// <c>resource: []</c>, <c>resource: {}</c>, and -- since
    /// <see cref="YamlValue.IsEmptyValue"/> is a falsiness test, not an emptiness
    /// test -- <c>resource: false</c>, <c>resource: 0</c>) is a malformed value,
    /// not a statement of abstractness, and keeps warning exactly as it does for
    /// title/description/tags: the carve-out moves one axis only (key
    /// presence) and never suppresses the value check.
    /// </summary>
    /// <param name="frontmatter">The document's frontmatter.</param>
    public static IReadOnlyList<string> RecommendedFieldsFor(Frontmatter frontmatter) =>
        frontmatter.IsAttestedComputation && frontmatter.Get("resource") is null
            ? Array.AsReadOnly(RecommendedFields.Where(f => f != "resource").ToArray())
            : RecommendedFields;

    /// <summary>Well-known OKF fields excluded from <see cref="ExtensionKeys"/>.</summary>
    private static readonly string[] KnownKeys =
    [
        "type", "title", "description", "resource", "tags",
        "timestamp",              // legacy §13.1, still recognized (not an extension)
        "generated", "verified",  // §5.2
        "sources", "usage_window",// §5.1
        "status", "stale_after",  // §5.4/§5.5
        "runtime", "parameters", "computation", "executor", "attester", // §10
    ];

    private readonly YamlMapping _map;

    /// <summary>Creates an empty frontmatter block.</summary>
    public Frontmatter()
    {
        _map = new YamlMapping();
    }

    private Frontmatter(YamlMapping map)
    {
        _map = map;
    }

    /// <summary>Wraps an existing mapping.</summary>
    public static Frontmatter FromMapping(YamlMapping map) => new(map);

    /// <summary>The underlying ordered mapping, in full.</summary>
    public YamlMapping AsMapping() => _map;

    /// <summary><c>true</c> if there are no keys.</summary>
    public bool IsEmpty => _map.IsEmpty;

    /// <summary>Raw value for an arbitrary key (including producer extensions).</summary>
    public YamlValue? Get(string key) => _map.Get(key);

    /// <summary>Sets a raw value for a key, preserving position if it already exists.</summary>
    public void Set(string key, YamlValue value) => _map.Insert(key, value);

    /// <summary>The **required** <c>type</c> field (§4.1). <c>null</c> if absent or not a scalar.</summary>
    public string? Type => _map.Get("type")?.AsDisplayString();

    /// <summary>The optional <c>title</c> field.</summary>
    public string? Title => _map.Get("title")?.AsDisplayString();

    /// <summary>The optional one-line <c>description</c>.</summary>
    public string? Description => _map.Get("description")?.AsDisplayString();

    /// <summary>The optional <c>resource</c> URI for the underlying asset.</summary>
    public string? Resource => _map.Get("resource")?.AsDisplayString();

    /// <summary>The optional ISO-8601 <c>timestamp</c> of last meaningful change.</summary>
    public string? Timestamp => _map.Get("timestamp")?.AsDisplayString();

    /// <summary>The §5.1 provenance sources (frontmatter field only; empty if the field is absent or malformed).</summary>
    public IReadOnlyList<Source> Sources => Provenance.ParseSources(_map.Get("sources"));

    /// <summary>The §5.1 <c>usage_window</c> sibling of <c>sources</c>, if present.</summary>
    public UsageWindow? UsageWindow => Provenance.ParseUsageWindow(_map.Get("usage_window"));

    /// <summary>
    /// The <c>usage_window</c> framing <paramref name="source"/>'s <c>usage_count</c>
    /// (§5.1): the entry's own window when it carries one, otherwise the shared
    /// sibling <see cref="UsageWindow"/>. The override is whole-object, not
    /// per-field -- an entry writing <c>usage_window: { from: X }</c> yields a
    /// window whose <c>To</c> is <see langword="null"/>; it does not inherit the
    /// shared window's <c>to</c>. A malformed override (a non-mapping value)
    /// parses to <see langword="null"/> and falls back to the shared window
    /// exactly as an absent one does.
    ///
    /// <para>Nothing ties <paramref name="source"/> to <em>this</em> frontmatter:
    /// <see cref="Source"/> is a standalone value type, so a caller can pass a
    /// <see cref="Source"/> read from a different document and silently get this
    /// document's shared window as the fallback. Pass a <see cref="Source"/>
    /// obtained from this frontmatter's own <see cref="Sources"/>.</para>
    /// </summary>
    /// <param name="source">A source entry, expected to come from this frontmatter's <see cref="Sources"/>.</param>
    public UsageWindow? EffectiveUsageWindow(Source source) => source.UsageWindow ?? this.UsageWindow;

    /// <summary>The §5.2 <c>generated</c> stamp, if present.</summary>
    public Stamp? Generated => Trust.ParseGenerated(_map.Get("generated"));

    /// <summary>The §5.2 <c>verified</c> stamps (a bare mapping normalizes to one element).</summary>
    public IReadOnlyList<Stamp> Verified => Trust.ParseVerified(_map.Get("verified"));

    /// <summary>The §5.3 trust tier derived from <see cref="Verified"/>.</summary>
    public TrustTier TrustTier => Trust.DeriveTier(Verified);

    /// <summary>The §5.4/§5.5 lifecycle (<c>status</c>, <c>stale_after</c>).</summary>
    // The static factory is namespace-qualified because this property shares
    // its name with the Lifecycle type (the C# "Color Color" case) — qualifying
    // keeps the static call unambiguous.
    public Lifecycle Lifecycle => OKF4net.Lifecycle.From(_map.Get("status")?.AsDisplayString(), _map.Get("stale_after")?.AsDisplayString());

    /// <summary><c>true</c> if <see cref="Type"/> is exactly <c>"Attested Computation"</c> (§10, ordinal comparison).</summary>
    public bool IsAttestedComputation =>
        string.Equals(Type, "Attested Computation", StringComparison.Ordinal);

    /// <summary>The §10.2 Attested Computation contract (<c>runtime</c>, <c>parameters</c>, <c>computation</c>, <c>executor</c>, <c>attester</c>), projected regardless of <see cref="IsAttestedComputation"/>.</summary>
    public AttestedComputationContract ComputationContract => AttestedComputation.Project(_map);

    /// <summary>The §5.2 <c>generated.at</c> timestamp, if any.</summary>
    public string? GeneratedAt => Generated?.At;

    /// <summary>The canonical "last meaningful change" time: <see cref="GeneratedAt"/>, falling back to the legacy <see cref="Timestamp"/> (§13.1).</summary>
    public string? LastChangedAt => GeneratedAt ?? Timestamp;

    /// <summary>
    /// The optional <c>tags</c> list. Non-scalar elements are dropped; a
    /// non-sequence <c>tags</c> value (including a bare scalar) yields an
    /// empty list.
    /// </summary>
    public IReadOnlyList<string> Tags => YamlValue.AsStringList(_map.Get("tags"));

    /// <summary>
    /// The keys present that are not well-known OKF fields — i.e. the
    /// producer-defined extension keys consumers must preserve (§4.1). Like
    /// <see cref="YamlMapping.Keys"/>, it lists untagged string keys only.
    /// </summary>
    public IReadOnlyList<string> ExtensionKeys =>
        _map.Keys.Where(k => !KnownKeys.Contains(k, StringComparer.Ordinal)).ToList();

    /// <summary>
    /// Structural equality: the underlying <see cref="YamlMapping"/>s are
    /// structurally equal (key/value-wise, order-preserving).
    /// </summary>
    public bool Equals(Frontmatter? other) => other is not null && (ReferenceEquals(this, other) || _map.Equals(other._map));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as Frontmatter);

    /// <inheritdoc/>
    public override int GetHashCode() => _map.GetHashCode();
}
