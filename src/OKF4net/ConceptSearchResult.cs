// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net;

/// <summary>Why a concept body could not be searched.</summary>
/// <remarks>Search results report body issues only once evictable body storage is available.</remarks>
public enum ConceptBodySearchIssueKind
{
    /// <summary>The loaded image needs to be refreshed.</summary>
    RefreshNeeded = 0,

    /// <summary>A required body was unavailable.</summary>
    Unavailable = 1,
}

/// <summary>An issue searching an individual concept body.</summary>
/// <remarks>Search results report body issues only once evictable body storage is available.</remarks>
/// <param name="ConceptId">The affected concept.</param>
/// <param name="Kind">The reason the body could not be searched.</param>
public sealed record ConceptBodySearchIssue(ConceptId ConceptId, ConceptBodySearchIssueKind Kind);

/// <summary>How completely a search examined the bodies of eligible concepts.</summary>
/// <param name="UsesEvictableBodies">Whether the image uses evictable body storage. Always <see langword="false"/> in search results until evictable bodies are available.</param>
/// <param name="ScoredWithoutBody">The number of eligible concepts scored without their body.</param>
/// <param name="Issues">Body issues encountered during search, in candidate order. Always empty in search results until evictable bodies are available.</param>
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
