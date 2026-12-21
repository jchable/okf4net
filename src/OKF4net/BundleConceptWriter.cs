// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Globalization;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>One concept stamped by <see cref="BundleConceptWriter.RecordVerifications"/>.</summary>
/// <param name="ConceptId">The concept that was stamped.</param>
/// <param name="At">
/// The timestamp written. Callers could format their own — the CLI and the
/// Agents layer both see <c>OkfTimestamp</c> through <c>InternalsVisibleTo</c> —
/// but two clocks are one too many: only the writer holds the seam tests pin,
/// so it reports what it wrote.
/// </param>
/// <param name="ReplacedAt">Retained for compatibility; always null for appended events (OKF v0.3 §5.3).</param>
public readonly record struct VerificationRecord(string ConceptId, string At, string? ReplacedAt)
{
    // Captured from the version actually written, not a possibly stale CLI bundle image.
    internal bool PredatesGenerated { get; init; }
    internal bool NeverCurrent { get; init; }
    internal bool IsFuture { get; init; }
}

/// <summary>
/// The outcome of <see cref="BundleConceptWriter.RecordVerifications"/>:
/// errors-as-data, never thrown.
///
/// <b>Read <see cref="Records"/>, not just <see cref="Recorded"/>.</b> Every
/// concept is validated before the first byte is written, so a rejected batch
/// — unknown id, malformed actor, non-conformant document — writes nothing.
/// But writing several files cannot be atomic: if the third write fails on
/// I/O, the first two are already on disk. <see cref="Recorded"/> is then
/// false while <see cref="Records"/> lists the concepts whose write returned
/// successfully, and <see cref="Message"/> names them.
///
/// <b>The precise scope of that list.</b> An entry means "this concept's write
/// was committed", which is stronger than "was validated" (the reason
/// <c>Records</c> is built in the write loop, not the prepare loop). Each
/// write is atomic per object (<see cref="Providers.IBundleProvider.WriteAsync"/>,
/// issue #157): the concept the batch stopped on holds its whole previous
/// content, unless the provider reported an outcome it could not establish
/// (<see cref="Providers.BundleWriteOutcomeUnknownException"/>), which the
/// message then says. The honest reading of a failed batch is: the concepts
/// listed are stamped, the one it stopped on is named in the message, and the
/// ones after it were not attempted. Retry only the unrecorded concepts if another
/// event for an already-recorded concept is not intended: every call appends.
///
/// <b>A write notification that fails</b> (the <c>onWriteCommitted</c> callback
/// throwing an exception the writer converts: an I/O error, an <see cref="OkfException"/>,
/// a conflict raised by another operation included) is not a failed write: the
/// concept is on disk, so it is in <see cref="Records"/>, and the batch goes on.
/// <see cref="Recorded"/> stays true when every stamp is on disk; <see cref="Message"/>
/// is then the confirmation followed by <c>; the write notification failed: …</c>.
/// An exception the writer does not convert (an <see cref="OperationCanceledException"/>,
/// for one) propagates once that concept is on disk, and the batch ends there.
/// </summary>
/// <param name="Recorded">Whether every stamp of the batch is on disk.</param>
/// <param name="Message">A confirmation (saying so when a write notification failed), or what went wrong and how far it got.</param>
/// <param name="Records">One entry per concept actually stamped, in the order given.</param>
public readonly record struct VerificationOutcome(bool Recorded, string Message, IReadOnlyList<VerificationRecord> Records)
{
    private readonly BundleWriteReport? _report;

    /// <summary>
    /// What the batch wrote, object by object (spec §1, §4): the keys of the concepts whose write
    /// was committed, in order — the concepts of <see cref="Records"/>, a concept whose write
    /// notification then failed included — and, when a write failed,
    /// that concept's key with the reason (<see cref="Message"/> without its <c>Error: </c> prefix
    /// and without the <c>— already written: …</c> suffix; for a typed provider refusal a library
    /// sentence naming keys and types, for a raw I/O failure the runtime's own message, which can
    /// name a host path, until issue #211). Empty for a batch refused before its
    /// first write; the concepts after a failed one were not attempted and are in neither list.
    /// Never <see langword="null"/>, <see langword="default"/> included.
    /// </summary>
    public BundleWriteReport Report
    {
        get => _report ?? BundleWriteReport.Empty;
        init => _report = value;
    }
}

/// <summary>
/// What is wrong with one id passed to <see cref="BundleConceptWriter.CheckVerificationTargets"/>.
/// </summary>
internal enum VerificationTargetProblemKind
{
    /// <summary><see cref="ConceptId.TryParse(string, out ConceptId?)"/> rejects it, it is the reserved
    /// <c>index</c>/<c>log</c> name, the writer's key policy refuses its key -- see
    /// <see cref="BundleConceptWriter"/>'s private <c>ValidateConceptTarget</c> -- or the provider refuses
    /// its path (a reparse point, an entry that could not be inspected).</summary>
    InvalidId,

    /// <summary>The id resolves to a well-formed path, but no file exists there with that EXACT
    /// case for every segment — an id differing only in case from the real on-disk entry (e.g.
    /// <c>METRICS/DAU</c> naming an on-disk <c>metrics/dau.md</c>) is, correctly, a DIFFERENT,
    /// nonexistent concept id, matching what <c>bundle.Get</c> (ordinal <see cref="ConceptId"/>
    /// equality against ids <see cref="Bundle.Load(string)"/> builds from the real directory
    /// listing) has always answered — not a case-insensitive alias for it.</summary>
    NotFound,

    /// <summary>The file exists (with the right case) but its content is not a well-formed OKF
    /// document (<see cref="DocumentParseException"/> or a strict-UTF-8 decode failure).</summary>
    ParseFailure,

    /// <summary>The file exists but could not be read — an <see cref="IOException"/> (e.g. held
    /// open exclusively by another process) or <see cref="UnauthorizedAccessException"/>.</summary>
    Unreadable,

    /// <summary>The document parses but has no non-empty <c>type</c> (§3.2).</summary>
    NotConformant,

    /// <summary>Two or more ids in the batch resolve to the same file.</summary>
    DuplicateName,
}

/// <summary>
/// One offending id found by <see cref="BundleConceptWriter.CheckVerificationTargets"/>, carrying
/// enough for a caller to phrase its own message — see that method's remarks for why this returns
/// only the FIRST offender rather than every problem in the batch.
/// </summary>
/// <param name="Kind">What is wrong with <paramref name="ConceptId"/>.</param>
/// <param name="ConceptId">The offending id, exactly as given by the caller (not normalized).</param>
/// <param name="Detail">
/// The specific reason, for kinds whose wording varies by cause: <c>BundleConceptWriter</c>'s
/// private <c>ValidateConceptTarget</c>'s own message, or its message for a path the provider refuses, for <see cref="VerificationTargetProblemKind.InvalidId"/>, or the underlying
/// exception's message for <see cref="VerificationTargetProblemKind.ParseFailure"/> and
/// <see cref="VerificationTargetProblemKind.Unreadable"/>. Captured once, here, rather than
/// re-derived by a renderer — re-running a disk check a second time to recover a string it already
/// had is both wasted I/O and, for a reparse-point check, a second window for the answer to change
/// underneath it. <see langword="null"/> for every other kind.
/// </param>
internal readonly record struct VerificationTargetProblem(VerificationTargetProblemKind Kind, string ConceptId, string? Detail = null)
{
    /// <summary>
    /// <see cref="Detail"/> terminated by EXACTLY ONE period — the single rule
    /// for the two renderers whose house style is a period-ended sentence
    /// (<see cref="BundleConceptWriter"/>'s own <c>FormatVerificationTargetProblem</c>
    /// and the <c>okf_verify</c> tool; the <c>okf verify</c> CLI verb terminates
    /// nothing and interpolates <see cref="Detail"/> directly).
    ///
    /// Neither "always append" nor "never append" is right, which is why this
    /// exists rather than a literal <c>.</c> at each call site: an
    /// <see cref="IOException"/>'s message always ends in a period already, so
    /// appending one produced a doubled <c>..</c> on every unreadable-concept
    /// refusal, while a library-authored reader message (<c>"… more than one
    /// YAML document"</c>) never ends in one and needs it.
    /// </summary>
    internal string DetailAsSentence() =>
        Detail is null or "" ? string.Empty
        : Detail.EndsWith('.') ? Detail
        : Detail + ".";
}

/// <summary>
/// The core, thread-safe write primitive for OKF bundles: producer-validated,
/// serialized create/update of a concept and an atomic read-modify-write
/// append-to-concept, over one bundle provider (spec §3, §4, §9). Every byte it
/// writes goes through <see cref="IBundleProvider.WriteAsync"/>, which commits each
/// object atomically under its own path guards; the writer validates every key
/// under the same policy as a load (spec §2), refuses a creation that would make
/// the tree invalid, and checks <see cref="BundleProviderCapabilities.CanWrite"/>
/// before anything else. Both <c>OKF4net.Agents.OkfBundleTools</c> and
/// <c>OKF4net.Catalog.FileMemoryStore</c> share this one write path and one
/// process-wide per-bundle lock registry (no duplicate lock registry, no divergent
/// second write path). Never throws for an expected error — I/O, YAML,
/// validation, provider refusals and conflicts are returned as an
/// <c>Error: ...</c> result string; a provider that cannot write is a host
/// mistake and throws <see cref="BundleReadOnlyException"/>.
/// </summary>
public sealed class BundleConceptWriter
{
    /// <summary>
    /// The prefix of the lock key of a writer over any provider but the filesystem one
    /// (decision B11): the key is this prefix and <see cref="IBundleProvider.Id"/>, which no
    /// canonical root path can equal (those are absolute).
    /// </summary>
    private const string ProviderLockPrefix = "provider:";

    /// <summary>
    /// One lock per resolved bundle root, shared across writers and aliases.
    /// Resolution happens at each acquisition, through
    /// <see cref="ReparsePoints.ResolveLockKey"/>; failures use the normalized
    /// lexical path. Case-insensitive registry keys deliberately over-serialize
    /// case-distinct paths rather than split ordinary case-variant spellings.
    /// <see cref="LexicalLocks"/> additionally keeps operations on the same
    /// lexical root serialized when resolution changes between acquisitions.
    /// </summary>
    /// <remarks>
    /// Both registries live for the process's lifetime: one entry per lexical
    /// root and one per resolved key ever observed, including new targets of a
    /// retargeted link. Hosts accepting untrusted bundle roots must bound those
    /// distinct roots and targets upstream. Entries cannot simply be evicted
    /// while writers may still be using their locks.
    /// </remarks>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> BundleLocks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Stable gates for identical namespace-normalized lexical roots (ordinal).
    /// Case-distinct aliases must not create extra dependencies between otherwise
    /// independent resolved bundles. An operation holds its gate and its
    /// resolved lock together, preserving same-root serialization across
    /// topology changes. A contended resolved lock is waited for WITHOUT this
    /// gate (see <see cref="EnterWriteLock"/>).
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LexicalLocks = new(StringComparer.Ordinal);

    /// <summary>
    /// Over the filesystem provider, its <see cref="FileSystemBundleProvider.Root"/> through
    /// <see cref="ReparsePoints.CanonicalizeRoot"/>, with Windows namespace forms
    /// normalized, computed once: the key of the lexical gate, and the
    /// starting point <see cref="ReparsePoints.ResolveLockKey"/> resolves from.
    /// Over any other provider, <see cref="ProviderLockPrefix"/> and its
    /// <see cref="IBundleProvider.Id"/>, used as it is (nothing to resolve).
    /// </summary>
    private readonly string _lexicalRoot;

    private readonly Action? _onWriteCommitted;
    private readonly BundleHandle? _handle;

    /// <summary>Where every byte is read and written.</summary>
    private readonly IBundleProvider _provider;

    /// <summary><see cref="_provider"/> when it is the filesystem provider: its root keys the lock registry and backs the obsolete <c>BundleRoot</c>, and its test hooks back the writer's.</summary>
    private readonly FileSystemBundleProvider? _fileSystem;

    /// <summary>The key policy every write is checked against: the provider's native constraints under the options' policy, exactly as a load builds it (spec §2, decision B2).</summary>
    private readonly BundleKeyValidator _validator;

    /// <summary>The bounds of every read and listing the writer makes (spec §6).</summary>
    private readonly BundleLimits _limits;

    private Action? _beforeLateReparseCheckForTest;

    /// <summary>When true, a meaningful write creates a <c>generated</c> mapping (OKF v0.3 §5.2) if none exists. Off by default.</summary>
    internal bool AutoStampGenerated { get; set; }

    /// <summary>
    /// Clock seam for the <c>generated</c> auto-stamp and for
    /// <see cref="RecordVerifications"/>'s <c>at</c>; overridable in tests.
    /// </summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// The §7 producer actor used by memory capture: the library version, not the spec version.
    /// Automatic generation timestamps never invent an actor (OKF v0.3 §5.2).
    /// </summary>
    internal static string DefaultProducerActor { get; } = "okf4net/" + ProductVersion.Library;

    /// <summary>Creates a writer over the directory <paramref name="bundleRoot"/>, through a <see cref="FileSystemBundleProvider"/> built over it.</summary>
    /// <param name="bundleRoot">The bundle's root directory.</param>
    /// <param name="onWriteCommitted">
    /// Optional callback invoked once after each successful write, after the
    /// write lock is released (#152: a callback under the lock could not call
    /// back into the same bundle) — the seam <c>OkfBundleTools</c> uses to
    /// invalidate its bundle cache. <see langword="null"/> (the default) for callers with no cache.
    /// It runs once the write is final, after any retry, and never causes one:
    /// an exception it throws that the writer converts (an I/O error, an
    /// <see cref="OkfException"/>, a provider conflict included) is reported as
    /// each write method says, the write committed; any other (an
    /// <see cref="OperationCanceledException"/>, for one) propagates to the
    /// caller unchanged, the write committed.
    /// </param>
    public BundleConceptWriter(string bundleRoot, Action? onWriteCommitted = null)
        : this(new FileSystemBundleProvider(bundleRoot ?? throw new ArgumentNullException(nameof(bundleRoot))), onWriteCommitted)
    {
    }

    /// <summary>
    /// Creates a writer over the provider and options of <paramref name="handle"/> (spec §5.2,
    /// §9). A committed write invalidates the handle for the next access by default.
    /// With <see cref="BundleHandle.PublishOwnWrites"/> enabled, the writer can publish the updated
    /// image when the storage evidence permits it. The caller's callback runs after the write lease is released.
    /// </summary>
    /// <param name="handle">The handle whose provider and image the writer updates.</param>
    /// <param name="onWriteCommitted">As for <see cref="BundleConceptWriter(string, Action?)"/>, run after the handle is updated or invalidated.</param>
    public BundleConceptWriter(BundleHandle handle, Action? onWriteCommitted = null)
        : this(
            (handle ?? throw new ArgumentNullException(nameof(handle))).Provider,
            handle.PublishOwnWrites ? onWriteCommitted : () =>
            {
                handle.Invalidate();
                onWriteCommitted?.Invoke();
            },
            handle.Options)
    {
        _handle = handle.PublishOwnWrites ? handle : null;
    }

    /// <summary>Creates a writer over <paramref name="provider"/> (spec §9).</summary>
    /// <param name="provider">Where the bundle is read and written. A provider whose <see cref="BundleProviderCapabilities.CanWrite"/> is <see langword="false"/> makes every write method throw <see cref="BundleReadOnlyException"/>. The in-process write lock is keyed by the provider's <see cref="IBundleProvider.Id"/> unless it is a <see cref="FileSystemBundleProvider"/> itself (keyed by its root): a decorator around a <see cref="FileSystemBundleProvider"/> therefore does not share the directory's lock with a writer built from the root string, and two such writers are serialised only by the provider's own commit lock and the write conditions (decision B11).</param>
    /// <param name="onWriteCommitted">As for <see cref="BundleConceptWriter(string, Action?)"/>.</param>
    /// <param name="options">The key policy, extra key validators and bounds the writer applies — the same as a load of this bundle should use, so that the writer never creates a key the load would discard. <see langword="null"/>: <see cref="BundleLoadOptions.Default"/>.</param>
    public BundleConceptWriter(IBundleProvider provider, Action? onWriteCommitted = null, BundleLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        _fileSystem = provider as FileSystemBundleProvider;
        _onWriteCommitted = onWriteCommitted;
        options ??= BundleLoadOptions.Default;
        _validator = new BundleKeyValidator(provider.NativeConstraints, options.KeyPolicy, options.ExtraKeyValidators);
        _limits = options.Limits;

        // Only the LEXICAL form is computed here (and an invalid path still
        // throws here, as before). The write lock's registry key is NOT: it
        // is resolved through reparse points each time a thread takes the
        // lock (EnterWriteLock), because the topology can change after
        // construction -- a writer built over `later/bundle` while `later` did
        // not exist must still meet a writer over the junction target once
        // `later` becomes a junction (#86). Any other provider is keyed by its
        // Id, which nothing resolves (decision B11).
        _lexicalRoot = _fileSystem is not null
            ? ReparsePoints.NormalizeNamespaceForLockKey(ReparsePoints.CanonicalizeRoot(_fileSystem.Root))
            : ProviderLockPrefix + provider.Id;
    }

    /// <summary>The bundle root, as passed to the constructor (the filesystem provider's <see cref="FileSystemBundleProvider.Root"/>). Obsolete (spec §9, §10): a writer over another provider has no root.</summary>
    /// <exception cref="NotSupportedException">The writer was built over another provider: a path has no meaning for it (spec §9).</exception>
    [Obsolete("BundleConceptWriter.BundleRoot has no meaning for a writer over a provider other than the filesystem: the writer exposes no provider, so keep the root path you constructed it with, or construct it over a FileSystemBundleProvider you hold and use that provider's Root. Removed with the asynchronous provider contract (#152).")]
    public string BundleRoot => _fileSystem?.Root
        ?? throw new NotSupportedException("this writer is not over a filesystem provider, so it has no bundle root");

