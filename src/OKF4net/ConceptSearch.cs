// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Providers;

namespace OKF4net;

/// <summary>A concept matched by <see cref="ConceptSearch"/>, with its score.</summary>
public sealed record ScoredConcept(Concept Concept, int Score);

/// <summary>
/// Full-text scoring of OKF concepts by query terms. Weights: title x3,
/// tags/description x2, body x1, summed over the query's whitespace-separated
/// terms (case-insensitive substring). This is the single shared scorer used
/// by <c>OkfBundleTools</c> (okf_search / context provider) and any other
/// consumer of a bundle's concepts.
/// </summary>
public static class ConceptSearch
{
    private const int EvictableExcerptLimit = 512;
    private static readonly ConceptSearchCoverage ResidentCoverage = new(false, 0, []);
    private static readonly ConceptSearchCoverage EvictableCoverage = new(true, 0, []);

    /// <summary>Searches a loaded bundle and optionally returns a matching body line per hit.</summary>
    /// <remarks>
    /// Exact search costs one read per cold eligible body, with up to
    /// <see cref="BundleLimits.MaxConcurrentRequests"/> bodies read in parallel on an evictable image.
    /// Fast search uses a single view of the cache and scores cold concepts using their metadata.
    /// </remarks>
    /// <param name="bundle">The loaded image to search.</param>
    /// <param name="query">Whitespace-separated, case-insensitive substring terms.</param>
    /// <param name="tag">An optional exact, case-insensitive tag filter.</param>
    /// <param name="includeExcerpts">Whether to include excerpts from matching bodies.</param>
    /// <param name="ct">Cancellation for the search.</param>
    /// <returns>The ordered hits and their body coverage.</returns>
    public static ValueTask<ConceptSearchResult> SearchAsync(
        Bundle bundle, string query, string? tag = null, bool includeExcerpts = false, CancellationToken ct = default) =>
        SearchAsyncCore(bundle, query, tag, includeExcerpts, ct);

