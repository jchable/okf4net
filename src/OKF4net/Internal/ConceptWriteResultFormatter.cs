// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Internal;

// Keep compatibility text (including exception details tracked by #211) out of the public record.
internal readonly record struct WriteOperationResult(ConceptWriteResult Result, string? FailureDetail = null,
    string? LogKind = null, string? LogDay = null, string? LegacyText = null, bool ExistedBeforeWrite = false)
{
    internal static WriteOperationResult Committed(BundleKey key, BundleObjectVersion version, int byteCount, bool existed,
        BundleWriteConditionKind condition = BundleWriteConditionKind.None)
    {
        var created = condition switch
        {
            BundleWriteConditionKind.MustNotExist => true,
            BundleWriteConditionKind.IfMatch => false,
            _ => !existed,
        };
        return new(new ConceptWriteResult(created ? ConceptWriteOutcome.Created : ConceptWriteOutcome.Written,
            key, version, byteCount, ConceptWriteReason.None, null), ExistedBeforeWrite: existed);
    }

    internal static WriteOperationResult Rejected(ConceptWriteOutcome outcome, ConceptWriteReason reason, string? detail,
        BundleKey? key = null) =>
        new(new ConceptWriteResult(outcome, key, null, 0, reason, Diagnostic(reason)), detail);

    internal WriteOperationResult WithNotificationFailure(string detail) => this with
    {
        Result = Result with
        {
            Reason = ConceptWriteReason.NotificationFailed,
            Message = Diagnostic(ConceptWriteReason.NotificationFailed),
        },
        FailureDetail = detail,
    };

    private static string Diagnostic(ConceptWriteReason reason) => reason switch
    {
        ConceptWriteReason.InvalidTarget => "The target is invalid or disallowed by the bundle's key policy.",
        ConceptWriteReason.InvalidContent => "The content could not be validated or written as text.",
        ConceptWriteReason.NameUnavailable => "The name is unavailable in the bundle.",
        ConceptWriteReason.AccessRefused => "The provider refused access to the target.",
        ConceptWriteReason.ConditionFailed => "The required object state or version did not match.",
        ConceptWriteReason.StorageFailure => "The storage operation failed.",
        ConceptWriteReason.OutcomeUnknown => "The provider could not determine whether the write committed.",
        ConceptWriteReason.NotificationFailed => "The write committed, but the notification failed.",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };
}

internal static class ConceptWriteResultFormatter
{
    internal static string Format(WriteOperationResult operation)
    {
        if (operation.LegacyText is { } text)
        {
            return text;
        }

        if (operation.FailureDetail is { } detail)
        {
            return Error(detail);
        }

        if (operation.LogKind is { } kind)
        {
            return $"Appended a '{kind}' entry under {operation.LogDay} in log.md.";
        }

        var result = operation.Result;
        var id = ConceptId.FromKey(result.Key!);
        var status = operation.ExistedBeforeWrite ? "updated" : "new";
        return $"Written {id} ({status}, {result.ByteCount} bytes). Remember to run okf_regenerate_indexes.";
    }

    internal static async ValueTask<string> FormatAsync(ValueTask<WriteOperationResult> operation) =>
        Format(await operation.ConfigureAwait(false));

    internal static string Error(string detail) => $"Error: {detail}";

    internal static string AlreadyExistsDetail(ConceptId id) =>
        $"'{id}' already exists; the write was refused. Read it before writing it.";

    internal static string ObservationConflictDetail(ConceptId id) =>
        $"'{id}' changed since it was read, or no longer exists; the write was refused. Read it again before writing it.";

    internal static string KeptChangingDetail(string subject, int attempts) =>
        $"{subject} kept changing while it was being written; the write was refused after {attempts} attempts.";

    // The fallback preserves the exception text for legacy callers (#211).
    internal static string ExceptionDetail(Exception error, string? subject) => (error, subject) switch
    {
        (BundleAccessRefusedException { Key: not null }, not null) =>
            $"{subject} resolves through a reparse point (symlink/junction), or an entry that could not be inspected, inside the bundle, which is not allowed.",
        (BundleWriteConflictException { Reason: BundleWriteConflictReason.NameUnavailable }, not null) =>
            $"{subject} cannot be stored under that name: the bundle holds an entry it would confuse with it (a directory, or a name differing only in case or Unicode form), or cannot hold the name.",
        _ => error.Message ?? string.Empty,
    };
}
