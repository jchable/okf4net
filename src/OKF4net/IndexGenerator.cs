// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.RegularExpressions;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>
/// Generation of <c>index.md</c> directory listings (OKF v0.3 §8). Regeneration keeps
/// a subdirectory's non-empty description from an existing parent entry whose link
/// resolves to the directory or its <c>index.md</c> only when the description
/// computed before carry-over has the default fallback prefix <c>Contains N: </c>
/// (one or more digits, then a colon and space) and the existing description falls
/// outside that pattern. Otherwise, the entry is written with the description
/// synthesized from the descriptions written in its child entries. Concept
/// descriptions come from frontmatter.
///
/// Some producers synthesize subdirectory descriptions with an LLM; since
/// OKF tooling must not require any particular model or network access, the
/// description synthesizer here is a pluggable delegate with a deterministic,
/// dependency-free default (<see cref="DefaultSynthesize"/>).
/// </summary>
public static class IndexGenerator
{
    private const string IndexFile = "index.md";

    /// <summary>
    /// A synthesizer for subdirectory descriptions: given the directory's
    /// path (relative to the bundle root) and its child (title, description)
    /// pairs, returns a one-line description.
    /// </summary>
    public delegate string Synthesize(string relativeDir, IReadOnlyList<(string Title, string Description)> children);

    /// <summary>
    /// Builds the markdown text of an <c>index.md</c> from a set of entries:
    /// entries are grouped by type under <c>#</c>-headings (types sorted
    /// ascending, ordinal), and within each group sorted by title
    /// (case-insensitive). Titles and descriptions are folded to one line. Titles
    /// are escaped and descriptions retain their Markdown syntax (OKF v0.3 §8).
    /// </summary>
    public static string BuildIndexText(IReadOnlyList<IndexEntry> entries)
    {
        var grouped = new SortedDictionary<string, List<IndexEntry>>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            var key = e.Type.Length == 0 ? "Other" : e.Type;
            if (!grouped.TryGetValue(key, out var list))
            {
                list = [];
                grouped[key] = list;
            }

            list.Add(e);
        }

        var sections = new List<string>();
        foreach (var (typ, items) in grouped)
        {
            // Stable sort by lowercased title, using UnicodeCaseFold for full
            // Unicode case folding over the Basic Multilingual Plane rather
            // than string.ToLowerInvariant()/StringComparer.Ordinal, which
            // handle characters like U+0130 (İ) and code points outside the
            // Basic Multilingual Plane differently -- see UnicodeCaseFold's doc
            // comments.
            var sorted = items
                .Select((item, ordinal) => (item, ordinal))
                .OrderBy(x => UnicodeCaseFold.ToLowercase(x.item.Title), Comparer<string>.Create(UnicodeCaseFold.CompareCodePoints))
                .ThenBy(x => x.ordinal)
                .Select(x => x.item)
                .ToList();

            var lines = new List<string> { $"# {typ}", string.Empty };
            foreach (var item in sorted)
            {
                var title = EscapeEntryText(FoldWhitespace(item.Title));
                var description = FoldWhitespace(item.Description);
                var suffix = description.Length == 0 ? string.Empty : $" - {description}";
                lines.Add($"* [{title}]({item.Link}){suffix}");
            }

            sections.Add(string.Join('\n', lines));
        }

