// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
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
/// <remarks>
/// OKF v0.3 §11.2: typed readers treat null, empty text and empty lists as
/// absent, including subfields. Optional text accessors return null for
/// empty text. <see cref="Get"/> and <see cref="AsMapping"/> keep
/// the original values for edits and round trips.
/// </remarks>
public sealed class Frontmatter : IEquatable<Frontmatter>
{
    /// <summary>
    /// Frontmatter keys a producer's enrichment workflow requires before a
    /// document is considered publishable. This is stricter than the concept eligibility
    /// rule in §3.2, which requires a non-empty <c>type</c>.
    /// </summary>
    public static IReadOnlyList<string> RequiredKeys { get; } = Array.AsReadOnly(["type", "title", "description"]);

    /// <summary>The §4.1 recommended keys a well-formed concept is expected to carry, before <see cref="RecommendedFieldsFor"/>'s per-document carve-out.</summary>
    public static IReadOnlyList<string> RecommendedFields { get; } = Array.AsReadOnly(["title", "description", "resource", "tags"]);

    /// <summary>
    /// The §4.1 recommended keys <paramref name="frontmatter"/> is expected to
    /// carry: <see cref="RecommendedFields"/>, minus <c>resource</c> for an
    /// Attested Computation whose <c>resource</c> is absent under §11.2.
    ///
    /// In v0.3 §4.1, a concept describing a physical resource can use <c>resource</c> as
    /// the URI that uniquely identifies that asset. Abstract concepts have no <c>resource</c>.
    /// A §10 Attested Computation is the one concept the spec both
    /// names normatively (§10.1) and shows without a <c>resource</c> in every
    /// example it gives (§10.2, Appendix A), so warning there would call a
    /// well-formed concept deficient. Keyed on that type alone: §4.1 leaves the
    /// type vocabulary open (S4.1-2), so nothing syntactic decides "abstract"
    /// in general -- see S4.1-8.
    ///
    /// OKF v0.3 §11.2 treats null, an empty string and an empty list as an
    /// absent key, so these also receive the exemption. Other unusable values
    /// (<c>{}</c>, <c>false</c>, <c>0</c>) keep the recommended-field warning.
    /// </summary>
    /// <param name="frontmatter">The document's frontmatter.</param>
    public static IReadOnlyList<string> RecommendedFieldsFor(Frontmatter frontmatter) =>
        frontmatter.IsAttestedComputation && Present(frontmatter.Get("resource")) is null
            ? Array.AsReadOnly(RecommendedFields.Where(f => f != "resource").ToArray())
            : RecommendedFields;

