// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>The caller's classification of a content write (OKF v0.3 §5.2).</summary>
public enum ContentChange
{
    /// <summary>A meaningful content change advances generated.at to the writer's current UTC time.</summary>
    Meaningful,

    /// <summary>A formatting, verification or index-only change preserves generated.at.</summary>
    Trivial,
}
