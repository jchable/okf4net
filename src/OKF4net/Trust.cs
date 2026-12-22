// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>One <c>{ by, at }</c> generation or verification stamp (§5.2). <see cref="By"/> is null when the mapping omitted the (required) <c>by</c> key.</summary>
public readonly record struct Stamp(Actor? By, string? At);

/// <summary>The trust tier derived from a concept's <c>verified</c> list (§5.3), lowest to highest.</summary>
public enum TrustTier
{
    /// <summary>No current <c>verified</c> events.</summary>
    Unverified,

    /// <summary>Current events exist, but none is from a well-formed <c>human:</c> actor.</summary>
    MachineConfirmed,

    /// <summary>A current event is from a well-formed <c>human:&lt;id&gt;</c> actor.</summary>
    HumanReviewed,
}

/// <summary>Parsing and tier derivation for the §5.2/§5.3 trust fields. All helpers are lenient and never throw.</summary>
public static class Trust
{
    /// <summary>Parses the <c>generated</c> mapping into a single <see cref="Stamp"/>; null if absent or not a mapping.</summary>
    public static Stamp? ParseGenerated(YamlValue? value)
        => value is YamlMapping m ? StampFrom(m) : null;

    /// <summary>Parses <c>verified</c>: a bare <c>{by,at}</c> mapping normalizes to a one-element list (§5.2); entries without <c>by</c> or <c>at</c> are ignored (v0.3 §11.2 rule 3).</summary>
    public static IReadOnlyList<Stamp> ParseVerified(YamlValue? value) =>
        YamlValue.AsList(value).OfType<YamlMapping>().Select(StampFrom)
            .Where(s => s.By is not null && s.At is not null).ToList();

    /// <summary>Derives a tier treating all supplied events as current. Use the three-argument overload for OKF v0.3 §5.3 currency.</summary>
    [Obsolete("Use DeriveTier(verified, generated, legacyTimestamp) to calculate trust from current events (OKF v0.3 §5.3).")]
    public static TrustTier DeriveTier(IReadOnlyList<Stamp> verified)
        => TierFromCurrent(verified);

    /// <summary>Derives the trust tier from current events only (OKF v0.3 §5.3). Historical human reviews no longer raise the tier.</summary>
    /// <param name="verified">The complete verification history.</param>
    /// <param name="generated">The current generation stamp; a mapping without a readable <c>at</c> makes every event non-current.</param>
    /// <param name="legacyTimestamp">The Appendix B fallback, used only when <paramref name="generated"/> is absent and this timestamp is readable.</param>
    public static TrustTier DeriveTier(IReadOnlyList<Stamp> verified, Stamp? generated, string? legacyTimestamp)
        => TierFromCurrent(CurrentEvents(verified, generated, legacyTimestamp));

    /// <summary>
    /// Returns readable verification events at or after the last content change, in document order (OKF v0.3 §5.3).
    /// Without a generation stamp or readable legacy timestamp, every readable event is current.
    /// A generation stamp without a readable <c>at</c> makes none current. History is never modified.
    /// </summary>
    /// <param name="verified">The complete verification history.</param>
    /// <param name="generated">The current generation stamp, or null when absent.</param>
    /// <param name="legacyTimestamp">The Appendix B fallback when generation is absent, regardless of the declared OKF version.</param>
    public static IReadOnlyList<Stamp> CurrentEvents(IReadOnlyList<Stamp> verified, Stamp? generated, string? legacyTimestamp)
    {
        DateTimeOffset? changedAt = null;
        if (generated is { } generation)
        {
            if (generation.At is not { } raw || !OkfTimestamp.TryParse(raw, out var instant))
            {
                return [];
            }
            changedAt = instant;
        }
        else if (legacyTimestamp is not null && OkfTimestamp.TryParseLegacy(legacyTimestamp, out var legacy))
        {
            changedAt = legacy;
        }

        return verified.Where(s => s.By is not null && s.At is { } at
            && OkfTimestamp.TryParse(at, out var instant)
            && (changedAt is null || instant >= changedAt.Value)).ToList();
    }

    /// <summary>
    /// Returns the event with the latest readable <c>at</c> (OKF v0.3 §5.2), or null when none is readable.
    /// Equal instants keep the first event in enumeration order; list position alone does not determine the latest check.
    /// </summary>
    /// <param name="verified">Verification events in document order.</param>
    public static Stamp? LatestEvent(IEnumerable<Stamp> verified)
    {
        Stamp? latest = null;
        DateTimeOffset latestAt = default;
        foreach (var stamp in verified)
        {
            if (stamp.At is { } at && OkfTimestamp.TryParse(at, out var instant)
                && (latest is null || instant > latestAt))
            {
                latest = stamp;
                latestAt = instant;
            }
        }
        return latest;
    }

    private static TrustTier TierFromCurrent(IReadOnlyList<Stamp> verified)
    {
        if (verified.Count == 0)
        {
            return TrustTier.Unverified;
        }

        return verified.Any(s => s.By is { IsHuman: true, IsWellFormed: true }) ? TrustTier.HumanReviewed : TrustTier.MachineConfirmed;
    }

    private static Stamp StampFrom(YamlMapping m)
    {
        var by = Frontmatter.Present(m.Get("by"))?.AsDisplayString();
        var at = Frontmatter.Present(m.Get("at"))?.AsDisplayString();
        return new Stamp(by is null ? null : Actor.Parse(by), at);
    }
}
