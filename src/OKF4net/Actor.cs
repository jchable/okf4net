// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>The classification of a v0.3 §7 actor.</summary>
public enum ActorKind
{
    /// <summary><c>human:&lt;id&gt;</c> — a person (drives the human-reviewed trust tier, §5.3).</summary>
    Human,

    /// <summary><c>process:&lt;id&gt;</c> — an automated process.</summary>
    Process,

    /// <summary><c>&lt;producer&gt;/&lt;version&gt;</c> — an agent/tool, or a malformed value without a scheme.</summary>
    Producer,

    /// <summary><c>team:&lt;id&gt;</c> — a group of people, treated as non-human for trust.</summary>
    Team,

    /// <summary><c>&lt;scheme&gt;:&lt;id&gt;</c> with any other scheme, treated as non-human for trust.</summary>
    Other,
}

/// <summary>
/// A parsed §7 actor (<c>generated.by</c>, <c>verified[].by</c>, <c>sources[].author</c>).
/// A colon before any slash selects the scheme form; otherwise the first slash separates
/// producer and version (v0.3 §7). Only the exact <c>human:</c> scheme is human.
/// <see cref="IsWellFormed"/> is false for an empty or whitespace-bearing scheme, an empty
/// id, or a producer form with an empty side. Loading never rejects a malformed actor.
/// </summary>
public readonly record struct Actor(string Raw, ActorKind Kind, string? Id, string? Producer, string? Version, bool IsWellFormed)
{
    /// <summary>True if this actor carries the <c>human:</c> prefix (regardless of well-formedness).</summary>
    public bool IsHuman => Kind == ActorKind.Human;

    /// <summary>Parses a raw actor string into its §7 form. Never throws.</summary>
    public static Actor Parse(string raw)
    {
        var colon = raw.IndexOf(':');
        var slash = raw.IndexOf('/');
        if (colon >= 0 && (slash < 0 || colon < slash))
        {
            var scheme = raw[..colon];
            var id = raw[(colon + 1)..];
            var kind = scheme switch
            {
                "human" => ActorKind.Human,
                "process" => ActorKind.Process,
                "team" => ActorKind.Team,
                _ => ActorKind.Other,
            };
            var wellFormed = scheme.Length > 0 && !scheme.Any(char.IsWhiteSpace) && id.Length > 0;
            return new Actor(raw, kind, id.Length == 0 ? null : id, null, null, wellFormed);
        }

        if (slash > 0 && slash < raw.Length - 1)
        {
            return new Actor(raw, ActorKind.Producer, null, raw[..slash], raw[(slash + 1)..], true);
        }

        return new Actor(raw, ActorKind.Producer, null, null, null, false);
    }
}