    // The optional callback lets tests pause a FAST search immediately before decoding.
    internal static ValueTask<ConceptSearchResult> SearchAsyncCore(
        Bundle bundle, string query, string? tag, bool includeExcerpts, CancellationToken ct, Action? beforeFastDecode = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ct.ThrowIfCancellationRequested();
        if (bundle.UsesEvictableBodies)
        {
            return bundle.Options.BodyOptions!.Search == BundleBodySearchMode.Fast
                ? ValueTask.FromResult(SearchFast(bundle, query, tag, includeExcerpts, ct, beforeFastDecode))
                : SearchEvictableAsync(bundle, query, tag, includeExcerpts, ct);
        }

        var hits = SearchCore(bundle.Concepts, query, tag, includeExcerpts, ct,
            static (match, excerpt) => new ConceptSearchHit(match, excerpt));
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ConceptSearchResult(hits, ResidentCoverage));
    }

    /// <summary>
    /// Scores <paramref name="concepts"/> against <paramref name="query"/>,
    /// optionally pre-filtered to those carrying <paramref name="tag"/>
    /// (<see cref="StringComparison.OrdinalIgnoreCase"/>). The query is split
    /// into terms on whitespace; each term is matched as an
    /// <see cref="StringComparison.OrdinalIgnoreCase"/> substring. A
    /// concept's score is the sum, over all terms, of the weights of every
    /// field the term is found in: title x3, tags/description x2, body x1.
    /// Returns matches (<c>Score &gt; 0</c>) ordered by descending score then
    /// ascending <see cref="ConceptId"/>. An empty/whitespace query (or one
    /// that splits into zero terms) yields an empty list rather than
    /// throwing.
    /// </summary>
    /// <param name="concepts">The candidate concepts to score.</param>
    /// <param name="query">The search query (whitespace-separated, case-insensitive substring terms).</param>
    /// <param name="tag">Optional tag filter: only concepts carrying this tag (OrdinalIgnoreCase).</param>
    /// <exception cref="InvalidOperationException">The candidates belong to an evictable bundle. Use <see cref="SearchAsync"/>.</exception>
    public static IReadOnlyList<ScoredConcept> Search(IEnumerable<Concept> concepts, string query, string? tag = null)
    {
        if (concepts is Bundle.EvictableConceptList)
        {
            throw EvictableSearchRefusal();
        }

        return SearchCore(concepts, query, tag, includeExcerpts: false, CancellationToken.None, static (match, _) => match);
    }

    private static InvalidOperationException EvictableSearchRefusal() =>
        new("The concept body is not resident. Use SearchAsync.");

    private static ConceptSearchResult SearchFast(
        Bundle bundle, string query, string? tag, bool includeExcerpts, CancellationToken ct, Action? beforeDecode)
    {
        var terms = SplitTerms(query);
        if (terms.Length == 0)
        {
            return new ConceptSearchResult([], EvictableCoverage);
        }

        var candidates = Candidates(bundle.Concepts, tag).ToArray();
        var residency = bundle.CaptureBodyResidency(candidates);
        var matches = new List<(ScoredConcept Match, string? Excerpt)>();
        var issues = new List<ConceptBodySearchIssue>();
        var omissions = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var concept = candidates[i];
            var (bytes, changed) = residency[i];
            if (changed)
            {
                issues.Add(new(concept.Id, ConceptBodySearchIssueKind.RefreshNeeded));
            }

            if (bytes is null)
            {
                omissions++;
                AddMatch(matches, concept, terms, default, includeExcerpts: false);
            }
            else
            {
                beforeDecode?.Invoke();
                using var body = new OkfDocument.BodyBuffer(bytes);
                AddMatch(matches, concept, terms, body.Text, includeExcerpts, EvictableExcerptLimit);
            }
        }

        ct.ThrowIfCancellationRequested();
        return new ConceptSearchResult(
            OrderMatches(matches, static (match, excerpt) => new ConceptSearchHit(match, excerpt)),
            omissions == 0 ? EvictableCoverage : new ConceptSearchCoverage(true, omissions, issues.AsReadOnly()));
    }

    private static async ValueTask<ConceptSearchResult> SearchEvictableAsync(
        Bundle bundle, string query, string? tag, bool includeExcerpts, CancellationToken ct)
    {
        var terms = SplitTerms(query);
        if (terms.Length == 0)
        {
            return new ConceptSearchResult([], EvictableCoverage);
        }

        var matches = new List<(ScoredConcept Match, string? Excerpt)>();
        var pending = new Queue<(Concept Concept, Task<string> Body)>();
        var window = bundle.Options.Limits.MaxConcurrentRequests;
        using var candidates = Candidates(bundle.Concepts, tag).GetEnumerator();
        using var waiters = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var hasCandidate = candidates.MoveNext();
            while (hasCandidate || pending.Count > 0)
            {
                while (hasCandidate && pending.Count < window && !ct.IsCancellationRequested)
                {
                    var next = candidates.Current;
                    pending.Enqueue((next, ReadBodyAsync(next, waiters.Token)));
                    hasCandidate = candidates.MoveNext();
                }

                ct.ThrowIfCancellationRequested();
                var (concept, read) = pending.Dequeue();
                string body;
                try
                {
                    body = await read.ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    ct.ThrowIfCancellationRequested();
                    var kind = e is BundleVersionMismatchException
                        ? ConceptBodySearchIssueKind.RefreshNeeded
                        : ConceptBodySearchIssueKind.Unavailable;
                    return new ConceptSearchResult([], new ConceptSearchCoverage(true, 0, [new(concept.Id, kind)]));
                }

                AddMatch(matches, concept, terms, body, includeExcerpts, EvictableExcerptLimit);
            }
        }
        finally
        {
            if (pending.Count > 0)
            {
                // Drain our cancelled waiters so only already-started shared flights can outlive the search.
                waiters.Cancel();
                foreach (var (_, read) in pending)
                {
                    await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        return new ConceptSearchResult(
            OrderMatches(matches, static (match, excerpt) => new ConceptSearchHit(match, excerpt)),
            EvictableCoverage);

        static async Task<string> ReadBodyAsync(Concept concept, CancellationToken token) =>
            await concept.Document.GetBodyAsync(token).ConfigureAwait(false);
    }

    private static IReadOnlyList<T> SearchCore<T>(
        IEnumerable<Concept> concepts, string query, string? tag, bool includeExcerpts, CancellationToken ct,
        Func<ScoredConcept, string?, T> project)
    {
        var terms = SplitTerms(query);
        if (terms.Length == 0)
        {
            return [];
        }

        var matches = new List<(ScoredConcept Match, string? Excerpt)>();
        foreach (var concept in Candidates(concepts, tag))
        {
            ct.ThrowIfCancellationRequested();
            if (concept.Document.HasEvictableBody)
            {
                throw EvictableSearchRefusal();
            }

            using var body = concept.Document.ReadBody();
            AddMatch(matches, concept, terms, body.Text, includeExcerpts);
        }

        return OrderMatches(matches, project);
    }

    private static string[] SplitTerms(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static IEnumerable<Concept> Candidates(IEnumerable<Concept> concepts, string? tag) =>
        string.IsNullOrWhiteSpace(tag)
            ? concepts
            : concepts.Where(c => c.Document.StoredFrontmatter.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)));

    private static void AddMatch(List<(ScoredConcept Match, string? Excerpt)> matches,
        Concept concept, string[] terms, ReadOnlySpan<char> body, bool includeExcerpts, int excerptLimit = int.MaxValue)
    {
        var score = ScoreConcept(concept, terms, body);
        if (score > 0)
        {
            matches.Add((new ScoredConcept(concept, score), includeExcerpts ? Excerpt(body, terms, excerptLimit) : null));
        }
    }

    private static IReadOnlyList<T> OrderMatches<T>(
        List<(ScoredConcept Match, string? Excerpt)> matches, Func<ScoredConcept, string?, T> project) =>
        matches
            .OrderByDescending(x => x.Match.Score)
            .ThenBy(x => x.Match.Concept.Id)
            .Select(x => project(x.Match, x.Excerpt))
            .ToList();

    /// <summary>
    /// The single shared excerpt: the first non-blank, trimmed body line
    /// containing any of the query's whitespace-separated terms
    /// (<see cref="StringComparison.OrdinalIgnoreCase"/> substring match), or
    /// <c>null</c> if none does (including when the query splits into zero
    /// terms). The line is returned as ONE line: every line terminator it
    /// holds (a CR, NEL, VT, FF, U+2028 or U+2029 inside an LF-delimited line)
    /// becomes a space, a control U+FFFD, and a bidirectional control is
    /// removed, the one model-facing fold rule (<c>ModelText.Fold</c>), applied
    /// before the line is trimmed and matched.
    /// </summary>
    /// <param name="body">The concept body to search for an excerpt line.</param>
    /// <param name="query">The search query (whitespace-separated, case-insensitive substring terms).</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public static string? Excerpt(string body, string query)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Excerpt(body.AsSpan(), SplitTerms(query));
    }

    private static string? Excerpt(ReadOnlySpan<char> body, string[] terms, int limit = int.MaxValue)
    {
        if (terms.Length == 0)
        {
            return null;
        }

        foreach (var rawLine in LfLines.SplitSpans(body))
        {
            // Folded before anything else (#122): LfLines splits on LF only, so a lone CR,
            // NEL, VT, FF, U+2028 or U+2029 inside a body line used to survive into the
            // returned excerpt, which every consumer prints on one line of its own.
            var line = ModelText.Fold(body[rawLine.Start..rawLine.ContentEnd].ToString()).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            foreach (var term in terms)
            {
                if (line.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    if (line.Length <= limit)
                    {
                        return line;
                    }

                    var end = limit - 1;
                    if (char.IsHighSurrogate(line[end - 1]) && char.IsLowSurrogate(line[end]))
                    {
                        end--;
                    }

                    return line[..end] + "…";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A concept's relevance score for <paramref name="terms"/>: the sum,
    /// over all terms, of the weights of every field the term is found in
    /// (<see cref="StringComparison.OrdinalIgnoreCase"/> substring match):
    /// title x3, tags/description x2, body x1.
    /// </summary>
    private static int ScoreConcept(Concept concept, string[] terms, ReadOnlySpan<char> body)
    {
        var frontmatter = concept.Document.StoredFrontmatter;
        var title = frontmatter.Title ?? string.Empty;
        var tagsAndDescription = string.Join(' ', frontmatter.Tags) + ' ' + (frontmatter.Description ?? string.Empty);

        var score = 0;
        foreach (var term in terms)
        {
            if (title.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 3;
            }

            if (tagsAndDescription.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 2;
            }

            if (body.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 1;
            }
        }

        return score;
    }

    /// <summary>
    /// Picks the top <paramref name="count"/> of an already-scored list while
    /// spreading scarce slots across top-level id segments.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The problem this solves, measured rather than supposed. On a 395-concept
    /// bundle shaped like a generated producer output, the curated concepts took
    /// <b>1 of 55</b> top-5 slots and 5 of 11 broad queries returned none at all
    /// in the top 20. Two mechanisms compound: <see cref="ScoreConcept"/> awards
    /// presence rather than frequency and caps at 6 per term, so ties are the
    /// common case; and <see cref="Search"/> breaks ties with
    /// <see cref="ConceptId"/> order, which is ordinal by segment, putting every
    /// <c>code/…</c> concept ahead of every <c>docs/…</c>, <c>overview</c> and
    /// <c>packages/…</c> one.
    /// </para>
    /// <para>
    /// Diversifying only <em>within</em> a score band was tried first and
    /// measured insufficient: a generated member literally named <c>Bundle</c>
    /// matches the query in its title, description and body and scores the
    /// maximum, while the curated concept that actually answers "bundle"
    /// mentions it only in its description and scores 2. They are in different
    /// bands, so no amount of within-band rotation reaches the curated one.
    /// </para>
    /// <para>
    /// So selection rotates across families outright: each top-level id segment
    /// is a family, families are visited in order of their best-scoring member
    /// (ties broken by segment, ordinal), and each contributes its next-best
    /// concept per rotation. Every family present in the results is therefore
    /// represented before any family takes a second slot. Within a family the
    /// input order — score, then id — is preserved exactly, and the
    /// highest-scoring concept overall is always first. With a single family
    /// this degrades to a plain truncation.
    /// </para>
    /// <para>
    /// The trade is deliberate: a high-scoring concept can be displaced by a
    /// lower-scoring one from an unrepresented family. That is the point. A
    /// window that shows twenty members of one type answers a narrower question
    /// than one that also shows the package and the document describing them.
    /// </para>
    /// <para>
    /// SCOPE. This is the <c>OKF4net.Agents</c>-side answer to a crowded
    /// window, not a global property of the scorer: <see cref="Search"/> is
    /// unchanged, and nothing applies this for a caller automatically. The
    /// catalog surfaces (<c>OkfBundleKnowledgeSource</c>,
    /// <c>FileMemoryStore</c>) return COMPLETE ranked lists and are therefore
    /// unaffected either way — but any caller that truncates one of those
    /// lists, or spends a budget down it, inherits the same starvation and
    /// must apply this itself. <see cref="TopDiversifiedBy"/> is the variant
    /// for lists that are not simply score-ordered.
    /// </para>
    /// </remarks>
    /// <param name="scored">Results from <see cref="Search"/>, in descending score order.</param>
    /// <param name="count">Maximum number of results to return.</param>
    /// <returns>At most <paramref name="count"/> results, in the order they should be shown.</returns>
    public static IReadOnlyList<ScoredConcept> TopDiversified(IReadOnlyList<ScoredConcept> scored, int count)
    {
        ArgumentNullException.ThrowIfNull(scored);

        if (count <= 0 || scored.Count == 0)
        {
            return [];
        }

        // Group by top-level id segment, preserving the input order (score
        // descending, then id) inside each family.
        var families = GroupIntoFamilies(
            scored,
            static entry => entry.Concept.Id.Segments is { Count: > 0 } segments ? segments[0] : string.Empty);

        // Visit families best-first, so the highest-scoring concept overall is
        // always picked first. Ordinal on the segment breaks ties, keeping the
        // rotation order deterministic.
        families.Sort((a, b) =>
        {
            var byScore = b.Queue.Peek().Score.CompareTo(a.Queue.Peek().Score);
            return byScore != 0 ? byScore : string.CompareOrdinal(a.Family, b.Family);
        });

        return RoundRobin(families, count, scored.Count);
    }

    /// <summary>
    /// The order-preserving sibling of <see cref="TopDiversified"/>: picks the
    /// top <paramref name="count"/> of <paramref name="items"/> while spreading
    /// scarce slots across the families named by <paramref name="familyOf"/>,
    /// visiting families in the order they FIRST APPEAR in
    /// <paramref name="items"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Same rotation, different family order, and the difference is the whole
    /// point of having two. <see cref="TopDiversified"/> re-derives the family
    /// order from the scores, which is right when the input is exactly
    /// <see cref="Search"/>'s output and wrong the moment a caller has already
    /// ordered the list by something else — a catalog resolver's
    /// source-fairness interleave, a priority weighting — because re-sorting by
    /// score silently undoes that work. Ordering families by first appearance
    /// instead keeps every upstream decision: within a family the incoming
    /// order is preserved exactly, and a passage its caller deliberately pulled
    /// to the head of its family keeps that head position and so is reached in
    /// the first rotation.
    /// </para>
    /// <para>
    /// For a list that IS score-ordered the two agree, since
    /// <see cref="ConceptId"/> compares segment by segment (ordinal): first
    /// appearance is then exactly "best score first, ties by first segment".
    /// </para>
    /// <para>
    /// Pass <c>items.Count</c> as <paramref name="count"/> to get a full
    /// diversified reordering rather than a truncation — the shape a caller
    /// wants when what bounds the list is a token budget spent top-down rather
    /// than a fixed slot count.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The item type; anything that can name a family.</typeparam>
    /// <param name="items">The already-ordered items to select from.</param>
    /// <param name="familyOf">Names the family an item belongs to (compared with <see cref="StringComparer.Ordinal"/>).</param>
    /// <param name="count">Maximum number of items to return.</param>
    /// <returns>At most <paramref name="count"/> items, in the order they should be shown.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> or <paramref name="familyOf"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<T> TopDiversifiedBy<T>(IReadOnlyList<T> items, Func<T, string> familyOf, int count)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(familyOf);

        if (count <= 0 || items.Count == 0)
        {
            return [];
        }

        return RoundRobin(GroupIntoFamilies(items, familyOf), count, items.Count);
    }

    /// <summary>
    /// Buckets <paramref name="items"/> by family, preserving the input order
    /// inside each bucket and returning the buckets in order of first
    /// appearance.
    /// </summary>
    private static List<(string Family, Queue<T> Queue)> GroupIntoFamilies<T>(IReadOnlyList<T> items, Func<T, string> familyOf)
    {
        var families = new List<(string Family, Queue<T> Queue)>();
        var byFamily = new Dictionary<string, Queue<T>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var family = familyOf(item) ?? string.Empty;
            if (!byFamily.TryGetValue(family, out var queue))
            {
                queue = new Queue<T>();
                byFamily[family] = queue;
                families.Add((family, queue));
            }

            queue.Enqueue(item);
        }

        return families;
    }

    /// <summary>
    /// Drains <paramref name="families"/> one item per family per rotation, in
    /// the given family order, until <paramref name="count"/> items are picked
    /// or every family is empty.
    /// </summary>
    private static List<T> RoundRobin<T>(List<(string Family, Queue<T> Queue)> families, int count, int total)
    {
        var visits = 0L;
        return RoundRobin(families, count, total, ref visits);
    }

    /// <summary>
    /// The rotation itself. A family leaves it as soon as its queue is drained,
    /// so each item costs one visit instead of every rotation revisiting every
    /// family (#279). <paramref name="visits"/> counts family visits so a test
    /// can bound the work without timing it. Every family passed in must hold
    /// at least one item.
    /// </summary>
    internal static List<T> RoundRobin<T>(List<(string Family, Queue<T> Queue)> families, int count, int total, ref long visits)
    {
        var picked = new List<T>(Math.Min(count, total));
        var live = families.Count;
        while (live > 0 && picked.Count < count)
        {
            var keep = 0;
            for (var i = 0; i < live; i++)
            {
                var family = families[i];
                visits++;
                picked.Add(family.Queue.Dequeue());
                if (family.Queue.Count > 0)
                {
                    families[keep++] = family;
                }

                if (picked.Count == count)
                {
                    return picked;
                }
            }

            live = keep;
        }

        return picked;
    }
}
