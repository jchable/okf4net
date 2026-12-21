// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Agents.Internal;

internal static class BodySearchText
{
    internal static bool IsReadFailure(Exception error, CancellationToken ct) =>
        error is not OutOfMemoryException && !(error is OperationCanceledException && ct.IsCancellationRequested);

    internal static ConceptBodySearchIssueKind IssueKind(Exception error) =>
        error is BundleVersionMismatchException ? ConceptBodySearchIssueKind.RefreshNeeded : ConceptBodySearchIssueKind.Unavailable;

    internal static ModelTextBuilder Append(ModelTextBuilder text, IEnumerable<ConceptSearchCoverage> coverage,
        IEnumerable<ConceptBodySearchIssueKind>? detailIssues = null, bool fastSearch = false)
    {
        var searchedEvictable = false;
        long omissions = 0;
        var issues = new HashSet<ConceptBodySearchIssueKind>();
        foreach (var source in coverage)
        {
            searchedEvictable |= source.UsesEvictableBodies;
            omissions += source.ScoredWithoutBody;
            issues.UnionWith(source.Issues.Select(issue => issue.Kind));
        }

        if (detailIssues is not null)
        {
            issues.UnionWith(detailIssues);
        }

        if (searchedEvictable || omissions > 0 || issues.Count > 0)
        {
            text.Line($"Concepts scored without their body: {omissions}.");
        }

        if (issues.Contains(ConceptBodySearchIssueKind.RefreshNeeded))
        {
            text.Line($"Concept body changed since the bundle was loaded. Refresh required.");
        }

        if (issues.Contains(ConceptBodySearchIssueKind.Unavailable))
        {
            if (fastSearch)
            {
                text.Line($"A required concept body could not be read. Please try again.");
            }
            else
            {
                text.Line($"A required concept body could not be read. Search unavailable.");
            }
        }

        return text;
    }

    internal static string ReadFailure(Exception error) => error is BundleVersionMismatchException
        ? ModelTextBuilder.Message($"Concept body changed since the bundle was loaded. Refresh required.")
        : ModelTextBuilder.Message($"A required concept body could not be read. Please try again.");
}
