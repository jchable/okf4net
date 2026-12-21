// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>
/// The GLOBAL failure of reading a bundle through its provider: the bundle as a whole (or its
/// provider) failed, as opposed to a problem of one object, which is a local state or a
/// finding (the error-priority rule of #139: global failures abort, per-resource states are
/// local). The message is library-authored (spec §7); the raw cause, when there is one, is
/// the inner exception.
/// <para>
/// A load (<see cref="Bundle.Load(string)"/>, <see cref="Bundle.Load(IBundleProvider, BundleLoadOptions?)"/>)
/// raises it for a root that is not a directory (the <see cref="string"/> overload); an I/O
/// error while listing the bundle, taking its version or reading a concept; a provider failure
/// or refusal (a path through a reparse point or an entry
/// that cannot be inspected, a root outside its confinement boundary, an object gone or changed
/// while it was read); or a global bound exceeded (entries, depth). Per-file problems — a
/// rejected name, an oversized or unparseable concept — are recorded in
/// <see cref="Bundle.ParseProblems"/> instead (a parse failure is a conformance error under §11.1).
/// </para>
/// <para>
/// A read made on a loaded image raises it too (#247): <see cref="Bundle.ReadResourceTextAsync"/>
/// and its synchronous spellings, for a typed provider failure or a raw storage error raised
/// while reading the object, and so do the readers built on it —
/// <see cref="BundleValidator.ValidateAsync"/> reading <c>index.md</c> and <c>log.md</c>, and
/// <c>AttestationOrchestrator.CaptureAsync</c> — instead of reporting the object as unreadable.
/// </para>
/// </summary>
public sealed class BundleLoadException : OkfException
{
    /// <summary>Creates the exception with a descriptive message.</summary>
    public BundleLoadException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with the raw provider failure as <see cref="Exception.InnerException"/> (the host-log channel, spec §7).</summary>
    public BundleLoadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// A single concept within a bundle (one markdown document).
/// </summary>
/// <remarks>
/// Equality, hashing and <see cref="object.ToString"/> cover the three positional members
/// only, as they did before <see cref="Key"/> existed: a loaded concept equals a hand-built
/// one with the same id, path and document. <c>with</c> still copies <see cref="Key"/>.
/// </remarks>
public sealed record Concept(ConceptId Id, string Path, OkfDocument Document)
{
    /// <summary>The concept's key in its provider; set by <see cref="Bundle.Load(IBundleProvider, BundleLoadOptions?)"/>, <see langword="null"/> for a hand-built instance.</summary>
    public BundleKey? Key { get; init; }

    /// <summary>Compares the three positional members (<see cref="Id"/>, <see cref="Path"/>, <see cref="Document"/>), never <see cref="Key"/>.</summary>
    public bool Equals(Concept? other) =>
        ReferenceEquals(this, other)
        || (other is not null
            && EqualityContract == other.EqualityContract
            && EqualityComparer<ConceptId>.Default.Equals(Id, other.Id)
            && EqualityComparer<string>.Default.Equals(Path, other.Path)
            && EqualityComparer<OkfDocument>.Default.Equals(Document, other.Document));

    /// <summary>Hashes the three positional members, as the compiler-synthesised hash did before <see cref="Key"/> existed.</summary>
    public override int GetHashCode() => unchecked(
        (((EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295)
            + EqualityComparer<ConceptId>.Default.GetHashCode(Id)) * -1521134295
            + EqualityComparer<string>.Default.GetHashCode(Path)) * -1521134295
            + EqualityComparer<OkfDocument>.Default.GetHashCode(Document));

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ");
        builder.Append(Id);
        builder.Append(", Path = ");
        builder.Append(Path);
        builder.Append(", Document = ");
        builder.Append(Document);
        return true;
    }
}

/// <summary>The kind of in-bundle target a link names (OKF v0.3 §6.1).</summary>
public enum LinkTargetKind
{
    /// <summary>An existing concept document.</summary>
    Concept,

    /// <summary>An existing Markdown file outside the set of concepts.</summary>
    NonConceptFile,

    /// <summary>An existing file with an extension other than <c>.md</c> or with no extension.</summary>
    Asset,

    /// <summary>The bundle root or a directory in the bundle.</summary>
    Directory,

    /// <summary>A path with no target in the bundle listing.</summary>
    Missing,
}

/// <summary>An internal body link or a path-field edge from a concept (OKF v0.3 §6.4).</summary>
/// <param name="Target">The concept-shaped id, when the target key can denote one.</param>
/// <param name="Exists">Whether the link targets an existing concept.</param>
/// <param name="Text">The body link text, or the path-field label.</param>
/// <param name="Raw">The destination from the Markdown body or frontmatter field.</param>
public sealed record ResolvedLink(ConceptId? Target, bool Exists, string Text, string Raw)
{
    /// <summary>Whether the target is an existing Markdown file outside the set of concepts.</summary>
    public bool TargetIsNonConceptFile
    {
        get => TargetKind == LinkTargetKind.NonConceptFile;
        init
        {
            if (value)
            {
                TargetKind = LinkTargetKind.NonConceptFile;
            }
            else if (TargetKind == LinkTargetKind.NonConceptFile)
            {
                TargetKind = Exists ? LinkTargetKind.Concept : LinkTargetKind.Missing;
            }
        }
    }

    /// <summary>The frontmatter field that supplied the path, or <see langword="null"/> for a body link.</summary>
    public string? Field { get; init; }

    /// <summary>The decoded bundle key, or <see langword="null"/> for the root.</summary>
    public BundleKey? Key { get; init; }

    /// <summary>The classification of the target in this bundle.</summary>
    public LinkTargetKind TargetKind { get; init; } = Exists ? LinkTargetKind.Concept : LinkTargetKind.Missing;

    internal bool IsBroken => Field is null && TargetKind == LinkTargetKind.Missing && Target is not null;

    internal ConceptId? GraphTarget => TargetKind == LinkTargetKind.Concept || IsBroken ? Target : null;
}

/// <summary>
/// Loading and traversing an OKF *bundle*: a directory tree of markdown
/// files (§3).
///
/// <see cref="Load(string)"/> walks a directory, classifies every non-reserved
/// <c>.md</c> file as a <see cref="Concept"/> or <see cref="NonConceptFile"/> (v0.3 §3.2), records the reserved
/// <c>index.md</c> / <c>log.md</c> files, and builds the cross-link graph
/// (§6). Loading is **permissive** by design: files whose frontmatter
/// cannot be parsed are collected into <see cref="ParseProblems"/> rather than
/// aborting the load, and broken links are retained as edges to
/// non-existent concepts.
/// Published collections are read-only, and edits to a document's frontmatter
/// or the root index's extensions are local to the caller.
/// </summary>
public sealed class Bundle
{
    private const string IndexFilename = "index.md";
    private const string LogFilename = "log.md";

    /// <summary>
    /// The comparison used for the §6.2 bundle-root containment check in
    /// <see cref="TryResolveResource"/>. Deliberately
    /// <see cref="StringComparison.Ordinal"/> on EVERY platform. Case-sensitivity
    /// is a runtime property of the specific volume, NOT of the OS: APFS/HFS+ can
    /// be mounted case-sensitive on macOS, and Windows has case-sensitive
    /// directories (per-directory flag, ReFS, WSL) -- so an OS-based heuristic
    /// (e.g. "OrdinalIgnoreCase on Windows/macOS") leaves this security boundary
    /// bypassable on those volumes, exactly as on Linux. Ordinal rejects only a
    /// candidate whose root-prefix differs from <see cref="Root"/> in CASE; since
    /// a legitimate candidate is built from <see cref="Root"/> / <c>concept.Path</c>
    /// (and <see cref="Path.GetFullPath(string)"/> preserves case), that can happen
    /// only via a <c>..</c> climb re-entering a case-variant sibling of the root --
    /// precisely the escape §6.2 must block. Legitimate paths keep Root's exact
    /// case and are unaffected. See <see cref="ReparsePoints.IsWithin"/>'s remarks.
    /// </summary>
    private static readonly StringComparison PathComparison = StringComparison.Ordinal;
    private static readonly BundleKeyValidator LegacyFileSystemKeys = new(
        BundleKeyConstraintSets.ForCurrentOperatingSystem(), BundleKeyPolicy.Native);

    /// <summary>Reserved filenames with defined meaning at any level (§3.1).</summary>
    public static readonly string[] ReservedFilenames = [IndexFilename, LogFilename];

    private readonly Dictionary<ConceptId, int> _index;
    private readonly Dictionary<ConceptId, SnapshotList<ResolvedLink>> _outbound;
    private readonly Dictionary<ConceptId, SnapshotList<ConceptId>> _backlinks;
    private readonly Dictionary<ConceptId, (ReplacementResult Step, bool Malformed)> _replacementPaths = [];
    private readonly Dictionary<ConceptId, ReplacementResult> _replacements = [];
    private readonly bool _allowsLegacyPathFallback;
    private readonly long _metadataEstimate;
    private readonly IReadOnlyList<BundleListing>? _listing;
    private readonly Dictionary<BundleKey, LoadedMarkdown>? _markdown;

    internal readonly record struct SnapshotWrite(BundleKey Key, BundleObjectVersion? Version, string? Text, int ByteCount)
    {
        internal BundleObjectVersion ObjectVersion => new(Version!.Value.Token);
    }

    private sealed record LoadedMarkdown(
        BundleObjectVersion? Version, long Estimate, Concept? Concept = null,
        IReadOnlyList<ConceptLink>? Links = null, NonConceptFile? NonConcept = null, BundleParseError? Problem = null);

    private sealed record Derivation(Bundle Previous, SnapshotWrite Write);

    private readonly EvictableBodyCache? _bodyCache;
    private long _skeletonBytes;
    private int _loadedVersionInvalidated;
    private Action? _onLoadedVersionMismatch;

    private Bundle(
        IBundleProvider provider,
        BundleLoadOptions options,
        BundleKeyValidator validator,
        BundleVersion version,
        (BundleMetadata Metadata, bool AllowsLegacyPathFallback, long Estimate) metadata,
        List<Concept> concepts,
        List<NonConceptFile> nonConceptFiles,
        Dictionary<ConceptId, int> index,
        List<BundleKey> indexKeys,
        List<BundleKey> logKeys,
        List<BundleParseError> parseProblems,
        HashSet<BundleKey> rejectedKeys,
        List<BundleKey> rejectedPrefixes,
        List<BundlePortabilityIssue> portabilityIssues,
        Dictionary<BundleKey, BundleObjectVersion> objectVersions,
        List<IReadOnlyList<ConceptLink>> scannedLinks,
        IReadOnlyList<BundleKey> listedKeys,
        IReadOnlyList<BundleListing>? listing,
        Dictionary<BundleKey, LoadedMarkdown>? markdown,
        long estimatedMemoryBytes,
        Bundle? previous,
        EvictableBodyCache? bodyCache,
        BundleObjectVersion? rootIndexVersion,
        CancellationToken ct)
    {
        Provider = provider;
        Options = options;
        _validator = validator;
        Version = version;
        (Metadata, _allowsLegacyPathFallback, _metadataEstimate) = metadata;
        _listing = listing;
        _markdown = markdown;
        if (listing is not null)
        {
            _surveyProbes = [];
            _surveyReads = [];
        }
        _bodyCache = bodyCache;
        RootIndexVersion = rootIndexVersion;
        Concepts = bodyCache is null ? new SnapshotList<Concept>(concepts) : new EvictableConceptList(concepts);
        NonConceptFiles = new SnapshotList<NonConceptFile>(nonConceptFiles);
        _index = index;
        IndexKeys = new SnapshotList<BundleKey>(indexKeys);
        LogKeys = new SnapshotList<BundleKey>(logKeys);
        ParseProblems = new SnapshotList<BundleParseError>(parseProblems);
#pragma warning disable CS0618 // the display-path projections are kept, obsolete, until their removal (spec §10)
        IndexFiles = new SnapshotList<string>(indexKeys.Select(k => BundleDisplayPath.Compose(provider.Location, k)).ToList());
        LogFiles = new SnapshotList<string>(logKeys.Select(k => BundleDisplayPath.Compose(provider.Location, k)).ToList());
        ParseErrors = new SnapshotList<(string, string)>(parseProblems.Select(p => (DisplayPathOf(provider.Location, p), p.Error)).ToList());
#pragma warning restore CS0618
        RejectedKeys = new ReadOnlySet<BundleKey>(rejectedKeys);
        RejectedPrefixes = new SnapshotList<BundleKey>(rejectedPrefixes);
        _rejectedPrefixFolds = rejectedPrefixes.Select(validator.FoldKeyText).ToHashSet(StringComparer.Ordinal);
        PortabilityIssues = new SnapshotList<BundlePortabilityIssue>(portabilityIssues);
        ObjectVersions = new SnapshotDictionary<BundleKey, BundleObjectVersion>(objectVersions);
        ExecutableResources = new SnapshotDictionary<ConceptId, ExecutableResourceSurvey>(_executableResources);
        (_outbound, _backlinks) = BuildGraph(concepts, index, scannedLinks, listedKeys, this, ct);
        if (previous is not null)
        {
            ShareUnchanged(_outbound, previous._outbound);
            ShareUnchanged(_backlinks, previous._backlinks);
        }

        _skeletonBytes = checked(estimatedMemoryBytes + (options.BodyOptions is null
            ? SnapshotMemory.OfLinks(_outbound.Values.Sum(links => links.Count(link => link.Field is not null)))
            : _outbound.Values.Sum(links => SnapshotMemory.OfCompactGraphLinks(links))));
        if (Options.MemoryCeilingBytes is { } ceiling && _skeletonBytes > ceiling)
        {
            throw Translate(new BundleMemoryCeilingExceededException(ceiling, _skeletonBytes), null);
        }

        if (_bodyCache is not null)
        {
            _bodyCache.Image = this;
            _bodyCache.SetCapacity(BodyCacheCapacity(options, _skeletonBytes));
        }

        BuildReplacements(ct);
    }