    /// <summary>
    /// Takes this bundle's write lock and returns a <see cref="WriteLease"/> whose
    /// <see cref="WriteLease.Dispose"/> releases it. Every write this class performs
    /// runs inside one, and a co-located caller (<c>OkfBundleTools</c>'s cache
    /// access and index regeneration) takes one to serialize its own
    /// read-modify-write sequences against this writer's writes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The guarantee, exactly: writers in one process serialize when, at the
    /// moment they take the lock, their roots resolve to the same directory
    /// (<see cref="ReparsePoints.ResolveLockKey"/>). A junction or symlink to
    /// the bundle, or to one of its ancestors, is such an alias and shares the
    /// lock. If resolution fails, the key falls back to the lexical root, so
    /// the lock is then shared only by spellings of the same lexical path. A
    /// topology change DURING an operation is not followed: the acquisition
    /// resolves the root once, and the lease keeps what it resolved for the
    /// whole operation. A stable lexical gate also keeps another operation on
    /// the same lexical root from overlapping it, even if resolution changes.
    /// </para>
    /// <para>
    /// There is no ambient re-entrance (#152): a lease is not tied to a thread,
    /// so it survives an <see langword="await"/>, and an operation that already
    /// holds the lease must pass it to the code it calls (the <c>…Locked</c>
    /// bodies) instead of acquiring again, which would wait for itself. No
    /// operation in this library holds two bundles' leases at once.
    /// </para>
    /// <para>
    /// A contended resolved lock is waited for WITHOUT the gate, then the
    /// acquisition resolves and tries again: the owner of the resolved lock
    /// can never be waiting for a gate this caller holds, so no wait cycle
    /// passes through a gate.
    /// </para>
    /// <para>
    /// Still in-process only: nothing here serializes a second process writing
    /// the same bundle, and a C# lock cannot stop an external actor mutating
    /// the bundle's files on disk -- see <see cref="ValidateConceptTarget"/>'s
    /// remarks for that separate, residual TOCTOU limitation.
    /// </para>
    /// </remarks>
    internal WriteLease EnterWriteLock()
    {
        var gate = LexicalLocks.GetOrAdd(_lexicalRoot, static _ => new SemaphoreSlim(1, 1));
        while (true)
        {
            SemaphoreSlim? resolved = null;
            var gateTaken = false;
            var resolvedTaken = false;
            try
            {
                gate.Wait();
                gateTaken = true;

                // Resolve AFTER the gate, including after each wait: an earlier
                // operation may have changed the root.
                resolved = ResolveLockObject();
                if (resolved.Wait(0))
                {
                    resolvedTaken = true;
                    var lease = new WriteLease(gate, resolved);
                    // Both holds now belong to the lease.
                    gateTaken = false;
                    resolvedTaken = false;
                    return lease;
                }
            }
            finally
            {
                if (resolvedTaken)
                {
                    resolved!.Release();
                }

                if (gateTaken)
                {
                    gate.Release();
                }
            }

            // Never wait for another operation's resolved lock while holding
            // the lexical gate. Wait without it, then retry BOTH acquisition
            // and resolution; this wait is not the operation's hold.
            BeforeContendedWaitForTest?.Invoke();
            resolved!.Wait();
            resolved.Release();
        }
    }

