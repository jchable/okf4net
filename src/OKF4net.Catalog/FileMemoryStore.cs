// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Providers;

namespace OKF4net.Catalog;

/// <summary>
/// Filesystem <see cref="IMemoryStore"/>, through the provider seam (spec §9). Path
/// derivation is isolated in <see cref="MemoryPath.For"/>; every read, write, deletion and
/// enumeration goes through a <see cref="FileSystemBundleProvider"/>: one per tier root,
/// and, for a scope, one rooted at the scope's directory and confined to the tier root, so
/// the chain from the tier root to the scope is re-checked STRICTly before every access (a
/// reparse point or an entry that cannot be inspected on it refuses the scope: a guard
/// fails closed). Writes reuse the core <see cref="OKF4net.BundleConceptWriter"/>
/// (producer validation + per-path lock + the provider's guards) over the tier's provider.
/// Read/write/delete/enumerate are all generic over <see cref="MemoryTier"/> -- a tier
/// absent from the configured roots is simply treated as "no source configured"
/// (errors-as-data), not a special case per tier. A host can instead give one
/// <see cref="IBundleProvider"/> per tier (the second constructor): a scope is then the view of
/// its key prefix in that provider, and a deletion removes its keys only (no directory).
/// </summary>
/// <remarks>
/// <para><b>A scope exists while it holds a key</b> (spec §9, decision 14): a scope whose
/// directory is empty, or absent, is read and enumerated as nothing and deleted as a no-op.
/// A scope is loaded at every read, as before (no <see cref="BundleHandle"/>; spec §5.3).</para>
/// <para><b>Deleting a scope</b> enumerates the keys under its prefix and deletes each object
/// on its own (<see cref="IBundleProvider.DeleteAsync"/>, unconditional); there is no multi-object
/// transaction, and the result says per tier what was deleted and what failed
/// (<see cref="MemoryTierDeletion.Report"/>), so a failed deletion can be run again. When every
/// object was deleted, the scope's now-empty directories are removed too, bottom-up and without
/// following a link (see <see cref="RemoveScopeDirectories"/>): the directory names carry the
/// lowercased tenant, user and session ids, so the scope's OWN directory, the one named for its
/// own id, does not outlive it. Its parent directories are kept and still carry the ids of the
/// levels above: <c>memory-session/&lt;tenant&gt;-&lt;hash&gt;/&lt;user&gt;-&lt;hash&gt;/</c> after a user's sessions
/// are erased, <c>memory-user/&lt;tenant&gt;-&lt;hash&gt;/</c> after the last user. A directory that
/// cannot be removed (it holds a link or a file the provider did not list) is a failure under the
/// scope's prefix, so the tier is not reported as succeeded.</para>
/// <para>A scope's listing that fails for any other reason than a refusal (a subdirectory that
/// cannot be listed, a bound of <see cref="BundleLimits"/> exceeded) is an unavailable scope,
/// reported as data: a diagnostic on a read, nothing on an enumeration, a failure on a deletion,
/// each naming the failure by its type, never by a runtime message that could name a host path.</para>
/// </remarks>
public sealed class FileMemoryStore : IMemoryStore
{
    // Most-specific first (spec §6.1).
    private static readonly MemoryTier[] ReadOrder = [MemoryTier.Session, MemoryTier.User, MemoryTier.Tenant];

    /// <summary>Any key: <see cref="IBundleProvider.ExistsAsync"/> on it runs the scope provider's boundary check before anything is listed.</summary>
    private static readonly BundleKey ProbeKey = BundleKey.Parse("index.md");

    private readonly Dictionary<MemoryTier, TierStorage> _tierProviders;

    /// <summary>Test seam, after the provider's <c>*ForTest</c> precedent: called with a scope directory (or one of its descendants) right before each of its two guards in <see cref="RemoveScopeDirectories"/> (before it is listed, and again before it is removed), so a test can swap a directory for a link between the inspection and the system call.</summary>
    internal Action<string>? BeforeScopeDirectoriesRemovedForTest { get; set; }