    private static void ShareUnchanged<T>(Dictionary<ConceptId, SnapshotList<T>> current, Dictionary<ConceptId, SnapshotList<T>> previous)
    {
        foreach (var (id, items) in current)
        {
            if (previous.TryGetValue(id, out var old) && items.SequenceEqual(old))
            {
                current[id] = old;
            }
        }
    }

    /// <summary>
    /// The display path of a load problem (spec §8): the key's path when the name is a key,
    /// otherwise the raw name as listed, unquoted, with <c>/</c> turned into the OS separator —
    /// the same <c>Path.Combine(root, …)</c> string the loader printed before the provider
    /// seam, whatever the reason the name was rejected. Escaping, when an output needs it,
    /// is that output's own (the JSON writer, the site's HTML encoding), never a second layer here.
    /// </summary>
    private static string DisplayPathOf(string location, BundleParseError problem)
    {
        if ((problem.Key ?? (BundleKey.TryParse(problem.RawName, out var parsed, out _) ? parsed : null)) is { } key)
        {
            return BundleDisplayPath.Compose(location, key);
        }

        return System.IO.Path.Combine(location, problem.RawName.Replace('/', System.IO.Path.DirectorySeparatorChar));
    }

    /// <summary>
    /// The display path of one of this bundle's <see cref="ParseProblems"/> (spec §8): the
    /// <see cref="Location"/>, then the key's segments joined by the OS separator when the name
    /// is a key, else the raw name as listed with <c>/</c> turned into the OS separator — the
    /// same string the loader printed for an unparseable file before the provider seam. The one
    /// text every output (the CLI, its JSON, the viewer's index page) prints for a problem; it
    /// escapes nothing, that is each output's own job.
    /// </summary>
    /// <param name="problem">One of <see cref="ParseProblems"/> (or any problem to display under this bundle's location).</param>
    public string DisplayPath(BundleParseError problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return DisplayPathOf(Location, problem);
    }

    /// <summary>
    /// Loads a bundle from a directory tree through the default
    /// <see cref="FileSystemBundleProvider"/> (spec §8).
    ///
    /// Throws for a non-directory root, an I/O failure, a
    /// global bound exceeded (<see cref="BundleLimits.Default"/>: entries, depth) and a refusal
    /// by the provider's STRICT guards — a directory under the root whose link status cannot be
    /// inspected aborts the load before it is listed. A symlink or junction under the root is
    /// skipped, never followed. Per-file problems — a rejected name, an oversized or
    /// unparseable concept — are recorded in <see cref="ParseProblems"/>.
    /// </summary>
    /// <exception cref="BundleLoadException"><paramref name="root"/> does not exist or is not a directory, an I/O error occurred, a global bound was exceeded, or the provider refused an access.</exception>
    public static Bundle Load(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new BundleLoadException($"bundle root is not a directory: {root}");
        }

