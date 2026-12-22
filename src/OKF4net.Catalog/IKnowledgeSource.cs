// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Catalog;

/// <summary>
/// A single searchable knowledge source -- one bundle, in V1
/// (<see cref="OkfBundleKnowledgeSource"/>). A <see cref="GroupedKnowledgeResolver"/>
/// fans a query out across every enabled <see cref="KnowledgeCatalogSource"/>
/// as one of these.
/// </summary>
public interface IKnowledgeSource
{
    /// <summary>The source's id (matches its owning <see cref="KnowledgeCatalogSource.Id"/>).</summary>
    string Id { get; }

    /// <summary>
    /// Searches this source for <paramref name="query"/>. Never throws for a
    /// <em>data</em> condition -- any failure (e.g. the source's bundle could
    /// not be loaded) is reported via <see cref="KnowledgeSearchResult.Diagnostic"/>
    /// with an empty <see cref="KnowledgeSearchResult.Passages"/> instead. The
    /// only exceptions this method throws are <see cref="ArgumentNullException"/>
    /// for a <see langword="null"/> <paramref name="query"/> and
    /// <see cref="OperationCanceledException"/> when <paramref name="ct"/> is
    /// cancelled -- both caller/programming errors or explicit cancellation,
    /// not source-data failures.
    /// </summary>
    ValueTask<KnowledgeSearchResult> SearchAsync(KnowledgeQuery query, CancellationToken ct = default);
}

/// <summary>
/// The result of searching a single <see cref="IKnowledgeSource"/>.
/// </summary>
/// <param name="Passages">
/// The matching passages, in the source's own relevance order (for
/// <see cref="OkfBundleKnowledgeSource"/>: the core scorer's
/// descending-score, then ascending concept-id order). Empty when the
/// source found nothing or could not return ranked passages.
/// </param>
/// <param name="Diagnostic">
/// Non-<see langword="null"/> only when the source could not be searched or its
/// body coverage was incomplete. A complete search may match nothing and still
/// have a <see langword="null"/> diagnostic.
/// </param>
public sealed record KnowledgeSearchResult(IReadOnlyList<KnowledgePassage> Passages, KnowledgeDiagnostic? Diagnostic)
{
    /// <summary>
    /// The typed body coverage of an executed search. Non-<see langword="null"/> for
    /// every executed search, including a complete one with zero matches; its
    /// <see cref="ConceptSearchCoverage.UsesEvictableBodies"/> says whether the image
    /// keeps its bodies evictable.
    /// </summary>
    public ConceptSearchCoverage? BodyCoverage { get; init; }
}