    /// <summary>How many levels below a scope's own directory <see cref="RemoveScopeDirectories"/> goes. A memory scope never nests in practice, and the guard walks every ancestor of every directory, so the cost of a tree is quadratic in its depth (35 s measured at 1 024 levels): the bound keeps a deep tree written into a scope from being a cheap way to stall an erasure. Objects are deleted by key whatever their depth; only this cleanup of empty directories is bounded.</summary>
    private const int MaxScopeDirectoryDepth = 64;

    /// <summary>Test seam: the depth bound of <see cref="RemoveScopeDirectories"/>, <see cref="MaxScopeDirectoryDepth"/> unless a test lowers it.</summary>
    internal int ScopeDirectoryDepthBoundForTest { get; set; } = MaxScopeDirectoryDepth;

    /// <summary>Test seam: the bounds a scope's listing is consumed under in <see cref="ProbeAsync"/>, <see cref="BundleLimits.Default"/> unless a test lowers them (its ten million entries are too many to reach in a test).</summary>
    internal BundleLimits ProbeLimitsForTest { get; set; } = BundleLimits.Default;

    /// <summary>Creates a store over the given per-tier, resolved absolute source roots: one <see cref="FileSystemBundleProvider"/> per tier root, each scope read through a provider rooted at its directory and confined to the tier root, and a deleted scope's emptied directories removed (see <see cref="RemoveScopeDirectories"/>).</summary>
    public FileMemoryStore(IReadOnlyDictionary<MemoryTier, string> tierRoots)
    {
        ArgumentNullException.ThrowIfNull(tierRoots);
        _tierProviders = tierRoots.ToDictionary(pair => pair.Key, pair =>
        {
            var provider = new FileSystemBundleProvider(pair.Value);
            return new TierStorage(provider, provider);
        });
    }

    /// <summary>
    /// Creates a store over one provider per tier, given by the host (spec §9): a tier absent from
    /// <paramref name="tierProviders"/> has no source configured, exactly as with the directory
    /// constructor. The keys of a tier are the same as under a tier root (<see cref="MemoryPath.For"/>,
    /// <c>memory-session/…</c> and so on), so one provider can back several tiers. A scope is the view of its
    /// key prefix in the tier's provider: it is read, enumerated and written through that provider on the
    /// full key, under whatever guards the provider applies, and a write the provider refuses is a failed
    /// <see cref="MemoryWriteResult"/>, never an exception (a provider that cannot write, such as
    /// <see cref="BundleProviderExtensions.AsReadOnly"/>, included).
    /// </summary>
    /// <remarks>
    /// Deleting a scope deletes its keys only. Even when a provider is a
    /// <see cref="FileSystemBundleProvider"/>, the store does not remove the directories a deletion
    /// empties, whose names carry the lowercased tenant, user and session ids: that cleanup is the
    /// directory constructor's alone, the one place the store reaches the filesystem directly. A host that
    /// needs a scope's directories gone with it builds the store from its tier roots instead.
    /// </remarks>
    /// <param name="tierProviders">The provider of each configured tier; the dictionary is copied, so a later change to it is not seen.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tierProviders"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A provider in <paramref name="tierProviders"/> is <see langword="null"/>.</exception>
    public FileMemoryStore(IReadOnlyDictionary<MemoryTier, IBundleProvider> tierProviders)
    {
        ArgumentNullException.ThrowIfNull(tierProviders);
        _tierProviders = tierProviders.ToDictionary(
            pair => pair.Key,
            pair => new TierStorage(HostProvider(pair.Value ?? throw new ArgumentException($"The provider of memory tier '{pair.Key}' is null.", nameof(tierProviders))), null));
    }

    /// <summary>
    /// A host-given tier provider as the store uses it: a <see cref="FileSystemBundleProvider"/>
    /// as is (the library's own; the writer derives its lock key from its root), any other behind
    /// <see cref="TypeOnlyFailuresProvider"/>, so a failure of the host's provider reaches a result
    /// by its type only, never by its text (spec §7).
    /// </summary>
    private static IBundleProvider HostProvider(IBundleProvider provider) =>
        provider is FileSystemBundleProvider ? provider : new TypeOnlyFailuresProvider(provider);