        return Load(new FileSystemBundleProvider(root), null);
    }

    /// <summary>
    /// Loads a bundle through <paramref name="provider"/> (spec §1, §2, §6): consumes the
    /// listing under the core's own entry, depth and key-length bounds, validates the names
    /// as a tree under <paramref name="options"/>' policy, reads every <c>.md</c> object within
    /// the byte bound, parses the concepts and builds the link graph. Permissive by design: a
    /// rejected name, an oversized or unparseable concept goes to <see cref="ParseProblems"/>;
    /// only a provider failure or a global bound (entries, depth) throws.
    /// </summary>
    /// <param name="provider">Where the bundle is read.</param>
    /// <param name="options">The key policy, extra validators and bounds, or <see langword="null"/> for <see cref="BundleLoadOptions.Default"/>.</param>
    /// <param name="ct">Cancels the load: it ends with an <see cref="OperationCanceledException"/>, never a <see cref="BundleLoadException"/>.</param>
    /// <exception cref="BundleLoadException">The provider failed, refused the access, or a global bound was exceeded. The raw cause is the inner exception.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/> specifies an unknown body storage mode.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> specifies incompatible body storage settings.</exception>
    public static ValueTask<Bundle> LoadAsync(IBundleProvider provider, BundleLoadOptions? options = null, CancellationToken ct = default) =>
        LoadAsync(provider, options, ct, retainWriteState: false);

    internal static ValueTask<Bundle> LoadAsync(IBundleProvider provider, BundleLoadOptions? options, CancellationToken ct, bool retainWriteState)
    {
        ArgumentNullException.ThrowIfNull(provider);
        options ??= BundleLoadOptions.Default;
        options.ValidateBodyOptions();
        return LoadCoreAsync(provider, options, ct, options.Limits.MaxConcurrentRequests, retainWriteState);
    }

    /// <summary>
    /// The load, reading the concepts with at most <paramref name="readDegree"/> reads in flight (the
    /// asynchronous spelling uses <see cref="BundleLimits.MaxConcurrentRequests"/>; the synchronous one,
    /// 1: its path is the sequential one, so what the CLI prints never depends on a scheduler).
    /// Whatever the degree, the outcome is the same: concepts in key order, and a failure
    /// that ends the load names the failing key of the smallest rank.
    /// </summary>
    private static async ValueTask<Bundle> LoadCoreAsync(IBundleProvider provider, BundleLoadOptions? options, CancellationToken ct, int readDegree, bool retainWriteState = false)
    {
        options ??= BundleLoadOptions.Default;
        var compact = options.BodyOptions is not null;
        if (options.ExtraKeyValidators is { } validators)
        {
            options = options with { ExtraKeyValidators = new SnapshotList<Func<BundleKey, string?>>(validators.ToArray()) };
        }

        var limits = options.Limits;
        // One provider scope for the whole load: a provider that supports it lists each
        // directory once for the listing, the version and every read, and keeps nothing past
        // this call (FileSystemBundleProvider's BeginScope says what is and is not reused).
        using var scope = ProviderScopes.Begin(provider);

        // The token is read BEFORE the listing (spec of 2026-11-16 §4.7 a): a change between the two
        // then gives an image newer than its token, which the next comparison reloads; the opposite
        // order gave an image older than its token, believed fresh until the storage changed again.
        BundleVersion version;
        try
        {
            version = await provider.GetVersionAsync(limits, ct).ConfigureAwait(false);
        }
        catch (BundleProviderException e)
        {
            throw Translate(e, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BundleLoadException($"I/O error while reading the bundle version ({e.GetType().Name})", e);
        }

        List<string> treeInput;
        List<string> overLength;
        var ceiling = options.MemoryCeilingBytes;
        var declaredLengths = ceiling is null || compact ? null : new Dictionary<string, long>(StringComparer.Ordinal);
        var listing = retainWriteState ? new List<BundleListing>() : null;
        try
        {
            (treeInput, overLength) = await ListNamesAsync(provider, limits, ct, declaredLengths: declaredLengths, listingFacts: listing).ConfigureAwait(false);
        }
        catch (BundleProviderException e)
        {
            throw Translate(e, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BundleLoadException($"I/O error while listing the bundle ({e.GetType().Name})", e);
        }

        if (listing is not null && (version.Token is null || !listing.All(HasListingEvidence)))
        {
            listing = null;
        }

        return (await BuildSnapshotAsync(provider, options, version, treeInput, overLength, listing, declaredLengths, readDegree, null, ct).ConfigureAwait(false))!;
    }

    /// <summary>Whether this image retained enough listing evidence to attempt a derivation.</summary>
    internal bool CanDeriveAfterWrite => _listing is not null;

    /// <summary>Verifies the storage evidence and rebuilds the snapshot from the committed text and retained object state.</summary>
    internal async ValueTask<Bundle?> DeriveAfterWriteAsync(SnapshotWrite write, CancellationToken ct)
    {
        if (_listing is null)
        {
            return null;
        }

        // The verification listing must be fresh even on providers that memoize walks within a scope.
        var version = await Provider.GetVersionAsync(Options.Limits, ct).ConfigureAwait(false);
        var listing = new List<BundleListing>();
        var (treeInput, overLength) = await ListNamesAsync(Provider, Options.Limits, ct, listingFacts: listing).ConfigureAwait(false);
        if (version.Token is null || !ListingMatchesWrite(listing, write))
        {
            return null;
        }

        return await BuildSnapshotAsync(Provider, Options, version, treeInput, overLength, listing, null, 1, new Derivation(this, write), ct).ConfigureAwait(false);
    }

    private bool ListingMatchesWrite(List<BundleListing> fresh, SnapshotWrite write)
    {
        var name = write.Key.ToString();
        var old = _listing!.ToDictionary(entry => entry.RawName, StringComparer.Ordinal);
        var existed = old.Remove(name);
        var found = false;
        foreach (var entry in fresh)
        {
            if (!HasListingEvidence(entry))
            {
                return false;
            }

            if (entry.RawName == name)
            {
                if (found || write.Text is null || write.Version is not { Token: not null }
                    || entry.Length != write.ByteCount || (entry.Version is { } listed && listed != write.Version)
                    || (entry.ModifiedTicks is not null && entry.ModifiedTicks != write.Version.Value.CommittedModifiedTicks))
                {
                    return false;
                }

                found = true;
            }
            else if (!old.Remove(entry.RawName, out var previous) || entry != previous || entry.ModifiedTicks != previous.ModifiedTicks)
            {
                return false;
            }
        }

        return old.Count == 0 && (write.Text is null ? existed && !found : found);
    }

    // A name and length alone can miss a change that the bundle token already includes.
    private static bool HasListingEvidence(BundleListing entry) =>
        entry.Version is { Token: not null } || entry.ModifiedTicks is not null;

    private static async ValueTask<Bundle?> BuildSnapshotAsync(
        IBundleProvider provider, BundleLoadOptions options, BundleVersion version,
        List<string> treeInput, List<string> overLength, List<BundleListing>? listing,
        Dictionary<string, long>? declaredLengths, int readDegree, Derivation? derivation, CancellationToken ct)
    {
        var compact = options.BodyOptions is not null;
        var bodyCache = options.BodyOptions?.Storage == BundleBodyStorageMode.Evictable
            ? new EvictableBodyCache(options.Limits.MaxConcurrentRequests)
            : null;
        var limits = options.Limits;
        var ceiling = options.MemoryCeilingBytes;
        var validator = new BundleKeyValidator(provider.NativeConstraints, options.KeyPolicy, options.ExtraKeyValidators);
        var parseProblems = new List<BundleParseError>();
        var rejectedKeys = new HashSet<BundleKey>();
        foreach (var raw in overLength)
        {
            BundleKey.TryParse(raw, out var longKey, out _);
            if (longKey is not null)
            {
                rejectedKeys.Add(longKey);
            }

            if (MarkdownPaths.HasMarkdownExtension(raw))
            {
                parseProblems.Add(new BundleParseError(raw, longKey, $"key is longer than the {KeyByteBound(provider, limits)}-byte bound"));
            }
        }

        var tree = validator.ValidateTree(treeInput, overLength);
        foreach (var rejection in tree.Rejected)
        {
            if (BundleKey.TryParse(rejection.RawName, out var rejectedKey, out _))
            {
                rejectedKeys.Add(rejectedKey);
            }

            // Only a .md name is diagnosed (spec §2, enumeration scope); other names were never examined.
            if (MarkdownPaths.HasMarkdownExtension(rejection.RawName))
            {
                parseProblems.Add(new BundleParseError(rejection.RawName, null, rejection.Reason));
            }
        }

        var mdKeys = tree.Accepted.Where(k => k.IsMarkdown).ToList();
        mdKeys.Sort((a, b) => PathOrdering.CompareComponentWise(a.ToString(), b.ToString()));
        var portabilityIssues = FindPortabilityIssues(provider, options, treeInput, overLength, mdKeys);

        var conceptKeys = mdKeys.Where(k => k.Name is not (IndexFilename or LogFilename)).ToList();
        var listingEstimate = listing is null ? 0 : SnapshotMemory.OfListing(listing, conceptKeys.Count);

        // The memory ceiling (#151), first from the sizes the listing declared: their estimate is what the
        // reads would add up to at least, so a bundle already over the ceiling is refused before any read.
        if (ceiling is { } before && declaredLengths is not null)
        {
            var declared = listingEstimate;
            foreach (var key in conceptKeys)
            {
                // An object over the byte bound is skipped by the reads as a parse problem and never enters the
                // estimate, so it is not charged here either: the preflight stays a lower bound of what the load adds.
                if (declaredLengths.TryGetValue(key.ToString(), out var length) && length <= limits.MaxObjectBytes)
                {
                    declared += SnapshotMemory.OfObject(length) + SnapshotMemory.OfName(key, provider.Location);
                }
            }

            if (declared > before)
            {
                throw Translate(new BundleMemoryCeilingExceededException(before, declared), null);
            }
        }

        var concepts = new List<Concept>();
        var nonConceptFiles = new List<NonConceptFile>();
        var indexKeys = new List<BundleKey>();
        var logKeys = new List<BundleKey>();
        var objectVersions = new Dictionary<BundleKey, BundleObjectVersion>();
        var markdown = listing is null ? null : new Dictionary<BundleKey, LoadedMarkdown>();
        var chunk = derivation is null ? new byte[ReadChunkBytes] : []; // derivation never opens an object

        // Without a ceiling every concept is read ahead, up to the degree. With one, the reads go a window of `readDegree`
        // keys at a time, each window started when the loop reaches its first key: a concept's links, alias copies and
        // expanded tags, which count toward the ceiling, are known only once it is parsed, so reading everything first
        // would download a bundle the first concepts already refuse. A window is still read in parallel, and the loop still
        // meets the keys in order.
        var prefetched = ceiling is null && !compact && derivation is null
            ? await PrefetchConceptsAsync(provider, conceptKeys, limits, readDegree, null, ct).ConfigureAwait(false)
            : new Dictionary<BundleKey, PrefetchedRead>();
        var conceptRank = 0;
        var estimate = compact ? SnapshotMemory.OfCompactLoadSkeleton(
            mdKeys.Where(key => key.Name is IndexFilename or LogFilename), parseProblems, rejectedKeys,
            tree.RejectedPrefixes, portabilityIssues, provider.Location) : listingEstimate;
        if (bodyCache is not null)
        {
            estimate = checked(estimate + SnapshotMemory.EvictableCacheBytes);
        }

        if (compact)
        {
            CheckMemoryCeiling(ceiling, estimate);
            bodyCache?.SetCapacity(BodyCacheCapacity(options, estimate));
        }

        var scannedLinks = new List<IReadOnlyList<ConceptLink>>();

        foreach (var key in mdKeys)
        {
            ct.ThrowIfCancellationRequested();
            switch (key.Name)
            {
                case IndexFilename:
                    indexKeys.Add(key);
                    break;
                case LogFilename:
                    logKeys.Add(key);
                    break;
                default:
                    {
                        if ((compact || ceiling is not null) && readDegree > 1 && !prefetched.ContainsKey(key))
                        {
                            // Compact accounts for retained objects after parsing, never for these read buffers.
                            var window = await PrefetchConceptsAsync(provider, conceptKeys.GetRange(conceptRank, Math.Min(readDegree, conceptKeys.Count - conceptRank)), limits, readDegree, compact ? null : ceiling - estimate, ct).ConfigureAwait(false);
                            foreach (var (windowKey, windowRead) in window)
                            {
                                prefetched[windowKey] = windowRead;
                            }
                        }

                        conceptRank++;
                        LoadedMarkdown loaded;
                        if (derivation is null)
                        {
                            loaded = await ReadMarkdownAsync(provider, key, options, chunk, prefetched, estimate, bodyCache, ct).ConfigureAwait(false);
                        }
                        else if (derivation.Write.Key.Equals(key))
                        {
                            if (derivation.Write.Text is not { } text || derivation.Write.ByteCount > limits.MaxObjectBytes)
                            {
                                return null;
                            }

                            loaded = ParseMarkdown(provider, key, text, derivation.Write.ObjectVersion, options, estimate, bodyCache: null);
                        }
                        else if (!derivation.Previous._markdown!.TryGetValue(key, out loaded!))
                        {
                            return null; // a previously rejected key is now admitted and would need a read
                        }

                        markdown?.Add(key, loaded);
                        estimate += loaded.Estimate;
                        if (markdown is not null && loaded.Links is { } retained)
                        {
                            estimate += SnapshotMemory.OfScannedLinks(retained);
                        }

                        if (loaded.Version is { } objectVersion)
                        {
                            objectVersions.Add(key, objectVersion);
                        }

                        if (loaded.Concept is { } concept)
                        {
                            concepts.Add(concept);
                            scannedLinks.Add(loaded.Links!);
                        }

                        if (loaded.NonConcept is { } nonConcept)
                        {
                            nonConceptFiles.Add(nonConcept);
                        }

                        if (loaded.Problem is { } problem)
                        {
                            if (compact)
                            {
                                estimate += SnapshotMemory.OfParseProblem(problem, provider.Location);
                            }

                            parseProblems.Add(problem);
                        }

                        CheckMemoryCeiling(ceiling, estimate);
                        bodyCache?.SetCapacity(BodyCacheCapacity(options, estimate));
                        break;
                    }
            }
        }

        var index = new Dictionary<ConceptId, int>();
        for (var i = 0; i < concepts.Count; i++)
        {
            index[concepts[i].Id] = i;
        }

        var rootIndex = BundleKey.Parse(IndexFilename);
        (BundleMetadata Metadata, bool AllowsLegacyPathFallback, long Estimate, BundleObjectVersion? Version) metadata;
        if (derivation is null)
        {
            metadata = await ReadMetadataAsync(provider, limits, indexKeys, chunk, ct).ConfigureAwait(false);
        }
        else if (!indexKeys.Contains(rootIndex))
        {
            metadata = (new BundleMetadata(), true, 0, null);
        }
        else if (derivation.Write.Key.Equals(rootIndex))
        {
            if (derivation.Write.Text is not { } text || derivation.Write.ByteCount > limits.MaxObjectBytes)
            {
                return null;
            }

            metadata = ParseMetadata(text, null);
        }
        else if (derivation.Previous.IndexKeys.Contains(rootIndex))
        {
            var old = derivation.Previous;
            metadata = (old.Metadata, old._allowsLegacyPathFallback, old._metadataEstimate, null);
        }
        else
        {
            return null;
        }

        estimate += metadata.Estimate;
        if (bodyCache is not null)
        {
            estimate += SnapshotMemory.OfVersionToken(metadata.Version);
        }

        CheckMemoryCeiling(ceiling, estimate);

        // One path order for every problem, whatever stage found it (a bound, the tree
        // validation, the read, the parse): the order the loader before the seam reported its
        // errors in — every `.md` path sorted component-wise, `/` and `\` both separating —
        // so a rejected name sits among the others instead of ahead of them. Stable: two
        // names that compare equal (`a\b.md` and `a/b.md`) keep the order they were found in.
        parseProblems = [.. parseProblems.OrderBy(p => p.RawName, Comparer<string>.Create(PathOrdering.CompareComponentWise))];

        var bundle = new Bundle(provider, options, validator, version, (metadata.Metadata, metadata.AllowsLegacyPathFallback, metadata.Estimate), concepts, nonConceptFiles, index, indexKeys, logKeys, parseProblems, rejectedKeys, tree.RejectedPrefixes.ToList(), portabilityIssues, objectVersions, scannedLinks, tree.Accepted, listing, markdown, estimate, derivation?.Previous, bodyCache, bodyCache is null ? null : metadata.Version, ct);

        // The executable resources of every §10 concept are read and hashed now (spec §5.1),
        // inside the load's scope, so that an execution can later be pinned to the version
        // this image was loaded with. A resource's own problem is a state, never a load failure.
        await bundle.SurveyExecutableResourcesAsync(chunk, derivation, ct).ConfigureAwait(false);
        if (bundle._surveyProbes is not null && bundle._surveyReads is not null)
        {
            bundle._skeletonBytes += SnapshotMemory.OfExecutableSurvey(bundle._surveyProbes.Count, bundle._surveyReads.Count);
        }
        CheckMemoryCeiling(ceiling, bundle._skeletonBytes);
        return bundle;
    }

    private static long BodyCacheCapacity(BundleLoadOptions options, long skeleton)
    {
        var residual = options.MemoryCeilingBytes!.Value - skeleton;
        return Math.Min(residual, options.BodyOptions!.MaxCacheBytes ?? residual);
    }

    private static void CheckMemoryCeiling(long? ceiling, long estimate)
    {
        if (ceiling is { } limit && estimate > limit)
        {
            throw Translate(new BundleMemoryCeilingExceededException(limit, estimate), null);
        }
    }

    private static async ValueTask<LoadedMarkdown> ReadMarkdownAsync(
        IBundleProvider provider, BundleKey key, BundleLoadOptions options, byte[] chunk,
        Dictionary<BundleKey, PrefetchedRead> prefetched, long estimate, EvictableBodyCache? bodyCache, CancellationToken ct)
    {
        try
        {
            (string Text, BundleObjectVersion Version) read;
            if (prefetched.TryGetValue(key, out var ahead))
            {
                if (options.BodyOptions is not null)
                {
                    prefetched.Remove(key);
                }

                ahead.Failure?.Throw(); // the lowest-ranked failure is observed first
                read = (ahead.Text!, ahead.Version);
            }
            else
            {
                read = await ReadTextAtAsync(provider, key, options.Limits, chunk, null, ct, classifyMarkdownEncoding: true).ConfigureAwait(false);
            }

            return ParseMarkdown(provider, key, read.Text, read.Version, options, estimate, bodyCache);
        }
        catch (BundleObjectTooLargeException e)
        {
            return new(null, 0, Problem: new BundleParseError(key.ToString(), key, e.Message));
        }
        catch (BundleProviderException e)
        {
            throw Translate(e, key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BundleLoadException($"I/O error reading '{key}' ({e.GetType().Name})", e);
        }
        catch (MarkdownEncodingException e)
        {
            // OKF v0.3 §4 and §11.1: an opened frontmatter block must parse.
            var problem = e.HasOpeningFence
                ? new BundleParseError(key.ToString(), key, "file is not valid UTF-8") { Code = DiagnosticCode.NotUtf8 }
                : null;
            var bytes = SnapshotMemory.OfObject(options.BodyOptions is null ? e.ByteCount : 0) + SnapshotMemory.OfName(key, provider.Location)
                + SnapshotMemory.OfNonConceptFiles(1);
            if (bodyCache is not null)
            {
                bytes = checked(bytes + SnapshotMemory.OfExtraVersionToken(e.Version));
            }

            return new(e.Version, bytes, NonConcept: new NonConceptFile(key, NonConceptReason.NotUtf8), Problem: problem);
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new BundleLoadException("I/O error: stream did not contain valid UTF-8");
        }
    }

    private static LoadedMarkdown ParseMarkdown(
        IBundleProvider provider, BundleKey key, string text, BundleObjectVersion version,
        BundleLoadOptions options, long estimate, EvictableBodyCache? bodyCache)
    {
        var compact = options.BodyOptions is not null;
        var bytes = (compact ? SnapshotMemory.PerObjectBytes : SnapshotMemory.OfText(text))
            + SnapshotMemory.OfName(key, provider.Location);
        if (bodyCache is not null)
        {
            bytes = checked(bytes + SnapshotMemory.OfExtraVersionToken(version));
        }

        CheckMemoryCeiling(options.MemoryCeilingBytes, estimate + bytes);
        try
        {
            var document = OkfDocument.Parse(text);
            // OKF v0.3 §3.2: classify membership before building the id.
            if (!document.HasConformantType)
            {
                return new(version, bytes + SnapshotMemory.OfNonConceptFiles(1),
                    NonConcept: new NonConceptFile(key, document.HasFrontmatterBlock ? NonConceptReason.NoType : NonConceptReason.NoFrontmatter)
                    {
                        DisplacedFenceCause = document.DisplacedFirstLineFenceCause(),
                        FenceHasTrailingBlanks = document.FirstLineIsFenceWithTrailingBlanks(),
                    });
            }

            var id = ConceptId.FromKey(key);
            var links = document.Links();
            bytes = checked(bytes + (compact ? SnapshotMemory.OfCompactScannedLinks(links) : SnapshotMemory.OfLinks(links.Count))
                + SnapshotMemory.OfFrontmatter(document));
            if (bodyCache is not null)
            {
                var slot = document.EvictableBody(bodyCache, key, version, out var body);
                bytes = checked(bytes + SnapshotMemory.OfEvictableDocument(document, slot));
                CheckMemoryCeiling(options.MemoryCeilingBytes, estimate + bytes);
                bodyCache.SetCapacity(BodyCacheCapacity(options, estimate + bytes));
                bodyCache.Initialize(slot, body);
            }
            else if (compact)
            {
                document.CompactBody();
                bytes = checked(bytes + SnapshotMemory.OfCompactDocument(document));
            }

            document.SealForSnapshot();
            var concept = new Concept(id, BundleDisplayPath.Compose(provider.Location, key), document) { Key = key };
            return new(version, bytes, concept, links);
        }
        catch (Exception e) when (e is DocumentParseException or ConceptIdException)
        {
            return new(version, bytes, Problem: new BundleParseError(key.ToString(), key, e.Message));
        }
    }

    /// <summary>
    /// The synchronous load over a provider: <see cref="LoadAsync(IBundleProvider, BundleLoadOptions?, CancellationToken)"/> through the non-blocking
    /// bridge (#152), for the code that has not become asynchronous. It never waits: a load that
    /// is still pending when it returns is cancelled and abandoned, and the call throws
    /// <see cref="InvalidOperationException"/> naming the async overload. Not public API: a host
    /// loads through <see cref="LoadAsync(IBundleProvider, BundleLoadOptions?, CancellationToken)"/>, or <see cref="Load(string)"/> for a directory.
    /// </summary>
    internal static Bundle Load(IBundleProvider provider, BundleLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        options?.ValidateBodyOptions();
        return SyncBridge.RunCancellable(ct => LoadCoreAsync(provider, options, ct, readDegree: 1));
    }

    /// <summary>What reading one concept object gave: its text and version, or the failure the loop will meet at its rank.</summary>
    private readonly record struct PrefetchedRead(string? Text, BundleObjectVersion Version, ExceptionDispatchInfo? Failure);

    /// <summary>
    /// Reads the concept objects with at most <paramref name="degree"/> reads in flight, each into the
    /// slot of its own key (#152). Empty — the loop reads inline, as the synchronous load always did —
    /// when the degree is 1 or there is nothing to overlap. Reads START in key order and none is
    /// started once a lower-ranked one has failed with a failure that ends the load, so the loop, which
    /// meets the slots in key order, finds the smallest rank first: the error text never depends on
    /// which read finished first. A per-object failure that is only a parse problem (an object over the
    /// byte bound), or a Markdown encoding failure, does not stop the starting. A cancellation of
    /// the caller's token propagates once every started read has ended.
    /// </summary>
    private static async ValueTask<Dictionary<BundleKey, PrefetchedRead>> PrefetchConceptsAsync(IBundleProvider provider, List<BundleKey> keys, BundleLimits limits, int degree, long? ceiling, CancellationToken ct)
    {
        var outcomes = new Dictionary<BundleKey, PrefetchedRead>();
        if (degree <= 1 || keys.Count <= 1)
        {
            return outcomes;
        }

        using var slots = new SemaphoreSlim(Math.Min(degree, keys.Count));
        var lowestFailed = int.MaxValue;
        var readEstimate = 0L; // the memory estimate (#151) of the reads that have ended
        var started = new List<(BundleKey Key, Task<PrefetchedRead> Read)>(keys.Count);
        ExceptionDispatchInfo? cancelled = null;
        try
        {
            for (var rank = 0; rank < keys.Count; rank++)
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);

                // No read starts once a lower rank has failed, nor once the reads that ended are over the memory
                // ceiling: reads start in key order, so what was started is a prefix whose estimate is already over,
                // and the loop, summing the same reads in key order, refuses inside it.
                if (Volatile.Read(ref lowestFailed) < rank || (ceiling is { } over && Interlocked.Read(ref readEstimate) > over))
                {
                    slots.Release();
                    break;
                }

                started.Add((keys[rank], ReadOneAsync(keys[rank], rank)));
            }
        }
        catch (OperationCanceledException e) when (ct.IsCancellationRequested)
        {
            cancelled = ExceptionDispatchInfo.Capture(e);
        }

        // Every started read ends before this method returns or throws: the provider scope and the
        // semaphore outlive them, and the caller never sees the load come back while the host's reads still run.
        foreach (var (key, read) in started)
        {
            try
            {
                outcomes[key] = await read.ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (ct.IsCancellationRequested)
            {
                cancelled ??= ExceptionDispatchInfo.Capture(e);
            }
        }

        cancelled?.Throw();
        return outcomes;

        async Task<PrefetchedRead> ReadOneAsync(BundleKey key, int rank)
        {
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(ReadChunkBytes);
            try
            {
                var read = await ReadTextAtAsync(provider, key, limits, buffer, null, ct, classifyMarkdownEncoding: true).ConfigureAwait(false);
                if (ceiling is not null)
                {
                    Interlocked.Add(ref readEstimate, SnapshotMemory.OfText(read.Text) + SnapshotMemory.OfName(key, provider.Location));
                }

                return new PrefetchedRead(read.Text, read.Version, null);
            }
            catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
            {
                if (e is MarkdownEncodingException encoding && ceiling is not null)
                {
                    Interlocked.Add(ref readEstimate, SnapshotMemory.OfObject(encoding.ByteCount) + SnapshotMemory.OfName(key, provider.Location));
                }

                if (e is not (BundleObjectTooLargeException or MarkdownEncodingException))
                {
                    int seen;
                    while (rank < (seen = Volatile.Read(ref lowestFailed)) && Interlocked.CompareExchange(ref lowestFailed, rank, seen) != seen)
                    {
                    }
                }

                return new PrefetchedRead(null, default, ExceptionDispatchInfo.Capture(e));
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                slots.Release();
            }
        }
    }

    /// <summary>
    /// Surveys the <c>computation</c> file and the <c>attester.resource</c> of every Attested
    /// Computation concept (spec §5.1): each is resolved like any §6.2 value
    /// (<see cref="TryResolveResourceKey"/>) and, when it resolves, read through the one bounded
    /// reader so that its version is known. The rule is local: a missing, unreadable, oversized
    /// or refused resource is a state of that resource; a global failure (a bound of spec §6, a
    /// provider refusal that is not the resource's own path) still fails the load, as it would
    /// without the survey (spec §5.1, revision 6).
    /// </summary>
    private async ValueTask SurveyExecutableResourcesAsync(byte[] chunk, Derivation? derivation, CancellationToken ct)
    {
        // One read per KEY per load (design decision 17): N concepts sharing one file cost one read.
        var reads = _surveyReads ?? [];
        foreach (var concept in Concepts)
        {
            ct.ThrowIfCancellationRequested();
            var frontmatter = concept.Document.StoredFrontmatter;
            if (!frontmatter.IsAttestedComputation)
            {
                continue;
            }

            var contract = frontmatter.ComputationContract;
            var survey = new ExecutableResourceSurvey(
                await SurveyResourceAsync(concept, "computation", contract.ComputationPath, chunk, reads, derivation, ct).ConfigureAwait(false),
                await SurveyResourceAsync(concept, "attester.resource", contract.Attester?.Resource, chunk, reads, derivation, ct).ConfigureAwait(false));
            if (_bodyCache is not null)
            {
                _skeletonBytes = checked(_skeletonBytes + SnapshotMemory.OfExecutableSurvey(survey));
                if (_skeletonBytes > Options.MemoryCeilingBytes!.Value)
                {
                    throw Translate(new BundleMemoryCeilingExceededException(Options.MemoryCeilingBytes.Value, _skeletonBytes), null);
                }

                _bodyCache.SetCapacity(BodyCacheCapacity(Options, _skeletonBytes));
            }

            _executableResources[concept.Id] = survey;
        }
    }

    private async ValueTask<ExecutableResource> SurveyResourceAsync(Concept concept, string field, string? rawPath, byte[] chunk,
        Dictionary<BundleKey, (ExecutableResourceState State, BundleObjectVersion? Version)> reads, Derivation? derivation, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(rawPath))
        {
            return new ExecutableResource(field, null, ExecutableResourceState.Undeclared, null, null);
        }

        var (path, status) = await ResolveResourceAsync(concept, rawPath, ProbeAsync, ct, _declaredComputationKeys).ConfigureAwait(false);
        var key = path.Key;
        switch (status)
        {
            case ResourceResolutionStatus.Url:
                return new ExecutableResource(field, rawPath, ExecutableResourceState.Url, null, null);
            case ResourceResolutionStatus.Unsafe:
                return new ExecutableResource(field, rawPath, ExecutableResourceState.Unsafe, null, null);
            case ResourceResolutionStatus.Missing:
                return new ExecutableResource(field, rawPath, ExecutableResourceState.Missing, null, null);
        }

        if (!reads.TryGetValue(key!, out var result))
        {
            if (derivation is null)
            {
                result = await ReadForSurveyAsync(key!, chunk, ct).ConfigureAwait(false);
            }
            else if (derivation.Write.Key.Equals(key))
            {
                if (!derivation.Previous._surveyReads!.TryGetValue(key!, out var previous) || previous.State != ExecutableResourceState.Pinned)
                {
                    throw new InvalidOperationException("The written executable resource needs a fresh read.");
                }

                result = derivation.Write.ByteCount > Options.Limits.MaxObjectBytes
                    ? (ExecutableResourceState.TooLarge, null)
                    : (ExecutableResourceState.Pinned, derivation.Write.ObjectVersion);
            }
            else if (!derivation.Previous._surveyReads!.TryGetValue(key!, out result))
            {
                throw new InvalidOperationException("The executable resource needs a fresh read.");
            }

            reads.Add(key!, result);
        }

        return new ExecutableResource(field, rawPath, result.State, key, result.Version);

        async ValueTask<ResourceResolutionStatus> ProbeAsync(BundleKey candidate, CancellationToken token)
        {
            if (!IsKeyAllowed(candidate, out _))
            {
                return ResourceResolutionStatus.Unsafe;
            }

            if (derivation is null)
            {
                var current = await ProbeAllowedResourceKeyAsync(candidate, token).ConfigureAwait(false);
                if (_surveyProbes is not null)
                {
                    _surveyProbes[candidate] = current;
                }
                return current;
            }

            ResourceResolutionStatus known;
            var writtenKey = derivation.Write.Key;
            if (writtenKey.Equals(candidate))
            {
                known = derivation.Write.Text is null ? ResourceResolutionStatus.Missing : ResourceResolutionStatus.Resolved;
            }
            else
            {
                // A file/directory transition can affect a probe even when the candidate was not written.
                var folded = _validator.FoldKeyText(candidate);
                var written = _validator.FoldKeyText(writtenKey);
                if (folded == written || folded.StartsWith(written + "/", StringComparison.Ordinal)
                    || written.StartsWith(folded + "/", StringComparison.Ordinal)
                    || !derivation.Previous._surveyProbes!.TryGetValue(candidate, out known))
                {
                    throw new InvalidOperationException("The executable resource needs a fresh probe.");
                }
            }

            _surveyProbes![candidate] = known;
            return known;
        }
    }

    private async ValueTask<(ExecutableResourceState State, BundleObjectVersion? Version)> ReadForSurveyAsync(BundleKey key, byte[] chunk, CancellationToken ct)
    {
        try
        {
            var read = await ReadTextAtAsync(Provider, key, Options.Limits, chunk, null, ct).ConfigureAwait(false);
            return (ExecutableResourceState.Pinned, read.Version);
        }
        catch (BundleObjectTooLargeException)
        {
            return (ExecutableResourceState.TooLarge, null);
        }
        catch (BundleObjectNotFoundException)
        {
            return (ExecutableResourceState.Missing, null);
        }
        catch (BundleAccessRefusedException)
        {
            return (ExecutableResourceState.Unsafe, null);
        }
        catch (BundleProviderException e)
        {
            throw Translate(e, key); // a bound or a global refusal: the load fails, as without the survey
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            // Every raw I/O failure stays the resource's state here, StorageFailure's codes
            // included (#247): a code such as EIO can be one bad file, and one entry must
            // never make the whole bundle unloadable. Only post-load reads classify them.
            return (ExecutableResourceState.Unreadable, null);
        }
    }

    /// <summary>
    /// The second, portability pass of a load under a policy other than
    /// <see cref="BundleKeyPolicy.Strict"/> (spec §2, layer 3): the same raw names — the
    /// unadmitted ones included — through a <see cref="BundleKeyPolicy.Strict"/> validator with
    /// the same provider constraints and extra validators. Every accepted <c>.md</c> key in
    /// <paramref name="acceptedMarkdown"/> that it refuses, by <see cref="BundleKeyValidator.CheckKey"/>
    /// or by a tree rejection, gives one issue with its reason, in the order of
    /// <paramref name="acceptedMarkdown"/>. One more linear tree validation over names already
    /// in memory: no provider I/O. Empty under <see cref="BundleKeyPolicy.Strict"/>.
    /// </summary>
    private static List<BundlePortabilityIssue> FindPortabilityIssues(IBundleProvider provider, BundleLoadOptions options, List<string> treeInput, List<string> overLength, List<BundleKey> acceptedMarkdown)
    {
        var issues = new List<BundlePortabilityIssue>();
        if (options.KeyPolicy == BundleKeyPolicy.Strict || acceptedMarkdown.Count == 0)
        {
            return issues;
        }

        var strict = new BundleKeyValidator(provider.NativeConstraints, BundleKeyPolicy.Strict, options.ExtraKeyValidators);
        var reasons = new Dictionary<BundleKey, string>();
        foreach (var rejection in strict.ValidateTree(treeInput, overLength).Rejected)
        {
            if (BundleKey.TryParse(rejection.RawName, out var key, out _))
            {
                reasons.TryAdd(key, rejection.Reason);
            }
        }

        foreach (var key in acceptedMarkdown)
        {
            if (reasons.TryGetValue(key, out var reason))
            {
                issues.Add(new BundlePortabilityIssue(key, reason));
            }
        }

        return issues;
    }

    /// <summary>
    /// Builds the public message of a provider failure from the exception's type and fields
    /// only (spec §7): a provider may have put storage internals in its message, which stays
    /// on the inner exception for the host's log.
    /// </summary>
    private static BundleLoadException Translate(BundleProviderException e, BundleKey? key) => e switch
    {
        BundleLimitExceededException l => new BundleLoadException($"the bundle exceeds the {BundleLimitExceededException.Describe(l.Bound)} bound ({l.Limit})", e),
        BundleAccessRefusedException r => new BundleLoadException(
            (r.Key ?? key) is { } k ? $"access to '{k}' was refused by the provider" : "access to the bundle was refused by its provider", e),
        BundleObjectNotFoundException n => new BundleLoadException($"no object under '{n.Key}'", e),
        BundleVersionMismatchException m => new BundleLoadException($"'{m.Key}' changed while it was being read", e),
        BundleReadOnlyException => new BundleLoadException("the provider refused a write", e),
        _ => new BundleLoadException(key is null ? $"provider failure ({e.GetType().Name})" : $"provider failure reading '{key}' ({e.GetType().Name})", e),
    };

    /// <summary>
    /// Consumes <paramref name="provider"/>'s listing of the whole bundle under the core's own
    /// bounds, whatever the provider does (spec §6): entries while consuming; depth and key
    /// length on every included RAW name, before any parsing, so a name that also breaks a base rule
    /// cannot bypass a global bound (the third review slipped <c>bad\name/a/b.md</c> past
    /// <c>MaxDepth = 1</c> that way). Returns the names to validate as a tree and, apart, the
    /// names refused for their length — still physically there: the tree validation counts their
    /// ancestors as prefixes, so <c>x.md</c> beside an over-long <c>x.md/…</c> is a conflict.
    /// Provider exceptions and the bounds' <see cref="BundleLimitExceededException"/> propagate.
    /// The one listing of the whole bundle that applies every bound (entries, depth, key length) for a load or a regeneration: <see cref="Load(IBundleProvider, BundleLoadOptions?)"/>
    /// and <see cref="IndexGenerator"/> both list through it.
    /// <para>With <paramref name="under"/>, it is the listing of that prefix of the provider's key
    /// space as a bundle of its own (how the catalog's memory store lists one scope of a tier
    /// provider): only the names strictly under <c>under/</c> are kept (a name a provider listed
    /// outside it is dropped, never returned), the depth is counted below the prefix, and the
    /// names are returned in full, as keys of the provider.</para>
    /// <para>A name is over-long past <see cref="KeyByteBound"/>: the limits' bound, lowered for a
    /// provider whose keys are stored under a longer name (<see cref="IReservedKeyBytes"/>).</para>
    /// <para>Dot names are outside the bundle (OKF v0.3 §3.2), skipped before depth and key
    /// bounds. <paramref name="includeDotNames"/> requests the raw storage listing for scope
    /// erasure: temporaries and dot directories may contain memory and must remain visible.</para>
    /// </summary>
    internal static async ValueTask<(List<string> TreeInput, List<string> OverLength)> ListNamesAsync(IBundleProvider provider, BundleLimits limits, CancellationToken ct, BundleKey? under = null, Dictionary<string, long>? declaredLengths = null, bool includeDotNames = false, List<BundleListing>? listingFacts = null)
    {
        var treeInput = new List<string>();
        var overLength = new List<string>();
        var count = 0;
        var keyByteBound = KeyByteBound(provider, limits);
        var strip = under is null ? null : under + "/";
        var prefixDepth = under?.Segments.Count ?? 0;
        var listings = includeDotNames
            ? provider.EnumerateAsync(under, limits, ct)
            : EnumerateForBundle(provider, under, limits, ct);
        await foreach (var listing in listings.WithCancellation(ct).ConfigureAwait(false))
        {
            if (++count > limits.MaxEntries)
            {
                throw new BundleLimitExceededException(BundleBound.Entries, limits.MaxEntries);
            }

            var raw = listing.RawName;
            if (strip is not null && !(raw.Length > strip.Length && raw.StartsWith(strip, StringComparison.Ordinal)))
            {
                continue;
            }

            if (!includeDotNames && BundleNames.HasDotSegment(raw))
            {
                continue;
            }

            if (raw.Split('/').Length - prefixDepth > limits.MaxDepth)
            {
                throw new BundleLimitExceededException(BundleBound.Depth, limits.MaxDepth);
            }

            listingFacts?.Add(listing);
            if (System.Text.Encoding.UTF8.GetByteCount(raw) > keyByteBound)
            {
                overLength.Add(raw);
                continue;
            }

            treeInput.Add(raw);
            if (declaredLengths is not null && listing.Length is { } length and >= 0)
            {
                declaredLengths[raw] = length;
            }
        }

        return (treeInput, overLength);
    }

    /// <summary>
    /// Uses the provider's pruned listing when available (OKF v0.3 §3.2 rule 4), otherwise
    /// its public listing. Callers still apply their own bounds and dot-name filtering.
    /// </summary>
    internal static IAsyncEnumerable<BundleListing> EnumerateForBundle(IBundleProvider provider, BundleKey? prefix, BundleLimits limits, CancellationToken ct) =>
        provider is IPrunedBundleListing pruned
            ? pruned.EnumeratePrunedAsync(prefix, limits, ct)
            : provider.EnumerateAsync(prefix, limits, ct);

    /// <summary>
    /// The longest name, in UTF-8 bytes, that a listing of <paramref name="provider"/> admits as a
    /// key: <see cref="BundleLimits.MaxKeyBytes"/>, and, for a provider that stores its keys under a
    /// longer name (<see cref="IReservedKeyBytes"/>), no more than what is left of
    /// <see cref="BundleKey.MaxUtf8Bytes"/> once that name's extra bytes are counted.
    /// </summary>
    internal static int KeyByteBound(IBundleProvider provider, BundleLimits limits) =>
        provider is IReservedKeyBytes reserved
            ? Math.Min(limits.MaxKeyBytes, BundleKey.MaxUtf8Bytes - reserved.ReservedKeyBytes)
            : limits.MaxKeyBytes;

    /// <summary>
    /// <see cref="ListNamesAsync"/> through the non-blocking bridge (#152), for the writer and the
    /// index generator until they have their own asynchronous form.
    /// </summary>
    internal static (List<string> TreeInput, List<string> OverLength) ListNames(IBundleProvider provider, BundleLimits limits) =>
        SyncBridge.RunCancellable(ct => ListNamesAsync(provider, limits, ct));

    /// <summary>The size of the copy buffer <see cref="ReadText"/> reads through.</summary>
    internal const int ReadChunkBytes = 81920;

    /// <summary>
    /// Reads one object as strict UTF-8, counting bytes against the bound (spec §6) whatever the
    /// provider says. <paramref name="chunk"/> is the caller's copy buffer, reused across the
    /// objects of one load. The destination is pre-sized from <see cref="BundleObject.Length"/>
    /// when the provider declares one within the bound — a hint only: the bytes are still
    /// counted and an overrun still throws, whatever the declared length. The one bounded reader
    /// of the core: <see cref="BundleConceptWriter"/> reads the objects it rewrites through it.
    /// </summary>
    internal static string ReadText(IBundleProvider provider, BundleKey key, BundleLimits limits, byte[] chunk, out BundleObjectVersion version) =>
        ReadTextAt(provider, key, limits, chunk, null, out version);

    /// <summary>As <see cref="ReadText"/>, pinned: with <paramref name="expected"/>, the provider reads only the object at that version (spec §5.4) and throws <see cref="BundleVersionMismatchException"/> otherwise.</summary>
    internal static string ReadTextAt(IBundleProvider provider, BundleKey key, BundleLimits limits, byte[] chunk, BundleObjectVersion? expected, out BundleObjectVersion version)
    {
        var read = SyncBridge.RunCancellable(ct => ReadTextAtAsync(provider, key, limits, chunk, expected, ct));
        version = read.Version;
        return read.Text;
    }

    /// <summary>
    /// The asynchronous bounded reader (#152): the same reading as <see cref="ReadText"/> — strict
    /// UTF-8, bytes counted against the bound whatever the provider says, destination pre-sized from
    /// a declared length within the bound — and, with <paramref name="expected"/>, pinned (spec §5.4).
    /// Returns the text with the version of the object read. The one bounded reader of the core.
    /// With <paramref name="classifyMarkdownEncoding"/>, invalid UTF-8 reports the opening fence
    /// status, byte count and object version to the loader. All callers use strict decoding.
    /// </summary>
    internal static async ValueTask<(string Text, BundleObjectVersion Version)> ReadTextAtAsync(IBundleProvider provider, BundleKey key, BundleLimits limits, byte[] chunk, BundleObjectVersion? expected, CancellationToken ct, bool classifyMarkdownEncoding = false, bool verifyReturnedVersion = false)
    {
        var obj = await provider.ReadAsync(key, expected, ct).ConfigureAwait(false);
        try
        {
            if (verifyReturnedVersion && expected != obj.Version)
            {
                throw BundleVersionMismatchException.ForLoadedVersion(key);
            }

            using var buffer = obj.Length is { } declared && declared >= 0 && declared <= limits.MaxObjectBytes && declared <= Array.MaxLength
                ? new MemoryStream((int)declared)
                : new MemoryStream();
            long total = 0;
            int read;
            while ((read = await obj.Content.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > limits.MaxObjectBytes)
                {
                    throw new BundleObjectTooLargeException(key, total, limits.MaxObjectBytes);
                }

                buffer.Write(chunk, 0, read);
            }

            try
            {
                return (OkfEncodings.Strict.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), obj.Version);
            }
            catch (System.Text.DecoderFallbackException e) when (classifyMarkdownEncoding)
            {
                throw new MarkdownEncodingException(buffer.Length, obj.Version, HasOpeningFence(buffer), e);
            }
        }
        finally
        {
            await obj.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool HasOpeningFence(MemoryStream buffer)
    {
        var bytes = buffer.GetBuffer();
        return buffer.Length >= 4 && bytes[0] == '-' && bytes[1] == '-' && bytes[2] == '-' && bytes[3] is (byte)'\r' or (byte)'\n';
    }

    internal sealed class MarkdownEncodingException(long byteCount, BundleObjectVersion version, bool hasOpeningFence, System.Text.DecoderFallbackException cause)
        : OkfException(cause.Message, cause)
    {
        internal long ByteCount { get; } = byteCount;

        internal BundleObjectVersion Version { get; } = version;

        internal bool HasOpeningFence { get; } = hasOpeningFence;
    }

    /// <summary>The bundle's root: the provider's displayable location (the root directory for the filesystem). Obsolete: the same string as <see cref="Location"/>.</summary>
    [Obsolete("Bundle.Root is the provider's displayable location: use Bundle.Location (or Bundle.Provider). The path-based members are removed with the asynchronous provider contract (#152).")]
    public string Root => Provider.Location;

    /// <summary>The provider this bundle was loaded from (spec §1).</summary>
    public IBundleProvider Provider { get; }

    /// <summary>The provider's displayable location; the obsolete <c>Root</c> is the same string.</summary>
    public string Location => Provider.Location;

    /// <summary>The options the bundle was loaded with.</summary>
    public BundleLoadOptions Options { get; }

    /// <summary>The provider's bundle token when the image was loaded or verified after a host write (spec §5.1).</summary>
    public BundleVersion Version { get; }

    /// <summary>
    /// The memory this image takes, estimated (#151): a linear model over the size of every concept object the
    /// load read, its name (the characters of its key, and of the provider's <see cref="Location"/>, which its
    /// display path holds), its links, the nodes its frontmatter writes out (with the collections and mapping entries
    /// among them), the nodes its frontmatter's aliases copied (a copied sequence or mapping counting for more than a
    /// shared scalar), and the tags its frontmatter keeps, strings and characters (a <c>%TAG</c> prefix expands into
    /// every tag that uses it) — approximate, not a measurement of the managed heap (a calibration test pins it
    /// against retained bytes on reference bundles, and holds that no frontmatter shape it measures is counted below
    /// its tolerance, some being counted well above). The figure
    /// <see cref="BundleLoadOptions.MemoryCeilingBytes"/> is enforced against. The root index's retained
    /// metadata is charged for its YAML block and parsed values. Index bodies, <c>log.md</c> and the
    /// executable resources surveyed at the load are discarded, so their contents are not counted.
    /// When write publication is enabled and the listing supports it, the estimate also charges
    /// listing facts, reusable Markdown state and executable resource observations.
    /// Non-concepts are charged only for their text (or byte count when not UTF-8) and name;
    /// their documents are discarded, so that part of the estimate is deliberately conservative.
    /// With compact storage, the estimate counts the resident UTF-8 body arrays, frontmatter text
    /// and retained link text. Discarded concept source text and transient read and decode buffers
    /// are outside the compact estimate. For an evictable image this is the skeleton plus the
    /// current cache charge, which can change as bodies are read.
    /// </summary>
    public long EstimatedMemoryBytes => _skeletonBytes + (_bodyCache?.Charge ?? 0);

    internal bool UsesEvictableBodies => _bodyCache is not null;

    internal (byte[]? Bytes, bool Changed)[] CaptureBodyResidency(Concept[] candidates) =>
        _bodyCache!.CaptureResidency(candidates);

    internal sealed class EvictableConceptList(IList<Concept> items) : SnapshotList<Concept>(items);

    internal BundleObjectVersion? RootIndexVersion { get; }

    internal bool LoadedVersionInvalidated => Volatile.Read(ref _loadedVersionInvalidated) != 0;

    internal void OnLoadedVersionMismatch(Action callback) => _onLoadedVersionMismatch = callback;

    internal async ValueTask<string> ReadAtLoadedVersionAsync(BundleKey key, BundleObjectVersion expected, CancellationToken ct)
    {
        try
        {
            var read = await ReadResourceTextBoundedAsync(key, expected, Options.Limits.MaxObjectBytes, ct, verifyReturnedVersion: true).ConfigureAwait(false);
            return read.Text;
        }
        catch (Exception e) when (e is BundleVersionMismatchException or FileNotFoundException)
        {
            if (Interlocked.Exchange(ref _loadedVersionInvalidated, 1) == 0)
            {
                _onLoadedVersionMismatch?.Invoke();
            }

            throw BundleVersionMismatchException.ForLoadedVersion(key);
        }
    }

    /// <summary>The keys of every <c>index.md</c>, in load order; <see cref="BundleDisplayPath.Compose"/> with <see cref="Location"/> gives their display paths (the obsolete <c>IndexFiles</c>).</summary>
    public IReadOnlyList<BundleKey> IndexKeys { get; }

    /// <summary>The keys of every <c>log.md</c>, in load order; <see cref="BundleDisplayPath.Compose"/> with <see cref="Location"/> gives their display paths (the obsolete <c>LogFiles</c>).</summary>
    public IReadOnlyList<BundleKey> LogKeys { get; }

    /// <summary>Every problem met while loading (spec §2): rejected <c>.md</c> names, oversized or unparseable concepts. <see cref="DisplayPath"/> gives each one's display path (the obsolete <c>ParseErrors</c> is that projection).</summary>
    public IReadOnlyList<BundleParseError> ParseProblems { get; }

    /// <summary>Keys the tree validation or a bound rejected (spec §2), whatever their extension: they stay rejected for <see cref="IsKeyAllowed"/> even though the provider may still hold them.</summary>
    public IReadOnlySet<BundleKey> RejectedKeys { get; }

    /// <summary>The colliding or conflicting keys the tree validation condemned (spec §2), as listed. <see cref="IsKeyAllowed"/> matches them in their <b>folded</b> form, so every spelling of a condemned prefix is refused, even for an object created after the load.</summary>
    public IReadOnlyList<BundleKey> RejectedPrefixes { get; }

    /// <summary>
    /// The accepted <c>.md</c> keys whose names the portable profile
    /// (<see cref="BundleKeyPolicy.Strict"/>) would have refused (spec §2, layer 3), in path
    /// order: they loaded, but would not survive every filesystem.
    /// <see cref="BundleValidator.Validate"/> reports each as a
    /// <see cref="DiagnosticCode.KeyNotPortable"/> warning. Always empty when the bundle was
    /// loaded under <see cref="BundleKeyPolicy.Strict"/>.
    /// </summary>
    public IReadOnlyList<BundlePortabilityIssue> PortabilityIssues { get; }

    /// <summary>The version of every concept object read at load time (spec §5.1).</summary>
    public IReadOnlyDictionary<BundleKey, BundleObjectVersion> ObjectVersions { get; }

    private readonly Dictionary<ConceptId, ExecutableResourceSurvey> _executableResources = [];
    private readonly HashSet<BundleKey> _declaredComputationKeys = [];
    private readonly Dictionary<BundleKey, ResourceResolutionStatus>? _surveyProbes;
    private readonly Dictionary<BundleKey, (ExecutableResourceState State, BundleObjectVersion? Version)>? _surveyReads;

    /// <summary>Whether a §10.2 declaration names this key, including a candidate with no stored object.</summary>
    internal bool IsDeclaredComputationResource(BundleKey key) => _declaredComputationKeys.Contains(key);

    /// <summary>
    /// The executable resources of every Attested Computation concept of this image — its
    /// <c>computation</c> file and its <c>attester.resource</c> — with the state each was found
    /// in at the load (spec §5.1): <see cref="ExecutableResourceState.Pinned"/> with its version,
    /// or why it cannot be executed. One entry per concept whose frontmatter
    /// <see cref="Frontmatter.IsAttestedComputation"/>; a concept with a problem is still in
    /// <see cref="Concepts"/>, readable, validated and audited.
    /// </summary>
    public IReadOnlyDictionary<ConceptId, ExecutableResourceSurvey> ExecutableResources { get; }

    private readonly BundleKeyValidator _validator;
    private readonly HashSet<string> _rejectedPrefixFolds;

    /// <summary>
    /// The one guard in front of every late access to a key (spec §2, decision 11): the key
    /// policy, the keys and prefixes the tree validation rejected, and the depth and
    /// key-length bounds this bundle was loaded with. <paramref name="reason"/> says which.
    /// </summary>
    public bool IsKeyAllowed(BundleKey key, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Segments.Count > Options.Limits.MaxDepth)
        {
            reason = $"'{key}' exceeds the depth bound ({Options.Limits.MaxDepth})";
            return false;
        }

        if (key.Utf8ByteCount > Options.Limits.MaxKeyBytes)
        {
            reason = $"'{key}' exceeds the key-length bound ({Options.Limits.MaxKeyBytes} bytes)";
            return false;
        }

        if (_validator.CheckKey(key) is { } policyReason)
        {
            reason = policyReason;
            return false;
        }

        if (RejectedKeys.Contains(key))
        {
            reason = $"'{key}' was rejected when the bundle was loaded";
            return false;
        }

        // Prefixes are compared in their folded form (decision 11): a prefix condemned for a
        // case collision condemns every spelling of itself, not only the ones that were listed
        // (the third review re-entered `Ab`/`aB` through `AB`).
        for (var depth = 1; depth <= key.Segments.Count; depth++)
        {
            var prefix = BundleKey.FromSegments(key.Segments.Take(depth).ToList());
            if (_rejectedPrefixFolds.Contains(_validator.FoldKeyText(prefix)))
            {
                reason = $"'{key}' is under '{prefix}', which was rejected when the bundle was loaded";
                return false;
            }
        }

        reason = null;
        return true;
    }

    /// <summary>All successfully parsed concepts, in path order.</summary>
    public IReadOnlyList<Concept> Concepts { get; }

    /// <summary>
    /// Non-reserved Markdown files skipped as non-concepts, in load order (OKF v0.3 §3.2).
    /// Their documents are not retained. An invalid UTF-8 file that starts with an exact opening
    /// fence also appears in <see cref="ParseProblems"/> (OKF v0.3 §11.1).
    /// </summary>
    public IReadOnlyList<NonConceptFile> NonConceptFiles { get; }

    /// <summary>Number of concepts.</summary>
    public int Count => Concepts.Count;

    /// <summary><c>true</c> if the bundle has no concepts.</summary>
    public bool IsEmpty => Concepts.Count == 0;

    /// <summary>Looks up a concept by id.</summary>
    public Concept? Get(ConceptId id) => _index.TryGetValue(id, out var i) ? Concepts[i] : null;

    /// <summary><c>true</c> if a concept with this id exists.</summary>
    public bool Contains(ConceptId id) => _index.ContainsKey(id);

    /// <summary>Paths of all <c>index.md</c> files found (§8). Obsolete: the display paths of <see cref="IndexKeys"/>.</summary>
    [Obsolete("Bundle.IndexFiles projects Bundle.IndexKeys through the display rule: use IndexKeys, and BundleDisplayPath.Compose(bundle.Location, key) for a path to print. The path-based members are removed with the asynchronous provider contract (#152).")]
    public IReadOnlyList<string> IndexFiles { get; }

    /// <summary>Paths of all <c>log.md</c> files found (§9). Obsolete: the display paths of <see cref="LogKeys"/>.</summary>
    [Obsolete("Bundle.LogFiles projects Bundle.LogKeys through the display rule: use LogKeys, and BundleDisplayPath.Compose(bundle.Location, key) for a path to print. The path-based members are removed with the asynchronous provider contract (#152).")]
    public IReadOnlyList<string> LogFiles { get; }

    /// <summary>Files whose frontmatter could not be parsed during loading, as (path, error message) pairs. Obsolete: <see cref="ParseProblems"/> with <see cref="DisplayPath"/>.</summary>
    [Obsolete("Bundle.ParseErrors projects Bundle.ParseProblems through the display rule: use ParseProblems (the raw name, the key when the name is one, the error), and bundle.DisplayPath(problem) for a path to print. The path-based members are removed with the asynchronous provider contract (#152).")]
    public IReadOnlyList<(string Path, string Error)> ParseErrors { get; }

    /// <summary>
    /// Outbound body links (including links to assets and directories), followed by fields
    /// that resolve to concepts (OKF v0.3 §6.4). A field contributes at most one edge.
    /// </summary>
    public IReadOnlyList<ResolvedLink> LinksFrom(ConceptId id) =>
        _outbound.GetValueOrDefault(id) ?? SnapshotList<ResolvedLink>.Empty;

    /// <summary>The distinct ids of concepts with a body link or a path field pointing to the given concept (OKF v0.3 §6.4).</summary>
    public IReadOnlyList<ConceptId> Backlinks(ConceptId id) =>
        _backlinks.GetValueOrDefault(id) ?? SnapshotList<ConceptId>.Empty;

    /// <summary>Follows a deprecated concept's <c>superseded_by</c> chain in this bundle (OKF v0.3 §5.4).</summary>
    public ReplacementResult ReplacementOf(ConceptId id) =>
        _replacements.GetValueOrDefault(id);

    internal bool HasMalformedReplacementPath(Concept concept) =>
        concept.Document.StoredFrontmatter.SupersededBy is null || _replacementPaths.GetValueOrDefault(concept.Id).Malformed;

    private void BuildReplacements(CancellationToken ct)
    {
        foreach (var (id, declaration) in _replacementPaths)
        {
            ct.ThrowIfCancellationRequested();
            if (declaration.Step.Reason == ReplacementReason.None || _replacements.ContainsKey(id))
            {
                continue;
            }

            var visited = new HashSet<ConceptId>();
            var current = id;
            ReplacementResult result;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (_replacements.TryGetValue(current, out result))
                {
                    break;
                }

                var step = _replacementPaths.GetValueOrDefault(current).Step;
                if (step.Reason == ReplacementReason.None)
                {
                    result = new(current, ReplacementReason.Followed);
                    break;
                }

                if (!visited.Add(current))
                {
                    result = new(null, ReplacementReason.Cycle);
                    break;
                }

                if (step.Replacement is not { } target)
                {
                    result = step;
                    break;
                }

                current = target;
            }

            // Every actionable concept along this path has the same outcome. Cache the
            // suffixes so that validating an entire long chain takes linear work.
            foreach (var source in visited)
            {
                _replacements[source] = result;
            }
        }
    }

    /// <summary>
    /// Body links to missing concept-shaped Markdown targets, as (source, raw target) pairs.
    /// Broken links are permitted by the spec (v0.3 §6.1) — this is
    /// informational.
    /// </summary>
    public IReadOnlyList<(ConceptId Source, string RawTarget)> BrokenLinks()
    {
        var result = new List<(ConceptId Source, string RawTarget)>();
        foreach (var id in Concepts.Select(c => c.Id))
        {
            foreach (var link in LinksFrom(id))
            {
                if (link.IsBroken)
                {
                    result.Add((id, link.Raw));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// The declared OKF version from the bundle-root <c>index.md</c>
    /// frontmatter, if present (<c>okf_version</c>, §8.1 and §12). This is the only
    /// place frontmatter is permitted in an <c>index.md</c>.
    ///
    /// Computed once while <see cref="Load(IBundleProvider, BundleLoadOptions?)"/> builds the
    /// bundle and stored, so it reflects the same load-time snapshot as the rest of this
    /// <see cref="Bundle"/>: a later change to the root <c>index.md</c> in storage
    /// does not affect an already-loaded instance. A legitimate <c>null</c> (no
    /// root <c>index.md</c>, no <c>okf_version</c> key, unparseable frontmatter, or a
    /// root <c>index.md</c> that is gone, over the byte bound, unreadable or not valid
    /// UTF-8 when it is read) is a stored value like any other. Any other provider failure
    /// while reading it — a refusal by the provider's STRICT guards, for instance — is not a
    /// <c>null</c>: the load throws <see cref="BundleLoadException"/>.
    /// </summary>
    public string? OkfVersion => Metadata.OkfVersion;

    /// <summary>Bundle-level metadata captured at load time from the root <c>index.md</c> (v0.3 §8.1).</summary>
    public BundleMetadata Metadata { get; }

    private static async ValueTask<(BundleMetadata Metadata, bool AllowsLegacyPathFallback, long Estimate, BundleObjectVersion? Version)> ReadMetadataAsync(IBundleProvider provider, BundleLimits limits, List<BundleKey> indexKeys, byte[] chunk, CancellationToken ct)
    {
        var key = BundleKey.Parse(IndexFilename);
        if (!indexKeys.Contains(key))
        {
            return (new BundleMetadata(), true, 0, null);
        }

        string text;
        BundleObjectVersion versionAtRead;
        try
        {
            (text, versionAtRead) = await ReadTextAtAsync(provider, key, limits, chunk, null, ct).ConfigureAwait(false);
        }
        catch (BundleObjectNotFoundException)
        {
            return (new BundleMetadata(), true, 0, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            // An unreadable version keeps the display value absent and disables the §12.1 fallback.
            return (new BundleMetadata(), false, 0, null);
        }
        catch (BundleProviderException e)
        {
            // A global failure (a bound, a refusal) is a load failure, not an absent version.
            throw Translate(e, key);
        }

        return ParseMetadata(text, versionAtRead);
    }

    private static (BundleMetadata Metadata, bool AllowsLegacyPathFallback, long Estimate, BundleObjectVersion? Version) ParseMetadata(string text, BundleObjectVersion? versionAtRead)
    {
        OkfDocument doc;
        try
        {
            doc = OkfDocument.Parse(text);
        }
        catch (DocumentParseException)
        {
            return (new BundleMetadata(), false, 0, versionAtRead);
        }

        var declared = Frontmatter.Present(doc.Frontmatter.Get("okf_version"));
        // Lenient §12.1 fallback for unquoted YAML numbers, where 0.20 and 0.2 are equal.
        // Quoted values retain version-component semantics.
        var allowsFallback = declared switch
        {
            null => true,
            YamlInt { Value: <= 0 } => true,
            YamlFloat { Value: var number } => double.IsFinite(number) && number <= 0.2,
            YamlString { Value: var version } => version.AsSpan().IndexOfAnyExcept("0123456789.") < 0
                && System.Version.TryParse(version, out var parsed) && parsed is { Major: 0, Minor: <= 2, Build: -1 },
            _ => false,
        };

        var estimate = 0L;
        if (!doc.Frontmatter.IsEmpty && FrontmatterEnvelope.Find(text, out var envelope, out _) == FrontmatterEnvelopeKind.Found)
        {
            var bytes = OkfEncodings.NoBom.GetByteCount(text.AsSpan(envelope.BlockStart, envelope.BlockEnd - envelope.BlockStart));
            estimate = SnapshotMemory.OfObject(bytes) + SnapshotMemory.OfFrontmatter(doc);
        }

        return (new BundleMetadata(doc.Frontmatter.AsMapping()), allowsFallback, estimate, versionAtRead);
    }

    /// <summary>
    /// Resolves an OKF v0.3 §6.2 value relative to its containing file or the bundle root.
    /// The lexical rules and §12.1 fallback are shared with <see cref="TryResolveResourceKey"/>.
    /// This obsolete filesystem API keeps its OS existence check and returns a display path
    /// for missing local candidates. Use <see cref="TryResolveResourceKey"/> to apply the
    /// provider's key policy, exact-name rules and access guards.
    /// </summary>
    /// <exception cref="NotSupportedException">The bundle's provider is not a <see cref="FileSystemBundleProvider"/>.</exception>
    [Obsolete("Bundle.TryResolveResource uses OS filesystem checks: use Bundle.TryResolveResourceKey, then Bundle.ReadResourceText(BundleKey). The path-based members are removed with the asynchronous provider contract (#152).")]
    public bool TryResolveResource(Concept concept, string rawPath, out string? absolutePath, out ResourceResolutionStatus status)
    {
        RequireFileSystemForPathMembers();
        var result = SyncBridge.RunCancellable(ct => ResolveResourceAsync(concept, rawPath, ProbeLegacyResourceAsync, ct));
        status = result.Status;
        absolutePath = null;
        if (status is ResourceResolutionStatus.Resolved or ResourceResolutionStatus.Missing)
        {
            var root = ReparsePoints.CanonicalizeRoot(Location);
            absolutePath = result.Path.Key is { } key ? LegacyResourcePath(root, key) : root;
        }

        return true;
    }

    private ValueTask<ResourceResolutionStatus> ProbeLegacyResourceAsync(BundleKey candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fullRoot = ReparsePoints.CanonicalizeRoot(Location);
        var path = LegacyResourcePath(fullRoot, candidate);
        // Keep the historical existence probe for this obsolete API. Its read gate is strict.
        if (LegacyFileSystemKeys.CheckKey(candidate) is not null || !ReparsePoints.IsWithin(fullRoot, path, PathComparison)
            || ReparsePoints.IsReparsePoint(path) || ReparsePoints.HasReparsePointAncestor(fullRoot, path))
        {
            return ValueTask.FromResult(ResourceResolutionStatus.Unsafe);
        }

        return ValueTask.FromResult(File.Exists(path) ? ResourceResolutionStatus.Resolved : ResourceResolutionStatus.Missing);
    }

    private static string LegacyResourcePath(string root, BundleKey key) =>
        System.IO.Path.Join(root, key.ToString().Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// <summary>
    /// Reads a resolved resource's text content as strict UTF-8 (throws on
    /// invalid byte sequences rather than substituting U+FFFD, and never
    /// reinterprets a byte-order mark as a different encoding). Intended to be
    /// called only on an <paramref name="absolutePath"/> produced by
    /// <see cref="TryResolveResource"/> with
    /// <see cref="ResourceResolutionStatus.Resolved"/>.
    /// </summary>
    /// <remarks>
    /// Path safety is established by <see cref="TryResolveResource"/>, and
    /// re-checked here, STRICTLY, immediately before the read: the path must
    /// still be inside <see cref="Root"/>, and neither it nor any directory
    /// between it and <see cref="Root"/> may be a reparse point or an entry
    /// whose link status cannot be inspected. <see cref="TryResolveResource"/>
    /// keeps the lenient predicate, because its status is what <c>okf validate</c>
    /// reports and that must not change; but it answers "not a link" for a
    /// junction whose attributes the current user may not read, and the OS
    /// still follows that junction on the read -- measured returning a file
    /// outside the bundle root through <c>okf_get_computation</c>. A read is a
    /// guard, so it fails closed; see
    /// <c>ReparsePoints.IsReparsePointOrUninspectable</c>. Every in-repo reader
    /// of a resolved resource (<c>okf_get_computation</c>, and
    /// <c>AttestationOrchestrator</c>'s computation and attester source) goes
    /// through this method, and each already reports a thrown
    /// <see cref="UnauthorizedAccessException"/> as an unreadable resource.
    ///
    /// The re-check applies to whatever path a caller passes, not only to
    /// <see cref="TryResolveResource"/> output: a path outside <see cref="Root"/>
    /// handed in directly is refused too. This method no longer reads an
    /// arbitrary file, which is a breaking change for any caller that used it
    /// that way, outside its documented contract.
    /// </remarks>
    /// <exception cref="NotSupportedException">The bundle's provider is not a <see cref="FileSystemBundleProvider"/>.</exception>
    /// <exception cref="UnauthorizedAccessException">
    /// <paramref name="absolutePath"/> is outside <see cref="Root"/>, or it or a
    /// directory between it and <see cref="Root"/> is a reparse point or could
    /// not be inspected; or the OS denies the read.
    /// </exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The content is not valid UTF-8.</exception>
    [Obsolete("Bundle.ReadResourceText(string) reads a host path, outside the provider seam: use Bundle.ReadResourceText(BundleKey) on the key Bundle.TryResolveResourceKey resolved. The path-based members are removed with the asynchronous provider contract (#152).")]
    public string ReadResourceText(string absolutePath)
    {
        RequireFileSystemForPathMembers();
        var fullRoot = ReparsePoints.CanonicalizeRoot(Root);
        var fullPath = System.IO.Path.GetFullPath(absolutePath);
        if (ReparsePoints.IsWithin(fullRoot, fullPath, PathComparison)
            && BundleNames.HasDotSegment(System.IO.Path.GetRelativePath(fullRoot, fullPath).Replace(System.IO.Path.DirectorySeparatorChar, '/')))
        {
            throw new FileNotFoundException("The resource is not part of the bundle.", absolutePath);
        }

        if (!ReparsePoints.IsWithin(fullRoot, fullPath, PathComparison)
            || ReparsePoints.IsReparsePointOrUninspectable(fullPath)
            || ReparsePoints.HasReparsePointOrUninspectableAncestor(fullRoot, fullPath, PathComparison))
        {
            throw new UnauthorizedAccessException(
                "The resource is outside the bundle root, or resolves through a reparse point (symlink/junction) or an entry that could not be inspected inside it; refusing to read it.");
        }

        return OkfEncodings.Strict.GetString(File.ReadAllBytes(fullPath));
    }

    /// <summary>D7: the path-based members have no meaning over a provider other than the filesystem (its Root is a display string).</summary>
    private void RequireFileSystemForPathMembers()
    {
        if (Provider is not FileSystemBundleProvider)
        {
            throw new NotSupportedException(
                "This bundle is not served by a FileSystemBundleProvider, so its Root is a display string, not a path: use Bundle.TryResolveResourceKey, then Bundle.ReadResourceText(BundleKey).");
        }
    }

    /// <summary>
    /// Resolves an OKF v0.3 §6.2 path value using the key policy and provider.
    /// An absent file-relative candidate can fall back to the bundle root (§12.1).
    /// Always returns <see langword="true"/> and reports the outcome in <paramref name="status"/>.
    /// The key is non-null only for <see cref="ResourceResolutionStatus.Resolved"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The provider answers later. Use <see cref="ResolveResourceKeyAsync"/>.</exception>
    public bool TryResolveResourceKey(Concept concept, string rawPath, out BundleKey? key, out ResourceResolutionStatus status)
    {
        (key, status) = SyncBridge.RunCancellable(ct => ResolveResourceKeyAsync(concept, rawPath, ct));
        return true;
    }

    /// <summary>
    /// Asynchronously resolves a §6.2 path field through the same rules as <see cref="TryResolveResourceKey"/>.
    /// A provider access refusal is <see cref="ResourceResolutionStatus.Unsafe"/>.
    /// </summary>
    /// <returns>The key (non-null only when resolved) and the status.</returns>
    /// <exception cref="BundleLoadException">The provider failed for another reason than an access refusal.</exception>
    public async ValueTask<(BundleKey? Key, ResourceResolutionStatus Status)> ResolveResourceKeyAsync(Concept concept, string rawPath, CancellationToken ct = default)
    {
        var (path, status) = await ResolveResourceAsync(concept, rawPath, ProbeResourceKeyAsync, ct).ConfigureAwait(false);
        return (status == ResourceResolutionStatus.Resolved ? path.Key : null, status);
    }

    /// <summary>Resolves a path field declared by the root index (v0.3 §8.1).</summary>
    internal ValueTask<ResourceResolutionStatus> ResolveRootIndexResourceAsync(BundleKey indexKey, string rawPath, CancellationToken ct) =>
        ProbeResolutionAsync(OkfPathResolver.Resolve(indexKey, rawPath, PathContext.Field), ProbeResourceKeyAsync, ct);

    private async ValueTask<(PathResolution Path, ResourceResolutionStatus Status)> ResolveResourceAsync(
        Concept concept, string rawPath, Func<BundleKey, CancellationToken, ValueTask<ResourceResolutionStatus>> probe, CancellationToken ct,
        HashSet<BundleKey>? declaredKeys = null)
    {
        ArgumentNullException.ThrowIfNull(concept);
        ArgumentNullException.ThrowIfNull(rawPath);
        var fileKey = concept.Key ?? concept.Id.ToKey();
        var primary = OkfPathResolver.Resolve(fileKey, rawPath, PathContext.Field);
        if (primary is { Kind: PathResolutionKind.Key, Key: { } primaryKey })
        {
            declaredKeys?.Add(primaryKey);
        }

        var status = await ProbeResolutionAsync(primary, probe, ct).ConfigureAwait(false);

        // §12.1 retries the same URI reference from the root only after a missing file candidate.
        if (status == ResourceResolutionStatus.Missing && primary.Kind == PathResolutionKind.Key
            && _allowsLegacyPathFallback && fileKey.Segments.Count > 1
            && OkfPathResolver.Classify(rawPath) == FrontmatterResourceKind.ConceptRelative)
        {
            var fallback = OkfPathResolver.Resolve(fileKey, rawPath, PathContext.LegacyFieldRoot);
            if (fallback is { Kind: PathResolutionKind.Key, Key: { } fallbackKey } && !Equals(fallbackKey, primary.Key))
            {
                // Creating either missing candidate can change what the same
                // declaration will resolve to on the next load.
                declaredKeys?.Add(fallbackKey);
                var fallbackStatus = await ProbeResolutionAsync(fallback, probe, ct).ConfigureAwait(false);
                if (fallbackStatus != ResourceResolutionStatus.Missing)
                {
                    return (fallback, fallbackStatus);
                }
            }
        }

        return (primary, status);
    }

    private static async ValueTask<ResourceResolutionStatus> ProbeResolutionAsync(
        PathResolution resolution, Func<BundleKey, CancellationToken, ValueTask<ResourceResolutionStatus>> probe, CancellationToken ct)
    {
        switch (resolution.Kind)
        {
            case PathResolutionKind.External:
                return ResourceResolutionStatus.Url;
            case PathResolutionKind.Outside:
            case PathResolutionKind.Unresolvable:
                return ResourceResolutionStatus.Unsafe;
        }

        if (resolution.Key is not { } key || BundleNames.HasDotSegment(key.ToString()))
        {
            return ResourceResolutionStatus.Missing;
        }

        var status = await probe(key, ct).ConfigureAwait(false);
        // The provider may refuse access to a directory prefix, but it can never supply an object for it.
        return resolution.Kind == PathResolutionKind.Directory && status == ResourceResolutionStatus.Resolved
            ? ResourceResolutionStatus.Missing
            : status;
    }

    private async ValueTask<ResourceResolutionStatus> ProbeResourceKeyAsync(BundleKey candidate, CancellationToken ct)
    {
        if (!IsKeyAllowed(candidate, out _))
        {
            return ResourceResolutionStatus.Unsafe;
        }

        return await ProbeAllowedResourceKeyAsync(candidate, ct).ConfigureAwait(false);
    }

    private async ValueTask<ResourceResolutionStatus> ProbeAllowedResourceKeyAsync(BundleKey candidate, CancellationToken ct)
    {
        try
        {
            return await Provider.ExistsAsync(candidate, ct).ConfigureAwait(false)
                ? ResourceResolutionStatus.Resolved
                : ResourceResolutionStatus.Missing;
        }
        catch (BundleAccessRefusedException)
        {
            return ResourceResolutionStatus.Unsafe;
        }
        catch (Exception e) when (e is BundleProviderException or IOException or UnauthorizedAccessException)
        {
            throw new BundleLoadException($"provider failure resolving '{candidate}' ({e.GetType().Name})", e);
        }
    }

    /// <summary>
    /// Reads a resolved resource as strict UTF-8 through the provider, after
    /// <see cref="IsKeyAllowed"/> (spec §2) and the provider's own STRICT guards and
    /// confinement boundary (spec §8). Messages are library-authored (§7); the raw cause is
    /// the inner exception. A refusal — by this bundle's guard or by the provider — surfaces
    /// as <see cref="UnauthorizedAccessException"/> and a missing object as
    /// <see cref="FileNotFoundException"/>, so existing callers classify both as before.
    /// <para>
    /// The exceptions keep the error-priority rule of #139 (global failures abort, per-resource
    /// states are local): <see cref="UnauthorizedAccessException"/>, <see cref="IOException"/>
    /// (<see cref="BundleObjectTooLargeException"/> and <see cref="FileNotFoundException"/>
    /// included) and <see cref="System.Text.DecoderFallbackException"/> are problems of THIS
    /// object, which a caller may report as a finding about it; a failure of the provider itself
    /// — a typed provider failure, or a raw storage error raised while looking up or reading the object — is a
    /// <see cref="BundleLoadException"/>, which is none of those, so a caller that absorbs the
    /// local ones lets it through (#247).
    /// </para>
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The key is not allowed, or the provider refused the access.</exception>
    /// <exception cref="IOException">The object is missing, too large, or cannot be read (a failure of that object, never of the storage).</exception>
    /// <exception cref="BundleLoadException">The provider failed rather than the object (#247): a typed provider failure other than a refusal, a missing object, an oversized object or a version mismatch — a bound, a network, a credential, a timeout — or a raw storage error raised while looking up or reading the object (a device not ready, a network path or host unreachable, a timeout, <c>EIO</c>). The message names the key and exception type. The original cause is the inner exception.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The content is not valid UTF-8.</exception>
    public string ReadResourceText(BundleKey key) => ReadResourceText(key, null, out _);

    /// <summary>
    /// As <see cref="ReadResourceText(BundleKey)"/>, reporting the object's
    /// <paramref name="version"/> and, with <paramref name="expected"/>, pinned to it (spec §5.4):
    /// the provider reads only the object at that version, so sanctioned code that changed since
    /// it was observed or surveyed is never handed to a runtime.
    /// </summary>
    /// <param name="key">The resolved key.</param>
    /// <param name="expected">The version the read is pinned to, or <see langword="null"/> for the current object.</param>
    /// <param name="version">The version of the object read.</param>
    /// <exception cref="BundleVersionMismatchException">The object's version is not <paramref name="expected"/>; nothing is returned.</exception>
    /// <exception cref="UnauthorizedAccessException">The key is not allowed, or the provider refused the access.</exception>
    /// <exception cref="IOException">The object is missing, too large, or cannot be read (a failure of that object, never of the storage).</exception>
    /// <exception cref="BundleLoadException">The provider failed rather than the object (#247): a typed provider failure other than a refusal, a missing object, an oversized object or a version mismatch — a bound, a network, a credential, a timeout — or a raw storage error raised while looking up or reading the object (a device not ready, a network path or host unreachable, a timeout, <c>EIO</c>). The message names the key and exception type. The original cause is the inner exception.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The content is not valid UTF-8.</exception>
    /// <exception cref="InvalidOperationException">The provider answers later (it does not complete synchronously): this synchronous spelling never waits, so it throws; use <see cref="ReadResourceTextAsync"/>.</exception>
    public string ReadResourceText(BundleKey key, BundleObjectVersion? expected, out BundleObjectVersion version)
    {
        var read = SyncBridge.RunCancellable(ct => ReadResourceTextAsync(key, expected, ct));
        version = read.Version;
        return read.Text;
    }

    /// <summary>
    /// <see cref="ReadResourceText(BundleKey, BundleObjectVersion?, out BundleObjectVersion)"/>
    /// without the blocking (#152): the same bounds, pinning and exception mapping, the provider
    /// read asynchronously. Returns the text and the version of the object read.
    /// </summary>
    /// <exception cref="BundleVersionMismatchException">The object's version is not <paramref name="expected"/>; nothing is returned.</exception>
    /// <exception cref="UnauthorizedAccessException">The key is not allowed, or the provider refused the access.</exception>
    /// <exception cref="IOException">The object is missing, too large, or cannot be read (a failure of that object, never of the storage).</exception>
    /// <exception cref="BundleLoadException">The provider failed rather than the object (#247): a typed provider failure other than a refusal, a missing object, an oversized object or a version mismatch — a bound, a network, a credential, a timeout — or a raw storage error raised while looking up or reading the object (a device not ready, a network path or host unreachable, a timeout, <c>EIO</c>). The message names the key and exception type. The original cause is the inner exception.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">The content is not valid UTF-8.</exception>
    public ValueTask<(string Text, BundleObjectVersion Version)> ReadResourceTextAsync(BundleKey key, BundleObjectVersion? expected = null, CancellationToken ct = default) =>
        ReadResourceTextBoundedAsync(key, expected, Options.Limits.MaxObjectBytes, ct);

    /// <summary>
    /// <see cref="ReadResourceTextAsync(BundleKey, BundleObjectVersion?, CancellationToken)"/> under a byte bound of
    /// its own, at most the image's <see cref="BundleLimits.MaxObjectBytes"/>: a caller that can use only so much of
    /// the text (<c>okf_read_concept</c>'s stored-text display) gets <see cref="BundleObjectTooLargeException"/>
    /// once the bytes copied from the provider's stream pass that bound, and nothing is decoded. Only the core's
    /// copy and its decoding are saved: the provider still reads what it reads, and the filesystem provider reads
    /// and hashes the whole object (up to its own bound) before the core sees a byte.
    /// </summary>
    internal async ValueTask<(string Text, BundleObjectVersion Version)> ReadResourceTextBoundedAsync(BundleKey key, BundleObjectVersion? expected, long maxBytes, CancellationToken ct, bool verifyReturnedVersion = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (BundleNames.HasDotSegment(key.ToString()))
        {
            throw new FileNotFoundException($"no object under '{key}'", key.ToString());
        }

        if (!IsKeyAllowed(key, out var reason))
        {
            throw new UnauthorizedAccessException(reason);
        }

        var limits = maxBytes < Options.Limits.MaxObjectBytes ? Options.Limits with { MaxObjectBytes = maxBytes } : Options.Limits;
        try
        {
            return await ReadTextAtAsync(Provider, key, limits, new byte[ReadChunkBytes], expected, ct, verifyReturnedVersion: verifyReturnedVersion).ConfigureAwait(false);
        }
        catch (FileNotFoundException) when (verifyReturnedVersion)
        {
            throw;
        }
        catch (BundleVersionMismatchException)
        {
            throw;
        }
        catch (BundleAccessRefusedException e)
        {
            throw new UnauthorizedAccessException($"access to '{key}' was refused by the provider", e);
        }
        catch (BundleObjectNotFoundException e)
        {
            throw new FileNotFoundException($"no object under '{key}'", key.ToString(), e);
        }
        catch (BundleObjectTooLargeException)
        {
            throw;
        }
        catch (BundleProviderException e)
        {
            // The provider failed, not the object (#247): a global failure, as for the load.
            throw Translate(e, key);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new UnauthorizedAccessException($"access to '{key}' was denied ({e.GetType().Name})", e);
        }
        catch (IOException e) when (StorageFailure.IsStorageFailure(e))
        {
            throw StorageFailed(e, key);
        }
        catch (IOException e)
        {
            throw new IOException($"I/O error reading '{key}' ({e.GetType().Name})", e);
        }
    }

    /// <summary>
    /// A raw I/O failure of the storage itself (<see cref="StorageFailure"/>, #247) as a global
    /// failure: the message names the key and the exception type only (spec §7), the cause is
    /// the inner exception.
    /// </summary>
    private static BundleLoadException StorageFailed(IOException e, BundleKey key) =>
        new($"provider failure reading '{key}' ({e.GetType().Name})", e);

    /// <summary>
    /// Builds the outbound link and backlink maps for all concepts.
    /// <para>
    /// Called by <see cref="Load(IBundleProvider, BundleLoadOptions?)"/>. It is internal rather than private so that
    /// <c>BundleBacklinksScaleTests</c> can run it on in-memory concepts at a scale
    /// no test should write to disk. Being internal also makes it callable from
    /// every assembly this one grants <c>InternalsVisibleTo</c> (<c>okf</c>,
    /// <c>okf-render</c>, <c>OKF4net.Agents</c>, <c>OKF4net.Catalog</c>,
    /// <c>OKF4net.Viewer</c>), but only the tests call it.
    /// </para>
    /// <para>
    /// Precondition, not checked: <paramref name="concepts"/> and <paramref name="index"/>
    /// come from the same snapshot, with <paramref name="index"/> mapping every id in
    /// <paramref name="concepts"/>, as <see cref="Load(IBundleProvider, BundleLoadOptions?)"/> builds them. The index decides
    /// whether a link target exists; a mismatched pair gives wrong existence flags and
    /// backlinks, with no error.
    /// </para>
    /// </summary>
    internal static (Dictionary<ConceptId, SnapshotList<ResolvedLink>> Outbound, Dictionary<ConceptId, SnapshotList<ConceptId>> Backlinks) BuildGraph(
        List<Concept> concepts,
        Dictionary<ConceptId, int> index,
        List<IReadOnlyList<ConceptLink>>? scannedLinks = null,
        IReadOnlyList<BundleKey>? listedKeys = null,
        Bundle? snapshot = null,
        CancellationToken ct = default)
    {
        var outbound = new Dictionary<ConceptId, SnapshotList<ResolvedLink>>();
        var backlinks = new Dictionary<ConceptId, List<ConceptId>>();
        // An ordinal snapshot of the listing answers both exact-file and directory-prefix
        // queries without provider I/O or a scan of all paths for each link.
        var listing = listedKeys?.ToArray() ?? [];
        var names = listing.Select(key => key.ToString()).ToArray();
        Array.Sort(names, listing, StringComparer.Ordinal);
        Func<BundleKey, CancellationToken, ValueTask<ResourceResolutionStatus>> probeListed = ProbeListedResource;

        // The (target, source) edges already credited as backlinks. A source is
        // added to a target's list only on its first citation of that target, so
        // each list stays de-duplicated in first-citation order, i.e. in concept
        // order; the set makes that membership test O(1) where a scan of the
        // list was quadratic in a target's citer count (#148). It is exactly
        // equivalent to scanning the list, since a target's list holds precisely
        // the sources recorded in the set for that target -- including when two
        // concepts share an id, which Load does not prevent.
        var credited = new HashSet<(ConceptId Target, ConceptId Source)>();

        for (var i = 0; i < concepts.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var c = concepts[i];
            var resolved = new List<ResolvedLink>();
            var sourceKey = c.Key ?? c.Id.ToKey();

            // The load scanned each concept's links already (one per concept, in the same order); anything else scans here.
            foreach (var link in scannedLinks?[i] ?? c.Document.Links())
            {
                var path = link.ResolvePath(sourceKey);
                if (path.Kind is not (PathResolutionKind.Key or PathResolutionKind.Directory)
                    || (path.Key is { } key && BundleNames.HasDotSegment(key.ToString())))
                {
                    continue;
                }

                var (kind, targetKey, target) = Classify(path);
                Add(new ResolvedLink(target, kind == LinkTargetKind.Concept, link.Text, link.Target)
                {
                    Key = targetKey,
                    TargetKind = kind,
                });
            }

            if (snapshot is not null)
            {
                // OKF v0.3 §6.4: body links precede the edges from the uniquely labelled §6.2 fields.
                var isAttestedComputation = c.Document.StoredFrontmatter.IsAttestedComputation;
                foreach (var resource in c.Document.FrontmatterResources())
                {
                    if (resource.Kind == FrontmatterResourceKind.ScopeDescriptor)
                    {
                        continue;
                    }

                    var isReplacement = resource.Field == "superseded_by";
                    if (isReplacement && resource.RawPath.AsSpan().Trim().Contains(' '))
                    {
                        snapshot._replacementPaths[c.Id] = (default, true);
                        continue;
                    }

                    // This probe completes synchronously against the loaded listing. The same
                    // resolver and §12.1 fallback also serve live provider resource lookups.
                    // Retain §10.2 run instructions for the write guard without opening
                    // or pinning them as part of the executable resource survey.
                    var declaredKeys = isAttestedComputation && resource.Field == "executor.resource"
                        ? snapshot._declaredComputationKeys
                        : null;
                    var (path, status) = snapshot.ResolveResourceAsync(c, resource.RawPath, probeListed, ct, declaredKeys).GetAwaiter().GetResult();
                    var (kind, targetKey, target) = status is ResourceResolutionStatus.Resolved or ResourceResolutionStatus.Missing
                        ? Classify(path)
                        : (LinkTargetKind.Missing, null, null);

                    if (status == ResourceResolutionStatus.Resolved && kind == LinkTargetKind.Concept)
                    {
                        Add(new ResolvedLink(target, true, resource.Field, resource.RawPath)
                        {
                            Field = resource.Field,
                            Key = targetKey,
                            TargetKind = kind,
                        });
                    }

                    if (isReplacement)
                    {
                        var malformed = path.Kind == PathResolutionKind.Unresolvable;
                        var step = c.Document.StoredFrontmatter.Lifecycle.Status == ConceptStatus.Deprecated && !malformed
                            ? (status, kind) switch
                            {
                                (ResourceResolutionStatus.Resolved, LinkTargetKind.Concept) => new(target, ReplacementReason.Followed),
                                (ResourceResolutionStatus.Missing, LinkTargetKind.Missing) => new(null, ReplacementReason.Missing),
                                _ => new ReplacementResult(null, ReplacementReason.NotAConcept),
                            }
                            : default;
                        snapshot._replacementPaths[c.Id] = (step, malformed);
                    }
                }
            }

            outbound[c.Id] = resolved.Count == 0 ? SnapshotList<ResolvedLink>.Empty : new SnapshotList<ResolvedLink>(resolved);

            void Add(ResolvedLink link)
            {
                resolved.Add(link);
                if (!link.Exists || link.Target is not { } target || !credited.Add((target, c.Id)))
                {
                    return;
                }

                if (!backlinks.TryGetValue(target, out var entry))
                {
                    entry = [];
                    backlinks[target] = entry;
                }

                entry.Add(c.Id);
            }
        }

        return (outbound, backlinks.ToDictionary(pair => pair.Key, pair => new SnapshotList<ConceptId>(pair.Value)));

        (LinkTargetKind Kind, BundleKey? Key, ConceptId? Target) Classify(PathResolution path)
        {
            var target = path is { Kind: PathResolutionKind.Key, Key: { } key } ? ConceptLink.ConceptTarget(key) : null;
            var (kind, listedKey) = ClassifyLinkTarget(path, target, index, names, listing);
            return (kind, listedKey, kind == LinkTargetKind.Directory ? null : target);
        }

        ValueTask<ResourceResolutionStatus> ProbeListedResource(BundleKey candidate, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!snapshot!.IsKeyAllowed(candidate, out _))
            {
                return ValueTask.FromResult(ResourceResolutionStatus.Unsafe);
            }

            var (kind, _, _) = Classify(new(PathResolutionKind.Key, candidate));
            return ValueTask.FromResult(kind is LinkTargetKind.Missing or LinkTargetKind.Directory ? ResourceResolutionStatus.Missing : ResourceResolutionStatus.Resolved);
        }
    }

    private static (LinkTargetKind Kind, BundleKey? Key) ClassifyLinkTarget(
        PathResolution path, ConceptId? target, Dictionary<ConceptId, int> index, string[] names, BundleKey[] listing)
    {
        if (path.Kind == PathResolutionKind.Directory || path.Key is not { } key)
        {
            return (LinkTargetKind.Directory, path.Key);
        }

        var file = Array.BinarySearch(names, key.ToString(), StringComparer.Ordinal);
        // Share the listing's key with every link to that file.
        var listedKey = file >= 0 ? listing[file] : key;

        if (target is not null && index.ContainsKey(target))
        {
            return (LinkTargetKind.Concept, listedKey);
        }

        if (file >= 0)
        {
            return (key.IsMarkdown ? LinkTargetKind.NonConceptFile : LinkTargetKind.Asset, listedKey);
        }

        var prefix = key + "/";
        var firstChild = ~Array.BinarySearch(names, prefix, StringComparer.Ordinal);
        var kind = firstChild < names.Length && names[firstChild].StartsWith(prefix, StringComparison.Ordinal)
            ? LinkTargetKind.Directory
            : LinkTargetKind.Missing;
        return (kind, key);
    }
}
