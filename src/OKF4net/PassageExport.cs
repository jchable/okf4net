// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using OKF4net.Internal;

namespace OKF4net;

/// <summary>A passage and its embedding input, identity and OKF v0.3 metadata.</summary>
/// <param name="Id">The <paramref name="SectionId"/> with a piece suffix when split.</param>
/// <param name="SectionId">The source section's identity within the bundle, independent of the budget.</param>
/// <param name="ConceptId">The concept this passage belongs to.</param>
/// <param name="Ordinal">The zero-based position among emitted passages of this concept.</param>
/// <param name="Headings">The section's heading path, with each element truncated to 200 code points.</param>
/// <param name="Text">The slice of the normalized concept body.</param>
/// <param name="EmbedText">The title and heading context, a blank line, and <paramref name="Text"/>.</param>
/// <param name="EmbedHash">The SHA-256 of the UTF-8 embedding text as lowercase hex with a <c>sha256:</c> prefix.</param>
/// <param name="Oversize">Whether the emitted passage exceeds the budget and cannot be split further.</param>
/// <param name="Type">The concept's type, when present.</param>
/// <param name="Title">The full concept title, when present.</param>
/// <param name="Tags">The concept's tags.</param>
/// <param name="Trust">The §5.3 trust tier.</param>
/// <param name="ReviewOutdated">Whether verification history exists with no current event (§5.2–§5.3).</param>
/// <param name="Status">The §5.4 lifecycle status, with <see cref="ConceptStatus.Stable"/> as the default.</param>
/// <param name="StatusKnown">Whether the status was absent or recognized.</param>
/// <param name="StaleAfter">The §5.5 deadline in UTC, when readable.</param>
/// <param name="StaleAfterEpochMs">The deadline in Unix milliseconds rounded up, when readable.</param>
/// <param name="StaleAfterMalformed">Whether a supplied deadline was unreadable or non-scalar.</param>
/// <param name="StatusRaw">The original scalar text of an unknown status (§5.4), if any.</param>
/// <param name="Stale">Whether the deadline has elapsed at export time (§5.5), or null when unreadable.</param>
/// <param name="SupersededBy">The declared replacement path (§5.4), if readable.</param>
/// <param name="ReplacementId">The final concept reached through the replacement chain (§5.4), if any.</param>
public sealed record Passage(
    string Id,
    string SectionId,
    ConceptId ConceptId,
    int Ordinal,
    IReadOnlyList<string> Headings,
    string Text,
    string EmbedText,
    string EmbedHash,
    bool Oversize,
    string? Type,
    string? Title,
    IReadOnlyList<string> Tags,
    TrustTier Trust,
    bool ReviewOutdated,
    ConceptStatus Status,
    bool StatusKnown,
    DateTimeOffset? StaleAfter,
    long? StaleAfterEpochMs,
    bool StaleAfterMalformed,
    string? StatusRaw,
    bool? Stale,
    string? SupersededBy,
    ConceptId? ReplacementId);

/// <summary>Exports passages from the loaded concepts in a bundle.</summary>
public static class PassageExport
{
    /// <summary>The version of the passage JSONL format.</summary>
    public const string FormatVersion = "okf-passages/1";

    /// <summary>
    /// Audits the bundle when enumeration starts, then yields passages in concept-id
    /// order and in document order within each concept. Sections without content are omitted.
    /// </summary>
    /// <param name="bundle">A loaded bundle. Its contents must remain unchanged during enumeration.</param>
    /// <param name="budget">An optional limit for the embedding text of each passage.</param>
    /// <returns>A lazy sequence of passages that retains the split of one concept at a time.</returns>
    public static IEnumerable<Passage> Enumerate(Bundle bundle, PassageBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.UsesEvictableBodies)
        {
            // Evictable documents refuse the synchronous body (design #153, ruling 7); the export is synchronous.
            throw new InvalidOperationException("Passage export needs resident bodies. Load with the default or Compact body storage.");
        }

