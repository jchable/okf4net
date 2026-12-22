// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>The lifecycle state of a concept (§5.4). Absent <c>status</c> ⇒ <see cref="Stable"/>.</summary>
public enum ConceptStatus
{
    /// <summary>Not yet reviewed; possibly incomplete.</summary>
    Draft,

    /// <summary>Default; ready for consumption.</summary>
    Stable,

    /// <summary>Kept for links and history; no longer current.</summary>
    Deprecated,

    /// <summary>An unrecognized or non-scalar status; excluded from current-knowledge filters (OKF v0.3 §5.4).</summary>
    Unknown,
}

/// <summary>A concept's freshness as determined only by <c>stale_after</c> (OKF v0.3 §5.5, §11.2).</summary>
public enum Freshness
{
    /// <summary>No deadline is present.</summary>
    NoDeadline,

    /// <summary>The evaluation instant precedes the deadline.</summary>
    Fresh,

    /// <summary>The evaluation instant is at or after the deadline.</summary>
    Stale,

    /// <summary>A deadline is present but cannot be read; it must not be treated as fresh.</summary>
    Unreadable,
}

/// <summary>
/// A concept's lifecycle fields (§5.4/§5.5): <c>status</c> and <c>stale_after</c>.
/// Parsing is lenient — an unknown status resolves to <see cref="ConceptStatus.Unknown"/> with
/// <see cref="StatusIsKnown"/> false, and a malformed <c>stale_after</c> leaves
/// <see cref="StaleAfter"/> null with <see cref="StaleAfterMalformed"/> true.
/// For date diagnostics the validator parses <see cref="StaleAfterRaw"/>
/// directly through the shared §5 seam (<see cref="OkfTimestamp.TryParse"/>),
/// the same way it does for the other five §5 timestamp keys.
/// </summary>
/// <remarks>
/// OKF v0.3 §5 accepts RFC 3339 date-time values with an offset and full dates (midnight UTC).
/// Other spellings have no instant and yield <see cref="Freshness.Unreadable"/>, never fresh.
/// </remarks>
public readonly record struct Lifecycle(ConceptStatus Status, bool StatusIsKnown, string? StaleAfterRaw, DateTimeOffset? StaleAfter)
{
    /// <summary>The original scalar text of an unknown status; null for known, absent or non-scalar status values.</summary>
    public string? StatusRaw { get; init; }

    /// <summary>True when a present <c>stale_after</c> is a list or mapping, which is unreadable (OKF v0.3 §5.5, §11.2).</summary>
    public bool StaleAfterIsNotScalar { get; init; }

    /// <summary>True when a <c>stale_after</c> value is present but could not be parsed at all.</summary>
    public bool StaleAfterMalformed => StaleAfterIsNotScalar || (StaleAfterRaw is not null && StaleAfter is null);

    /// <summary>The UTC calendar date of <see cref="StaleAfter"/>, for rendering. Null when it did not parse.</summary>
    public DateOnly? StaleAfterDate =>
        StaleAfter is { } d ? DateOnly.FromDateTime(d.UtcDateTime) : null;

    /// <summary>Whether the concept is stale as of <paramref name="now"/> (§5.5: <c>now &gt;= stale_after</c>).</summary>
    /// <param name="now">The instant to evaluate staleness at, typically <see cref="IOkfClock.Now"/>.</param>
    public bool IsStale(DateTimeOffset now) => FreshnessAt(now) == Freshness.Stale;

    /// <summary>Evaluates freshness without treating an unreadable deadline as fresh (OKF v0.3 §5.5, §11.2).</summary>
    /// <param name="now">The instant to evaluate against, typically <see cref="IOkfClock.Now"/>.</param>
    public Freshness FreshnessAt(DateTimeOffset now) => StaleAfterMalformed
        ? Freshness.Unreadable
        : StaleAfter is { } deadline
            ? now >= deadline ? Freshness.Stale : Freshness.Fresh
            : Freshness.NoDeadline;

    /// <summary>Builds a <see cref="Lifecycle"/> from raw <c>status</c> and <c>stale_after</c> display strings.</summary>
    /// <param name="statusRaw">The raw <c>status</c> value; null or empty means absent (§11.2).</param>
    /// <param name="staleAfterRaw">The raw <c>stale_after</c> value; null or empty means absent (§11.2).</param>
    public static Lifecycle From(string? statusRaw, string? staleAfterRaw)
    {
        var (status, known) = statusRaw switch
        {
            null or "" => (ConceptStatus.Stable, true),
            "draft" => (ConceptStatus.Draft, true),
            "stable" => (ConceptStatus.Stable, true),
            "deprecated" => (ConceptStatus.Deprecated, true),
            _ => (ConceptStatus.Unknown, false),
        };

        // The public string-based factory follows the same §11.2 empty-string rule.
        staleAfterRaw = staleAfterRaw is "" ? null : staleAfterRaw;
        var instant = staleAfterRaw is not null && OkfTimestamp.TryParse(staleAfterRaw, out var parsed)
            ? (DateTimeOffset?)parsed
            : null;
        return new Lifecycle(status, known, staleAfterRaw, instant) { StatusRaw = known ? null : statusRaw };
    }

    // Keep collection shapes until after applying the shared §11.2 absence rule.
    internal static Lifecycle From(YamlValue? statusRaw, YamlValue? staleAfterRaw)
    {
        var status = Frontmatter.Present(statusRaw);
        var deadline = Frontmatter.Present(staleAfterRaw);
        var lifecycle = From(status?.AsDisplayString(), deadline?.AsDisplayString());
        return lifecycle with
        {
            Status = status is not null && status.AsDisplayString() is null ? ConceptStatus.Unknown : lifecycle.Status,
            StatusIsKnown = status is null || (status.AsDisplayString() is not null && lifecycle.StatusIsKnown),
            StaleAfterIsNotScalar = deadline is not null && deadline.AsDisplayString() is null,
        };
    }
}
