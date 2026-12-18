// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>How a consumer treats a stale concept (§5.5). <see cref="Use"/> is the zero value, so an unset policy admits everything.</summary>
public enum StaleMode
{
    /// <summary>Admit stale concepts (surface a stale flag; never drop). The safe default.</summary>
    Use,

    /// <summary>Admit stale concepts only within <see cref="StalePolicy.GraceDays"/> of <c>stale_after</c>.</summary>
    Tolerate,

    /// <summary>Exclude stale concepts and unreadable deadlines.</summary>
    Strict,
}

/// <summary>A consumer-side policy for stale concepts (§5.5). Lives in the core so both Agents and Catalog share one implementation.</summary>
public readonly record struct StalePolicy(StaleMode Mode, int GraceDays)
{
    /// <summary>Admit every concept, stale or not (default).</summary>
    public static StalePolicy Use => new(StaleMode.Use, 0);

    /// <summary>Exclude stale concepts and unreadable deadlines (OKF v0.3 §5.5, §11.2).</summary>
    public static StalePolicy Strict => new(StaleMode.Strict, 0);

    /// <summary>Admit stale concepts up to <paramref name="graceDays"/> days past <c>stale_after</c>; refuse unreadable deadlines (OKF v0.3 §5.5, §11.2).</summary>
    public static StalePolicy Tolerate(int graceDays) => new(StaleMode.Tolerate, graceDays);

    /// <summary>Whether a concept with lifecycle <paramref name="lc"/> should be surfaced as of <paramref name="now"/>.</summary>
    /// <param name="lc">The concept's lifecycle fields.</param>
    /// <param name="now">The instant to evaluate against, typically <see cref="IOkfClock.Now"/>.</param>
    public bool Admits(Lifecycle lc, DateTimeOffset now) => Mode switch
    {
        StaleMode.Use => true,
        StaleMode.Strict => lc.FreshnessAt(now) is Freshness.NoDeadline or Freshness.Fresh,
        // IsStale is `now >= stale_after` (§5.5), so the grace window's far
        // edge is exclusive too: Tolerate(0) and Strict now answer
        // identically at the boundary.
        StaleMode.Tolerate => lc.FreshnessAt(now) switch
        {
            Freshness.NoDeadline or Freshness.Fresh => true,
            Freshness.Stale => now - lc.StaleAfter!.Value < TimeSpan.FromDays(GraceDays),
            _ => false,
        },
        _ => true,
    };
}
