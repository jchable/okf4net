// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Catalog;

/// <summary>
/// A single non-fatal condition surfaced by a knowledge search as data (see
/// <see cref="KnowledgeDiagnosticCode"/>).
/// </summary>
/// <param name="Code">The specific condition.</param>
/// <param name="SourceId">
/// The <see cref="KnowledgeCatalogSource.Id"/> the diagnostic is about, for a
/// per-source condition (<see cref="KnowledgeDiagnosticCode.SourceUnavailable"/>,
/// <see cref="KnowledgeDiagnosticCode.SourceStale"/>,
/// <see cref="KnowledgeDiagnosticCode.DuplicateDirectory"/>);
/// <see langword="null"/> for a catalog-wide condition
/// (<see cref="KnowledgeDiagnosticCode.NoEnabledSources"/>,
/// <see cref="KnowledgeDiagnosticCode.NoMatches"/>).
/// </param>
/// <param name="Message">A human-readable description, for logs and diagnostics.</param>
public sealed record KnowledgeDiagnostic(KnowledgeDiagnosticCode Code, string? SourceId, string Message)
{
    /// <summary>Body coverage of the source search described by this diagnostic, when available.</summary>
    public ConceptSearchCoverage? BodyCoverage { get; init; }

    internal bool HasIncompleteBodyCoverage =>
        BodyCoverage is { } coverage && (coverage.ScoredWithoutBody > 0 || coverage.Issues.Count > 0);

    internal static KnowledgeDiagnostic? ForBodyCoverage(string sourceId, ConceptSearchCoverage coverage)
    {
        if (!coverage.UsesEvictableBodies && coverage.ScoredWithoutBody == 0 && coverage.Issues.Count == 0)
        {
            return null;
        }

        var code = coverage.Issues.Any(issue => issue.Kind == ConceptBodySearchIssueKind.Unavailable)
            ? KnowledgeDiagnosticCode.BodySearchUnavailable
            : coverage.Issues.Any(issue => issue.Kind == ConceptBodySearchIssueKind.RefreshNeeded)
                ? KnowledgeDiagnosticCode.BodySearchRefreshNeeded
                : KnowledgeDiagnosticCode.BodySearchCoverage;
        var message = code switch
        {
            KnowledgeDiagnosticCode.BodySearchUnavailable => "A required concept body could not be read.",
            KnowledgeDiagnosticCode.BodySearchRefreshNeeded => "A required concept body changed since the bundle was loaded.",
            _ => "The search reports coverage for evictable concept bodies.",
        };
        return new KnowledgeDiagnostic(code, sourceId, message) { BodyCoverage = coverage };
    }
}