    /// <summary>
    /// <see cref="EnterWriteLock"/> without the blocking (#152): the same acquisition, the waits
    /// asynchronous and cancellable. A cancelled wait leaves nothing held.
    /// </summary>
    internal async ValueTask<WriteLease> EnterWriteLockAsync(CancellationToken ct)
    {
        var gate = LexicalLocks.GetOrAdd(_lexicalRoot, static _ => new SemaphoreSlim(1, 1));
        while (true)
        {
            SemaphoreSlim? resolved = null;
            var gateTaken = false;
            var resolvedTaken = false;
            try
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                gateTaken = true;

                // Resolve AFTER the gate, including after each wait (see EnterWriteLock).
                resolved = ResolveLockObject();
                if (resolved.Wait(0))
                {
                    resolvedTaken = true;
                    var lease = new WriteLease(gate, resolved);
                    gateTaken = false;
                    resolvedTaken = false;
                    return lease;
                }
            }
            finally
            {
                if (resolvedTaken)
                {
                    resolved!.Release();
                }

                if (gateTaken)
                {
                    gate.Release();
                }
            }

            BeforeContendedWaitForTest?.Invoke();
            await resolved!.WaitAsync(ct).ConfigureAwait(false);
            resolved.Release();
        }
    }

    /// <summary>How one write operation runs: the token it honours, and whether it is the synchronous spelling (its lock wait and its retry waits block; it never awaits anything that is not already complete).</summary>
    private readonly record struct WriteRun(CancellationToken Ct, bool Synchronous)
    {
        internal static WriteRun Sync => new(CancellationToken.None, true);

        internal static WriteRun Async(CancellationToken ct) => new(ct, false);
    }

    private async ValueTask<WriteLease> AcquireLeaseAsync(WriteRun run) =>
        run.Synchronous ? EnterWriteLock() : await EnterWriteLockAsync(run.Ct).ConfigureAwait(false);

    /// <summary>
    /// Test-only hook, invoked (if set) on the acquiring thread in
    /// <see cref="EnterWriteLock"/> after it found the resolved lock busy
    /// and released the gate, immediately before it waits for that lock.
    /// </summary>
    internal Action? BeforeContendedWaitForTest { get; set; }

    /// <summary>
    /// The registry object this writer's root resolves to NOW, without
    /// taking it. Test-only.
    /// </summary>
    internal object CurrentLockObjectForTest() => ResolveLockObject();

    /// <summary>
    /// This writer's lexical gate, so a test can hold it from another thread
    /// and stand in for a writer caught between taking the gate and taking its
    /// resolved lock. Test-only.
    /// </summary>
    internal SemaphoreSlim LexicalGateForTest() => LexicalLocks.GetOrAdd(_lexicalRoot, static _ => new SemaphoreSlim(1, 1));

    private SemaphoreSlim ResolveLockObject() =>
        BundleLocks.GetOrAdd(_fileSystem is not null ? ReparsePoints.ResolveLockKey(_lexicalRoot) : _lexicalRoot, static _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Test-only hook, invoked (if set) immediately before the late
    /// reparse-point re-check of a write. Over a <see cref="FileSystemBundleProvider"/>
    /// it is that provider's <c>ParentsResolvedForTest</c>: it fires inside
    /// <see cref="IBundleProvider.WriteAsync"/> once the object's parent directories
    /// exist (found, or just created), before the provider's STRICT re-check of
    /// the whole path and before its temporary is created — exactly where the
    /// writer's own <see cref="Directory.CreateDirectory(string)"/> and late
    /// re-check sat before the write moved behind the provider. Lets a test
    /// deterministically simulate a filesystem substitution racing the final
    /// write -- e.g. deleting the just-created parent directory and replacing
    /// it with a junction to an external directory -- at exactly the point
    /// such a race would need to land, instead of relying on real (flaky,
    /// unreliable) thread timing. Over any other provider it has no effect
    /// (script that provider instead). <see langword="internal"/>, always
    /// <see langword="null"/> outside tests, so it has zero effect on
    /// production behavior.
    /// </summary>
    internal Action? BeforeLateReparseCheckForTest
    {
        get => _beforeLateReparseCheckForTest;
        set
        {
            _beforeLateReparseCheckForTest = value;
            if (_fileSystem is not null)
            {
                _fileSystem.ParentsResolvedForTest = value is null ? null : _ => value();
            }
        }
    }

    /// <summary>
    /// Creates or updates one concept document. Producer-grade validation
    /// (<see cref="OkfDocument.Validate"/>: non-empty <c>type</c>,
    /// <c>title</c>, and <c>description</c>) runs BEFORE
    /// anything is written — on failure, the file on disk (if any) is left
    /// untouched. Never throws for expected errors (a null/blank/malformed
    /// concept id, a reserved id, invalid frontmatter YAML, or a failed
    /// validation) — those are reported as a plain-text message instead.
    ///
    /// <b>What an existing file keeps.</b> A concept that already exists is read and edited, not
    /// written again (design §6.5, <see cref="FrontmatterEdit"/>): only the values that differ are
    /// rewritten, at the smallest grain that holds each change, and every other byte stays —
    /// comments, quoting, layout, line breaks and key order. The file's key order wins over the
    /// caller's: a key the caller leaves out is removed, a new one goes last. The body is
    /// compared as <see cref="OkfDocument.Parse"/> reads it (a final line break, and CRLF for LF,
    /// do not count): an equal body keeps its bytes, a body that continues it keeps them and adds
    /// the new lines in the file's line break, any other replaces everything after the closing
    /// fence. A Trivial write equal to the file changes no byte and is still a write (provider, result,
    /// notification). The whole emitted document is written instead to a file that gives no base
    /// (no frontmatter block, a frontmatter that does not read, a file that cannot be read), and
    /// by an unconditional write over a file that kept changing for <see cref="MaxAttempts"/>
    /// attempts. An edit that cannot be made without changing a value writes nothing and returns
    /// an error.
    /// Meaningful writes advance generated.at even if the caller resends the old stamp (OKF v0.3 §5.2).
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>tables/refunds</c>.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 (as inside a document's frontmatter block, without the <c>---</c> delimiters; nested maps and lists keep their structure).</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public string WriteConcept(string conceptId, string frontmatterYaml, string body, ContentChange change = ContentChange.Meaningful) =>
        WriteConcept(conceptId, frontmatterYaml, body, BundleWriteCondition.None, change);

    /// <summary>
    /// Like <see cref="WriteConcept(string, string, string, ContentChange)"/>, under a condition the provider checks
    /// atomically with the write (spec §4): <see cref="BundleWriteCondition.IfMatch"/> with the version a
    /// read returned replaces the concept only if it has not changed since;
    /// <see cref="BundleWriteCondition.MustNotExist"/> creates it only if it does not exist yet;
    /// <see cref="BundleWriteCondition.None"/> is the unconditional write of the three-argument overload.
    /// A condition that does not hold writes nothing and returns an <c>Error: …</c> that tells the caller
    /// to read the concept (again). Never retried: a retry would overwrite what the caller has not seen.
    /// The caller's condition is the condition of the write: under <see cref="BundleWriteCondition.IfMatch"/>
    /// the targeted edit is made only when the file is read at that version (otherwise the write is
    /// attempted as is and refused); <see cref="BundleWriteCondition.MustNotExist"/> reads nothing;
    /// <see cref="BundleWriteCondition.None"/> writes the edit under the version it read and, on a
    /// conflict, reads and edits again (<see cref="MaxAttempts"/> attempts in all), then writes the whole
    /// document with no condition, so an unconditional write never fails on a conflict.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>tables/refunds</c>.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 (as inside a document's frontmatter block, without the <c>---</c> delimiters; nested maps and lists keep their structure).</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="condition">The condition on the concept's current version.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public string WriteConcept(string conceptId, string frontmatterYaml, string body, BundleWriteCondition condition, ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.Format(SyncBridge.Run(WriteConceptCoreAsync(conceptId, frontmatterYaml, body, condition, change, WriteRun.Sync)));

    /// <summary>The asynchronous <see cref="WriteConcept(string, string, string, ContentChange)"/> (#152): the same writing, the provider asked asynchronously; cancellable until the provider commits.</summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>).</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2, without the <c>---</c> delimiters.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="ct">Cancels the write before its commit: nothing is written, and the call ends with an <see cref="OperationCanceledException"/>. After the commit the result is returned and the write notification runs.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public ValueTask<string> WriteConceptAsync(string conceptId, string frontmatterYaml, string body, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.FormatAsync(WriteConceptCoreAsync(conceptId, frontmatterYaml, body, BundleWriteCondition.None, change, WriteRun.Async(ct)));

    /// <summary>The asynchronous <see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/> (#152).</summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>).</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2, without the <c>---</c> delimiters.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="condition">The condition on the concept's current version.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public ValueTask<string> WriteConceptAsync(string conceptId, string frontmatterYaml, string body, BundleWriteCondition condition, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.FormatAsync(WriteConceptCoreAsync(conceptId, frontmatterYaml, body, condition, change, WriteRun.Async(ct)));

    /// <summary>Writes a concept and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 without the enclosing fences.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ConceptWriteResult TryWriteConcept(string conceptId, string frontmatterYaml, string body, ContentChange change = ContentChange.Meaningful) =>
        TryWriteConcept(conceptId, frontmatterYaml, body, BundleWriteCondition.None, change);

    /// <summary>Writes a concept under the supplied write condition and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 without the enclosing fences.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="condition">The condition the provider checks atomically with the write.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ConceptWriteResult TryWriteConcept(string conceptId, string frontmatterYaml, string body, BundleWriteCondition condition, ContentChange change = ContentChange.Meaningful) =>
        SyncBridge.Run(WriteConceptCoreAsync(conceptId, frontmatterYaml, body, condition, change, WriteRun.Sync)).Result;

    /// <summary>Writes a concept and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 without the enclosing fences.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ValueTask<ConceptWriteResult> TryWriteConceptAsync(string conceptId, string frontmatterYaml, string body, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        TryWriteConceptAsync(conceptId, frontmatterYaml, body, BundleWriteCondition.None, ct, change);

    /// <summary>Writes a concept under the supplied write condition and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 without the enclosing fences.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="condition">The condition the provider checks atomically with the write.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public async ValueTask<ConceptWriteResult> TryWriteConceptAsync(string conceptId, string frontmatterYaml, string body, BundleWriteCondition condition, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        (await WriteConceptCoreAsync(conceptId, frontmatterYaml, body, condition, change, WriteRun.Async(ct)).ConfigureAwait(false)).Result;

    /// <summary>Applies a caller's policy to validated frontmatter under the write lease, before the conditioned write.</summary>
    internal ValueTask<string> WriteConceptAsync(string conceptId, string frontmatterYaml, string body, BundleWriteCondition condition,
        Func<Frontmatter, CancellationToken, ValueTask<string?>>? refuseWrite, CancellationToken ct, ContentChange change) =>
        ConceptWriteResultFormatter.FormatAsync(WriteConceptCoreAsync(conceptId, frontmatterYaml, body, condition, change, WriteRun.Async(ct), refuseWrite));

    private async ValueTask<WriteOperationResult> WriteConceptCoreAsync(string conceptId, string frontmatterYaml, string body, BundleWriteCondition condition, ContentChange change, WriteRun run,
        Func<Frontmatter, CancellationToken, ValueTask<string?>>? refuseWrite = null)
    {
        GuardWritable(run);
        if (string.IsNullOrWhiteSpace(conceptId))
        {
            return Refuse(ConceptWriteReason.InvalidTarget, "invalid concept id — it must not be empty.");
        }

        if (conceptId.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidTarget, "invalid concept id — it must not contain a null character.");
        }

        if (frontmatterYaml is null)
        {
            return Refuse(ConceptWriteReason.InvalidContent, "frontmatter must not be null.");
        }

        if (frontmatterYaml.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidContent, "invalid frontmatter — it must not contain a null character.");
        }

        if (body is null)
        {
            return Refuse(ConceptWriteReason.InvalidContent, "body must not be null.");
        }

        if (body.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidContent, "invalid body — it must not contain a null character.");
        }

        ConceptTarget? resolved = null;
        return await RunResultAsync(
            async () =>
            {
                var targetError = ValidateConceptTarget(conceptId, out var target);
                if (targetError is not null)
                {
                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidTarget, targetError);
                }

                resolved = target;
                var (wanted, buildError) = ValidateContent(YamlValue.Parse(frontmatterYaml), body);
                if (buildError is not null)
                {
                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, buildError, target.Key);
                }

                // Serialized under the bundle's write lock (shared with
                // AppendToConceptAtomic and, since EnterWriteLock takes it from
                // the process-wide BundleLocks registry under the root's resolved
                // key, with every OTHER BundleConceptWriter instance whose root
                // resolves to this same directory, not just this instance) so
                // concurrent writers can't interleave the read of the current
                // file with another writer's write. The committed
                // callback runs after the lock is released (#152).
                return await WriteThenNotifyAsync(async committed =>
                {
                    if (refuseWrite is not null && await refuseWrite(wanted!.Frontmatter, run.Ct).ConfigureAwait(false) is { } refusal)
                    {
                        return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, null, target.Key) with { LegacyText = refusal };
                    }

                    return await WriteConceptLockedAsync(target, wanted!, change, condition, committed, run).ConfigureAwait(false);
                }, run).ConfigureAwait(false);
            },
            ex => WriteFailure(ex, resolved?.Key, resolved is { } target ? $"'{target.Id}'" : null)).ConfigureAwait(false);
    }

    /// <summary>
    /// Like <see cref="WriteConcept(string, string, string, ContentChange)"/>, but takes an already-built
    /// <see cref="Frontmatter"/> instead of pre-serialized YAML text — skips the serialize/re-parse
    /// round trip for a programmatic caller (e.g. the forthcoming <c>OkfDocumentBuilder</c>). Same
    /// producer-grade validation, per-bundle lock, reparse-point guards and targeted edit of an
    /// existing file as the string overload (both share <see cref="ValidateConceptTarget"/>,
    /// <see cref="ValidateContent"/>, and <see cref="WriteConceptLockedAsync"/>).
    ///
    /// Operates on a shallow copy of <paramref name="frontmatter"/>'s underlying mapping, never the
    /// caller's own <see cref="YamlMapping"/> instance — <see cref="Frontmatter.AsMapping"/> returns
    /// that instance directly (no defensive copy of its own), and mutating it in place (e.g. via
    /// auto-stamping, see <see cref="ApplyContentChange"/>) would otherwise silently modify an object
    /// the caller may still hold and inspect afterward.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>tables/refunds</c>.</param>
    /// <param name="frontmatter">The frontmatter to write. Not mutated by this call.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public string WriteConcept(string conceptId, Frontmatter frontmatter, string body, ContentChange change = ContentChange.Meaningful) =>
        WriteConcept(conceptId, frontmatter, body, BundleWriteCondition.None, change);

    /// <summary>
    /// Like <see cref="WriteConcept(string, Frontmatter, string, ContentChange)"/>, under a condition the provider checks
    /// atomically with the write — see <see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/>.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>tables/refunds</c>.</param>
    /// <param name="frontmatter">The frontmatter to write. Not mutated by this call.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="condition">The condition on the concept's current version.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public string WriteConcept(string conceptId, Frontmatter frontmatter, string body, BundleWriteCondition condition, ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.Format(SyncBridge.Run(WriteConceptCoreAsync(conceptId, frontmatter, body, condition, change, WriteRun.Sync)));

    /// <summary>The asynchronous <see cref="WriteConcept(string, Frontmatter, string, ContentChange)"/> (#152).</summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>).</param>
    /// <param name="frontmatter">The frontmatter to write. Not mutated by this call.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public ValueTask<string> WriteConceptAsync(string conceptId, Frontmatter frontmatter, string body, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.FormatAsync(WriteConceptCoreAsync(conceptId, frontmatter, body, BundleWriteCondition.None, change, WriteRun.Async(ct)));

    /// <summary>The asynchronous <see cref="WriteConcept(string, Frontmatter, string, BundleWriteCondition, ContentChange)"/> (#152).</summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>).</param>
    /// <param name="frontmatter">The frontmatter to write. Not mutated by this call.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="condition">The condition on the concept's current version.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public ValueTask<string> WriteConceptAsync(string conceptId, Frontmatter frontmatter, string body, BundleWriteCondition condition, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.FormatAsync(WriteConceptCoreAsync(conceptId, frontmatter, body, condition, change, WriteRun.Async(ct)));

    /// <summary>Writes a concept and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatter">The frontmatter to write. This call leaves it unchanged.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ConceptWriteResult TryWriteConcept(string conceptId, Frontmatter frontmatter, string body, ContentChange change = ContentChange.Meaningful) =>
        TryWriteConcept(conceptId, frontmatter, body, BundleWriteCondition.None, change);

    /// <summary>Writes a concept under the supplied write condition and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatter">The frontmatter to write. This call leaves it unchanged.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="condition">The condition the provider checks atomically with the write.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ConceptWriteResult TryWriteConcept(string conceptId, Frontmatter frontmatter, string body, BundleWriteCondition condition, ContentChange change = ContentChange.Meaningful) =>
        SyncBridge.Run(WriteConceptCoreAsync(conceptId, frontmatter, body, condition, change, WriteRun.Sync)).Result;

    /// <summary>Writes a concept and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatter">The frontmatter to write. This call leaves it unchanged.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ValueTask<ConceptWriteResult> TryWriteConceptAsync(string conceptId, Frontmatter frontmatter, string body, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        TryWriteConceptAsync(conceptId, frontmatter, body, BundleWriteCondition.None, ct, change);

    /// <summary>Writes a concept under the supplied write condition and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatter">The frontmatter to write. This call leaves it unchanged.</param>
    /// <param name="body">The Markdown body.</param>
    /// <param name="condition">The condition the provider checks atomically with the write.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public async ValueTask<ConceptWriteResult> TryWriteConceptAsync(string conceptId, Frontmatter frontmatter, string body, BundleWriteCondition condition, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        (await WriteConceptCoreAsync(conceptId, frontmatter, body, condition, change, WriteRun.Async(ct)).ConfigureAwait(false)).Result;

    private async ValueTask<WriteOperationResult> WriteConceptCoreAsync(string conceptId, Frontmatter frontmatter, string body, BundleWriteCondition condition, ContentChange change, WriteRun run)
    {
        GuardWritable(run);
        if (string.IsNullOrWhiteSpace(conceptId))
        {
            return Refuse(ConceptWriteReason.InvalidTarget, "invalid concept id — it must not be empty.");
        }

        if (conceptId.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidTarget, "invalid concept id — it must not contain a null character.");
        }

        ArgumentNullException.ThrowIfNull(frontmatter);

        if (body is null)
        {
            return Refuse(ConceptWriteReason.InvalidContent, "body must not be null.");
        }

        if (body.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidContent, "invalid body — it must not contain a null character.");
        }

        ConceptTarget? resolved = null;
        return await RunResultAsync(
            async () =>
            {
                var targetError = ValidateConceptTarget(conceptId, out var target);
                if (targetError is not null)
                {
                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidTarget, targetError);
                }

                resolved = target;
                var wanted = new OkfDocument(Frontmatter.FromMapping(ShallowCopy(frontmatter.AsMapping())), body);
                wanted.Validate();
                return await WriteThenNotifyAsync(committed => WriteConceptLockedAsync(target, wanted, change, condition, committed, run), run).ConfigureAwait(false);
            },
            ex => WriteFailure(ex, resolved?.Key, resolved is { } target ? $"'{target.Id}'" : null)).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies <paramref name="map"/>'s entries into a fresh <see cref="YamlMapping"/>, preserving
    /// its <see cref="YamlValue.Tag"/> (design §6.2), order and every entry verbatim (including a
    /// duplicate or non-string key, via <see cref="YamlMapping.PushRaw"/>) — a shallow copy, sufficient because
    /// <see cref="WriteConcept(string, Frontmatter, string, ContentChange)"/> replaces only top-level values
    /// in the copy, and copies generated before changing its at; the targeted edit only reads it.
    /// </summary>
    private static YamlMapping ShallowCopy(YamlMapping map)
    {
        var copy = new YamlMapping { Tag = map.Tag };
        foreach (var (key, value) in map.Entries)
        {
            copy.PushRaw(key, value);
        }

        return copy;
    }

    /// <summary>
    /// Atomically reads, transforms, and rewrites one concept's body under
    /// the shared bundle lock — the seam a same-day memory-capture caller
    /// (e.g. <c>OKF4net.Agents.OkfContextProvider.CaptureMemory</c>) uses to
    /// close a lost-update race (E2): before this
    /// existed, a caller that read a concept's body via a cached bundle,
    /// built a new body from it OUTSIDE any lock, then called the plain
    /// <see cref="WriteConcept(string, string, string, ContentChange)"/>, could have that read/build/write sequence
    /// interleave with a concurrent caller doing the same for the same
    /// concept — both read the same "before" body, and the second write
    /// silently clobbers the first's change (a lost update), even if some
    /// OTHER, already-locked write faithfully recorded both calls, producing
    /// a count divergence between the two.
    /// Here, the read of the concept's CURRENT on-disk body, the caller's
    /// <paramref name="buildBody"/> transform, and the validated write all
    /// happen inside one unbroken hold of the bundle's write lock
    /// (<see cref="EnterWriteLock"/>), so two
    /// concurrent calls for the same concept id can never interleave: the
    /// second call's read always observes the first call's completed write.
    /// Because that lock comes from the process-wide
    /// <c>BundleLocks</c> registry (keyed by the bundle root resolved through
    /// reparse points when the lock is taken),
    /// this holds for two concurrent calls on the SAME <see cref="BundleConceptWriter"/>
    /// instance AND for two concurrent calls on two SEPARATE instances
    /// whose roots resolve to the same directory, a junction or symlink to it
    /// included -- but only within one process:
    /// it does not serialize a second process writing the same bundle path.
    /// The write is therefore conditioned on the version read
    /// (<see cref="BundleWriteCondition.IfMatch"/>, or
    /// <see cref="BundleWriteCondition.MustNotExist"/> for a creation). The filesystem provider
    /// coordinates the condition check and commit across cooperating processes of the same
    /// user when its local lock cache is available (see <see cref="FileSystemBundleProvider.WriteAsync"/>).
    /// On a conflict or commit-lock timeout, the
    /// whole read-transform-write is tried again on what is there now —
    /// at most <see cref="MaxAttempts"/> attempts, with a short random delay
    /// between them (spec §4). After the last attempt a conflict is returned as an
    /// <c>Error: ...</c> message. A final commit-lock timeout is rethrown by the retry loop and
    /// reported as a storage failure. Reuses the exact same target validation (<see cref="ValidateConceptTarget"/>),
    /// producer-grade validation (<see cref="OkfDocument.Validate"/>),
    /// and write (<see cref="WriteValidatedContentLockedAsync"/>) and notification (<see cref="WriteThenNotifyAsync"/>)
    /// steps <see cref="WriteConcept(string, string, string, ContentChange)"/> itself uses — this is a locked
    /// read-modify-write wrapped AROUND that same core, not a divergent
    /// second write path.
    ///
    /// <b>What an existing file keeps.</b> The write is the targeted edit (design §6.5,
    /// <see cref="FrontmatterEdit"/>) of the text just read. A meaningful append advances
    /// generated.at; a Trivial append preserves it. Unchanged values keep their bytes under
    /// the editor's normal grain and read-back rules, including announced whole-frontmatter
    /// edits when required by anchors or root structure. A body
    /// handed back as received (a final line break does not count) keeps every byte. A body
    /// that continues the received one keeps the existing body but for its final line break,
    /// then takes the appended lines, each with that line break; when the body has none, the
    /// closing fence's, or the opening fence's when the closing fence has none or ends with a
    /// lone CR after an opening fence that does not. Any other body replaces everything after
    /// the closing fence. The rule for a lone CR follows the opening fence: in a file whose
    /// opening fence ends with a lone CR, every CR or CRLF of the new body is a line break;
    /// in any other file a lone CR stays a character of the body.
    /// A file with no frontmatter block, or one that does not read, is refused and left as it
    /// is.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>memory/2026-07-24</c>.</param>
    /// <param name="frontmatterYamlIfCreating">
    /// Frontmatter used only when the concept does not yet exist. When it
    /// already exists, its own frontmatter is used (generated.at advances for a meaningful
    /// append) and this parameter is ignored.
    /// </param>
    /// <param name="buildBody">
    /// Given the concept's current body (<see langword="null"/> if it does
    /// not yet exist), returns the full new body to write. Invoked once per
    /// attempt — at most <see cref="MaxAttempts"/> times — inside the lock,
    /// each time against the freshly re-read current body, never a caller's
    /// own stale, pre-lock snapshot. It must therefore be a pure function of
    /// the body it receives: no side effect, nothing counted per call.
    /// </param>
    /// <returns>
    /// The same style of result text as <see cref="WriteConcept(string, string, string, ContentChange)"/> (a
    /// <c>Written ...</c> confirmation) or an <c>Error: ...</c> message;
    /// never throws (except as below, or what <paramref name="buildBody"/> itself throws).
    /// </returns>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public string AppendToConceptAtomic(
        string conceptId,
        string frontmatterYamlIfCreating,
        Func<string?, string> buildBody,
        ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.Format(SyncBridge.Run(AppendToConceptAtomicCoreAsync(conceptId, frontmatterYamlIfCreating, buildBody, change, WriteRun.Sync)));

    /// <summary>The asynchronous <see cref="AppendToConceptAtomic"/> (#152): the same read-modify-write under the bundle's write lock, the provider asked asynchronously. <paramref name="buildBody"/> stays synchronous: it is called with the current body, once per attempt.</summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>).</param>
    /// <param name="frontmatterYamlIfCreating">The frontmatter used only when the concept does not exist yet.</param>
    /// <param name="buildBody">Gets the current body (<see langword="null"/> for a new concept) and returns the new one.</param>
    /// <param name="ct">Cancels the operation before its commit; a cancelled wait for the lock leaves nothing held. A cancellation the provider raises on the read while <paramref name="ct"/> is not cancelled (a timeout of its own) is a read that failed: the append is refused, naming the concept, and nothing is written.</param>
    /// <param name="change">Meaningful refreshes generated.at when the document changes (OKF v0.3 §5.2–§5.3). Auto-stamping creates a generation mapping when none exists. Trivial and identical writes preserve the stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public ValueTask<string> AppendToConceptAtomicAsync(
        string conceptId,
        string frontmatterYamlIfCreating,
        Func<string?, string> buildBody,
        CancellationToken ct = default,
        ContentChange change = ContentChange.Meaningful) =>
        ConceptWriteResultFormatter.FormatAsync(AppendToConceptAtomicCoreAsync(conceptId, frontmatterYamlIfCreating, buildBody, change, WriteRun.Async(ct)));

    /// <summary>Updates a concept's body atomically and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatterYamlIfCreating">The YAML frontmatter used when the concept is new.</param>
    /// <param name="buildBody">Transforms the current body, which is <see langword="null"/> for a new concept. May run again on retry.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ConceptWriteResult TryAppendToConceptAtomic(string conceptId, string frontmatterYamlIfCreating,
        Func<string?, string> buildBody, ContentChange change = ContentChange.Meaningful) =>
        SyncBridge.Run(AppendToConceptAtomicCoreAsync(conceptId, frontmatterYamlIfCreating, buildBody, change, WriteRun.Sync)).Result;

    /// <summary>Updates a concept's body atomically using asynchronous provider I/O and returns a structured result.</summary>
    /// <param name="conceptId">The concept id without the <c>.md</c> extension.</param>
    /// <param name="frontmatterYamlIfCreating">The YAML frontmatter used when the concept is new.</param>
    /// <param name="buildBody">Transforms the current body, which is <see langword="null"/> for a new concept. May run again on retry.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <param name="change">Whether the change should advance the generation stamp.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public async ValueTask<ConceptWriteResult> TryAppendToConceptAtomicAsync(string conceptId, string frontmatterYamlIfCreating,
        Func<string?, string> buildBody, CancellationToken ct = default, ContentChange change = ContentChange.Meaningful) =>
        (await AppendToConceptAtomicCoreAsync(conceptId, frontmatterYamlIfCreating, buildBody, change, WriteRun.Async(ct)).ConfigureAwait(false)).Result;

    private async ValueTask<WriteOperationResult> AppendToConceptAtomicCoreAsync(
        string conceptId,
        string frontmatterYamlIfCreating,
        Func<string?, string> buildBody,
        ContentChange change,
        WriteRun run)
    {
        GuardWritable(run);
        if (string.IsNullOrWhiteSpace(conceptId))
        {
            return Refuse(ConceptWriteReason.InvalidTarget, "invalid concept id — it must not be empty.");
        }

        if (conceptId.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidTarget, "invalid concept id — it must not contain a null character.");
        }

        if (frontmatterYamlIfCreating is null)
        {
            return Refuse(ConceptWriteReason.InvalidContent, "frontmatter must not be null.");
        }

        if (frontmatterYamlIfCreating.Contains('\0'))
        {
            return Refuse(ConceptWriteReason.InvalidContent, "invalid frontmatter — it must not contain a null character.");
        }

        ConceptTarget? resolved = null;
        return await RunResultAsync(
            async () =>
            {
                var targetError = ValidateConceptTarget(conceptId, out var target);
                if (targetError is not null)
                {
                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidTarget, targetError);
                }

                resolved = target;

                // The read of the current body, the caller's transform, and the
                // validated write all happen inside this ONE lock acquisition —
                // never released and reacquired in between — which is what makes
                // the whole read-modify-write atomic against a concurrent
                // WriteConcept/AppendToConceptAtomic call for the same concept.
                // The write is conditioned on the version read, so a writer
                // outside this lock can be detected by the provider's commit check.
                // A conflict re-reads and runs buildBody again (WithRetries).
                return await WriteThenNotifyAsync(committed => WithRetriesAsync(target.Key, $"'{target.Id}'", async () =>
                {
                    // Strict UTF-8: a non-UTF-8 concept file throws
                    // DecoderFallbackException (caught by RunTool below)
                    // rather than being silently re-decoded and rewritten.
                    (string Text, BundleObjectVersion Version)? current;
                    try
                    {
                        current = await ReadCurrentAsync(target.Key, run).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException e) when (!run.Ct.IsCancellationRequested)
                    {
                        // R30, for an append: a cancellation the provider raises on its own is a
                        // failed read, and an append refuses rather than write over what it could
                        // not read. Only the caller's cancellation propagates.
                        return WriteOperationResult.Rejected(ConceptWriteOutcome.Failed, ConceptWriteReason.StorageFailure,
                            ReadCancelledByProvider(conceptId, e), target.Key);
                    }

                    // Fail-closed: if the existing concept has malformed
                    // frontmatter (hand-edited, or a prior partial/crashed
                    // write), OkfDocument.Parse throws DocumentParseException
                    // (caught by RunTool -> Error text) so this append is
                    // dropped rather than overwriting a possibly important
                    // file. This is stricter than a permissive bundle-load
                    // path, which would treat an unparseable file as absent
                    // and silently recreate it.
                    var existingDoc = current is { } existing ? OkfDocument.Parse(existing.Text) : null;

                    var newBody = buildBody(existingDoc?.Body);
                    if (newBody is null)
                    {
                        return Refuse(ConceptWriteReason.InvalidContent, "body must not be null.", target.Key);
                    }

                    if (newBody.Contains('\0'))
                    {
                        return Refuse(ConceptWriteReason.InvalidContent, "invalid body — it must not contain a null character.", target.Key);
                    }

                    string? content;
                    string? buildError;
                    try
                    {
                        (content, buildError) = existingDoc is null
                            ? BuildValidatedContent(ParseFrontmatterAndMaybeStamp(frontmatterYamlIfCreating, change), newBody)
                            : EditAppendedContent(conceptId, current!.Value.Text, existingDoc, newBody, change);
                    }
                    catch (YamlEmitException e)
                    {
                        // A creation emits the caller's frontmatter; an edit emits it only on
                        // its last resort. Either way a tag only a %TAG directive can write
                        // has no form the emitter could give it back in (design §6.4, point 2).
                        return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent,
                            NotAppendable(conceptId, e.Message), target.Key);
                    }

                    if (buildError is not null)
                    {
                        return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, buildError, target.Key);
                    }

                    return await WriteValidatedContentLockedAsync(target, content!, ConditionFor(current), committed, run, existedBefore: current is not null).ConfigureAwait(false);
                }, run), run).ConfigureAwait(false);
            },
            ex => WriteFailure(ex, resolved?.Key, resolved is { } target ? $"'{target.Id}'" : null)).ConfigureAwait(false);
    }

    /// <summary>
    /// The content of an append to an existing concept: the producer validation a creation runs,
    /// on the file's own frontmatter and <paramref name="newBody"/>, then the targeted edit of
    /// <paramref name="text"/> (design §6.5), which also advances generated.at for a meaningful append. A file with no
    /// frontmatter block has an empty frontmatter and fails that validation, so it is never
    /// written over. Writes nothing.
    /// </summary>
    /// <exception cref="DocumentValidationException">The frontmatter fails producer validation.</exception>
    /// <exception cref="YamlEmitException">The edit had to emit the frontmatter again and the emitter refused it.</exception>
    private (string? Content, string? Error) EditAppendedContent(string conceptId, string text, OkfDocument existing, string newBody, ContentChange change)
    {
        var wanted = existing.Frontmatter.AsMapping();
        new OkfDocument(existing.Frontmatter, newBody).Validate();

        FrontmatterEditResult edit;
        try
        {
            edit = FrontmatterEdit.Apply(text, wanted, newBody, change == ContentChange.Trivial ? null : StampMeaningfulChange);
        }
        catch (DocumentValidationException e)
        {
            // The engine's own last refusal (nothing it writes reads back as the expected
            // document); no input of an append is known to reach it. Nothing is written.
            return (null, NotAppendable(conceptId, e.Message));
        }

        // NoBase is unreachable while the validation above refuses a file without a block;
        // kept so an append can never write a re-serialized document over the file.
        return edit.Coarsest == EditGrain.NoBase ? (null, NoFrontmatterToEdit) : (edit.Text, null);
    }

    /// <summary>
    /// The refusal of an append or a stamp whose read the provider cancelled while the caller's
    /// token was not cancelled (R30: a timeout of its own, say). Both refuse rather than write over
    /// what they could not read; worded as a stamp's unreadable target, the exception's type named,
    /// never its text.
    /// </summary>
    private static string ReadCancelledByProvider(string conceptId, OperationCanceledException e) =>
        $"concept {DebugQuote.Quote(conceptId)} could not be read: {ProviderCancelledReadDetail(e)}.";

    /// <summary>The cause in <see cref="ReadCancelledByProvider"/>, without its final period.</summary>
    private static string ProviderCancelledReadDetail(OperationCanceledException e) =>
        $"the provider cancelled the read ({e.GetType().Name})";

    /// <summary>The refusal of an append <see cref="AppendToConceptAtomic"/> cannot write.</summary>
    private static string NotAppendable(string conceptId, string detail) =>
        $"concept {DebugQuote.Quote(conceptId)}: the append could not be written ({detail}).";

    /// <summary>
    /// Records a review of every concept in <paramref name="conceptIds"/> by appending
    /// a new <c>{ by, at }</c> event to its <c>verified</c> list (OKF v0.3 §5.2–§5.3).
    /// Even identical events for one actor are appended; history grows on every call.
    /// Existing events, extensions and ignored entries retain their values.
    ///
    /// The single targeted editor preserves every byte outside the insertion zone.
    /// A block list keeps historical entries byte for byte; a flow list or bare mapping
    /// is emitted as a block list. Used anchors, explicit root keys and flow roots follow
    /// the editor's announced WholeFrontmatter rules, retaining values and tags.
    /// The engine reads back and compares the entire intended document before writing.
    /// A file without a frontmatter block or an edit that would discard a tag is refused.
    /// This is a Trivial change: generated.at never moves.
    ///
    /// Fully validated before the first write: inside one hold of the bundle
    /// lock, every concept id is checked and resolved to its bundle key, then
    /// each target is read, edited and validated, all before a single byte is
    /// written. The pre-checks read the files too, so they cannot run before
    /// the lock is taken: a concurrent writer of the same concept would make
    /// them fail on a sharing violation or a half-written file (#131). A batch is therefore REJECTED as a whole — an
    /// unknown id, a malformed actor or a non-conformant document writes
    /// nothing.
    ///
    /// It is NOT a transaction (spec §4: no multi-object transaction). Each
    /// concept is written atomically, conditioned on the version it was
    /// prepared from, but a failure during the write phase (I/O, permissions,
    /// a path the provider refuses at its late re-check, a conflict with a
    /// writer outside this lock) leaves the concepts already written stamped.
    /// That case reports <c>Recorded = false</c> with <c>Records</c> listing
    /// the concepts whose write was committed, and a message ending
    /// <c>— already written: …</c>; <see cref="VerificationOutcome"/> states
    /// exactly what the list does and does not promise.
    /// The writer's batch lock is in-process. The filesystem provider coordinates
    /// each individual commit across cooperating processes when its local lock cache
    /// is available (see <see cref="FileSystemBundleProvider.WriteAsync"/>).
    ///
    /// A stamp is a dated declaration, not an authentication result: this
    /// method cannot and does not check that the caller is who
    /// <paramref name="by"/> names. What makes a stamp credible is where it
    /// lands — a reviewed diff — not the tool that wrote it.
    /// </summary>
    /// <param name="conceptIds">Concept ids (paths without <c>.md</c>); each must already exist.</param>
    /// <param name="by">The §7 actor recording the review; must be well-formed with a visible id or visible producer and version.</param>
    /// <param name="at">
    /// Timestamp in the library's own UTC shape (<c>yyyy-MM-ddTHH:mm:ssZ</c>);
    /// null uses <see cref="UtcNow"/>.
    /// </param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    public VerificationOutcome RecordVerifications(IReadOnlyList<string> conceptIds, string by, string? at = null) =>
        SyncBridge.Run(RecordVerificationsCoreAsync(conceptIds, by, at, WriteRun.Sync));

    /// <summary>
    /// The asynchronous <see cref="RecordVerifications"/> (#152): the same batch, under one hold of
    /// the bundle's write lock, the provider asked asynchronously. A cancellation before anything
    /// is written ends with an <see cref="OperationCanceledException"/>; one that arrives after the
    /// first commit stops the batch between two objects and returns the outcome: the stamps that
    /// landed in <see cref="VerificationOutcome.Records"/>, the objects not attempted in
    /// <see cref="VerificationOutcome.Report"/>'s <c>Failed</c> list, and the write notification still run
    /// for each stamp that landed (the handle's image is invalidated). Only the caller's cancellation
    /// does that: one the provider raises on a read while <paramref name="ct"/> is not cancelled (a
    /// timeout of its own) is a read that failed, refused like an unreadable concept, naming it.
    /// </summary>
    /// <param name="conceptIds">The concepts to stamp.</param>
    /// <param name="by">The §7 actor.</param>
    /// <param name="at">A UTC timestamp of the form <c>yyyy-MM-ddTHH:mm:ssZ</c>, or <see langword="null"/> for now.</param>
    /// <param name="ct">Cancels the batch, as above.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    public ValueTask<VerificationOutcome> RecordVerificationsAsync(IReadOnlyList<string> conceptIds, string by, string? at = null, CancellationToken ct = default) =>
        RecordVerificationsCoreAsync(conceptIds, by, at, WriteRun.Async(ct));

    /// <summary>Prepares the same verification batch as a real run without writing it.</summary>
    internal string? PreviewVerifications(IReadOnlyList<string> conceptIds, string by, string? at, List<VerificationRecord> preview)
    {
        var outcome = SyncBridge.Run(RecordVerificationsCoreAsync(conceptIds, by, at, WriteRun.Sync, preview));
        return outcome.Recorded ? null : outcome.Message;
    }

    private async ValueTask<VerificationOutcome> RecordVerificationsCoreAsync(IReadOnlyList<string> conceptIds, string by, string? at, WriteRun run,
        List<VerificationRecord>? preview = null)
    {
        GuardWritable(run);
        if (conceptIds is null || conceptIds.Count == 0)
        {
            return Failed("Error: no concept id given.");
        }

        // Guard every element before any of them reaches ValidateConceptTarget:
        // ConceptId.TryParse's Parse -> s.Split('/') throws NullReferenceException
        // for a null element (NRE is not in RunTool's catch filter), and a JSON
        // binder handing this list to a string[] can put a null in it regardless
        // of nullable annotations. Mirrors WriteConcept's own id guards verbatim.
        foreach (var conceptId in conceptIds)
        {
            if (string.IsNullOrWhiteSpace(conceptId))
            {
                return Failed("Error: invalid concept id — it must not be empty.");
            }

            if (conceptId.Contains('\0'))
            {
                return Failed("Error: invalid concept id — it must not contain a null character.");
            }
        }

        // THE governed gate for a control-bearing actor — see
        // LineSafeText.ContainsControlCharacter for why it lives on the write
        // path and what it does not cover. Every layer above inherits it from
        // here: the CLI verb and okf_verify re-run the same predicate only to
        // phrase a better message, and both renderers interpolate `by` into a
        // line with no escaping precisely because nothing this method wrote can
        // carry a newline. Note this refuses the value rather than sanitizing
        // it: an actor is an identity, and silently rewriting one would store a
        // different identity than the caller asked for.
        //
        // Checked BEFORE the well-formedness arm below, whose message echoes
        // `by`: echoing a newline-bearing value would forge a line in the
        // caller's error output — the very thing being closed here.
        if (by is not null && LineSafeText.ContainsControlCharacter(by))
        {
            return Failed("Error: a §7 actor must not contain control, bidirectional or invisible format characters.");
        }

        // Strict on input, permissive on read: an empty or invisible id names
        // nobody (v0.3 §7), but Actor.IsHuman still promotes its tier on read.
        // The CLI and tool share this write-only check for their early feedback.
        if (by is null || !VerificationActor.IsValid(by))
        {
            return Failed($"Error: '{by}' is not a well-formed §7 actor.");
        }

        // NOT BundleValidator.IsIso8601DateTime: that predicate validates the
        // date and ignores everything after the `T` (Validate.cs:618), because
        // reading frontmatter is deliberately permissive. Writing is not: a
        // stamp this library produces is UTC in one exact shape, and accepting
        // "2026-08-28" or a +02:00 offset here would write a value the field's
        // own documentation calls UTC.
        var now = UtcNow();
        var stampedAt = at ?? OkfTimestamp.FormatUtc(now);

        // Guarded for the same reason `by` is, and it took an external review to
        // see it: rejecting a malformed `at` is NOT enough, because the
        // rejection message below QUOTES it. A strict parse stops the value
        // being written; it does nothing about the value being echoed, so
        // `--at $'bad\nrecorded …'` forged a line in the caller's error stream
        // on a run that wrote nothing. Refused before it is quoted.
        if (LineSafeText.ContainsControlCharacter(stampedAt))
        {
            return Failed("Error: a timestamp must not contain control, bidirectional or invisible format characters.");
        }

        if (!OkfTimestamp.IsEmittedUtcForm(stampedAt))
        {
            return Failed($"Error: '{stampedAt}' is not a UTC timestamp of the form yyyy-MM-ddTHH:mm:ssZ.");
        }

        var verificationTime = new VerificationTime(stampedAt, at is not null, now);
        var records = new List<VerificationRecord>(conceptIds.Count);
        var written = new List<BundleKey>(conceptIds.Count);
        var failures = new List<BundleWriteFailure>();
        string? subject = null;
        var message = await RunToolAsync(async () =>
        {
            // Target validation also reads the files. Keep it in the same
            // lock hold as prepare/write: otherwise a cooperating writer can
            // expose a sharing violation or a partially written document (#131).
            string? recordedPrefix = null;
            async ValueTask<string> RecordLockedAsync()
            {
                // Checked FIRST for five of its six kinds, so THIS method's own
                // refusal names the offender: before this call existed, an
                // unparseable concept escaped as an unattributed, generic
                // "Error: {yaml/parse message}" naming no concept at all -- the
                // exact gap the CLI verb and the okf_verify tool each worked
                // around with their own duplicate pre-loop.
                //
                // NotConformant is deliberately EXCLUDED here (left to fall
                // through to the unchanged prepare loop below, where
                // ValidateConformance already runs): a concept missing `type`
                // can ALSO be one of the hostile shapes below it -- a corrupted
                // round-trip, an unemittable deep nesting -- and those failures
                // are strictly MORE specific and were surfacing first long before
                // this method existed. (A third shape, an indented `---` inside a
                // block scalar misread as the closing fence (finding #C7-A), no
                // longer exists: OkfDocument.IsFenceLine accepts only a column-0
                // fence, §4.) Short-circuiting on NotConformant here would let
                // the generic missing-type message pre-empt a specific, better diagnostic. Bailing out here for the
                // OTHER five kinds carries no such risk FOR THE SAME ID: an
                // invalid id, a missing file, an unreadable file, an unparseable
                // document or a resolved-path duplicate are all structurally
                // prior to any edit attempt in the unchanged loop below too, so
                // moving THAT id's detection earlier changes nothing about what
                // would eventually have been reported for it. This does NOT hold
                // ACROSS ids in a batch with more than one problem: e.g. a batch
                // `[concept-with-a-NaN-float, metrics/nope]` used to refuse on
                // index 0 (the NaN concept, reached first by the old sequential
                // per-index loop below); bailing out here on CheckVerificationTargets's
                // own id-validity/existence/duplicate scan instead reports index
                // 1 (`metrics/nope`, "does not exist") first, since that scan
                // runs its OWN passes over every id before this method's prepare
                // loop ever starts. Both are correct refusals of the same batch;
                // which one is named first can move.
                var targetProblem = await CheckVerificationTargetsLockedAsync(conceptIds, run).ConfigureAwait(false);
                if (targetProblem is { Kind: not VerificationTargetProblemKind.NotConformant } problem)
                {
                    return FormatVerificationTargetProblem(problem);
                }

                var targets = new List<ConceptTarget>(conceptIds.Count);
                foreach (var conceptId in conceptIds)
                {
                    var targetError = ValidateConceptTarget(conceptId, out var target);
                    if (targetError is not null)
                    {
                        return ConceptWriteResultFormatter.Error(targetError);
                    }

                    targets.Add(target);
                }

                // No duplicate-by-path check here any more (a prior review round
                // singled this exact loop out as dead code once the early
                // CheckVerificationTargets call above ran first): that call
                // applies the identical resolved-path, case-insensitive rule to
                // every id in the batch before this line is ever reached, so a
                // batch containing any duplicate already returned via
                // FormatVerificationTargetProblem above. See
                // CheckVerificationTargets's own duplicate-check block for the
                // rule's rationale (moved there from this comment).

                // PREPARE every concept — read, parse, append the event, and
                // validate — before writing any of them, so an unknown,
                // unreadable, or non-conformant concept later in the list
                // rejects the WHOLE batch, even though earlier concepts in it
                // already built successfully.
                var prepared = new List<PreparedStamp>(targets.Count);
                for (var i = 0; i < targets.Count; i++)
                {
                    subject = $"'{targets[i].Id}'";
                    var (prepareError, stamp) = await PrepareStampAsync(targets[i], conceptIds[i], by, verificationTime, run).ConfigureAwait(false);
                    if (prepareError is not null)
                    {
                        return prepareError;
                    }

                    prepared.Add(stamp);
                }

                if (preview is not null)
                {
                    preview.AddRange(prepared.Select(stamp => stamp.Record));
                    return string.Empty;
                }

                void MarkCancelledRemainder(int first)
                {
                    for (var j = first; j < prepared.Count; j++)
                    {
                        failures.Add(new BundleWriteFailure(prepared[j].Target.Key, "not attempted (cancelled)"));
                    }
                }

                // Writing N objects cannot be atomic: the provider commits each
                // one atomically, but a failure here — I/O, permissions, a
                // refusal of the provider's late path guard, a conflict with a
                // writer outside this lock — leaves the earlier concepts
                // stamped. `records` is built HERE, one entry per committed
                // write, deliberately NOT in the prepare loop above: that is
                // what makes it mean "landed", not "was validated". A
                // batch rejected during PREPARE never reaches this loop, so
                // `records` stays empty; a batch that fails partway through
                // WRITE leaves `records` holding exactly the prefix that
                // actually landed — no separate trim/rollback step
                // to keep in sync, and no way for a future early return in
                // this loop to under- or over-report what landed.
                for (var i = 0; i < prepared.Count; i++)
                {
                    var stamp = prepared[i];
                    if (run.Ct.IsCancellationRequested)
                    {
                        // Cancelled (Q5 of the design): with nothing committed it is an ordinary
                        // cancellation; after a first commit the batch stops BETWEEN two objects and
                        // says exactly what landed and what was not attempted.
                        if (written.Count == 0)
                        {
                            run.Ct.ThrowIfCancellationRequested();
                        }

                        MarkCancelledRemainder(i);
                        return $"Error: cancelled after {records.Count} of {prepared.Count} verification(s); the rest were not attempted — already written: {string.Join(", ", records.Select(r => r.ConceptId))}";
                    }

                    // Once something has committed, the object in flight is finished whatever the token
                    // says: a cancellation then stops the batch BETWEEN objects (the check above), never
                    // in the middle of one, so what landed is always reported and notified.
                    var stepRun = written.Count > 0 ? new WriteRun(CancellationToken.None, run.Synchronous) : run;
                    var name = $"'{stamp.Target.Id}'";
                    subject = name;
                    var committed = false;
                    string writeResult;
                    try
                    {
                        // Conditioned on the version the stamp was prepared
                        // from. A conflict (a writer outside this lock) prepares
                        // THIS concept again from what is there now and retries;
                        // the concepts already written stay written.
                        var attempt = 0;
                        writeResult = ConceptWriteResultFormatter.Format(await WithRetriesAsync(stamp.Target.Key, name, async () =>
                        {
                            if (++attempt > 1)
                            {
                                var (prepareError, fresh) = await PrepareStampAsync(stamp.Target, stamp.Record.ConceptId, by, verificationTime, stepRun).ConfigureAwait(false);
                                if (prepareError is not null)
                                {
                                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent,
                                        null, stamp.Target.Key) with
                                    {
                                        LegacyText = prepareError,
                                    };
                                }

                                stamp = fresh;
                            }

                            return await WriteValidatedContentLockedAsync(stamp.Target, stamp.Content, BundleWriteCondition.IfMatch(stamp.Version), () => committed = true, stepRun, existedBefore: true).ConfigureAwait(false);
                        }, stepRun).ConfigureAwait(false));
                    }
                    catch (OperationCanceledException ex) when (!stepRun.Ct.IsCancellationRequested)
                    {
                        // R30: the provider cancelled this write on its own. Preserve the committed prefix.
                        var cancellationReason = $"the provider cancelled the write ({ex.GetType().Name})";
                        failures.Add(new BundleWriteFailure(stamp.Target.Key, cancellationReason));
                        MarkCancelledRemainder(i + 1);
                        writeResult = $"Error: {name}: {cancellationReason}";
                        if (i + 1 < prepared.Count)
                        {
                            writeResult += $"; {prepared.Count - i - 1} verification(s) not attempted (cancelled)";
                        }

                        return records.Count == 0
                            ? writeResult
                            : $"{writeResult} — already written: {string.Join(", ", records.Select(r => r.ConceptId))}";
                    }
                    catch (Exception ex) when (IsExpectedFailure(ex))
                    {
                        writeResult = Translate(ex, subject);
                    }

                    if (committed)
                    {
                        // On disk: recorded, and the batch goes on. The notification runs
                        // now that the write is final, outside the catch above (B48), so
                        // nothing it throws is taken for a failure of the write; a failed
                        // one is said once the batch ends.
                        records.Add(stamp.Record);
                        written.Add(stamp.Target.Key);
                        continue;
                    }

                    // The reason is the message without its prefix; an exception with an
                    // empty message leaves nothing, and a failure needs a reason (the
                    // constructor would throw, and RunTool would swallow the whole outcome).
                    var reason = writeResult.StartsWith("Error: ", StringComparison.Ordinal)
                        ? writeResult["Error: ".Length..]
                        : writeResult;
                    failures.Add(new BundleWriteFailure(
                        stamp.Target.Key,
                        string.IsNullOrWhiteSpace(reason) ? "the write failed without giving a reason." : reason));
                    return records.Count == 0
                        ? writeResult
                        : $"{writeResult} — already written: {string.Join(", ", records.Select(r => r.ConceptId))}";
                }

                recordedPrefix = $"Recorded {prepared.Count} verification(s) by {by} at {stampedAt}";
                return recordedPrefix + ".";
            }

            string locked;
            var lease = await AcquireLeaseAsync(run).ConfigureAwait(false);
            try
            {
                locked = await RecordLockedAsync().ConfigureAwait(false);
            }
            finally
            {
                lease.Dispose();
            }

            // The write notification runs once per committed write, after the lease is released
            // (#152): the writes are final, so nothing it throws is a failure of the batch; a failed
            // one is said once the batch ends, and only when the batch completed.
            string? notificationFailure = null;
            for (var i = 0; i < written.Count; i++)
            {
                if (NotifyCommitted() is { } notificationError)
                {
                    notificationFailure ??= notificationError;
                }
            }

            return recordedPrefix is not null && notificationFailure is not null
                ? $"{recordedPrefix}; the write notification failed: {notificationFailure}"
                : locked;
        }, () => subject).ConfigureAwait(false);

        // On failure, Records is NOT emptied: it carries whatever reached disk
        // before the failure, so a caller can tell "nothing happened" from
        // "three of five were stamped and then it broke".
        var report = written.Count == 0 && failures.Count == 0
            ? BundleWriteReport.Empty
            : new BundleWriteReport(written, [], failures);
        return message.StartsWith("Error:", StringComparison.Ordinal)
            ? new VerificationOutcome(false, message, records) { Report = report }
            : new VerificationOutcome(true, message, records) { Report = report };

        static VerificationOutcome Failed(string message) => new(false, message, []) { Report = BundleWriteReport.Empty };
    }

    /// <summary>A concept <see cref="PrepareStampFrom"/> read, stamped and checked, ready to be written: its new content and the version that content was built from.</summary>
    private readonly record struct PreparedStamp(ConceptTarget Target, string Content, BundleObjectVersion Version, VerificationRecord Record);

    private readonly struct VerificationTime(string at, bool explicitAt, DateTime now)
    {
        private readonly DateTimeOffset _instant = OkfTimestamp.TryParse(at, out var instant) ? instant : default;

        internal string At => at;

        internal VerificationRecord Assess(string conceptId, Stamp? generated)
        {
            // OKF v0.3 §5.3 and lot 5 design §3.
            var readable = OkfTimestamp.TryParse(generated?.At ?? string.Empty, out var generatedAt);
            return new VerificationRecord(conceptId, at, null)
            {
                PredatesGenerated = explicitAt && readable && _instant < generatedAt,
                NeverCurrent = generated is not null && !readable,
                IsFuture = explicitAt && _instant.UtcTicks > now.Ticks,
            };
        }
    }

    /// <summary>
    /// Reads <paramref name="target"/>'s current text through the provider, appends
    /// <paramref name="by"/>'s stamp into its <c>verified</c> block in place and checks the
    /// result, exactly as <see cref="RecordVerifications"/> describes: <see langword="null"/> and
    /// the prepared stamp, or the <c>Error: ...</c> refusal. Writes nothing. CALLER MUST hold the
    /// write lock.
    /// </summary>
    /// <param name="target">The concept to stamp.</param>
    /// <param name="conceptId">The id as the caller gave it, for the refusals.</param>
    /// <param name="by">The §7 actor.</param>
    /// <param name="time">The UTC timestamp and clock reading for its warnings.</param>
    /// <param name="run">How the operation runs (token, synchronous or not).</param>
    private async ValueTask<(string? Error, PreparedStamp Stamp)> PrepareStampAsync(ConceptTarget target, string conceptId, string by, VerificationTime time, WriteRun run)
    {
        (string Text, BundleObjectVersion Version)? read;
        try
        {
            read = await ReadCurrentAsync(target.Key, run).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!run.Ct.IsCancellationRequested)
        {
            // R30, for a stamp: a cancellation the provider raises on its own is a failed read,
            // and a stamp refuses rather than write over what it could not read.
            return (ConceptWriteResultFormatter.Error(ReadCancelledByProvider(conceptId, e)), default);
        }

        if (read is not { } current)
        {
            return ($"Error: concept {DebugQuote.Quote(conceptId)} does not exist.", default);
        }

        var error = PrepareStampFrom(current, target, conceptId, by, time, out var prepared);
        return (error, prepared);
    }

    private string? PrepareStampFrom((string Text, BundleObjectVersion Version) current, ConceptTarget target, string conceptId, string by, VerificationTime time, out PreparedStamp prepared)
    {
        prepared = default;

        var text = current.Text;
        var document = OkfDocument.Parse(text);

        // A stamp edits a frontmatter; it never writes a whole new document over a
        // file that has none (the engine's "no base", design §6.5: only WriteConcept
        // may). Same refusal, same message, as before the targeted edit.
        if (!document.HasFrontmatterBlock)
        {
            return ConceptWriteResultFormatter.Error(NoFrontmatterToEdit);
        }

        var wanted = document.Frontmatter.AsMapping();
        var appended = AppendStamp(wanted.Get("verified"), by, time.At);
        if (appended is null)
        {
            return NotEditableInPlace(conceptId, "the value the stamp would replace carries a YAML tag, which the new stamp would drop");
        }

        // The wanted document is the file's own, with only `verified` appended:
        // Frontmatter.AsMapping returns the live mapping the document just read,
        // so every other key keeps its value, its tag and its place.
        wanted.Insert("verified", appended);
        ApplyContentChange(wanted, ContentChange.Trivial);

        // The targeted edit (design §6.5) rewrites only what changed, at the
        // smallest grain that holds it, and keeps every byte outside it; a comment
        // on a rewritten or removed value's lines goes with it. The whole
        // frontmatter is emitted again (comments, quoting and layout lost) for an
        // anchor an alias uses on what changes, a `verified` written as an
        // explicit key, and a root mapping in flow style; RecordVerifications'
        // doc comment lists the cases. It reads its candidate back
        // and compares it with the WHOLE expected document, frontmatter (key order
        // included, NaN equal to NaN) and body (point 7), so no stamp count stands
        // in for that check. The body handed back is the one read: it keeps its bytes.
        FrontmatterEditResult edit;
        try
        {
            edit = FrontmatterEdit.Apply(text, wanted, document.Body);
        }
        catch (YamlEmitException e)
        {
            // What the edit has to emit keeps its tags, and a tag only a %TAG
            // directive can write has no form the emitter could give it back in
            // (design §6.4, point 2). Its other refusals are the output bounds.
            // Its messages show stored text escaped, on one line.
            return NotEditableInPlace(conceptId, e.Message);
        }
        catch (DocumentValidationException e)
        {
            // Not even the whole frontmatter emitted again reads back as the
            // expected document: nothing is written.
            return NotEditableInPlace(conceptId, e.Message);
        }

        if (edit.Coarsest == EditGrain.NoBase)
        {
            // Unreachable while the check above holds (the engine finds no base
            // only where Parse finds no block), kept so a stamp can never write a
            // re-serialized document over the file.
            return ConceptWriteResultFormatter.Error(NoFrontmatterToEdit);
        }

        // Attributed here, at the SAME point this check has
        // always run (deliberately not moved earlier -- see the
        // early CheckVerificationTargets call above, which
        // excludes NotConformant for exactly this reason): a
        // bare DocumentValidationException naming no concept at
        // all is what CmdVerify and okf_verify used to work
        // around with a pre-loop of their own.
        try
        {
            OkfDocument.Parse(edit.Text).ValidateConformance();
        }
        catch (DocumentValidationException)
        {
            return FormatVerificationTargetProblem(
                new VerificationTargetProblem(VerificationTargetProblemKind.NotConformant, conceptId));
        }

        prepared = new PreparedStamp(target, edit.Text, current.Version, time.Assess(conceptId, document.Frontmatter.Generated));
        return null;
    }

    /// <summary>The refusal of a stamp on a concept with no frontmatter block, worded as before the targeted edit.</summary>
    private const string NoFrontmatterToEdit = "document has no frontmatter fence to edit";

    /// <summary>The refusal of a stamp <see cref="PrepareStampFrom"/> cannot write into the file as it is.</summary>
    private static string NotEditableInPlace(string conceptId, string detail) =>
        $"Error: concept {DebugQuote.Quote(conceptId)}: the verified block could not be edited in place ({detail}).";

    /// <summary>The key of the bundle root's change log (spec §9).</summary>
    internal const string LogKey = "log.md";

    /// <summary>
    /// Appends one entry to the bundle root's <c>log.md</c> (spec §9) under
    /// <paramref name="date"/> (today, UTC, by default), creating the file if it
    /// does not yet exist. If a heading for that date already exists, the entry
    /// is appended to the end of that day's entries (days are newest-first by
    /// convention, but entries within a day stay chronological). The single
    /// write path of <c>log.md</c> (spec §3): the read-modify-write runs under
    /// this writer's lock, is written through the provider conditioned on the
    /// version read (<see cref="BundleWriteCondition.IfMatch"/>, or
    /// <see cref="BundleWriteCondition.MustNotExist"/> for a new log), and is
    /// retried on a conflict like <see cref="AppendToConceptAtomic"/>. The
    /// existing file, if any, is read as strict UTF-8. The entry is inserted at the end of
    /// its day's section, or in a new section placed newest-first (OKF v0.3 §9).
    /// The insertion follows the file's line endings and preserves the existing text, including
    /// any leading frontmatter block or byte-order mark. It checks that the new entry and
    /// all previous history read back before writing. Never throws for expected errors
    /// (a <paramref name="kind"/> or
    /// <paramref name="text"/> that <see cref="GuardLogField"/> refuses — empty,
    /// or carrying a line break, a control character or a bidirectional control
    /// character — a <c>log.md</c> that fails strict UTF-8 decoding, a path the
    /// provider refuses): those are reported as a plain-text message instead.
    /// A write notification (<c>onWriteCommitted</c>) runs once the entry is committed,
    /// after the attempt that committed it; an exception it throws that the writer
    /// converts (a conflict raised by another operation included) is reported the same
    /// way, <c>Error: {message}</c>, although the entry is in <c>log.md</c>, appended
    /// once: it is never retried (decision B48).
    /// </summary>
    /// <param name="kind">Entry kind, e.g. <c>Update</c> or <c>Creation</c>.</param>
    /// <param name="text">The entry text.</param>
    /// <param name="date">The day the entry goes under; <see langword="null"/>: the UTC date of <see cref="UtcNow"/>.</param>
    /// <returns><c>Appended a '{kind}' entry under {date} in log.md.</c>, with the folded kind, or an <c>Error: ...</c> message.</returns>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public string AppendLog(string kind, string text, DateOnly? date = null) =>
        ConceptWriteResultFormatter.Format(SyncBridge.Run(AppendLogCoreAsync(kind, text, date, WriteRun.Sync)));

    /// <summary>The asynchronous <see cref="AppendLog"/> (#152): the same entry appended to <c>log.md</c> under the bundle's write lock, the provider asked asynchronously.</summary>
    /// <param name="kind">The entry's kind.</param>
    /// <param name="text">The entry's text.</param>
    /// <param name="date">The day of the entry, or <see langword="null"/> for today (UTC).</param>
    /// <param name="ct">Cancels the operation before its commit.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <remarks>This is the agent-facing spelling. See the corresponding typed method for structured results.</remarks>
    public ValueTask<string> AppendLogAsync(string kind, string text, DateOnly? date = null, CancellationToken ct = default) =>
        ConceptWriteResultFormatter.FormatAsync(AppendLogCoreAsync(kind, text, date, WriteRun.Async(ct)));

    /// <summary>Appends an entry to <c>log.md</c> and returns a structured result.</summary>
    /// <param name="kind">The entry's kind.</param>
    /// <param name="text">The entry's text.</param>
    /// <param name="date">The day of the entry, or <see langword="null"/> for today (UTC).</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public ConceptWriteResult TryAppendLog(string kind, string text, DateOnly? date = null) =>
        SyncBridge.Run(AppendLogCoreAsync(kind, text, date, WriteRun.Sync)).Result;

    /// <summary>Appends an entry to <c>log.md</c> using asynchronous provider I/O and returns a structured result.</summary>
    /// <param name="kind">The entry's kind.</param>
    /// <param name="text">The entry's text.</param>
    /// <param name="date">The day of the entry, or <see langword="null"/> for today (UTC).</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write.</exception>
    public async ValueTask<ConceptWriteResult> TryAppendLogAsync(string kind, string text, DateOnly? date = null, CancellationToken ct = default) =>
        (await AppendLogCoreAsync(kind, text, date, WriteRun.Async(ct)).ConfigureAwait(false)).Result;

    internal ValueTask<string> AppendLogGuardedAsync(string kind, string text, Func<BundleKey, CancellationToken, ValueTask<string?>> refuseWrite, CancellationToken ct) =>
        ConceptWriteResultFormatter.FormatAsync(AppendLogCoreAsync(kind, text, null, WriteRun.Async(ct), refuseWrite));

    private async ValueTask<WriteOperationResult> AppendLogCoreAsync(string kind, string text, DateOnly? date, WriteRun run,
        Func<BundleKey, CancellationToken, ValueTask<string?>>? refuseWrite = null)
    {
        GuardWritable(run);
        var key = BundleKey.Parse(LogKey);
        if (GuardLogField(kind, "kind") is { } kindError)
        {
            return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, kindError, key);
        }

        if (GuardLogField(text, "text") is { } textError)
        {
            return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, textError, key);
        }

        var day = (date ?? DateOnly.FromDateTime(UtcNow())).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var foldedKind = FoldLogField(kind);
        var foldedText = FoldLogField(text);
        return await RunResultAsync(
            async () =>
            {
                if (_validator.CheckKey(key) is { } refused)
                {
                    return Refuse(ConceptWriteReason.InvalidTarget, $"log.md cannot be written under the bundle's key policy: {refused}.", key);
                }

                // Serialized under the bundle write lock (shared with every
                // other write of this writer): without it, two concurrent
                // AppendLog calls could both read the same "before" text, each
                // append their own entry to it, and the second write would
                // silently clobber the first (a lost update). The version
                // condition protects the write from a stale read.
                return await WriteThenNotifyAsync(async committed =>
                {
                    if (refuseWrite is not null && await refuseWrite(key, run.Ct).ConfigureAwait(false) is { } refusal)
                    {
                        return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidTarget, null, key) with { LegacyText = refusal };
                    }

                    return await WithRetriesAsync(key, LogKey, async () =>
                    {
                        // Strict UTF-8, matching ChangesSince: a non-UTF-8
                        // log.md throws DecoderFallbackException (caught by
                        // RunTool) instead of being silently re-decoded with
                        // U+FFFD replacement characters and rewritten that way.
                        var current = await ReadCurrentAsync(key, run).ConfigureAwait(false);

                        if (current is null && await BundleTreeCheck.CheckCreationAsync(_provider, _validator, key, _limits, run.Ct).ConfigureAwait(false) is { } conflict)
                        {
                            return Refuse(ConceptWriteReason.NameUnavailable, $"{conflict}.", key);
                        }

                        // Not WriteValidatedContentLocked, the primitive of concept
                        // writes and verification stamps: log.md is written by this
                        // conditioned Write of its own. Its commit is reported to
                        // WriteThenNotify, as AppendToConceptAtomic's is, so the
                        // notification runs once, after the retries (decision B48).
                        var original = current?.Text ?? string.Empty;
                        var updated = ChangeLog.InsertEntry(original, day, foldedKind, foldedText);
                        if (!ChangeLog.IsEntryAppended(ChangeLog.Parse(original), ChangeLog.Parse(updated), day, new LogEntry(foldedKind, foldedText)))
                        {
                            return Refuse(ConceptWriteReason.InvalidContent,
                                $"could not append under {DebugQuote.Quote(day)} in log.md and read back the entry with the existing history.", key);
                        }

                        var (version, bytes) = await CommitContentAsync(key, updated, ConditionFor(current), committed, run.Ct).ConfigureAwait(false);

                        return WriteOperationResult.Committed(key, version, bytes, current is not null) with
                        {
                            LogKind = foldedKind,
                            LogDay = day,
                        };
                    }, run).ConfigureAwait(false);
                }, run).ConfigureAwait(false);
            },
            ex => WriteFailure(ex, key, LogKey)).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates one <see cref="AppendLog"/> argument, returning the rejection
    /// message or <see langword="null"/> when it is acceptable.
    ///
    /// Both of that method's arguments get the identical checks, so they share
    /// one validator rather than two copies that could drift.
    ///
    /// <para><b>Three treatments, one boundary.</b> A caller-supplied field is
    /// written into the user's repository AND echoed into a tool result, so
    /// every character that survives does so for a stated reason:</para>
    ///
    /// <list type="bullet">
    /// <item><c>\n</c> and <c>\r</c> — <b>REJECTED</b>. They split
    /// CommonMark lines on re-read: a newline lets an entry forge a fabricated
    /// <c>## &lt;date&gt;</c> heading or <c>* entry</c> bullet that a later
    /// <c>ChangeLog.Parse</c> reads back as genuine audit-trail history (§9).
    /// Rejected rather than stripped, so the caller learns the write did not
    /// happen.</item>
    /// <item>U+000C, U+0085, U+2028 and U+2029 — <b>FOLDED</b> to a space at
    /// the write (<see cref="FoldLogField"/>), not rejected. They cannot forge
    /// a §9 line, they only split a downstream renderer, and most callers
    /// cannot see them, so failing a call over one would cost more than it
    /// buys.</item>
    /// <item>Every other control character — <b>REJECTED</b>: ESC, backspace,
    /// BEL, VT, DEL and the rest of C0/C1. None has a legitimate use in a log
    /// entry, and each forges what a HUMAN reading the audit trail sees rather
    /// than what it says: <c>ESC[2K ESC[1A</c> rewrites the terminal line
    /// <c>cat log.md</c> just printed, backspace erases it. Folding them would
    /// silently rewrite the caller's words, and persisting them writes a
    /// rendering attack into the repository.</item>
    /// <item>Every bidirectional CONTROL character — <b>REJECTED</b>: U+061C,
    /// U+200E, U+200F, U+202A–U+202E and U+2066–U+2069
    /// (<see cref="IsBidiControl"/>). Each reorders the text a reader is shown
    /// without changing the bytes stored, so the <c>log.md</c> a human reads
    /// and the <c>log.md</c> a tool reads disagree. Ordinary right-to-left
    /// TEXT is NOT affected: Arabic and Hebrew letters carry their own strong
    /// direction and need none of these.</item>
    /// <item><c>\t</c> — <b>ACCEPTED, verbatim in the interior of the field.</b>
    /// The one control character a log message may legitimately carry. Not
    /// folded to a space the way the four soft separators are: this guard
    /// rewrites a caller's words only when the character would otherwise
    /// break structure. A tab is not a CommonMark line terminator and it cannot reach the
    /// START of a line (the renderer always emits <c>* </c> first), the only
    /// position where markdown would read it as an indented code block. A
    /// LEADING or TRAILING tab does not survive, though: <see cref="FoldLogField"/>
    /// trims the field before this guard or the writer ever sees it, exactly
    /// as it has always trimmed a leading/trailing space — so <c>"\tUpdate\t"</c>
    /// is written (and echoed) as <c>Update</c>, not <c>&lt;TAB&gt;Update&lt;TAB&gt;</c>.</item>
    /// </list>
    ///
    /// <para>The control-character half reads <see cref="ModelText.Classify"/>
    /// — the repository's one classification, shared with
    /// <see cref="LineSafeText.ContainsControlCharacter"/> and the model-facing
    /// fold — rather than a second character list here. It runs over the FOLDED
    /// text (by then the four soft separators are spaces, and a terminator
    /// check would otherwise refuse U+2028/U+2029 and undo the fold), counts a
    /// remaining terminator or a control (TAB is ordinary there: the exemption
    /// above), and leaves the bidi class to the check after it, which has its
    /// own message. The value WRITTEN keeps its tabs.</para>
    /// </summary>
    /// <param name="value">The argument's value.</param>
    /// <param name="fieldName">The argument's name, as it appears in the message.</param>
    internal static string? GuardLogField(string value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return $"invalid {fieldName} — it must not be empty.";
        }

        if (value.Contains('\0'))
        {
            return $"invalid {fieldName} — it must not contain a null character.";
        }

        if (value.Contains('\n') || value.Contains('\r'))
        {
            return $"invalid {fieldName} — it must not contain a line break (this would let it "
                + "forge fake '## date' or '* entry' lines in log.md).";
        }

        var folded = FoldLogField(value);

        // ModelText's classes, the bidi ones left to the check below so that a
        // bidi control keeps its own message: a terminator the fold left (VT)
        // or a control other than TAB, which ModelText counts as ordinary.
        if (folded.Any(c => ModelText.Classify(c) is ModelTextCharClass.LineTerminator or ModelTextCharClass.Control))
        {
            return $"invalid {fieldName} — it must not contain a control character other than a "
                + "tab (ESC, backspace and BEL forge what a human reading log.md sees).";
        }

        if (ContainsBidiControl(folded))
        {
            return $"invalid {fieldName} — it must not contain a bidirectional control character "
                + "(U+061C, U+200E, U+200F, U+202A-U+202E, U+2066-U+2069 reorder the stored text on "
                + "display; ordinary right-to-left text needs none of them).";
        }

        return null;
    }

    /// <summary>
    /// True when the value carries any Unicode bidirectional CONTROL
    /// character — see <see cref="IsBidiControl"/> for the list and for why
    /// the whole class is refused rather than the two overrides alone.
    /// Checked apart from the control characters so that the refusal names
    /// the class it found.
    /// </summary>
    /// <param name="value">The guarded argument's value.</param>
    private static bool ContainsBidiControl(string value)
    {
        foreach (var c in value)
        {
            if (IsBidiControl(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The twelve Unicode bidirectional control characters: the marks U+061C
    /// (ALM), U+200E (LRM) and U+200F (RLM); the embeddings and overrides
    /// U+202A (LRE), U+202B (RLE), U+202C (PDF), U+202D (LRO) and U+202E
    /// (RLO); and the isolates U+2066 (LRI), U+2067 (RLI), U+2068 (FSI) and
    /// U+2069 (PDI).
    ///
    /// <para>The WHOLE class, not just the two overrides: an embedding or an
    /// isolate reorders a rendered line as effectively as U+202E, a
    /// terminator can unbalance one an author opened, and a mark reorders a
    /// neutral run. A rule that stopped at "override" would refuse
    /// <c>RLO</c> and pass <c>RLE</c>, which is not a distinction any reader
    /// of a rendered <c>log.md</c> can see.</para>
    ///
    /// <para><b>One list</b>, <see cref="ModelText.IsBidiControl"/>'s: the write
    /// guard (<see cref="ContainsBidiControl"/>) and the model-facing fold
    /// (<see cref="ModelText.Fold"/>, which removes what an older build, another
    /// producer or a human already put in the file) read the same twelve.</para>
    /// </summary>
    /// <param name="c">The character to classify.</param>
    internal static bool IsBidiControl(char c) => ModelText.IsBidiControl(c);

    /// <summary>
    /// The four separators <see cref="GuardLogField"/> deliberately does NOT
    /// reject, folded to a single space before the value is written. Leading
    /// and trailing whitespace, tabs included, is removed first by the
    /// <see cref="string.Trim()"/> this method also does — the same trimming
    /// an ordinary leading/trailing space has always had, and the reason a
    /// tab is "verbatim" only in the interior of a field (see the <c>\t</c>
    /// item on <see cref="GuardLogField"/>).
    ///
    /// <para><b>Why the asymmetry.</b> <c>\n</c> and <c>\r</c> are REFUSED
    /// (<see cref="GuardLogField"/>): CommonMark treats both as line breaks,
    /// so those characters could make a later read back a
    /// forged <c>## date</c> heading or <c>* entry</c> bullet as genuine
    /// audit-trail history (§9), and a caller who sent one needs to learn the
    /// write did not happen. U+000C, U+0085, U+2028 and U+2029 cannot do that —
    /// the §9 parser does not split on them — but they DO split a downstream
    /// markdown or JavaScript renderer of the same file, and they were
    /// persisted verbatim into the user's repository, where every other
    /// consumer inherits them. Refusing them too would fail a call over a
    /// character most callers cannot see, so they are folded and the call
    /// succeeds. Same rule as the read side (<c>ModelText.Fold</c>): nothing
    /// downstream can start a new line.</para>
    ///
    /// <para><see cref="string.ReplaceLineEndings(string)"/> rather than a
    /// hand-rolled set: it is the same helper the rendering side uses, and by
    /// the time this runs <see cref="GuardLogField"/> has already refused the
    /// only two terminators it folds that we do not want folded silently.</para>
    /// </summary>
    /// <param name="value">The guarded argument's value.</param>
    internal static string FoldLogField(string value) => value.Trim().ReplaceLineEndings(" ");

    /// <summary>
    /// Appends one event, retaining the existing sequence's tag and every historical entry,
    /// including ignored entries and extension keys (OKF v0.3 §5.3).
    /// A bare mapping becomes the first item. A malformed scalar is replaced as before,
    /// unless its tag would be lost, in which case the edit is refused.
    /// </summary>
    private static YamlSequence? AppendStamp(YamlValue? existing, string by, string at)
    {
        List<YamlValue> items;
        string? sequenceTag = null;
        switch (existing)
        {
            case YamlSequence sequence:
                items = [.. sequence.Items];
                sequenceTag = sequence.Tag;
                break;
            // `verified: { by, at }` — a bare mapping — is a shape ParseVerified
            // accepts, so normalize it into the list rather than discarding it.
            case YamlMapping single:
                items = [single];
                break;
            case { Tag: not null }:
                return null;
            default:
                items = [];
                break;
        }

        var stamp = new YamlMapping();
        stamp.Insert("by", new YamlString(by));
        stamp.Insert("at", new YamlString(at));

        items.Add(stamp);
        return new YamlSequence(items) { Tag = sequenceTag };
    }

    /// <summary>
    /// Whether <paramref name="value"/> contains a NaN <see cref="YamlFloat"/>
    /// anywhere in its tree, mapping keys included. It used to name the cause
    /// of <see cref="RecordVerifications"/>' refusal of every concept holding a
    /// NaN (its result check compared with <see cref="YamlValue.Equals(object?)"/>,
    /// under which NaN never equals itself). Since the targeted edit compares
    /// with NaN equal to NaN (<see cref="YamlValue.EqualsTreatingNaNAsEqual"/>,
    /// design §6.5 point 7), that refusal is gone and no writer calls this; it
    /// stays as the tested witness of the property below.
    /// </summary>
    /// <remarks>
    /// A value is unequal to itself exactly when it holds a NaN somewhere:
    /// <see cref="YamlValue.Equals(object?)"/> takes no by-reference shortcut,
    /// every pair it meets comparing a value with itself has the same type and
    /// count, and among scalars only NaN fails <c>==</c>. So this reuses that
    /// comparison and inherits its guarantees (#158): no recursion, and an
    /// answer on any value, including one built in code that holds itself.
    /// <c>A_value_holding_NaN_is_unequal_even_to_itself</c> pins the absence of
    /// the shortcut this relies on.
    /// </remarks>
    internal static bool ContainsNaN(YamlValue value) => !value.Equals(value);

    /// <summary>A validated concept id and the bundle key of its document, produced by <see cref="ValidateConceptTarget"/>.</summary>
    private readonly record struct ConceptTarget(ConceptId Id, BundleKey Key);

    /// <summary>
    /// Validates <paramref name="conceptId"/> — parseable, not the reserved
    /// <c>index</c>/<c>log</c> name — and the bundle key of its document
    /// (<c>{id}.md</c>) under the writer's key policy (spec §2, decision B2):
    /// the provider's native constraints under the options' policy, plus any
    /// extra validator, exactly as a load checks the same key. Shared by every
    /// write method so they can never diverge on what counts as a valid write
    /// target. Pure: no I/O, no lock.
    /// </summary>
    /// <remarks>
    /// <b>Path guards live behind the provider.</b> Whether the key's path goes
    /// through a symlink or a junction, or an entry that cannot be inspected,
    /// whether it stays inside the bundle root, and whether the volume would
    /// confuse the name with another, is the provider's to decide at the moment
    /// of the write (<see cref="FileSystemBundleProvider"/>: a STRICT check of
    /// the whole path before anything is listed, again after the parent
    /// directories exist, and again under its commit lock just before the
    /// commit). Its refusals come back as exceptions, which <see cref="Translate"/>
    /// turns into this class's own messages. The checks and the commit are still
    /// separate system calls, so a substitution by another local actor racing
    /// the last of them is a residual, documented limitation; the
    /// threat model is unchanged — an actor without write access to the bundle
    /// tree planting a reparse point ahead of time, or a stale one left over.
    /// </remarks>
    /// <returns>
    /// <see langword="null"/> and a populated <paramref name="target"/> on
    /// success; otherwise the diagnostic detail to report to the
    /// caller (and <paramref name="target"/> is <see langword="default"/>).
    /// </returns>
    private string? ValidateConceptTarget(string conceptId, out ConceptTarget target)
    {
        target = default;

        if (LineSafeText.ContainsControlCharacter(conceptId) || !ConceptId.TryParse(conceptId, out var id))
        {
            return $"invalid concept id {DebugQuote.Quote(conceptId)}. Concept ids are '/'-separated "
                + "bundle key segments without leading dots or line-unsafe characters.";
        }

        if (string.Equals(id.Name, "index", StringComparison.OrdinalIgnoreCase)
            || string.Equals(id.Name, "log", StringComparison.OrdinalIgnoreCase))
        {
            return $"'{id}' is a reserved concept id — the last segment must not be "
                + "'index' or 'log' in any casing (these would collide with the bundle's "
                + "index.md/log.md files on case-insensitive filesystems).";
        }

        if (!BundleKey.TryParse(id + ".md", out var key, out var reason))
        {
            return $"'{id}' cannot be a bundle key: {reason}.";
        }

        if (_validator.CheckKey(key) is { } refused)
        {
            return $"'{id}' cannot be written under the bundle's key policy: {refused}.";
        }

        target = new ConceptTarget(id, key);
        return null;
    }

    /// <summary>
    /// Checks whether every id in <paramref name="conceptIds"/> names a valid, existing,
    /// parseable document that qualifies as a concept (§3.2), with no two ids resolving to the same file — the single
    /// governed check behind <see cref="RecordVerifications"/> (called first thing, so its own
    /// refusal names the offender), the <c>okf verify</c> CLI verb, and the <c>okf_verify</c> tool.
    /// Before this method existed, the CLI and the tool each re-implemented an id-validity/existence/
    /// conformance loop of their own purely to phrase a nicer message than <see cref="RecordVerifications"/>'s
    /// own (then-unattributed) refusal — three spellings of the same eligibility check. This is the one.
    ///
    /// Reads only the <c>k</c> concept documents named in <paramref name="conceptIds"/>, through the
    /// provider (<see cref="IBundleProvider.ExistsAsync"/> and <see cref="IBundleProvider.ReadAsync"/>, whose
    /// names match exactly) — never <see cref="Bundle.Load(string)"/> — so answering a k-id question
    /// costs O(k) reads, not a full bundle parse. Read-only: it is not guarded by
    /// <see cref="BundleProviderCapabilities.CanWrite"/>.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> if every id is a valid, existing, parseable, conformant concept with
    /// no duplicate among the resolved paths; otherwise the FIRST offender this method finds,
    /// checking id validity for every id first, then the duplicate-by-resolved-path rule across
    /// every id, then existence, syntax, and concept eligibility per id in <paramref name="conceptIds"/> order. For any
    /// ONE id, this is the same order <see cref="RecordVerifications"/>'s own prepare loop checks
    /// that id in afterwards, up through concept eligibility (the loop's own remaining checks — the
    /// fence/NaN-float/deep-nesting refusals — start only past that point, since this method's
    /// conformance check does not cover them). It is NOT the same ACROSS ids in a batch with more
    /// than one problem: this method resolves validity, duplicates and existence, syntax, and concept eligibility for the
    /// WHOLE batch before the prepare loop ever starts, so a LATER id's not-found, unparseable,
    /// unreadable, invalid-id or duplicate problem (all caught here) now wins over an EARLIER id's
    /// fence, NaN-float or deep-nesting refusal (caught only downstream, in the prepare loop this
    /// method now runs ahead of) — the reverse of what the old single combined per-id loop
    /// reported. Both answers are correct refusals of the same batch; only which one is named
    /// first can move.
    /// </returns>
    internal VerificationTargetProblem? CheckVerificationTargets(IReadOnlyList<string> conceptIds)
    {
        // CLI/agent callers also use this preflight on its own. Serialize its
        // reads against writers; RecordVerifications runs the Locked body under
        // its own lease through the subsequent prepare/write as well.
        SyncBridge.RequireSynchronousProvider(_provider);
        return SyncBridge.Run(CheckVerificationTargetsAsync(conceptIds, WriteRun.Sync));
    }

    /// <summary>The asynchronous <see cref="CheckVerificationTargets"/> (#152), for <c>OkfBundleTools</c>.</summary>
    internal ValueTask<VerificationTargetProblem?> CheckVerificationTargetsAsync(IReadOnlyList<string> conceptIds, CancellationToken ct) =>
        CheckVerificationTargetsAsync(conceptIds, WriteRun.Async(ct));

    private async ValueTask<VerificationTargetProblem?> CheckVerificationTargetsAsync(IReadOnlyList<string> conceptIds, WriteRun run)
    {
        var lease = await AcquireLeaseAsync(run).ConfigureAwait(false);
        try
        {
            return await CheckVerificationTargetsLockedAsync(conceptIds, run).ConfigureAwait(false);
        }
        finally
        {
            lease.Dispose();
        }
    }

    private async ValueTask<VerificationTargetProblem?> CheckVerificationTargetsLockedAsync(IReadOnlyList<string> conceptIds, WriteRun run)
    {
        var targets = new List<ConceptTarget>(conceptIds.Count);
        for (var i = 0; i < conceptIds.Count; i++)
        {
            var targetError = ValidateConceptTarget(conceptIds[i], out var target);
            if (targetError is not null)
            {
                return new VerificationTargetProblem(VerificationTargetProblemKind.InvalidId, conceptIds[i], ConceptWriteResultFormatter.Error(targetError));
            }

            targets.Add(target);
        }

        // Duplicates are refused, not silently collapsed: preparing the same
        // file twice would build both versions from the same original
        // content and write it twice, reporting two records for the single
        // stamp that survives — a result that reads like two reviews.
        //
        // Checked on the RESOLVED target path, not the raw id string that was
        // passed in, and case-INSENSITIVELY. Note this is NOT the
        // "Windows/macOS are case-insensitive" heuristic Bundle.cs explicitly
        // rejects (see Bundle.PathComparison): case-sensitivity is a property
        // of the volume, not the OS, so no OS test could decide this
        // correctly either way. The comparison is deliberately pessimistic
        // instead — a batch is refused whenever two ids COULD name one file —
        // because the cost of the two errors is not symmetric: collapsing two
        // spellings on a case-insensitive volume silently double-reports a
        // single stamp, while the residual here is that on a case-SENSITIVE
        // volume genuinely holding both metrics/dau.md and metrics/DAU.md, a
        // batch naming both is refused and must be run as two. Stated rather
        // than reasoned away: that refusal is real, and this is the same call
        // the BundleLocks registry makes for the same class of bug.
        //
        // Formerly duplicated inside RecordVerifications's own prepare loop;
        // that copy is gone now that this method runs first and applies the
        // identical rule to the whole batch before the prepare loop's targets
        // list is even built, making the old copy unreachable dead code.
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < targets.Count; i++)
        {
            if (!seenKeys.Add(targets[i].Key.ToString()))
            {
                return new VerificationTargetProblem(VerificationTargetProblemKind.DuplicateName, conceptIds[i]);
            }
        }

        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            try
            {
                // The provider matches every segment of the key EXACTLY
                // (spec §2): an id like "METRICS/DAU" is not found for an
                // on-disk metrics/dau.md on any OS or volume, the same answer
                // Bundle.Load gives — it builds each concept's id from the
                // stored names, and ConceptId equality is ordinal.
                if (!await _provider.ExistsAsync(target.Key, run.Ct).ConfigureAwait(false))
                {
                    return new VerificationTargetProblem(VerificationTargetProblemKind.NotFound, conceptIds[i]);
                }

                // The concept eligibility check (§3.2) (OkfDocument.ValidateConformance
                // itself), not a second hand-rolled `Get("type")` check beside it.
                var document = OkfDocument.Parse((await Bundle.ReadTextAtAsync(_provider, target.Key, _limits, new byte[Bundle.ReadChunkBytes], null, run.Ct).ConfigureAwait(false)).Text);
                document.ValidateConformance();
            }
            catch (BundleAccessRefusedException ex)
            {
                // A path the provider refuses (a reparse point, an entry that
                // cannot be inspected) is an invalid target, as when the
                // writer checked the path itself; same message as a write.
                return new VerificationTargetProblem(VerificationTargetProblemKind.InvalidId, conceptIds[i], Translate(ex, $"'{target.Id}'"));
            }
            catch (BundleObjectNotFoundException)
            {
                return new VerificationTargetProblem(VerificationTargetProblemKind.NotFound, conceptIds[i]);
            }
            catch (DocumentValidationException)
            {
                return new VerificationTargetProblem(VerificationTargetProblemKind.NotConformant, conceptIds[i]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Never let an expected I/O condition (a file held open
                // exclusively by another process, a permissions error)
                // escape as an unhandled exception -- Bundle.Load wraps the
                // same two exception types into BundleLoadException so
                // `okf validate`/`info`/etc. report a clean `error:` line
                // instead of a stack trace; this check owes verify the same.
                return new VerificationTargetProblem(VerificationTargetProblemKind.Unreadable, conceptIds[i], ex.Message);
            }
            catch (OperationCanceledException ex) when (!run.Ct.IsCancellationRequested)
            {
                // R30: a cancellation the provider raises on its own (the caller's token is not
                // cancelled) is a read that failed; only the caller's cancellation propagates.
                return new VerificationTargetProblem(VerificationTargetProblemKind.Unreadable, conceptIds[i], ProviderCancelledReadDetail(ex));
            }
            catch (Exception ex) when (ex is OkfException or System.Text.DecoderFallbackException)
            {
                return new VerificationTargetProblem(VerificationTargetProblemKind.ParseFailure, conceptIds[i], ex.Message);
            }
        }

        return null;
    }

    /// <summary>
    /// Renders a <see cref="VerificationTargetProblem"/> in the wording <see cref="RecordVerifications"/>
    /// and the <c>okf_verify</c> tool already read for <see cref="VerificationTargetProblemKind.NotFound"/>
    /// and <see cref="VerificationTargetProblemKind.DuplicateName"/> — an <c>Error: </c>-prefixed,
    /// period-terminated sentence. <see cref="VerificationTargetProblemKind.NotConformant"/> is
    /// phrased the same way for the first time HERE (it used to reach a caller only as the bare,
    /// unattributed <see cref="DocumentValidationException"/> message); so is
    /// <see cref="VerificationTargetProblemKind.ParseFailure"/> and
    /// <see cref="VerificationTargetProblemKind.Unreadable"/>, both of which append
    /// <see cref="VerificationTargetProblem.Detail"/> — the underlying exception's own message —
    /// since a bare "could not be parsed"/"could not be read" with no cause is a worse diagnostic
    /// than the writer already had before this method existed (the unattributed message at least
    /// carried the parser's own detail). <see cref="VerificationTargetProblemKind.InvalidId"/>
    /// returns <see cref="VerificationTargetProblem.Detail"/> as captured by
    /// <see cref="CheckVerificationTargets"/> from <see cref="ValidateConceptTarget"/>'s own return
    /// value, or from the provider's refusal of the path — not re-derived here, since asking the
    /// provider a second time is both wasted I/O and a second window for that answer to change
    /// underneath it.
    /// </summary>
    private static string FormatVerificationTargetProblem(VerificationTargetProblem problem) => problem.Kind switch
    {
        VerificationTargetProblemKind.InvalidId => problem.Detail!,
        VerificationTargetProblemKind.NotFound =>
            $"Error: concept {DebugQuote.Quote(problem.ConceptId)} does not exist.",
        // DetailAsSentence, not "{Detail}.": an IOException's message already
        // ends in a period, and appending one doubled it (see that method).
        VerificationTargetProblemKind.ParseFailure =>
            $"Error: concept {DebugQuote.Quote(problem.ConceptId)} could not be parsed as a valid OKF document: {problem.DetailAsSentence()}",
        VerificationTargetProblemKind.Unreadable =>
            $"Error: concept {DebugQuote.Quote(problem.ConceptId)} could not be read: {problem.DetailAsSentence()}",
        VerificationTargetProblemKind.NotConformant =>
            $"Error: concept {DebugQuote.Quote(problem.ConceptId)} has no `type` and does not qualify as a concept (§3.2).",
        VerificationTargetProblemKind.DuplicateName =>
            $"Error: concept {DebugQuote.Quote(problem.ConceptId)} is named more than once.",
        _ => throw new ArgumentOutOfRangeException(nameof(problem)),
    };

    /// <summary>
    /// Parses <paramref name="frontmatterYaml"/> once and delegates the auto-stamp decision to
    /// <see cref="ApplyContentChange"/>. Returns the parsed (and possibly stamped) <see cref="YamlValue"/>
    /// for <see cref="BuildValidatedContent(YamlValue, string)"/> to validate and serialize directly —
    /// so the write path parses exactly once, never re-serializing and re-parsing a stamped mapping.
    /// Throws <see cref="Yaml.YamlParseException"/> on malformed frontmatter, caught by the caller's
    /// <see cref="RunToolAsync"/> wrapper before anything is written.
    /// </summary>
    private YamlValue ParseFrontmatterAndMaybeStamp(string frontmatterYaml, ContentChange change)
    {
        var parsed = YamlValue.Parse(frontmatterYaml);
        if (parsed is YamlMapping map)
        {
            ApplyContentChange(map, change, AutoStampGenerated, UtcNow);
        }

        return parsed;
    }

    /// <summary>
    /// The shared generation rule for writes and appends (OKF v0.3 §5.2).
    /// A meaningful write imposes at on every generated mapping, preserving by and extensions.
    /// AutoStampGenerated gates creation only: a generated block it creates names the library as its by
    /// (§5.2 makes generated.by REQUIRED); an existing generated keeps the by it has, or none. Trivial changes do nothing.
    /// The nested mapping is copied before mutation to protect callers' Frontmatter objects.
    /// </summary>
    internal static void ApplyContentChange(YamlMapping map, ContentChange change, bool autoStampGenerated = false, Func<DateTime>? utcNow = null)
    {
        if (change == ContentChange.Trivial)
        {
            return;
        }

        // v0.3 §5.2: a meaningful write owns at, even when the caller resends it.
        // Copy the nested mapping too: the Frontmatter overload must not mutate its caller.
        var generated = map.Get("generated") is YamlMapping mapping ? ShallowCopy(mapping)
            : autoStampGenerated ? NewGeneratedStamp() : null;
        if (generated is not null)
        {
            var now = utcNow?.Invoke() ?? DateTime.UtcNow;
            var second = now.Ticks / TimeSpan.TicksPerSecond;
            var at = new DateTime(second * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            // §5.3 counts equality as current. A review in the same whole second
            // must precede the new at, even if the review has fractional seconds.
            if (second < DateTime.MaxValue.Ticks / TimeSpan.TicksPerSecond
                && Trust.ParseVerified(map.Get("verified")).Any(review =>
                    review.At is { } raw && OkfTimestamp.TryParse(raw, out var instant)
                    && instant.UtcTicks / TimeSpan.TicksPerSecond == second))
            {
                at = at.AddSeconds(1);
            }

            generated.Insert("at", new YamlString(OkfTimestamp.FormatUtc(at)));
            map.Insert("generated", generated);
        }
    }

    private YamlMapping StampMeaningfulChange(YamlMapping frontmatter)
    {
        var stamped = ShallowCopy(frontmatter);
        ApplyContentChange(stamped, ContentChange.Meaningful, AutoStampGenerated, UtcNow);
        return stamped;
    }

    /// <summary>A generated block the auto-stamp creates names the library as its actor: §5.2 makes <c>generated.by</c> REQUIRED.</summary>
    private static YamlMapping NewGeneratedStamp()
    {
        var stamp = new YamlMapping();
        stamp.Insert("by", new YamlString(DefaultProducerActor));
        return stamp;
    }

    /// <summary>
    /// Builds and validates the <see cref="OkfDocument"/> for the already-parsed
    /// <paramref name="frontmatter"/> against <paramref name="body"/>, then
    /// serializes it — the exact producer-grade validation
    /// <see cref="WriteConcept(string, string, string, ContentChange)"/> performs, shared verbatim with a
    /// creation by <see cref="AppendToConceptAtomic"/>; an append to an existing concept runs
    /// the same <see cref="OkfDocument.Validate"/> (<see cref="EditAppendedContent"/>) so the
    /// two can never validate divergently. Throws <see cref="DocumentValidationException"/> (failed
    /// producer validation), caught by the caller's <see cref="RunToolAsync"/>
    /// wrapper, rather than returning an error for that case; only
    /// "frontmatter parses but isn't a mapping" is reported via the returned
    /// <c>Error</c> string.
    /// </summary>
    private static (string? Content, string? Error) BuildValidatedContent(YamlValue frontmatter, string body)
    {
        var (document, error) = ValidateContent(frontmatter, body);
        return (document?.Serialize(), error);
    }

    private static (OkfDocument? Document, string? Error) ValidateContent(YamlValue frontmatter, string body)
    {
        Frontmatter? fm = frontmatter switch
        {
            YamlNull => new Frontmatter(),
            YamlMapping map => Frontmatter.FromMapping(map),
            _ => null,
        };

        if (fm is null)
        {
            return (null, "frontmatter must be a YAML mapping (top-level 'key: value' entries; nested maps and lists allowed), not a list or scalar.");
        }

        var doc = new OkfDocument(fm, body);

        // Strict producer validation BEFORE any write. On failure this
        // throws DocumentValidationException (message lists MissingKeys),
        // caught by RunTool -- nothing is written for a failed write.
        doc.Validate();

        return (doc, null);
    }

    /// <summary>
    /// Writes already-validated <paramref name="content"/> as <paramref name="target"/>'s
    /// document through the provider, under <paramref name="condition"/>, and reports the
    /// commit through <paramref name="committed"/>. CALLER MUST already hold the write lock
    /// (<see cref="EnterWriteLock"/>) — this method does not acquire it itself, so that
    /// <see cref="AppendToConceptAtomic"/> and <see cref="RecordVerifications"/> can enclose
    /// their own preceding read-and-transform in the SAME lock acquisition as this write.
    /// The write primitive of concept writes and verification stamps: every overload of
    /// <see cref="WriteConcept(string, string, string, ContentChange)"/>, <see cref="AppendToConceptAtomic"/> and
    /// <see cref="RecordVerifications"/> write through here.
    /// </summary>
    /// <remarks>
    /// <para>A creation — the key absent at the provider — is first checked against the tree
    /// it would produce (<see cref="BundleTreeCheck"/>, OKF v0.3 §6, decision B10): a case twin,
    /// a Unicode-form twin under a policy that folds forms, an object on a proper prefix, or
    /// objects under the key, is refused here with a message naming the conflicting name,
    /// before anything is written. An update skips it.</para>
    /// <para>Provider exceptions propagate (the caller's <see cref="RunToolAsync"/>
    /// translates them, or the caller retries a conflict): nothing has then been written
    /// and <paramref name="committed"/> is not called, except for an outcome the
    /// provider could not establish (<see cref="BundleWriteOutcomeUnknownException"/>).</para>
    /// <para>Once <see cref="IBundleProvider.WriteAsync"/> has returned, the write is final: this
    /// method calls <paramref name="committed"/> and returns its confirmation, and nothing it
    /// does after the commit can throw. It never invokes <see cref="_onWriteCommitted"/>: the
    /// caller does, once its whole write operation — every attempt of a read-modify-write
    /// included — has returned (<see cref="WriteThenNotifyAsync"/>, <see cref="NotifyCommitted"/>), so
    /// that nothing the notification throws can be taken for a failure of the storage
    /// operation (decision B48).</para>
    /// </remarks>
    /// <param name="target">The concept being written.</param>
    /// <param name="content">The fully serialized, already-validated document content to write.</param>
    /// <param name="condition">The provider condition: <see cref="BundleWriteCondition.None"/> for an unconditional write.</param>
    /// <param name="existedBefore">
    /// Whether the object already existed, if the caller already knows it from a read made
    /// under the same write-lock hold. <see langword="null"/> means "not checked yet": this
    /// method asks the provider (<see cref="IBundleProvider.ExistsAsync"/>).
    /// </param>
    /// <param name="committed">Called once the provider has committed the write: the caller then notifies (<see cref="NotifyCommitted"/>).</param>
    /// <param name="run">How the operation runs (token, synchronous or not).</param>
    private async ValueTask<WriteOperationResult> WriteValidatedContentLockedAsync(ConceptTarget target, string content, BundleWriteCondition condition, Action committed, WriteRun run, bool? existedBefore = null)
    {
        var existed = existedBefore ?? await _provider.ExistsAsync(target.Key, run.Ct).ConfigureAwait(false);
        if (!existed
            && condition.Kind != BundleWriteConditionKind.IfMatch // never a creation
            && await BundleTreeCheck.CheckCreationAsync(_provider, _validator, target.Key, _limits, run.Ct).ConfigureAwait(false) is { } conflict)
        {
            return Refuse(ConceptWriteReason.NameUnavailable, $"{conflict}.", target.Key);
        }

        var (version, bytes) = await CommitContentAsync(target.Key, content, condition, committed, run.Ct).ConfigureAwait(false);
        return WriteOperationResult.Committed(target.Key, version, bytes, existed, condition.Kind);
    }

    /// <summary>Commits the bytes under the writer lease and gives the handle the exact text stored.</summary>
    private async ValueTask<(BundleObjectVersion Version, int Bytes)> CommitContentAsync(
        BundleKey key, string content, BundleWriteCondition condition, Action committed, CancellationToken ct)
    {
        var before = _handle is null ? null : await _handle.PrepareWriteAsync(ct).ConfigureAwait(false);
        var bytes = OkfEncodings.NoBom.GetBytes(content);
        var version = await _provider.WriteAsync(key, bytes, condition, ct).ConfigureAwait(false);
        committed();
        if (_handle is not null)
        {
            if (before is not null)
            {
                // Derive from the bytes the writer stored, including any replacement of malformed UTF-16.
                content = OkfEncodings.Strict.GetString(bytes);
            }

            await _handle.ApplyCommittedWriteAsync(before, new Bundle.SnapshotWrite(key, version, content, bytes.Length), ct).ConfigureAwait(false);
        }

        return (version, bytes.Length);
    }

    /// <summary>
    /// Runs one write operation — a single write, or every attempt
    /// of a read-modify-write — and, if it committed, invokes the write notification once that
    /// operation has returned (<see cref="NotifyCommitted"/>). The operation runs under the
    /// bundle's write lock (<see cref="EnterWriteLock"/>), and the notification runs AFTER the
    /// lease is released (#152), so a callback may call back into the same bundle.
    /// </summary>
    /// <param name="write">The operation; it calls the action it is given once the provider has committed.</param>
    /// <param name="run">How the operation runs (token, synchronous or not).</param>
    /// <returns>The write result, including any notification failure after commit.</returns>
    private async ValueTask<WriteOperationResult> WriteThenNotifyAsync(Func<Action, ValueTask<WriteOperationResult>> write, WriteRun run)
    {
        var committed = false;
        WriteOperationResult result;
        var lease = await AcquireLeaseAsync(run).ConfigureAwait(false);
        try
        {
            result = await write(() => committed = true).ConfigureAwait(false);
        }
        finally
        {
            lease.Dispose();
        }

        return committed && NotifyCommitted() is { } failure ? result.WithNotificationFailure(failure) : result;
    }

    /// <summary>
    /// Invokes <see cref="_onWriteCommitted"/> once, after a committed write, outside every retry
    /// and every catch of a conflict (decision B48): the write is final, so nothing the
    /// notification throws is a failure of the write — it is never retried, never read as a
    /// refused condition. An exception the writer converts (<see cref="IsExpectedFailure"/>: an
    /// I/O error, an <see cref="OkfException"/>, a conflict raised by another operation included)
    /// supplies the legacy diagnostic detail; any other — an
    /// <see cref="OperationCanceledException"/>, a host's bug — propagates to the caller unchanged,
    /// the write committed. Called after the write lock is released.
    /// </summary>
    /// <returns><see langword="null"/>, or the original exception message from a failed notification.</returns>
    private string? NotifyCommitted()
    {
        try
        {
            _onWriteCommitted?.Invoke();
            return null;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            // Preserve the callback exception message for the agent-facing result (B46).
            return ex.Message ?? string.Empty;
        }
    }

    /// <summary>
    /// The current text and version of <paramref name="key"/>, read through the provider as
    /// strict UTF-8 within the writer's bounds (<see cref="Bundle.ReadText"/>, the core's one
    /// bounded reader), or <see langword="null"/> when no object exists under it. A non-UTF-8
    /// object throws <see cref="System.Text.DecoderFallbackException"/> rather than being
    /// silently re-decoded and rewritten.
    /// </summary>
    private async ValueTask<(string Text, BundleObjectVersion Version)?> ReadCurrentAsync(BundleKey key, WriteRun run)
    {
        try
        {
            var read = await Bundle.ReadTextAtAsync(_provider, key, _limits, new byte[Bundle.ReadChunkBytes], null, run.Ct).ConfigureAwait(false);
            return (read.Text, read.Version);
        }
        catch (BundleObjectNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The condition of a read-modify-write: the version read, or no object at all.</summary>
    private static BundleWriteCondition ConditionFor((string Text, BundleObjectVersion Version)? current) =>
        current is { } c ? BundleWriteCondition.IfMatch(c.Version) : BundleWriteCondition.MustNotExist;

    /// <summary>What <see cref="ReadBaseAsync"/> found under a concept's key.</summary>
    private enum CurrentState
    {
        /// <summary>No object.</summary>
        Absent,

        /// <summary>An object whose text was read; whether it reads as a concept is the edit's question.</summary>
        Read,

        /// <summary>An object, or something, that could not be read: no base.</summary>
        Unreadable,
    }

    /// <summary>The current object of a <see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/>.</summary>
    private readonly record struct CurrentObject(CurrentState State, string? Text, BundleObjectVersion Version)
    {
        /// <summary>Whether the object existed, as <see cref="WriteValidatedContentLockedAsync"/> takes it: unknown after a failed read, so the provider is asked.</summary>
        public bool? Existed => State switch
        {
            CurrentState.Absent => false,
            CurrentState.Read => true,
            _ => null,
        };
    }

    /// <summary>
    /// The current text of <paramref name="key"/> as a base for <see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/>
    /// (design §6.5, "Conditions d'écriture"): every failure of the read — a decode error, an object
    /// above <see cref="BundleLimits.MaxObjectBytes"/>, an access the provider refuses, an I/O error,
    /// whatever a host's provider throws — is <see cref="CurrentState.Unreadable"/>, so a read never
    /// turns a write that would have succeeded into a failure: the write is attempted and its own
    /// result returned. Only the caller's cancellation propagates (R30): a cancellation the
    /// provider raises while the caller's token is not cancelled (a timeout of its own) is a read
    /// failure like the others. An <see cref="OutOfMemoryException"/> propagates, as everywhere in
    /// the core.
    /// </summary>
    private async ValueTask<CurrentObject> ReadBaseAsync(BundleKey key, WriteRun run)
    {
        try
        {
            return await ReadCurrentAsync(key, run).ConfigureAwait(false) is { } current
                ? new CurrentObject(CurrentState.Read, current.Text, current.Version)
                : new CurrentObject(CurrentState.Absent, null, default);
        }
        catch (Exception e) when (e is not OutOfMemoryException && !(e is OperationCanceledException && run.Ct.IsCancellationRequested))
        {
            return new CurrentObject(CurrentState.Unreadable, null, default);
        }
    }

    /// <summary>
    /// The write of every <see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/> overload
    /// (design §6.5, "Conditions d'écriture"). The current object is read for a base; the caller's
    /// condition is always the condition of the write that answers the caller.
    /// <list type="bullet">
    /// <item><see cref="BundleWriteCondition.MustNotExist"/>: nothing is read. The whole document is
    /// written under that condition: a creation, or the condition fails as before.</item>
    /// <item><see cref="BundleWriteCondition.IfMatch"/> of <c>v</c>: a file read at version <c>v</c> gets the
    /// targeted edit, written under <c>IfMatch(v)</c>. Absent, at another version, or without a base,
    /// the whole document is written under <c>IfMatch(v)</c> and the provider decides, with the
    /// message of before. Never retried.</item>
    /// <item><see cref="BundleWriteCondition.None"/>: absent, the document is created; without a
    /// base, it is written with no condition, as before; read, the targeted edit is written under the
    /// version read. A conflict or commit-lock timeout reads and edits again (OKF v0.3 §4),
    /// up to <see cref="MaxAttempts"/> attempts in all. A conflict on the last attempt falls
    /// back to writing the whole document with no condition. A final timeout is a storage failure,
    /// including on the unconditional fallback.</item>
    /// </list>
    /// An edit equal to the file is still written (the same bytes, the same version), reported
    /// "updated" and notified, as a write always was. An edit the engine cannot make — nothing it
    /// writes reads back as the wanted document (design §6.5, point 8) — writes nothing and returns
    /// an error naming the concept. CALLER MUST hold the write lock.
    /// </summary>
    /// <param name="target">The concept being written.</param>
    /// <param name="wanted">The caller's validated document before generation stamping.</param>
    /// <param name="change">Whether changed content should be stamped.</param>
    /// <param name="condition">The caller's condition.</param>
    /// <param name="committed">Called once the provider has committed the write.</param>
    /// <param name="run">How the operation runs (token, synchronous or not).</param>
    private async ValueTask<WriteOperationResult> WriteConceptLockedAsync(ConceptTarget target, OkfDocument wanted, ContentChange change, BundleWriteCondition condition, Action committed, WriteRun run)
    {
        var mapping = wanted.Frontmatter.AsMapping();
        YamlMapping? prepared = null;
        string? emitted = null;

        YamlMapping Prepare(YamlMapping frontmatter)
        {
            if (prepared is null)
            {
                var candidate = change == ContentChange.Trivial ? frontmatter : StampMeaningfulChange(frontmatter);
                // Retain the whole-document emitter's validation for programmatic inputs.
                emitted = new OkfDocument(Frontmatter.FromMapping(candidate), wanted.Body).Serialize();
                prepared = candidate;
            }

            return prepared;
        }

        string Emit()
        {
            Prepare(mapping);
            return emitted!;
        }

        if (condition.Kind == BundleWriteConditionKind.MustNotExist)
        {
            return await WriteConditionedLockedAsync(target, Emit(), condition, committed, run).ConfigureAwait(false);
        }

        if (condition.Kind == BundleWriteConditionKind.IfMatch)
        {
            var current = await ReadBaseAsync(target.Key, run).ConfigureAwait(false);
            string content;
            if (current.State == CurrentState.Read && current.Version == condition.Expected)
            {
                var (edited, error) = EditWrittenContent(target.Id, current.Text!, mapping, wanted.Body, Prepare);
                if (error is not null)
                {
                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, error, target.Key);
                }

                content = edited!.Text;
            }
            else
            {
                content = Emit();
            }

            return await WriteConditionedLockedAsync(target, content, condition, committed, run, current.Existed).ConfigureAwait(false);
        }

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var current = await ReadBaseAsync(target.Key, run).ConfigureAwait(false);
            if (current.State != CurrentState.Read)
            {
                return await WriteValidatedContentLockedAsync(target, Emit(), BundleWriteCondition.None, committed, run, current.Existed).ConfigureAwait(false);
            }

            var (edited, error) = EditWrittenContent(target.Id, current.Text!, mapping, wanted.Body, Prepare);
            if (error is not null)
            {
                return WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent, error, target.Key);
            }

            var edit = edited!;
            if (edit.Coarsest == EditGrain.NoBase)
            {
                return await WriteValidatedContentLockedAsync(target, edit.Text, BundleWriteCondition.None, committed, run, existedBefore: true).ConfigureAwait(false);
            }

            try
            {
                return await WriteValidatedContentLockedAsync(target, edit.Text, BundleWriteCondition.IfMatch(current.Version), committed, run, existedBefore: true).ConfigureAwait(false);
            }
            catch (BundleProviderException e) when (e is BundleWriteConflictException { Reason: BundleWriteConflictReason.ConditionFailed }
                || (attempt < MaxAttempts && e is BundleWriteNotCommittedException { InnerException: TimeoutException }))
            {
                // Re-read before editing again after a conflict or commit-lock timeout.
                if (attempt < MaxAttempts)
                {
                    await WaitBeforeRetryAsync(RetryDelay(attempt), run).ConfigureAwait(false);
                }
            }
        }

        // The file kept changing: the whole document, with no condition, as before the edit.
        return await WriteValidatedContentLockedAsync(target, Emit(), BundleWriteCondition.None, committed, run).ConfigureAwait(false);
    }

    /// <summary>
    /// The targeted edit of <paramref name="text"/> into the document of <paramref name="wanted"/> and
    /// <paramref name="body"/> (<see cref="FrontmatterEdit"/>), including its fallback text when
    /// the file gives no base. Returns a refusal when the engine cannot make the edit. Writes nothing.
    /// </summary>
    private static (FrontmatterEditResult? Edit, string? Error) EditWrittenContent(ConceptId id, string text, YamlMapping wanted,
        string body, Func<YamlMapping, YamlMapping>? prepare)
    {
        try
        {
            return (FrontmatterEdit.Apply(text, wanted, body, prepare), null);
        }
        catch (Exception e) when (e is DocumentValidationException or YamlEmitException)
        {
            // Not even the whole frontmatter emitted again reads back as the wanted document
            // (point 8), or what the edit has to emit keeps a key of the file the emitter
            // cannot write: nothing is written.
            return (null, NotRewritable(id, e.Message));
        }
    }

    /// <summary>The refusal of a <see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/> the targeted edit cannot make, naming the concept as its sibling refusals do.</summary>
    private static string NotRewritable(ConceptId id, string detail) =>
        $"'{id}': the existing file could not be edited into the document written ({detail}); nothing was written.";

    /// <summary>
    /// A write under a caller's condition (<see cref="WriteConcept(string, string, string, BundleWriteCondition, ContentChange)"/>):
    /// never retried, and a condition that does not hold becomes the writer's own message. CALLER
    /// MUST hold the write lock. The conflict caught here can only be the provider's refusal of the
    /// write: the notification runs after this method has returned (<see cref="WriteThenNotifyAsync"/>,
    /// decision B48).
    /// </summary>
    private async ValueTask<WriteOperationResult> WriteConditionedLockedAsync(ConceptTarget target, string content, BundleWriteCondition condition, Action committed, WriteRun run, bool? existedBefore = null)
    {
        try
        {
            return await WriteValidatedContentLockedAsync(target, content, condition, committed, run, existedBefore).ConfigureAwait(false);
        }
        catch (BundleWriteConflictException e) when (e.Reason == BundleWriteConflictReason.ConditionFailed && condition.Kind != BundleWriteConditionKind.None)
        {
            var detail = condition.Kind == BundleWriteConditionKind.MustNotExist
                ? ConceptWriteResultFormatter.AlreadyExistsDetail(target.Id)
                : ConceptWriteResultFormatter.ObservationConflictDetail(target.Id);
            return WriteOperationResult.Rejected(ConceptWriteOutcome.Conflict, ConceptWriteReason.ConditionFailed, detail, target.Key);
        }
    }

    internal static string WriteObservationConflict(ConceptId id) =>
        ConceptWriteResultFormatter.Error(ConceptWriteResultFormatter.ObservationConflictDetail(id));

    /// <summary>How many times a read-modify-write is attempted before a conflict is returned (spec §4, decision B5).</summary>
    internal const int MaxAttempts = 3;

    /// <summary>
    /// How a read-modify-write waits before its next attempt; <see cref="Thread.Sleep(TimeSpan)"/>,
    /// on the caller's thread, while the contract is synchronous (issue #152). A test replaces it
    /// to record the delays instead of sleeping.
    /// </summary>
    internal Action<TimeSpan> Sleep { get; set; } = Thread.Sleep;

    /// <summary>How an asynchronous read-modify-write waits before its next attempt; <see cref="Task.Delay(TimeSpan, CancellationToken)"/>, cancellable. A test replaces it to record the delays instead of waiting.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayAsync { get; set; } = static (delay, ct) => Task.Delay(delay, ct);

    private Task WaitBeforeRetryAsync(TimeSpan delay, WriteRun run)
    {
        if (run.Synchronous)
        {
            Sleep(delay);
            return Task.CompletedTask;
        }

        return DelayAsync(delay, run.Ct);
    }

    /// <summary>The random, growing delay after failed attempt <paramref name="attempt"/>: 10–40 ms after the first, 30–120 ms after the second (decision B5).</summary>
    internal static TimeSpan RetryDelay(int attempt) =>
        TimeSpan.FromMilliseconds(attempt == 1 ? Random.Shared.Next(10, 41) : Random.Shared.Next(30, 121));

    /// <summary>
    /// Runs a read-modify-write <paramref name="attempt"/>, retrying a
    /// <see cref="BundleWriteConflictReason.ConditionFailed"/> conflict or a commit-lock timeout
    /// up to <see cref="MaxAttempts"/> total attempts. The caller must hold the write lock and
    /// re-read the current state on each attempt. The loop waits <see cref="RetryDelay"/> between
    /// attempts. A final conflict returns the writer's conflict result for <paramref name="subject"/>.
    /// A final timeout is rethrown for the caller to report as a storage failure.
    /// An attempt holds the storage operation only — never the write notification, which its
    /// caller invokes once this method has returned (decision B48) — so a conflict caught here is
    /// always a refused write, never something that happened after a commit.
    /// </summary>
    private async ValueTask<WriteOperationResult> WithRetriesAsync(BundleKey key, string subject, Func<ValueTask<WriteOperationResult>> attempt, WriteRun run)
    {
        for (var n = 1; ; n++)
        {
            try
            {
                return await attempt().ConfigureAwait(false);
            }
            catch (BundleProviderException e) when (e is BundleWriteConflictException { Reason: BundleWriteConflictReason.ConditionFailed }
                or BundleWriteNotCommittedException { InnerException: TimeoutException })
            {
                if (n == MaxAttempts)
                {
                    if (e is BundleWriteNotCommittedException)
                    {
                        throw;
                    }

                    return WriteOperationResult.Rejected(ConceptWriteOutcome.Conflict, ConceptWriteReason.ConditionFailed,
                        ConceptWriteResultFormatter.KeptChangingDetail(subject, MaxAttempts), key);
                }

                await WaitBeforeRetryAsync(RetryDelay(n), run).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The capability guard of every write method (spec §3, decision B3): checked first,
    /// before any argument, read, lock or listing, so a refused call has no effect at all.
    /// A read-only provider is a host mistake, not a content error: the exception is thrown,
    /// never returned as an <c>Error:</c> string.
    /// </summary>
    private void GuardWritable(WriteRun run)
    {
        if (!_provider.Capabilities.CanWrite)
        {
            throw new BundleReadOnlyException(_provider.Id);
        }

        // The synchronous writer serves only a provider that completes before it returns (#152):
        // refused here, before any I/O, because a write started on another kind would commit
        // when the abandoned operation resumed.
        if (run.Synchronous)
        {
            SyncBridge.RequireSynchronousProvider(_provider);
        }
    }

    /// <summary>
    /// Runs a write-method body, converting any exception that a well-formed
    /// but unlucky input could still trigger — a producer-validation failure
    /// (<see cref="OkfException"/>, e.g. <see cref="DocumentValidationException"/>),
    /// a provider refusal or conflict (<see cref="BundleProviderException"/>),
    /// a rejected argument surfaced late by a BCL API (<see cref="ArgumentException"/>),
    /// a storage read/write failure (<see cref="IOException"/>,
    /// <see cref="UnauthorizedAccessException"/>), or a strict-UTF-8 decode
    /// failure reading an existing document (<see cref="System.Text.DecoderFallbackException"/>)
    /// — into a plain-text message (<see cref="Translate"/>). This is the single
    /// enforcement point for the "never throw for an expected error" rule.
    /// <see cref="BundleReadOnlyException"/> is not converted: it is a host mistake.
    /// </summary>
    /// <param name="body">The method body.</param>
    /// <param name="subject">How the message names the object being written, read when an exception is converted (<c>'tables/x'</c>, <c>log.md</c>); <see langword="null"/>, or returning <see langword="null"/>, before the body knows it.</param>
    private static ValueTask<string> RunToolAsync(Func<ValueTask<string>> body, Func<string?>? subject = null) =>
        RunResultAsync(body, ex => Translate(ex, subject?.Invoke()));

    private static async ValueTask<T> RunResultAsync<T>(Func<ValueTask<T>> body, Func<Exception, T> failure)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return failure(ex);
        }
    }

    private static WriteOperationResult Refuse(ConceptWriteReason reason, string detail, BundleKey? key = null) =>
        WriteOperationResult.Rejected(ConceptWriteOutcome.Refused, reason, detail, key);

    private static WriteOperationResult WriteFailure(Exception ex, BundleKey? key, string? subject)
    {
        var (outcome, reason) = ex switch
        {
            BundleWriteConflictException { Reason: BundleWriteConflictReason.NameUnavailable } =>
                (ConceptWriteOutcome.Refused, ConceptWriteReason.NameUnavailable),
            BundleWriteConflictException => (ConceptWriteOutcome.Conflict, ConceptWriteReason.ConditionFailed),
            BundleAccessRefusedException => (ConceptWriteOutcome.Refused, ConceptWriteReason.AccessRefused),
            BundleWriteOutcomeUnknownException => (ConceptWriteOutcome.Failed, ConceptWriteReason.OutcomeUnknown),
            BundleProviderException or IOException or UnauthorizedAccessException =>
                (ConceptWriteOutcome.Failed, ConceptWriteReason.StorageFailure),
            _ => (ConceptWriteOutcome.Refused, ConceptWriteReason.InvalidContent),
        };
        return WriteOperationResult.Rejected(outcome, reason, ConceptWriteResultFormatter.ExceptionDetail(ex, subject), key);
    }

    /// <summary>The exceptions <see cref="RunToolAsync"/> converts into an <c>Error:</c> string.</summary>
    private static bool IsExpectedFailure(Exception ex) =>
        ex is not BundleReadOnlyException
        && ex is OkfException or ArgumentException or IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException;

    /// <summary>
    /// The writer's message for a failure while writing <paramref name="subject"/> (spec §7: for the
    /// typed provider exceptions, built from the exception's type and fields, never from the
    /// provider's own text). A path the provider refuses keeps the message the writer gave its own
    /// reparse-point guard before the write moved behind the provider (decision B15); a name the
    /// storage cannot hold gets a library-authored one. Anything else is the exception's message
    /// unchanged — including a raw <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/>, whose .NET message may name a host path, exactly
    /// as the writer reported a <see cref="File.WriteAllText(string, string)"/> failure before
    /// (issue #211 tracks path-free I/O texts).
    /// </summary>
    private static string Translate(Exception ex, string? subject) =>
        ConceptWriteResultFormatter.Error(ConceptWriteResultFormatter.ExceptionDetail(ex, subject));
}
