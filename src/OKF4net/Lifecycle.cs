// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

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
}

/// <summary>
/// A concept's lifecycle fields (§5.4/§5.5): <c>status</c> and <c>stale_after</c>.
/// Parsing is lenient — an unknown status resolves to <see cref="ConceptStatus.Stable"/> with
/// <see cref="StatusIsKnown"/> false, and a malformed <c>stale_after</c> leaves
/// <see cref="StaleAfter"/> null with <see cref="StaleAfterMalformed"/> true.
/// The validator does not read either flag: it classifies <see cref="StaleAfterRaw"/>
/// directly through the shared §5 seam (<see cref="OkfTimestamp.Classify"/>),
/// the same way it does for the other five §5 timestamp keys.
/// </summary>
/// <remarks>
/// OKF v0.3 §5 accepts RFC 3339 date-time values with an offset and full dates (midnight UTC).
/// Other spellings have no instant. Invalid deadlines keep no deadline until lot 5.
/// </remarks>
public readonly record struct Lifecycle(ConceptStatus Status, bool StatusIsKnown, string? StaleAfterRaw, DateTimeOffset? StaleAfter)
{
    /// <summary>True when a <c>stale_after</c> value is present but could not be parsed at all.</summary>
    public bool StaleAfterMalformed => StaleAfterRaw is not null && StaleAfter is null;

    /// <summary>The UTC calendar date of <see cref="StaleAfter"/>, for rendering. Null when it did not parse.</summary>
    public DateOnly? StaleAfterDate =>
        StaleAfter is { } d ? DateOnly.FromDateTime(d.UtcDateTime) : null;

    /// <summary>Whether the concept is stale as of <paramref name="now"/> (§5.5: <c>now &gt;= stale_after</c>).</summary>
    /// <param name="now">The instant to evaluate staleness at, typically <see cref="IOkfClock.Now"/>.</param>
    public bool IsStale(DateTimeOffset now) => StaleAfter is { } d && now >= d;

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
            _ => (ConceptStatus.Stable, false),
        };

        // The public string-based factory follows the same §11.2 empty-string rule.
        staleAfterRaw = staleAfterRaw is "" ? null : staleAfterRaw;
        var instant = staleAfterRaw is not null && OkfTimestamp.TryParse(staleAfterRaw, out var parsed)
            ? (DateTimeOffset?)parsed
            : null;
        return new Lifecycle(status, known, staleAfterRaw, instant);
    }
}