        return EnumerateCore(bundle, budget);
    }

    private static IEnumerable<Passage> EnumerateCore(Bundle bundle, PassageBudget? budget)
    {
        foreach (var finding in ConceptAudit.Run(bundle, AuditQuery.All).Findings)
        {
            // The audit is over this same bundle and supplies a finding for every concept.
            var concept = bundle.Get(finding.Id)!;
            var conceptId = finding.Id.ToString();
            var title = finding.Title ?? conceptId;
            var sections = PassageSplitter.Split(concept.Document.Body, title, budget);
            var foldedTitle = PassageText.FoldHeaderTitle(title);
            var paths = new List<string>();
            var occurrences = new Dictionary<(string Parent, string Slug), int>();
            // Typed frontmatter applies the §11.2 absence rule. Audit uses the
            // same current verification events and freshness as its other consumers.
            var frontmatter = concept.Document.Frontmatter;
            var tags = frontmatter.Tags;
            var supersededBy = frontmatter.SupersededBy;
            var replacementId = bundle.ReplacementOf(finding.Id).Replacement;
            var lifecycle = finding.Lifecycle;
            var staleAfterEpochMs = OkfTimestamp.CeilingUnixMilliseconds(lifecycle.StaleAfter);
            var unreadableDeadline = finding.Freshness == Freshness.Unreadable;
            bool? stale = unreadableDeadline ? null : finding.IsStale;
            var ordinal = 0;

            var afterLast = 0;
            while (afterLast < sections.Count)
            {
                var first = afterLast++;
                while (afterLast < sections.Count && sections[afterLast].Part >= 2)
                {
                    afterLast++;
                }

                var section = sections[first];
                var path = SectionPath(section.Headings, paths, occurrences);
                if (!HasContent(sections, first, afterLast))
                {
                    continue;
                }

                var sectionId = conceptId + "#" + path;
                var headings = section.Headings.Select(PassageText.TruncateElement).ToArray();
                var header = PassageText.Header(foldedTitle, section.Headings);
                for (var i = first; i < afterLast; i++)
                {
                    var piece = sections[i];
                    var id = piece.Part == 0 ? sectionId : sectionId + "~" + piece.Part.ToString(CultureInfo.InvariantCulture);
                    var embedText = PassageText.EmbedText(header, piece.Text);
                    yield return new Passage(
                        id, sectionId, finding.Id, ordinal++, headings, piece.Text, embedText,
                        PassageText.EmbedHash(embedText), piece.Oversize, finding.Type, finding.Title, tags,
                        finding.Trust, finding.IsReviewOutdated, lifecycle.Status, lifecycle.StatusIsKnown,
                        lifecycle.StaleAfter?.ToUniversalTime(), staleAfterEpochMs, unreadableDeadline,
                        finding.StatusRaw, stale, supersededBy, replacementId);
                }
            }
        }
    }

    private static string SectionPath(
        IReadOnlyList<string> headings, List<string> paths, Dictionary<(string Parent, string Slug), int> occurrences)
    {
        var depth = headings.Count;
        if (depth == 0)
        {
            paths.Clear();
            paths.Add(string.Empty);
            return string.Empty;
        }

        var parent = paths[depth - 1];
        var slug = PassageText.Slug(headings[depth - 1]);
        var key = (parent, slug);
        var rank = occurrences.GetValueOrDefault(key) + 1;
        occurrences[key] = rank;

        var segment = rank == 1 ? slug : slug + "." + rank.ToString(CultureInfo.InvariantCulture);
        var path = depth == 1 ? segment : parent + "/" + segment;
        paths.RemoveRange(depth, paths.Count - depth);
        paths.Add(path);
        return path;
    }

    private static bool HasContent(IReadOnlyList<PassageSection> sections, int first, int afterLast)
    {
        var section = sections[first];
        var start = section.Headings.Count == 0 ? 0 : TextLines.Next(section.Text, 0).TerminatorEnd;
        if (ContainsNonBlankLine(section.Text, start))
        {
            return true;
        }

        // A section's pieces collectively cover its original text. Skip its heading only once.
        for (var i = first + 1; i < afterLast; i++)
        {
            if (ContainsNonBlankLine(sections[i].Text, 0))
            {
                return true;
            }
        }

        return false;

        static bool ContainsNonBlankLine(string text, int start)
        {
            while (start < text.Length)
            {
                var line = TextLines.Next(text, start);
                if (!PassageText.IsBlankLine(text.AsSpan(start, line.ContentEnd - start)))
                {
                    return true;
                }

                start = line.TerminatorEnd;
            }

            return false;
        }
    }
}