    /// <summary>Well-known OKF fields excluded from <see cref="ExtensionKeys"/>.</summary>
    private static readonly string[] KnownKeys =
    [
        "type", "title", "description", "resource", "tags",
        "timestamp",              // legacy Appendix B.1, still recognized (not an extension)
        "generated", "verified",  // §5.2
        "sources", "usage_window",// §5.1
        "status", "stale_after", "superseded_by", // §5.4/§5.5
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

    /// <summary>
    /// OKF v0.3 §11.2 rule 1: null, an empty string and an empty list read as
    /// an absent key. Unlike IsEmptyValue, this keeps empty mappings, zero and
    /// false present. It never changes the stored mapping or a producer extension.
    /// </summary>
    internal static YamlValue? Present(YamlValue? value) => value switch
    {
        null or YamlNull or YamlString { Value.Length: 0 } or YamlSequence { Items.Count: 0 } => null,
        _ => value,
    };

    /// <summary>Sets a raw value for a key, preserving position if it already exists.</summary>
    public void Set(string key, YamlValue value) => _map.Insert(key, value);

    /// <summary>The **required** <c>type</c> field (§4.1). <c>null</c> if absent or not a scalar.</summary>
    public string? Type => Present(_map.Get("type"))?.AsDisplayString();

    /// <summary>The optional <c>title</c> field.</summary>
    public string? Title => Present(_map.Get("title"))?.AsDisplayString();

    /// <summary>The optional one-line <c>description</c>.</summary>
    public string? Description => Present(_map.Get("description"))?.AsDisplayString();

    /// <summary>The optional <c>resource</c> URI for the underlying asset.</summary>
    public string? Resource => Present(_map.Get("resource"))?.AsDisplayString();

    /// <summary>The optional text of the <c>superseded_by</c> path (OKF v0.3 §5.4).</summary>
    public string? SupersededBy => Present(_map.Get("superseded_by"))?.AsString();

    /// <summary>The optional ISO-8601 <c>timestamp</c> of last meaningful change.</summary>
    public string? Timestamp => Present(_map.Get("timestamp"))?.AsDisplayString();

    /// <summary>The §5.1 provenance sources (frontmatter field only; empty if the field is absent or malformed).</summary>
    public IReadOnlyList<Source> Sources => Provenance.ParseSources(Present(_map.Get("sources")));

    /// <summary>The §5.1 <c>usage_window</c> sibling of <c>sources</c>, if present.</summary>
    public UsageWindow? UsageWindow => Provenance.ParseUsageWindow(Present(_map.Get("usage_window")));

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
    public Stamp? Generated => Trust.ParseGenerated(Present(_map.Get("generated")));

    /// <summary>The §5.2 <c>verified</c> stamps (a bare mapping normalizes to one element).</summary>
    public IReadOnlyList<Stamp> Verified => Trust.ParseVerified(Present(_map.Get("verified")));

    /// <summary>The current verification events, in document order (OKF v0.3 §5.3). <see cref="Verified"/> retains the complete history.</summary>
    public IReadOnlyList<Stamp> CurrentVerified => Trust.CurrentEvents(Verified, Generated, Timestamp);

    /// <summary>The OKF v0.3 §5.3 trust tier derived only from current events; historical reviews no longer raise the tier.</summary>
    public TrustTier TrustTier => Trust.DeriveTier(Verified, Generated, Timestamp);

    /// <summary>The §5.4/§5.5 lifecycle (<c>status</c>, <c>stale_after</c>).</summary>
    // The static factory is namespace-qualified because this property shares
    // its name with the Lifecycle type (the C# "Color Color" case) — qualifying
    // keeps the static call unambiguous.
    public Lifecycle Lifecycle => OKF4net.Lifecycle.From(_map.Get("status"), _map.Get("stale_after"));

    /// <summary><c>true</c> if <see cref="Type"/> is exactly <c>"Attested Computation"</c> (§10, ordinal comparison).</summary>
    public bool IsAttestedComputation =>
        string.Equals(Type, "Attested Computation", StringComparison.Ordinal);

    /// <summary>The §10.2 Attested Computation contract (<c>runtime</c>, <c>parameters</c>, <c>computation</c>, <c>executor</c>, <c>attester</c>), projected regardless of <see cref="IsAttestedComputation"/>.</summary>
    public AttestedComputationContract ComputationContract => AttestedComputation.Project(_map);

    /// <summary>The §5.2 <c>generated.at</c> timestamp, if any.</summary>
    public string? GeneratedAt => Generated?.At;

    /// <summary>
    /// The readable time of the last meaningful change from a generation mapping (OKF v0.3 §5.2–§5.3).
    /// Without a generation mapping, returns the legacy <see cref="Timestamp"/> (Appendix B).
    /// </summary>
    public string? LastChangedAt => Generated is { } generation
        ? generation.At is { } at && OkfTimestamp.IsConformant(at) ? at : null
        : Timestamp;

    /// <summary>
    /// The optional <c>tags</c> list. A single scalar is one tag, never split
    /// at commas (OKF v0.3 §11.2). Non-scalar and empty elements are dropped.
    /// </summary>
    public IReadOnlyList<string> Tags => YamlValue.AsStringList(Present(_map.Get("tags")));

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