    /// <summary>A tier's provider, and the same provider as a <see cref="FileSystemBundleProvider"/> when the store built it from a tier root (the directory constructor), which alone gives a scope its own filesystem provider and the removal of its emptied directories.</summary>
    private sealed record TierStorage(IBundleProvider Provider, FileSystemBundleProvider? FileSystem);

    private enum ScopeState
    {
        /// <summary>No key under the scope's prefix.</summary>
        Absent,

        /// <summary>At least one key under the scope's prefix.</summary>
        Present,

        /// <summary>The provider refuses the chain from the tier root to the scope (a reparse point, or an entry that cannot be inspected).</summary>
        Refused,

        /// <summary>The scope could not be listed (a subdirectory denies listing, an I/O failure, a bound of the limits exceeded).</summary>
        Unavailable,
    }

    /// <summary>What <see cref="ProbeAsync"/> found: the state, the failure's type name when it is <see cref="ScopeState.Unavailable"/>, and the full raw names listed under the scope's prefix.</summary>
    private readonly record struct ScopeProbe(ScopeState State, string? Failure, IReadOnlyList<string> Names);

    /// <summary>The type a failure is reported by: the original's for a host provider's failure (<see cref="HostProviderFailureException"/>), the exception's own otherwise.</summary>
    private static string FailureName(Exception e) => e is HostProviderFailureException host ? host.FailureType : e.GetType().Name;

    /// <summary>
    /// Whether <paramref name="e"/>, caught from a tier's provider, is reported as data (named by
    /// its type only): everything but a cancellation of the caller's own token and an
    /// <see cref="OutOfMemoryException"/>, the policy <see cref="BundleHandle"/> applies to a
    /// load. A host provider's own timeout surfacing as a <see cref="TaskCanceledException"/> is
    /// such a failure: the caller did not ask to stop.
    /// </summary>
    private static bool IsReportable(Exception e, CancellationToken ct) =>
        e is not OutOfMemoryException && !(e is OperationCanceledException && ct.IsCancellationRequested);

    /// <inheritdoc/>
    public async ValueTask<MemoryReadResult> ReadAsync(KnowledgeAccessScope scope, KnowledgeQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);

        var passages = new List<KnowledgePassage>();
        var diagnostics = new List<KnowledgeDiagnostic>();
        var coverage = new List<ConceptSearchCoverage>();

