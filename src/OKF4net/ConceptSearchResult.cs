// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>Why a concept body could not be searched.</summary>
public enum ConceptBodySearchIssueKind
{
    /// <summary>The loaded image needs to be refreshed.</summary>
    RefreshNeeded = 0,

    /// <summary>A required body was unavailable.</summary>
    Unavailable = 1,
}

/// <summary>An issue searching an individual concept body.</summary>
/// <param name="ConceptId">The affected concept.</param>
/// <param name="Kind">The reason the body could not be searched.</param>
public sealed record ConceptBodySearchIssue(ConceptId ConceptId, ConceptBodySearchIssueKind Kind);

/// <summary>How completely a search examined the bodies of eligible concepts.</summary>
/// <param name="UsesEvictableBodies">Whether the image uses evictable body storage.</param>
/// <param name="ScoredWithoutBody">The number of eligible concepts scored using metadata alone, including those with no match. Exact search always reports zero.</param>
/// <param name="Issues">Body issues observed during search, in candidate order.</param>
public sealed record ConceptSearchCoverage(
    bool UsesEvictableBodies, int ScoredWithoutBody, IReadOnlyList<ConceptBodySearchIssue> Issues);

/// <summary>A ranked match and its optional excerpt.</summary>
/// <param name="Match">The scored concept.</param>
/// <param name="Excerpt">The matching body line, when requested and available.</param>
public sealed record ConceptSearchHit(ScoredConcept Match, string? Excerpt);

/// <summary>The ranked hits and body coverage of an asynchronous concept search.</summary>
/// <param name="Hits">Positive matches, in score order with concept id ties.</param>
/// <param name="Coverage">The body coverage of this search.</param>
public sealed record ConceptSearchResult(IReadOnlyList<ConceptSearchHit> Hits, ConceptSearchCoverage Coverage);
