// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net;

/// <summary>The outcome of a single concept write or log append.</summary>
public enum ConceptWriteOutcome
{
    /// <summary>The writer committed an update.</summary>
    Written,

    /// <summary>The writer committed a new object.</summary>
    Created,

    /// <summary>The input or target was refused.</summary>
    Refused,

    /// <summary>The write condition was not met.</summary>
    Conflict,

    /// <summary>The operation failed to confirm a commit.</summary>
    Failed,
}

/// <summary>A machine-readable reason for a refusal, conflict, or failure.</summary>
public enum ConceptWriteReason
{
    /// <summary>No refusal, conflict, or failure occurred.</summary>
    None,

    /// <summary>The target is invalid, reserved, or disallowed by the bundle's key policy.</summary>
    InvalidTarget,

    /// <summary>The requested content or the document being edited could not be validated or written as text.</summary>
    InvalidContent,

    /// <summary>The target name is unavailable in the provider's key space.</summary>
    NameUnavailable,

    /// <summary>The provider refused access to the target.</summary>
    AccessRefused,

    /// <summary>The required object state or version did not match.</summary>
    ConditionFailed,

    /// <summary>The operation could not complete a storage read or write.</summary>
    StorageFailure,

    /// <summary>The provider could not determine whether the write committed.</summary>
    OutcomeUnknown,

    /// <summary>The write committed, but the post-commit notification failed.</summary>
    NotificationFailed,
}

/// <summary>The result of a single concept write, atomic concept append, or log append.</summary>
/// <param name="Outcome">Whether the write committed, was refused, met a conflict, or failed.</param>
/// <param name="Key">The bundle-relative target key, when resolved.</param>
/// <param name="Version">The version returned by the provider for a confirmed commit, or <see langword="null"/>.</param>
/// <param name="ByteCount">The number of bytes written for a confirmed commit, or zero.</param>
/// <param name="Reason">The reason for a refusal, conflict, or failure, if any. A notification failure retains the successful write outcome.</param>
/// <param name="Message">A short diagnostic without host paths, or <see langword="null"/> on success without a notification failure.</param>
public sealed record ConceptWriteResult(ConceptWriteOutcome Outcome, BundleKey? Key, BundleObjectVersion? Version,
    int ByteCount, ConceptWriteReason Reason, string? Message)
{
    /// <summary>Whether the writer reported the committed object as new.</summary>
    public bool IsNew => Outcome == ConceptWriteOutcome.Created;
}