        foreach (var tier in ReadOrder)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsApplicable(tier, scope) || !_tierProviders.TryGetValue(tier, out var tierStorage))
            {
                continue;
            }

            // Computed once per tier -- MemoryPath.For hashes a segment per
            // call -- and reused both to open the scope below and as every
            // hit's ConceptId prefix further down.
            var conceptIdPrefix = MemoryPath.For(tier, scope);
            if (!BundleKey.TryParse(conceptIdPrefix, out var prefix, out var keyFailure))
            {
                // An id the scope's character class admits can still make the prefix an invalid key (over-long).
                diagnostics.Add(new KnowledgeDiagnostic(KnowledgeDiagnosticCode.SourceUnavailable, $"memory:{tier}", $"Memory tier '{tier}' could not be loaded: {keyFailure}"));
                continue;
            }

            var scopeProvider = ScopeProvider(tierStorage, prefix);
            var probe = await ProbeAsync(tierStorage.Provider, scopeProvider, prefix, ct).ConfigureAwait(false);
            switch (probe.State)
            {
                case ScopeState.Absent:
                    continue;
                case ScopeState.Refused:
                    diagnostics.Add(new KnowledgeDiagnostic(KnowledgeDiagnosticCode.SourceUnavailable, $"memory:{tier}", $"Memory tier '{tier}' path is a reparse point or could not be inspected; refusing to read."));
                    continue;
                case ScopeState.Unavailable:
                    diagnostics.Add(new KnowledgeDiagnostic(KnowledgeDiagnosticCode.SourceUnavailable, $"memory:{tier}", $"Memory tier '{tier}' could not be loaded: {probe.Failure}"));
                    continue;
            }

            Bundle bundle;
            try
            {
                bundle = await Bundle.LoadAsync(scopeProvider, null, ct).ConfigureAwait(false);
            }
            catch (OkfException e)
            {
                diagnostics.Add(new KnowledgeDiagnostic(KnowledgeDiagnosticCode.SourceUnavailable, $"memory:{tier}", $"Memory tier '{tier}' could not be loaded: {e.Message}"));
                continue;
            }
            catch (Exception e) when (IsReportable(e, ct))
            {
                // A host provider's raw failure: its type only, never its text (spec §7).
                diagnostics.Add(new KnowledgeDiagnostic(KnowledgeDiagnosticCode.SourceUnavailable, $"memory:{tier}", $"Memory tier '{tier}' could not be loaded: {FailureName(e)}"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(query.Text))
            {
                continue;
            }

            var search = await ConceptSearch.SearchAsync(bundle, query.Text, query.Tag, includeExcerpts: true, ct).ConfigureAwait(false);
            if (search.Coverage.UsesEvictableBodies)
            {
                coverage.Add(search.Coverage);
            }

            if (KnowledgeDiagnostic.ForBodyCoverage($"memory:{tier}", search.Coverage) is { } diagnostic)
            {
                diagnostics.Add(diagnostic);
            }

            foreach (var result in search.Hits)
            {
                var hit = result.Match;
                var fm = hit.Concept.Document.StoredFrontmatter;
                passages.Add(new KnowledgePassage(
                    SourceId: $"memory:{tier}",
                    ConceptId: $"{conceptIdPrefix}/{hit.Concept.Id}",
                    Title: fm.Title,
                    Excerpt: result.Excerpt ?? string.Empty,
                    Score: hit.Score,
                    BundleRelativePath: OkfBundleKnowledgeSource.RelativePathOf(bundle, hit.Concept),
                    TrustTier: fm.TrustTier,
                    Lifecycle: fm.Lifecycle));
            }
        }

        return new MemoryReadResult(passages.AsReadOnly(), diagnostics.AsReadOnly())
        {
            BodyCoverage = coverage.Count == 0 ? [] : coverage.AsReadOnly(),
        };
    }

    /// <inheritdoc/>
    public async ValueTask<MemoryWriteResult> WriteAsync(KnowledgeAccessScope scope, MemoryEntry entry, MemoryTier tier, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(entry);
        ct.ThrowIfCancellationRequested();

        if (!_tierProviders.TryGetValue(tier, out var tierStorage))
        {
            return new MemoryWriteResult(false, $"No memory source configured for tier '{tier}'.");
        }

        var conceptId = $"{MemoryPath.For(tier, scope)}/{entry.ConceptName}";
        var writer = new BundleConceptWriter(tierStorage.Provider);
        var section = entry.SectionMarkdown;
        string result;
        try
        {
            result = await writer.AppendToConceptAtomicAsync(
                conceptId,
                entry.FrontmatterYamlIfCreating,
                current => current is null ? section : current.TrimEnd('\n') + "\n\n" + section,
                ct, change: ContentChange.Meaningful).ConfigureAwait(false);
        }
        catch (BundleReadOnlyException e)
        {
            // The writer leaves a read-only provider to its caller (a host mistake for it); a memory write fails as data.
            return new MemoryWriteResult(false, $"Error: Memory tier '{tier}' could not be written: {e.Message}");
        }
        catch (Exception e) when (IsReportable(e, ct))
        {
            // A host provider's raw failure: its type only, never its text (spec §7).
            return new MemoryWriteResult(false, $"Error: Memory tier '{tier}' could not be written ({FailureName(e)})");
        }

        return result.StartsWith("Error:", StringComparison.Ordinal)
            ? new MemoryWriteResult(false, result)
            : new MemoryWriteResult(true, null);
    }

    /// <inheritdoc/>
    public async ValueTask<MemoryDeleteResult> DeleteScopeAsync(KnowledgeAccessScope scope, MemoryTier? tier = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var tiers = tier is { } t ? [t] : ReadOrder.Where(x => IsApplicable(x, scope));
        var deletions = new List<MemoryTierDeletion>();
        var errors = new List<string>();

        foreach (var currentTier in tiers)
        {
            ct.ThrowIfCancellationRequested();
            if (!_tierProviders.TryGetValue(currentTier, out var tierStorage))
            {
                continue;
            }

            var tierProvider = tierStorage.Provider;

            var conceptIdPrefix = MemoryPath.For(currentTier, scope);
            if (!BundleKey.TryParse(conceptIdPrefix, out var prefix, out var keyFailure))
            {
                // No key exists for this scope, so nothing can be stored under it and nothing is touched; the one
                // failure is filed under the tier's fixed first segment, the nearest key there is.
                var invalid = $"the scope has no valid key ({keyFailure}) - nothing was deleted";
                errors.Add($"Memory tier '{currentTier}' subtree could not be deleted: {invalid}");
                deletions.Add(new MemoryTierDeletion(currentTier, new BundleWriteReport([], [], [new BundleWriteFailure(BundleKey.Parse(MemoryPath.TierDirectory(currentTier)), invalid)])));
                continue;
            }

            var probe = await ProbeAsync(tierProvider, ScopeProvider(tierStorage, prefix), prefix, ct).ConfigureAwait(false);
            switch (probe.State)
            {
                case ScopeState.Absent:
                    // No key, but directories may be left (a previous deletion that could not remove them).
                    if (RemoveScopeDirectories(tierStorage, prefix) is { } leftover)
                    {
                        errors.Add($"Memory tier '{currentTier}' subtree could not be deleted: {leftover}");
                        deletions.Add(new MemoryTierDeletion(currentTier, new BundleWriteReport([], [], [new BundleWriteFailure(prefix, leftover)])));
                    }

                    continue;
                case ScopeState.Refused:
                    var refusal = $"Memory tier '{currentTier}' path is a reparse point or could not be inspected; refusing to delete.";
                    errors.Add(refusal);
                    deletions.Add(new MemoryTierDeletion(currentTier, new BundleWriteReport([], [], [new BundleWriteFailure(prefix, refusal)])));
                    continue;
                case ScopeState.Unavailable:
                    var unavailable = $"the scope could not be listed ({probe.Failure}) - nothing was deleted";
                    errors.Add($"Memory tier '{currentTier}' subtree could not be deleted: {unavailable}");
                    deletions.Add(new MemoryTierDeletion(currentTier, new BundleWriteReport([], [], [new BundleWriteFailure(prefix, unavailable)])));
                    continue;
            }

            var deleted = new List<BundleKey>();
            var failed = new List<BundleWriteFailure>();
            foreach (var name in probe.Names)
            {
                ct.ThrowIfCancellationRequested();
                if (!BundleKey.TryParse(name, out var key, out var why))
                {
                    failed.Add(new BundleWriteFailure(prefix, $"{DebugQuote.Quote(name)} is not a key ({why}), so it cannot be deleted through the provider."));
                    continue;
                }

                try
                {
                    await tierProvider.DeleteAsync(key, BundleWriteCondition.None, ct).ConfigureAwait(false);
                    deleted.Add(key);
                }
                catch (BundleProviderException e)
                {
                    failed.Add(new BundleWriteFailure(key, e.Message));
                }
                catch (Exception e) when (IsReportable(e, ct))
                {
                    // The type only, with the key: the runtime's message can name a host path (#211),
                    // and a host provider's own exception can carry anything (spec §7).
                    failed.Add(new BundleWriteFailure(key, $"'{key}' could not be deleted ({FailureName(e)})"));
                }
            }

            if (failed.Count == 0 && RemoveScopeDirectories(tierStorage, prefix) is { } kept)
            {
                failed.Add(new BundleWriteFailure(prefix, kept));
            }

            if (failed.Count > 0)
            {
                errors.Add($"Memory tier '{currentTier}' subtree could not be deleted: {string.Join(", ", failed.Select(f => f.Reason))}");
            }

            deletions.Add(new MemoryTierDeletion(currentTier, new BundleWriteReport([], deleted.AsReadOnly(), failed.AsReadOnly())));
        }

        var error = errors.Count > 0 ? string.Join("; ", errors) : null;
        return new MemoryDeleteResult(deletions.AsReadOnly(), error);
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<MemoryConcept>> EnumerateAsync(KnowledgeAccessScope scope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var concepts = new List<MemoryConcept>();

        foreach (var tier in ReadOrder)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsApplicable(tier, scope) || !_tierProviders.TryGetValue(tier, out var tierStorage))
            {
                continue;
            }

            var conceptIdPrefix = MemoryPath.For(tier, scope);
            if (!BundleKey.TryParse(conceptIdPrefix, out var prefix, out _))
            {
                continue;
            }

            var scopeProvider = ScopeProvider(tierStorage, prefix);
            if ((await ProbeAsync(tierStorage.Provider, scopeProvider, prefix, ct).ConfigureAwait(false)).State != ScopeState.Present)
            {
                continue;
            }

            Bundle bundle;
            try
            {
                bundle = await Bundle.LoadAsync(scopeProvider, null, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OkfException || IsReportable(e, ct))
            {
                continue;
            }

            foreach (var concept in bundle.Concepts)
            {
                concepts.Add(new MemoryConcept(tier, $"{conceptIdPrefix}/{concept.Id}", concept.Document.StoredFrontmatter.Title));
            }
        }

        return concepts.AsReadOnly();
    }

    private static bool IsApplicable(MemoryTier tier, KnowledgeAccessScope scope) => scope.IsLocal || tier switch
    {
        MemoryTier.Session => scope.SessionId is not null,
        MemoryTier.User => scope.UserId is not null,
        MemoryTier.Tenant => scope.TenantId is not null,
        _ => false,
    };

    /// <summary>
    /// A provider rooted at the scope's directory (the tier provider's root plus the prefix's
    /// segments, the same string <c>Path.Combine</c> gave before the seam) and confined to the
    /// tier provider's root: the chain from that root to the scope is re-checked STRICTly before
    /// every access (spec §8), so the scope's concepts load with the ids and links a bundle
    /// rooted there has, as before. Derived from the tier provider, never from the dictionary
    /// the host passed, so a host that mutates its dictionary cannot make two operations disagree.
    /// </summary>
    /// <remarks>A tier whose provider the host gave (no <see cref="TierStorage.FileSystem"/>) is viewed through its key prefix instead (<see cref="PrefixedBundleProvider"/>): every access goes through the tier's provider on the full key.</remarks>
    private static IBundleProvider ScopeProvider(TierStorage tier, BundleKey prefix) =>
        tier.FileSystem is { } tierProvider
            ? new FileSystemBundleProvider(Path.Combine([tierProvider.Root, .. prefix.Segments]), confinementBoundary: tierProvider.Root)
            : new PrefixedBundleProvider(tier.Provider, prefix);

    /// <summary>
    /// The scope's state and keys: the chain from the tier root to the scope is checked first
    /// (<see cref="IBundleProvider.ExistsAsync"/> on the scope provider runs its boundary check
    /// before anything is listed, and answers for an absent root without throwing), then the
    /// tier provider lists the keys under the scope's prefix, consumed under the core's own
    /// bounds (<see cref="Bundle.ListNamesAsync"/>: a provider that ignores
    /// <see cref="BundleLimits.MaxEntries"/> is stopped there, not trusted), the names kept in full
    /// so a deletion can name every key. The listing walks the whole subtree, so it can fail for
    /// reasons other than a refusal (a subdirectory that denies listing, an I/O failure, a bound
    /// of the limits, a host provider's own failure): that is <see cref="ScopeState.Unavailable"/>,
    /// reported by the exception's type only. Nothing here throws for a storage condition; a
    /// cancellation of <paramref name="ct"/> propagates.
    /// </summary>
    private async ValueTask<ScopeProbe> ProbeAsync(IBundleProvider tierProvider, IBundleProvider scopeProvider, BundleKey prefix, CancellationToken ct)
    {
        try
        {
            await scopeProvider.ExistsAsync(ProbeKey, ct).ConfigureAwait(false);
            // A scope's existence and erasure include every stored object, even a temporary
            // or dot directory outside the knowledge bundle (OKF v0.3 §3.2).
            var (names, overLength) = await Bundle.ListNamesAsync(tierProvider, ProbeLimitsForTest, ct, prefix, includeDotNames: true).ConfigureAwait(false);
            List<string> all = [.. names, .. overLength];
            return new ScopeProbe(all.Count > 0 ? ScopeState.Present : ScopeState.Absent, null, all);
        }
        catch (BundleAccessRefusedException)
        {
            return new ScopeProbe(ScopeState.Refused, null, []);
        }
        catch (Exception e) when (IsReportable(e, ct))
        {
            return new ScopeProbe(ScopeState.Unavailable, FailureName(e), []);
        }
    }

    /// <summary>
    /// Removes the scope's directories once its objects are gone: bottom-up, only directories
    /// at or under the scope's own directory (never the tier root nor anything above the
    /// scope), each with a non-recursive <see cref="Directory.Delete(string, bool)"/>, and
    /// never following a link. Right before EVERY listing and EVERY removal of a directory the
    /// STRICT guard runs on that directory and each of its ancestors up to the tier root (a
    /// reparse point, or an entry whose link status cannot be read, is refused like a link), so
    /// a directory inspected earlier but swapped for a link since, or one of its ancestors
    /// swapped, is left alone. Returns <see langword="null"/> when nothing is left (or there was
    /// nothing), otherwise a sentence with no host path: a link or an uninspectable entry that
    /// was left in place, a tree nested more than <see cref="MaxScopeDirectoryDepth"/> levels below the
    /// scope's directory (the cleanup stops there, the directories are left in place), or a
    /// directory that is not empty or could not be removed, named by its exception's type.
    /// </summary>
    /// <remarks>
    /// <para>This is the ONE direct filesystem deletion left in <c>OKF4net.Catalog</c>: the provider
    /// seam has no directory deletion (design §8, objects only), and the directory names carry
    /// the lowercased tenant, user and session ids, so the erasure obligation behind
    /// <see cref="DeleteScopeAsync"/> keeps it; a provider-level directory deletion would remove
    /// this exception. Do not add another.</para>
    /// <para>The guard and the system call it precedes are two steps: a link planted by ANOTHER
    /// process between them is not excluded by this code (the cross-process window, #178). The
    /// non-recursive delete bounds what such a swap can cost: an EMPTY directory of the link's target.</para>
    /// </remarks>
    private string? RemoveScopeDirectories(TierStorage tier, BundleKey prefix)
    {
        if (tier.FileSystem is not { } tierProvider)
        {
            return null; // a provider the host gave: its keys are deleted, nothing else is touched
        }

        var tierRoot = ReparsePoints.CanonicalizeRoot(tierProvider.Root);
        var scopeDir = Path.GetFullPath(Path.Combine([tierRoot, .. prefix.Segments]));
        if (!Directory.Exists(scopeDir))
        {
            return null;
        }

        return RemoveEmptyDirectories(tierRoot, scopeDir, 0);
    }

    /// <summary><paramref name="depth"/> is the number of levels below the scope's own directory (0 for it).</summary>
    private string? RemoveEmptyDirectories(string tierRoot, string directory, int depth)
    {
        const string LinkOnPath = "a link, or an entry that could not be inspected, is on the path of a directory under the scope - its directories were left in place";
        if (depth > ScopeDirectoryDepthBoundForTest)
        {
            return "the scope's directories nest deeper than the depth bound - they were left in place";
        }

        BeforeScopeDirectoriesRemovedForTest?.Invoke(directory);
        if (ReparsePoints.HasReparsePointOrUninspectableAncestor(tierRoot, directory, StringComparison.Ordinal))
        {
            return LinkOnPath;
        }

        string? failure = null;
        try
        {
            foreach (var child in Directory.EnumerateDirectories(directory).ToList())
            {
                var childFailure = RemoveEmptyDirectories(tierRoot, child, depth + 1);
                failure ??= childFailure;
            }
        }
        catch (DirectoryNotFoundException)
        {
            return null; // gone already
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"a directory under the scope could not be listed ({FailureName(e)}) - its directories were left in place";
        }

        if (failure is not null)
        {
            return failure; // a child stays, so this directory cannot be removed either
        }

        BeforeScopeDirectoriesRemovedForTest?.Invoke(directory);
        if (ReparsePoints.HasReparsePointOrUninspectableAncestor(tierRoot, directory, StringComparison.Ordinal))
        {
            return LinkOnPath;
        }

        try
        {
            Directory.Delete(directory, recursive: false);
        }
        catch (DirectoryNotFoundException)
        {
            // gone already
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"a directory under the scope is not empty or could not be removed ({FailureName(e)}) - its directories were left in place";
        }

        return null;
    }
}
