// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>How following a deprecated concept's replacement path ended (OKF v0.3 §5.4).</summary>
public enum ReplacementReason
{
    /// <summary>The starting concept has no readable replacement path or is not deprecated.</summary>
    None,

    /// <summary>The chain reached a concept that is not deprecated or has no readable replacement path.</summary>
    Followed,

    /// <summary>The chain revisited a concept.</summary>
    Cycle,

    /// <summary>A path in the chain names an absent target.</summary>
    Missing,

    /// <summary>A path in the chain names a target outside the bundle or one that cannot serve as a concept.</summary>
    NotAConcept,
}

/// <summary>The final concept, if any, and the outcome of following <c>superseded_by</c>.</summary>
public readonly record struct ReplacementResult(ConceptId? Replacement, ReplacementReason Reason);
