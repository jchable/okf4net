// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>The caller's classification of a content write (OKF v0.3 §5.2).</summary>
public enum ContentChange
{
    /// <summary>
    /// A changed document advances <c>generated.at</c> to the writer's current UTC second,
    /// or the next second if that second contains a complete verification event.
    /// An identical document preserves the stamp.
    /// </summary>
    Meaningful,

    /// <summary>A formatting, verification or index-only change preserves generated.at.</summary>
    Trivial,
}