        return string.Join("\n\n", sections) + "\n";
    }

    /// <summary>
    /// The default, deterministic synthesizer: lists the child titles. Used
    /// when no custom (e.g. LLM-backed) synthesizer is supplied.
    /// </summary>
    public static string DefaultSynthesize(string relativeDir, IReadOnlyList<(string Title, string Description)> children)
    {
        if (children.Count == 0)
        {
            return string.Empty;
        }

        var titles = children.Select(c => c.Title);
        return $"Contains {children.Count}: {string.Join(", ", titles)}.";
    }

    /// <summary>
    /// Regenerates every <c>index.md</c> in the bundle using
    /// <see cref="DefaultSynthesize"/> when synthesis is needed.
    /// </summary>
    public static IReadOnlyList<string> RegenerateIndexes(string bundleRoot) =>
        RegenerateIndexesWith(bundleRoot, DefaultSynthesize);

    /// <summary>
    /// Test-only hook invoked once per directory about to get its
    /// <c>index.md</c>, after its entries are known and before that
    /// <c>index.md</c> is read and written through the provider -- where the
    /// provider's late guards run (see <see cref="RegenerateIndexesWith(string, Synthesize)"/>'s
    /// remarks). Its argument is the directory's display path: the bundle root, or
    /// the root followed by the directory's segments joined with the OS separator.
    /// Used by <c>IndexTests</c> to deterministically substitute a directory that
    /// was listed as a real one with a junction/symlink, in the exact narrow window
    /// such a race would need to land in. <c>internal</c> rather than
    /// test-conditional compilation, consistent with this assembly's
    /// <c>InternalsVisibleTo</c> grant to <c>OKF4net.Tests</c>. No-op (null) in
    /// production.
    /// </summary>
    internal static Action<string>? BeforeLateReparseCheckForTest { get; set; }

    /// <summary>
    /// Regenerates every <c>index.md</c> in the bundle, using the supplied
    /// synthesizer when a subdirectory's description needs synthesis.
    ///
    /// Directories are processed deepest-first so a parent index can reuse
    /// the descriptions computed for its children. Directories with no concept
    /// anywhere below them keep any existing index untouched. Non-concepts and
    /// reserved files are not listed (OKF v0.3 §3.1–§3.2). A subdirectory whose
    /// <c>.md</c> files are all non-concepts or reserved is not listed, unless it has
    /// an index of its own; one with no <c>.md</c> file at all is. Also skipped is
    /// every file or directory below the root whose name
    /// starts with a dot (<c>.git</c>, <c>.github</c>): it is neither listed
    /// nor indexed, and an <c>index.md</c> already inside one is left as it is.
    /// Returns the paths of the index files written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Runs through a <see cref="FileSystemBundleProvider"/> over
    /// <paramref name="bundleRoot"/> (trailing separators trimmed), exactly as
    /// <see cref="RegenerateIndexesWith(IBundleProvider, Synthesize, BundleLoadOptions?)"/>
    /// does with the default <see cref="BundleLoadOptions"/>; each returned path is
    /// that root followed by the <c>index.md</c>'s key segments joined with the OS
    /// separator, in the order the files were written. <paramref name="synthesize"/>
    /// receives the directory's path relative to the root with the OS separator
    /// (<c>a\b</c> on Windows). A <paramref name="bundleRoot"/> that is not an
    /// existing directory gives an empty list.
    /// </para>
    /// <para>
    /// <b>Reparse-point safety.</b> The bundle is listed by the provider's walk,
    /// which skips every symlink and junction under the root (never follows one)
    /// and refuses to enter a directory it cannot inspect; so a linked
    /// directory is neither indexed nor referenced. Every <c>index.md</c> is then
    /// read and written by the provider, whose guards are STRICT
    /// (<see cref="ReparsePoints.IsReparsePointOrUninspectable"/>) and run at the
    /// moment of the access: the whole path from the root, the <c>index.md</c>
    /// entry itself, again under the commit lock right before the commit. A
    /// directory replaced by a link, or an <c>index.md</c> planted as one, after
    /// the listing is refused there, and that <c>index.md</c> is SKIPPED (not in
    /// the returned list); regeneration continues with the remaining directories.
    /// The bundle root itself is never inspected: a symlinked or mounted root is a
    /// legitimate setup and is indexed like any other.
    /// </para>
    /// <para>
    /// <b>Root frontmatter (OKF v0.3 §8.1).</b> Regeneration preserves the entire existing block,
    /// including every key and its spelling, tags, anchors, comments and line breaks. The listing
    /// takes the file's line breaks. A listing that has not changed leaves every byte after the
    /// closing fence. When the root has no block, this overload writes the listing alone, as it
    /// does for every subdirectory index.
    /// </para>
    /// <para>
    /// <b>Atomic, conditional writes.</b> Each <c>index.md</c> is committed
    /// atomically, conditioned on the version just read (or on its absence), and a
    /// conflict with another writer is retried, at most three attempts in all, reading again
    /// each time. A regeneration relies on the provider to coordinate each commit.
    /// The filesystem provider coordinates cooperating writers across processes
    /// when its local lock cache is available (see <see cref="FileSystemBundleProvider.WriteAsync"/>).
    /// </para>
    /// <para>
    /// <b>Failures.</b> A root <c>index.md</c> that cannot be read or parsed, or that has no
    /// frontmatter block while its first non-blank line only looks like a fence (line 1 a
    /// <c>---</c> followed by blanks or a comment, indented, or after a byte-order mark; or, after
    /// blank lines, such a line or a <c>---</c> opening lines that hold a mapping or a key),
    /// or whose frontmatter cannot be preserved by the edit, is left untouched and skipped.
    /// Any other failure — an I/O error, a name the storage
    /// cannot hold, a write that kept conflicting — propagates and ends the run, as
    /// an I/O error did before the provider: the <c>index.md</c> files written
    /// until then stay written (none, when a concept could not be read: every read
    /// precedes the first write). A name the storage cannot hold ends the run with a
    /// <see cref="BundleWriteConflictException"/> whose reason is
    /// <see cref="BundleWriteConflictReason.NameUnavailable"/>, in two cases: a
    /// directory named <c>index.md</c> with files under it, and, on a volume that
    /// folds case (NTFS, the default macOS volume), a file whose name differs from
    /// <c>index.md</c> only in case (a root <c>Index.md</c>, or <c>sub/Index.md</c>).
    /// The second is deliberate, a failure that fails closed: the case variant is
    /// never written through and keeps its bytes and its name, where the write that
    /// preceded the provider overwrote it (after listing it as a document in its own
    /// <c>index.md</c>); a silent skip would leave the directory's <c>index.md</c>
    /// unwritten with no signal. The same goes for a non-root <c>index.md</c> that exists but
    /// cannot be read (mode 0200, an ACL denying ReadData, or larger than
    /// <see cref="BundleLimits.MaxObjectBytes"/>): its version is read before it is
    /// replaced, so the raw <see cref="UnauthorizedAccessException"/> or
    /// <see cref="BundleObjectTooLargeException"/> ends the run, where the write that
    /// preceded the provider replaced such a file without reading it.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> RegenerateIndexesWith(string bundleRoot, Synthesize synthesize) =>
        RegenerateIndexesWith(bundleRoot, synthesize, out _);

    /// <summary>
    /// <see cref="RegenerateIndexesWith(string, Synthesize)"/>, also giving the reason a root
    /// <c>index.md</c> was left as it is (a read, parse or edit refusal, or a first non-blank
    /// line that only looks like a fence), or <see langword="null"/> when none was: the
    /// <c>string</c> overloads skip it silently, and <c>okf index</c> always says why.
    /// The reason names index.md and its cause, never the file's content.
    /// </summary>
    internal static IReadOnlyList<string> RegenerateIndexesWith(string bundleRoot, Synthesize synthesize, out string? rootLeft)
    {
        rootLeft = null;
        if (!Directory.Exists(bundleRoot))
        {
            return [];
        }

        // §8: a trailing separator is trimmed (ReparsePoints.CanonicalizeRoot), so the
        // display paths below are the same for "dir" and "dir\".
        var root = ReparsePoints.CanonicalizeRoot(bundleRoot);
        string? left = null;
        var report = Regenerate(new FileSystemBundleProvider(root), synthesize, BundleLoadOptions.Default, legacy: true, reason => left = reason);
        rootLeft = left;
        return [.. report.Written.Select(key => BundleDisplayPath.Compose(root, key))];
    }

    /// <summary>
    /// Regenerates every <c>index.md</c> of the bundle held by <paramref name="provider"/>
    /// with <see cref="DefaultSynthesize"/>; see
    /// <see cref="RegenerateIndexesWith(IBundleProvider, Synthesize, BundleLoadOptions?)"/>.
    /// </summary>
    /// <param name="provider">Where the bundle is read and written.</param>
    /// <param name="options">The key policy and bounds the bundle is loaded with; <see langword="null"/>: <see cref="BundleLoadOptions.Default"/>.</param>
    /// <returns>The keys written, in order, and the <c>index.md</c> keys that could not be written, with why.</returns>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    public static BundleWriteReport RegenerateIndexes(IBundleProvider provider, BundleLoadOptions? options = null) =>
        RegenerateIndexesWith(provider, DefaultSynthesize, options);

    /// <inheritdoc cref="RegenerateIndexes(IBundleProvider, BundleLoadOptions?)"/>
    /// <param name="provider">Where the bundle is read and written.</param>
    /// <param name="options">The key policy and bounds, or <see langword="null"/> for the defaults.</param>
    /// <param name="indexOptions">Options for the generated indexes, or <see langword="null"/> for the defaults.</param>
    public static BundleWriteReport RegenerateIndexes(IBundleProvider provider, BundleLoadOptions? options, IndexOptions? indexOptions) =>
        RegenerateIndexesWith(provider, DefaultSynthesize, options, indexOptions);

    /// <summary>
    /// Regenerates every <c>index.md</c> of the bundle held by <paramref name="provider"/>
    /// (spec §8, §9): the bundle is listed and validated as a load under
    /// <paramref name="options"/> does. Each directory containing a concept at any
    /// depth gets an index of its direct concepts and of its subdirectories (OKF v0.3
    /// §3.1–§3.2). A subdirectory is listed if it contains a concept, already has an
    /// <c>index.md</c>, or holds no <c>.md</c> object at all (assets only).
    /// An existing index in a directory with no concept is left untouched; a key
    /// with a segment starting with a dot takes no part in either —
    /// deepest-first, and each <c>index.md</c> is written through the provider,
    /// conditioned on the version read (<see cref="BundleWriteCondition.IfMatch"/>, or
    /// <see cref="BundleWriteCondition.MustNotExist"/> for a new one), a creation first
    /// passing the tree check every creation of the core passes. A conflict is retried
    /// (at most three attempts in all), reading again each time.
    /// </summary>
    /// <param name="provider">Where the bundle is read and written.</param>
    /// <param name="synthesize">The subdirectory-description synthesizer; it receives the directory's key prefix with <c>/</c> as separator (<c>a/b</c>).</param>
    /// <param name="options">The key policy and bounds the bundle is loaded with; <see langword="null"/>: <see cref="BundleLoadOptions.Default"/>.</param>
    /// <returns>
    /// The keys written, in order, and one failure per <c>index.md</c> that was not:
    /// refused by the key policy of <paramref name="options"/> (a host's own validator
    /// included; that <c>index.md</c> is neither read nor written), refused by the provider (a
    /// link on its path), a name the storage cannot hold or a creation the tree check refuses, a
    /// write that kept conflicting, an I/O error, or a root <c>index.md</c> that could not be
    /// read, parsed or edited (left untouched). The reasons are library-authored, but for the key
    /// policy's own reason. A failure of one write ends nothing: the other directories are written.
    /// </returns>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted.</exception>
    /// <exception cref="BundleProviderException">Listing the bundle failed or exceeded a bound of <paramref name="options"/>, or a concept could not be read (nothing is written: every read precedes the first write). A concept that no longer exists, or whose content is unusable (too large, not valid UTF-8, unparsable frontmatter, no conformant <c>type</c>), is left out of its index instead.</exception>
    /// <exception cref="IOException">Listing the bundle or reading a concept failed; nothing was written.</exception>
    /// <exception cref="UnauthorizedAccessException">Reading a concept was refused; nothing was written.</exception>
    public static BundleWriteReport RegenerateIndexesWith(IBundleProvider provider, Synthesize synthesize, BundleLoadOptions? options = null) =>
        RegenerateIndexesWith(provider, synthesize, options, null);

    /// <inheritdoc cref="RegenerateIndexesWith(IBundleProvider, Synthesize, BundleLoadOptions?)"/>
    /// <param name="provider">Where the bundle is read and written.</param>
    /// <param name="synthesize">The subdirectory-description synthesizer.</param>
    /// <param name="options">The key policy and bounds, or <see langword="null"/> for the defaults.</param>
    /// <param name="indexOptions">Options for the generated indexes, or <see langword="null"/> for the defaults.</param>
    public static BundleWriteReport RegenerateIndexesWith(IBundleProvider provider, Synthesize synthesize, BundleLoadOptions? options, IndexOptions? indexOptions)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.Capabilities.CanWrite)
        {
            throw new BundleReadOnlyException(provider.Id);
        }

        ArgumentNullException.ThrowIfNull(synthesize);
        return Regenerate(provider, synthesize, options ?? BundleLoadOptions.Default, legacy: false, okfVersionWhenAbsent: indexOptions?.OkfVersionWhenAbsent);
    }

    /// <summary>
    /// The regeneration behind both families of overloads. <paramref name="legacy"/> is the
    /// <c>string</c> overloads' contract: an <c>index.md</c> key the policy refuses, a provider
    /// refusal (<see cref="BundleAccessRefusedException"/>, a STRICT guard) and an unreadable root
    /// <c>index.md</c> skip that directory silently,
    /// and every other failure propagates, ending the run; <c>relativeDir</c> uses the OS
    /// separator. Otherwise every per-directory failure becomes a <see cref="BundleWriteFailure"/>
    /// and the run goes on; <c>relativeDir</c> uses <c>/</c>. In <paramref name="legacy"/> mode,
    /// <paramref name="onRootLeft"/> receives the reason a root <c>index.md</c> that could not be
    /// read, parsed or edited, or whose first non-blank line only looks like a fence, was skipped
    /// (the report does not carry it).
    /// </summary>
    internal static BundleWriteReport Regenerate(IBundleProvider provider, Synthesize synthesize, BundleLoadOptions options, bool legacy, Action<string>? onRootLeft = null, string? okfVersionWhenAbsent = null)
    {
        // The synchronous regeneration serves only a provider that completes before it returns
        // (#152); refused before any listing or write.
        SyncBridge.RequireSynchronousProvider(provider);
        return SyncBridge.Run(RegenerateAsync(provider, synthesize, options, legacy, synchronous: true, CancellationToken.None, onRootLeft, okfVersionWhenAbsent));
    }

    /// <summary>
    /// <see cref="RegenerateIndexes(IBundleProvider, BundleLoadOptions?)"/> without the blocking
    /// (#152): the same regeneration, the provider asked asynchronously. A cancellation before the
    /// first index is written ends with an <see cref="OperationCanceledException"/>; one that
    /// arrives after stops the run between two indexes and returns the report: what was written,
    /// and the directories not attempted as failures (<c>not attempted (cancelled)</c>).
    /// </summary>
    /// <param name="provider">Where the bundle is read and the indexes are written.</param>
    /// <param name="options">The key policy, extra validators and bounds, or <see langword="null"/> for the defaults.</param>
    /// <param name="ct">Cancels the run, as above.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted. Thrown at the call, not delivered through the returned task (unlike the writer's asynchronous methods): an invalid use of the API, refused before anything starts.</exception>
    public static ValueTask<BundleWriteReport> RegenerateIndexesAsync(IBundleProvider provider, BundleLoadOptions? options = null, CancellationToken ct = default) =>
        RegenerateIndexesWithAsync(provider, DefaultSynthesize, options, ct);

    /// <inheritdoc cref="RegenerateIndexesAsync(IBundleProvider, BundleLoadOptions?, CancellationToken)"/>
    /// <param name="provider">Where the bundle is read and written.</param>
    /// <param name="options">The key policy and bounds, or <see langword="null"/> for the defaults.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <param name="indexOptions">Options for the generated indexes, or <see langword="null"/> for the defaults.</param>
    public static ValueTask<BundleWriteReport> RegenerateIndexesAsync(IBundleProvider provider, BundleLoadOptions? options, CancellationToken ct, IndexOptions? indexOptions) =>
        RegenerateIndexesWithAsync(provider, DefaultSynthesize, options, ct, indexOptions);

    /// <summary>
    /// <see cref="RegenerateIndexesWith(IBundleProvider, Synthesize, BundleLoadOptions?)"/> without the blocking (#152), cancellable as <see cref="RegenerateIndexesAsync(IBundleProvider, BundleLoadOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="provider">Where the bundle is read and the indexes are written.</param>
    /// <param name="synthesize">Produces the description of a directory with several entries.</param>
    /// <param name="options">The key policy, extra validators and bounds, or <see langword="null"/> for the defaults.</param>
    /// <param name="ct">Cancels the run, as <see cref="RegenerateIndexesAsync(IBundleProvider, BundleLoadOptions?, CancellationToken)"/> says.</param>
    /// <exception cref="BundleReadOnlyException">The provider cannot write; nothing was attempted. Thrown at the call, as for <see cref="RegenerateIndexesAsync(IBundleProvider, BundleLoadOptions?, CancellationToken)"/>.</exception>
    public static ValueTask<BundleWriteReport> RegenerateIndexesWithAsync(IBundleProvider provider, Synthesize synthesize, BundleLoadOptions? options = null, CancellationToken ct = default) =>
        RegenerateIndexesWithAsync(provider, synthesize, options, ct, null);

    /// <inheritdoc cref="RegenerateIndexesWithAsync(IBundleProvider, Synthesize, BundleLoadOptions?, CancellationToken)"/>
    /// <param name="provider">Where the bundle is read and written.</param>
    /// <param name="synthesize">The subdirectory-description synthesizer.</param>
    /// <param name="options">The key policy and bounds, or <see langword="null"/> for the defaults.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <param name="indexOptions">Options for the generated indexes, or <see langword="null"/> for the defaults.</param>
    public static ValueTask<BundleWriteReport> RegenerateIndexesWithAsync(IBundleProvider provider, Synthesize synthesize, BundleLoadOptions? options, CancellationToken ct, IndexOptions? indexOptions)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.Capabilities.CanWrite)
        {
            throw new BundleReadOnlyException(provider.Id);
        }

        ArgumentNullException.ThrowIfNull(synthesize);
        return RegenerateAsync(provider, synthesize, options ?? BundleLoadOptions.Default, legacy: false, synchronous: false, ct, okfVersionWhenAbsent: indexOptions?.OkfVersionWhenAbsent);
    }

    /// <summary>
    /// The regeneration, as <see cref="Regenerate"/> describes it. In <paramref name="legacy"/>
    /// mode, <paramref name="onRootLeft"/> receives the reason a root <c>index.md</c> that could not be
    /// read, parsed or edited, or whose first non-blank line only looks like a fence, was skipped
    /// (the report does not carry it).
    /// <paramref name="pathFreeStorageErrors"/> translates raw provider failures before they reach
    /// the tool while retaining the legacy skip and stop rules.
    /// </summary>
    internal static async ValueTask<BundleWriteReport> RegenerateAsync(IBundleProvider provider, Synthesize synthesize, BundleLoadOptions options, bool legacy, bool synchronous, CancellationToken ct, Action<string>? onRootLeft = null, string? okfVersionWhenAbsent = null,
        Action<BundleKey>? guardWrite = null, bool pathFreeStorageErrors = false)
    {
        var limits = options.Limits;
        var validator = new BundleKeyValidator(provider.NativeConstraints, options.KeyPolicy, options.ExtraKeyValidators);
        var tree = new Dictionary<string, Dictionary<string, Child>>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        var existingIndexes = new HashSet<string>(StringComparer.Ordinal);
        var markdownDirectories = new HashSet<string>(StringComparer.Ordinal);
        var documents = new Dictionary<string, IndexEntry>(StringComparer.Ordinal);

        // Listing and reading, inside one provider scope (each directory listed once): the
        // keys a load would accept, then every .md child's entry. Nothing is written yet.
        using (ProviderScopes.Begin(provider))
        {
            var (treeInput, overLength) = await StorageFailureException.TranslateAsync(
                () => Bundle.ListNamesAsync(provider, limits, ct), "the bundle", read: true, pathFreeStorageErrors).ConfigureAwait(false);
            var chunk = new byte[Bundle.ReadChunkBytes];
            foreach (var key in validator.ValidateTree(treeInput, overLength).Accepted)
            {
                var segments = key.Segments;
                // OKF v0.3 §3.1–§3.2: reserved files never become entries, and the
                // shared type predicate decides whether a readable document is a concept.
                var entry = key.IsMarkdown && key.Name is not (IndexFile or "log.md")
                    ? await StorageFailureException.TranslateAsync(() => ReadEntryAsync(provider, key, limits, chunk, ct),
                        $"'{key}'", read: true, pathFreeStorageErrors).ConfigureAwait(false)
                    : null;
                if (entry is not null)
                {
                    documents[key.ToString()] = entry;
                }

                if (key.Name == IndexFile)
                {
                    existingIndexes.Add(key.Parent?.ToString() ?? string.Empty);
                }

                for (var depth = 0; depth < segments.Count; depth++)
                {
                    var parent = string.Join('/', segments.Take(depth));
                    if (!tree.TryGetValue(parent, out var children))
                    {
                        children = new Dictionary<string, Child>(StringComparer.Ordinal);
                        tree[parent] = children;
                    }

                    var leaf = depth == segments.Count - 1;
                    children.TryGetValue(segments[depth], out var child);
                    children[segments[depth]] = leaf ? child with { IsObject = true } : child with { IsPrefix = true };
                    if (key.IsMarkdown)
                    {
                        markdownDirectories.Add(parent);
                    }

                    if (entry is not null)
                    {
                        directories.Add(parent);
                    }
                }
            }
        }

        // Deepest-first; ties broken by path for determinism.
        var order = directories.ToList();
        order.Sort((a, b) =>
        {
            var cmp = Depth(b).CompareTo(Depth(a));
            return cmp != 0 ? cmp : PathOrdering.CompareComponentWise(a, b);
        });

        if (guardWrite is not null)
        {
            // Check the whole regeneration before it can commit its first index.
            foreach (var directory in order)
            {
                guardWrite(IndexKey(directory));
            }
        }

        var written = new List<BundleKey>();
        var failed = new List<BundleWriteFailure>();
        var dirDescriptions = new Dictionary<string, (string Final, Lazy<string>? Computed)>(StringComparer.Ordinal);
        for (var position = 0; position < order.Count; position++)
        {
            var directory = order[position];
            if (ct.IsCancellationRequested)
            {
                // Cancelled: with nothing written it is an ordinary cancellation; after a first
                // index the run stops BETWEEN two indexes and says what it did not attempt.
                if (written.Count == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }

                for (var rest = position; rest < order.Count; rest++)
                {
                    var restKey = IndexKey(order[rest]);
                    failed.Add(new BundleWriteFailure(restKey, "not attempted (cancelled)"));
                }

                break;
            }

            var entries = new List<IndexEntry>();
            Dictionary<string, Lazy<string>>? computedDescriptions = null;
            var names = tree[directory].Keys.ToList();
            names.Sort(PathOrdering.CompareComponentWise);
            foreach (var name in names)
            {
                if (name == IndexFile)
                {
                    continue;
                }

                var child = tree[directory][name];
                var path = directory.Length == 0 ? name : directory + "/" + name;
                if (child.IsObject && MarkdownPaths.HasMarkdownExtension(name))
                {
                    if (documents.TryGetValue(path, out var document))
                    {
                        entries.Add(document);
                    }
                }
                else if (child.IsPrefix && (directories.Contains(path) || existingIndexes.Contains(path) || !markdownDirectories.Contains(path)))
                {
                    var (description, computed) = dirDescriptions.GetValueOrDefault(path);
                    var link = OkfPathResolver.EncodePath($"{name}/{IndexFile}");
                    entries.Add(new IndexEntry("Subdirectories", name, link, description ?? string.Empty));
                    if (computed is not null)
                    {
                        (computedDescriptions ??= new(StringComparer.Ordinal)).Add(link, computed);
                    }
                }
            }

            if (entries.Count == 0)
            {
                continue;
            }

            BeforeLateReparseCheckForTest?.Invoke(directory.Length == 0 ? provider.Location : BundleDisplayPath.Compose(provider.Location, BundleKey.Parse(directory)));

            var indexKey = IndexKey(directory);
            var (writtenEntries, failure) = await WriteIndexAsync(provider, validator, limits, indexKey, isRoot: directory.Length == 0, entries, computedDescriptions, legacy, synchronous, onRootLeft, okfVersionWhenAbsent, written.Count > 0 ? CancellationToken.None : ct, pathFreeStorageErrors).ConfigureAwait(false);
            if (failure is not null)
            {
                if (failure.Length > 0)
                {
                    failed.Add(new BundleWriteFailure(indexKey, failure));
                }

                continue;
            }

            written.Add(indexKey);
            if (directory.Length == 0)
            {
                continue;
            }

            var rel = legacy ? directory.Replace('/', Path.DirectorySeparatorChar) : directory;
            var final = SynthesizeDescription(synthesize, rel, writtenEntries);
            // A parent's carry-over decision uses the pre-carry-over synthesis throughout
            // the subtree. Compute it only if the parent's decision can change the text.
            var computedDescription = computedDescriptions is not null || !entries.SequenceEqual(writtenEntries)
                ? new Lazy<string>(() => SynthesizeDescription(synthesize, rel, entries, computedDescriptions))
                : null;
            dirDescriptions[directory] = (final, computedDescription);
        }

        return new BundleWriteReport(written, [], failed);
    }

    private static BundleKey IndexKey(string directory) =>
        BundleKey.Parse(directory.Length == 0 ? IndexFile : directory + "/" + IndexFile);

    private static string SynthesizeDescription(Synthesize synthesize, string relativeDir, IReadOnlyList<IndexEntry> entries, Dictionary<string, Lazy<string>>? computedDescriptions = null)
    {
        var pairs = entries.Select(entry => (entry.Title, Description: ComputedDescription(entry, computedDescriptions))).ToList();
        return pairs.Count == 1 && pairs[0].Description.Length != 0
            ? pairs[0].Description
            : synthesize(relativeDir, pairs);
    }

    private static string ComputedDescription(IndexEntry entry, Dictionary<string, Lazy<string>>? computedDescriptions) =>
        computedDescriptions?.GetValueOrDefault(entry.Link)?.Value ?? entry.Description;

    /// <summary>
    /// Reads and writes one <c>index.md</c>, retrying a conflict (spec §4, decision B5):
    /// returns the entries used by the successful write and a <see langword="null"/> failure.
    /// On failure, returns the reason it was not written, or an empty
    /// string for a silent skip (<paramref name="legacy"/>: a key the policy refuses, a provider
    /// refusal, an unreadable root, a root the frontmatter edit refuses). In <paramref name="legacy"/>
    /// mode every other failure is thrown. A root skipped because of a read, parse or edit
    /// refusal, or a first non-blank line that only looks like a fence, is reported to <paramref name="onRootLeft"/>.
    /// </summary>
    private static async ValueTask<(IReadOnlyList<IndexEntry> Entries, string? Failure)> WriteIndexAsync(IBundleProvider provider, BundleKeyValidator validator, BundleLimits limits, BundleKey key, bool isRoot, IReadOnlyList<IndexEntry> entries, Dictionary<string, Lazy<string>>? computedDescriptions, bool legacy, bool synchronous, Action<string>? onRootLeft, string? okfVersionWhenAbsent, CancellationToken ct, bool pathFreeStorageErrors)
    {
        // The run's key policy covers the index keys it produces, as it covers every concept the
        // writer writes (spec §2, decision B2): an index.md the validator refuses — a host's own
        // rule included — is neither read nor written, whether it exists or not.
        if (validator.CheckKey(key) is { } refused)
        {
            return ([], legacy ? string.Empty : $"index.md cannot be written under the bundle's key policy: {refused}");
        }

        // Concept links consist of a single encoded segment.
        var hasSubdirectories = entries.Any(entry => entry.Link.Contains('/'));
        var subject = $"'{key}'";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (current, unreadable) = await StorageFailureException.TranslateAsync(
                    () => ReadCurrentIndexAsync(provider, key, isRoot, hasSubdirectories, limits, ct), subject, read: true, pathFreeStorageErrors).ConfigureAwait(false);
                if (unreadable is not null)
                {
                    // A pre-existing root index.md that fails to read or parse (locked by
                    // another process, malformed YAML, bad encoding), or whose first non-blank
                    // line only looks like a fence, is left untouched rather than silently overwritten
                    // frontmatter-free, so a transient read failure or a stray blank can never
                    // drop bundle metadata, including the marker okf-mcp's discovery relies on.
                    if (legacy)
                    {
                        onRootLeft?.Invoke(unreadable);
                    }

                    return ([], legacy ? string.Empty : unreadable);
                }

                var root = current?.Root;
                var previousBody = root?.Body ?? current?.Text;
                var resolvedEntries = hasSubdirectories && previousBody is not null
                    ? CarryOverDescriptions(key, previousBody, entries, computedDescriptions)
                    : entries;
                var body = BuildIndexText(resolvedEntries);
                var content = body;

                // OKF v0.3 §8.1 keeps the whole root frontmatter, including unknown keys and
                // comments. The targeted edit changes only the body (§4, §4.1).
                var wanted = root is { HasFrontmatterBlock: true }
                    ? root.Frontmatter.AsMapping()
                    : null;
                var preserveFrontmatter = wanted is not null;
                if (!preserveFrontmatter && isRoot && okfVersionWhenAbsent is { } version)
                {
                    wanted = new YamlMapping();
                    wanted.Insert("okf_version", new YamlString(version));
                }

                if (wanted is not null)
                {
                    try
                    {
                        content = FrontmatterEdit.Apply(current?.Text ?? string.Empty, wanted, body).Text;
                    }
                    catch (Exception e) when (e is YamlEmitException or DocumentValidationException)
                    {
                        // A root the edit cannot write (a whole re-emission under a tag the
                        // emitter refuses, a candidate that never reads back) is left as it is,
                        // like an unreadable one: the reason names index.md and the exception
                        // type, never the emitter's message, which can quote the file's tag.
                        var left = preserveFrontmatter
                            ? $"the existing index.md was left as it is: its frontmatter could not be preserved ({e.GetType().Name})"
                            : $"index.md was not written: its frontmatter could not be created ({e.GetType().Name})";
                        if (legacy)
                        {
                            onRootLeft?.Invoke(left);
                        }

                        return ([], legacy ? string.Empty : left);
                    }
                }

                if (current is null && await StorageFailureException.TranslateAsync(() => BundleTreeCheck.CheckCreationAsync(provider, validator, key, limits, ct),
                    subject, read: false, pathFreeStorageErrors).ConfigureAwait(false) is { } conflict)
                {
                    return ([], legacy ? throw new BundleWriteConflictException(key, BundleWriteConflictReason.NameUnavailable) : conflict);
                }

                var bytes = OkfEncodings.NoBom.GetBytes(content);
                var condition = current is { } c ? BundleWriteCondition.IfMatch(c.Version) : BundleWriteCondition.MustNotExist;
                await StorageFailureException.TranslateAsync(() => provider.WriteAsync(key, bytes, condition, ct), subject, read: false, pathFreeStorageErrors).ConfigureAwait(false);
                return (resolvedEntries, null);
            }
            catch (BundleProviderException e) when (attempt < BundleConceptWriter.MaxAttempts
                && e is BundleWriteConflictException { Reason: BundleWriteConflictReason.ConditionFailed }
                    or BundleWriteNotCommittedException { InnerException: TimeoutException })
            {
                if (synchronous)
                {
                    Thread.Sleep(BundleConceptWriter.RetryDelay(attempt));
                }
                else
                {
                    await Task.Delay(BundleConceptWriter.RetryDelay(attempt), ct).ConfigureAwait(false);
                }
            }
            catch (BundleWriteConflictException e) when (e.Reason == BundleWriteConflictReason.ConditionFailed && !legacy)
            {
                return ([], $"index.md kept changing while it was being written; the write was refused after {BundleConceptWriter.MaxAttempts} attempts");
            }
            catch (BundleAccessRefusedException e)
            {
                return ([], legacy ? string.Empty : e.Message);
            }
            catch (Exception e) when (!legacy && e is not BundleReadOnlyException && (e is BundleProviderException or IOException or UnauthorizedAccessException))
            {
                return ([], e is BundleProviderException ? e.Message : $"I/O error while regenerating the index ({e.GetType().Name})");
            }
        }
    }

    private static IReadOnlyList<IndexEntry> CarryOverDescriptions(BundleKey indexKey, string body, IReadOnlyList<IndexEntry> entries, Dictionary<string, Lazy<string>>? computedDescriptions)
    {
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        var directory = indexKey.Parent;
        foreach (var (link, description) in LinkScanner.ExtractIndexEntries(body))
        {
            if (description.Length == 0 || HasDefaultDescriptionPrefix(description))
            {
                continue;
            }

            var resolved = link.ResolvePath(indexKey);
            var target = resolved is { Kind: PathResolutionKind.Key, Key.Name: IndexFile }
                ? resolved.Key.Parent
                : resolved.Key;
            if (target is not null && Equals(target.Parent, directory))
            {
                descriptions.TryAdd(OkfPathResolver.EncodePath($"{target.Name}/{IndexFile}"), FoldWhitespace(description));
            }
        }

        return descriptions.Count == 0 ? entries :
            [.. entries.Select(entry => descriptions.TryGetValue(entry.Link, out var description) &&
                description != entry.Description && HasDefaultDescriptionPrefix(ComputedDescription(entry, computedDescriptions))
                ? entry with { Description = description }
                : entry)];
    }

    private static bool HasDefaultDescriptionPrefix(string description) =>
        Regex.IsMatch(description, @"\AContains [0-9]+: ");

    /// <summary>
    /// The <c>index.md</c> under <paramref name="key"/> as it is now: <see langword="null"/>
    /// when there is none; otherwise its version, the text when needed for carry-over or root
    /// metadata, and the parsed root document. <c>Unreadable</c> is the reason a root
    /// <c>index.md</c> that exists is left as it is: it cannot be read, decoded or parsed, or
    /// it has no frontmatter block while its first non-blank line starts with <c>---</c>
    /// (<see cref="OkfDocument.DemotedRootIndexFrontmatterProblem"/>, OKF v0.3 §4 and §8.1).
    /// The reason names the fence problem without quoting the file.
    /// </summary>
    private static async ValueTask<((BundleObjectVersion Version, string? Text, OkfDocument? Root)? Current, string? Unreadable)> ReadCurrentIndexAsync(IBundleProvider provider, BundleKey key, bool isRoot, bool hasSubdirectories, BundleLimits limits, CancellationToken ct)
    {
        try
        {
            if (isRoot || hasSubdirectories)
            {
                try
                {
                    var read = await Bundle.ReadTextAtAsync(provider, key, limits, new byte[Bundle.ReadChunkBytes], null, ct, classifyMarkdownEncoding: !isRoot).ConfigureAwait(false);
                    if (!isRoot)
                    {
                        return ((read.Version, read.Text, null), null);
                    }

                    var document = OkfDocument.Parse(read.Text);
                    if (document.DemotedRootIndexFrontmatterProblem() is { } lookalike)
                    {
                        return (null, "the existing index.md was left as it is: " + lookalike);
                    }

                    return ((read.Version, read.Text, document), null);
                }
                catch (BundleObjectTooLargeException) when (!isRoot)
                {
                    // OKF v0.3 §8.1: only the root needs its existing text to regenerate.
                }
            }

            var obj = await provider.ReadAsync(key, null, ct).ConfigureAwait(false);
            await using (obj.ConfigureAwait(false))
            {
                return ((obj.Version, null, null), null);
            }
        }
        catch (Bundle.MarkdownEncodingException e)
        {
            return ((e.Version, null, null), null);
        }
        catch (BundleObjectNotFoundException)
        {
            return (null, null);
        }
        catch (Exception e) when (isRoot && e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException or DocumentParseException)
        {
            return (null, "the existing index.md could not be read or parsed, so it was left as it is");
        }
    }

    /// <summary>
    /// The index entry of one <c>.md</c> child, or <see langword="null"/> when its CONTENT rules it
    /// out — larger than <see cref="BundleLimits.MaxObjectBytes"/>, not valid UTF-8, frontmatter
    /// that does not parse, no conformant <c>type</c> (v0.3 §3.2) — or that no longer exists (deleted
    /// between the listing and the read, so the index is right without it): such a document is left
    /// out of its directory's index, as a load leaves it out of the concepts. A READ that fails (an I/O,
    /// access or provider failure) is not a verdict on the content and propagates, as
    /// <see cref="Bundle"/>'s own load does: the reads precede every write, so the run ends with
    /// nothing written instead of reporting a success whose index silently omits the concept
    /// (#331's class). The title is the frontmatter's, or the file stem; the link is the
    /// URI-encoded file name (§6).
    /// </summary>
    private static async ValueTask<IndexEntry?> ReadEntryAsync(IBundleProvider provider, BundleKey key, BundleLimits limits, byte[] chunk, CancellationToken ct)
    {
        OkfDocument doc;
        try
        {
            doc = OkfDocument.Parse((await Bundle.ReadTextAtAsync(provider, key, limits, chunk, null, ct).ConfigureAwait(false)).Text);
        }
        catch (Exception e) when (e is BundleObjectNotFoundException or BundleObjectTooLargeException or System.Text.DecoderFallbackException or DocumentParseException)
        {
            return null;
        }

        if (!doc.HasConformantType)
        {
            return null;
        }

        var stem = key.Name[..^3];
        return new IndexEntry(doc.Frontmatter.Type ?? string.Empty, doc.Frontmatter.Title ?? stem,
            OkfPathResolver.EncodePath(key.Name), doc.Frontmatter.Description ?? string.Empty);
    }

    private static string FoldWhitespace(string text) => Regex.Replace(text.Trim(), @"\s+", " ");

    /// <summary>
    /// Escapes a link label so it stays one link: the backslash, the brackets, the backtick and
    /// the angle bracket (each can start a construct that swallows the closing <c>](…)</c>),
    /// and an ampersand only where it starts a character reference.
    /// </summary>
    private static string EscapeEntryText(string text)
    {
        var escaped = text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal)
            .Replace("<", "\\<", StringComparison.Ordinal);
        return Regex.Replace(escaped, "&(?=#?[A-Za-z0-9]+;)", "\\&");
    }

    /// <summary>The number of segments of a key prefix (0 for the root).</summary>
    private static int Depth(string prefix) => prefix.Length == 0 ? 0 : prefix.Count(c => c == '/') + 1;

    /// <summary>What a name stands for under one prefix: an object, the prefix of other keys, or both (a tree the policy lets through).</summary>
    private readonly record struct Child(bool IsObject, bool IsPrefix);
}

/// <summary>Options for regenerating indexes through a bundle provider.</summary>
public sealed class IndexOptions
{
    /// <summary>
    /// The bundle version (<c>major.minor</c>) to write as <c>okf_version</c> (OKF v0.3 §8.1) when generating a root
    /// index that is missing or has no frontmatter. The default, <see langword="null"/>, leaves
    /// the bundle version undeclared in that case. Existing frontmatter is preserved in full.
    /// </summary>
    public string? OkfVersionWhenAbsent { get; init; }
}

/// <summary>
/// One row in a generated index: a <c>(type, title, relative_link,
/// description)</c> tuple.
/// </summary>
/// <param name="Type">The concept type, or <c>"Subdirectories"</c> for a child directory.</param>
/// <param name="Title">Display title before link-label escaping.</param>
/// <param name="Link">Relative link target.</param>
/// <param name="Description">Description (may be empty), folded for display.</param>
public sealed record IndexEntry(string Type, string Title, string Link, string Description);
