// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;

namespace OKF4net.Internal;

/// <summary>
/// The audit summary, one audit finding line, and one verification record
/// line -- rendered once and shared by <c>okf audit</c>/<c>okf verify</c>
/// (<c>OKF4net.Cli</c>, assembly name <c>okf</c>) and the
/// <c>okf_audit</c>/<c>okf_verify</c> agent tools (<c>OKF4net.Agents</c>);
/// both have <c>InternalsVisibleTo</c> on this assembly (see
/// <c>OKF4net.csproj</c>). Internal rather than public: this renders
/// golden-locked CLI text (<c>tests/fixtures/golden/audit-v02.out</c>,
/// <c>verify.out</c>), and publishing a text-format API on the NuGet package
/// would freeze that wording for a consumer that does not exist.
/// </summary>
internal static class AuditText
{
    /// <summary>
    /// Writes the bundle-wide summary counters shared by both audit
    /// renderers: <c>as of:</c> through the <c>stale:</c> line, including its
    /// trailing newline. Deliberately excludes the leading <c>bundle:</c>
    /// line and the trailing worklist heading/lines -- each caller frames
    /// those itself (the CLI always prints a <c>bundle:</c> line and a
    /// <c>needs attention</c> heading; the tool prints neither, and picks
    /// <c>needs attention</c> or <c>selected</c> depending on its own
    /// <c>staleOnly</c> parameter, capping the worklist at 20).
    /// </summary>
    /// <param name="w">The writer to append to.</param>
    /// <param name="report">The audit report to summarize.</param>
    public static void WriteSummary(TextWriter w, AuditReport report)
    {
        foreach (var line in AuditLine.Summary(report))
        {
            w.Write(line.Text + "\n");
        }
    }

    /// <summary>Renders one concept line: id, freshness, trust tier, status -- two spaces between fields.</summary>
    /// <param name="finding">The finding to render.</param>
    public static string FormatFinding(AuditFinding finding) => AuditLine.Finding(finding).Text;

    /// <summary>
    /// One line this renderer produced, with no line terminator of its own: the
    /// only form in which a line of <see cref="AuditText"/> enters an agent tool's
    /// result (<c>ModelTextBuilder.Rendered</c>, #122). Its constructor is
    /// private, so the only way to obtain one is one of the renderers below —
    /// which are this class's own — and no arbitrary string can pass for a
    /// rendered line. The CLI keeps the <see langword="string"/> methods
    /// above, whose bytes are these lines' and are golden-locked.
    /// </summary>
    internal sealed class AuditLine
    {
        private AuditLine(string text) => Text = text;

        /// <summary>The rendered line, without a terminator.</summary>
        public string Text { get; }

        /// <inheritdoc/>
        public override string ToString() => Text;

        /// <summary>
        /// The bundle-wide summary counters, <c>as of:</c> through
        /// <c>stale:</c>, one item per line (an empty item for each blank
        /// line). See <see cref="WriteSummary"/>, which writes each followed
        /// by <c>\n</c>.
        /// </summary>
        /// <param name="report">The audit report to summarize.</param>
        internal static IReadOnlyList<AuditLine> Summary(AuditReport report)
        {
            var lines = new List<AuditLine>
            {
                new($"as of:      {report.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"),
                new($"concepts:   {report.ConceptCount}"),
            };
            if (report.NonConceptFileCount > 0)
            {
                lines.Add(new($"non-concepts: {report.NonConceptFileCount}"));
            }

            // Labels come from AuditVocabulary; only display order is decided here.
            lines.Add(new(string.Empty));
            lines.Add(new("trust:"));

            foreach (var tier in AuditVocabulary.TrustTiersInOrder.Reverse())
            {
                lines.Add(new($"  {report.TrustCounts[tier],4}  {AuditVocabulary.Name(tier)}"));
            }

            lines.Add(new(string.Empty));
            lines.Add(new("status:"));
            foreach (var status in AuditVocabulary.StatusesInOrder)
            {
                if (status == ConceptStatus.Unknown && report.StatusCounts[status] == 0)
                {
                    continue;
                }

                lines.Add(new($"  {report.StatusCounts[status],4}  {AuditVocabulary.Name(status)}"));
            }

            lines.Add(new(string.Empty));
            lines.Add(new($"stale:      {report.StaleCount} of {report.ConceptCount} past stale_after"));
            if (report.UnreadableStaleAfterCount > 0)
            {
                lines.Add(new($"{report.UnreadableStaleAfterCount} unreadable stale_after"));
            }

            return lines;
        }

        /// <summary>One concept line: see <see cref="FormatFinding"/>.</summary>
        /// <param name="finding">The finding to render.</param>
        internal static AuditLine Finding(AuditFinding finding)
        {
            var freshness = AuditVocabulary.Freshness(finding.Lifecycle, finding.IsStale);
            var status = AuditVocabulary.Name(finding.Lifecycle.Status);
            if (finding.StatusRaw is { } raw)
            {
                status += $" ({Field(raw)})";
            }

            return new($"{finding.Id}  {freshness}  {AuditVocabulary.Name(finding.Trust)}  {status}");
        }

        /// <summary>One verification record line: see <see cref="FormatVerificationRecord"/>.</summary>
        /// <param name="record">The record <see cref="BundleConceptWriter.RecordVerifications"/> reported.</param>
        /// <param name="by">The actor the caller verified as.</param>
        internal static AuditLine Record(VerificationRecord record, string by)
        {
            return new($"recorded {Field(record.ConceptId)}  {Field(by)}  {Stamp(record.At)}");
        }
    }

    /// <summary>
    /// Renders one appended verification event as <c>recorded {id}  {by}  {at}</c>.
    /// Each value is independently line-safe through <see cref="Field"/> or <see cref="Stamp"/>.
    /// The compatibility member <c>ReplacedAt</c> is never rendered (OKF v0.3 §5.3).
    /// </summary>
    /// <param name="record">The record <see cref="BundleConceptWriter.RecordVerifications"/> reported.</param>
    /// <param name="by">The actor the caller verified as -- echoed as given, not re-read from the record.</param>
    public static string FormatVerificationRecord(VerificationRecord record, string by) =>
        AuditLine.Record(record, by).Text;

    internal static IEnumerable<string> VerificationWarnings(VerificationRecord record, bool dryRun = false)
    {
        var recording = dryRun ? "would be recorded" : "was recorded";
        if (record.PredatesGenerated)
        {
            yield return $"--at is before generated.at; the event {recording} but is not current.";
        }
        if (record.NeverCurrent)
        {
            yield return $"generated has no readable at; the event {recording} but cannot be current.";
        }
        if (record.IsFuture)
        {
            yield return dryRun
                ? "--at is in the future; the event would be recorded and stay current through later rewrites."
                : "--at is in the future; the event was recorded and stays current through later rewrites.";
        }
    }

    /// <summary>
    /// Renders one <c>okf verify --dry-run</c> line:
    /// <c>would record {id}  {by}  {at}</c>, with the fixed placeholder
    /// <c>(now)</c> standing for an absent <c>--at</c>. Lives beside
    /// <see cref="FormatVerificationRecord"/> and shares its
    /// <see cref="Field"/>/<see cref="Stamp"/> rules, so the dry run and the
    /// real run cannot drift into two record shapes with two safety
    /// contracts (it used to be interpolated raw in <c>OkfCli</c>).
    /// </summary>
    /// <param name="conceptId">The id as the caller named it.</param>
    /// <param name="by">The actor the caller would verify as.</param>
    /// <param name="at">The caller's <c>--at</c>, or <see langword="null"/> when the stamp would be "now".</param>
    public static string FormatDryRunRecord(string conceptId, string by, string? at) =>
        $"would record {Field(conceptId)}  {Field(by)}  {(at is null ? "(now)" : Stamp(at))}";

    /// <summary>Renders the writer's verification refusal for the CLI's <c>error:</c> line.</summary>
    internal static string FormatVerificationRefusal(string message, bool dryRun = false)
    {
        var detail = message.Replace("Error: ", string.Empty, StringComparison.Ordinal);
        return dryRun ? $"would refuse: {detail}" : detail;
    }

    /// <summary>
    /// A timestamp field: raw ONLY when it is spelled exactly as
    /// <c>okf verify</c> writes a stamp (<c>yyyy-MM-ddTHH:mm:ssZ</c>, checked
    /// by <see cref="OkfTimestamp.IsEmittedUtcForm"/> -- the same strict test
    /// <c>--at</c> and the writer apply), and ALWAYS a
    /// <see cref="DebugQuote.Quote"/> literal otherwise, control character or
    /// not.
    ///
    /// <para>Stricter than <see cref="Field"/> because the superseded stamp is
    /// read from the bundle: a stored value of literal <c>"</c> and <c>\</c>
    /// characters, with no control character at all, used to render
    /// byte-identical to a genuinely quoted LF value, and an empty or blank
    /// one shifted the two-space separators a <c>cut</c>-based pipeline
    /// splits on. Under this rule a raw stamp is always a real, canonical
    /// timestamp and a quoted one always means "stored non-canonical value".
    /// Every stamp in the goldens is canonical, so their bytes do not
    /// move.</para>
    /// </summary>
    /// <param name="value">A stamp about to be interpolated into one line.</param>
    private static string Stamp(string value) =>
        OkfTimestamp.IsEmittedUtcForm(value) ? value : DebugQuote.Quote(value);

    /// <summary>
    /// One interpolated value, made safe to sit inside a single rendered
    /// line: returned verbatim when it carries nothing that would break a
    /// line-oriented rendering of it, and as a <see cref="DebugQuote.Quote"/>
    /// literal (escaped, double-quoted) when it does.
    ///
    /// <para><b>Conditional on purpose.</b> Quoting every value would change
    /// every byte of <c>verify.out</c> for no gain; quoting only a value that
    /// needs it is a no-op on everything the golden captures (and every value
    /// the callers' guards admit), so the CLI's wording stays put. The
    /// trigger is the one shared predicate,
    /// <see cref="LineSafeText.ContainsControlCharacter"/> (every C0/C1
    /// control, U+2028/U+2029 and the bidi controls), and the spelling is the one shared
    /// quoter, <see cref="DebugQuote.Quote"/> -- the same helper every
    /// <c>okf verify</c> refusal already quotes an id with -- so neither the
    /// character test nor the escape format is forked here.</para>
    ///
    /// <para>Escape rather than fold to a space: a folded value reads as an
    /// ordinary one (<c>human:ada recorded x …</c>), where the quoted form
    /// says exactly what is in the value and that something unusual is. A
    /// bidi control now triggers the quote too (the predicate shares
    /// <see cref="ModelText"/>'s classes, #122), though
    /// <see cref="DebugQuote.Quote"/> leaves it in place inside the quotes: it
    /// reorders a line's display, it does not end it, and the agent tools fold
    /// these lines once more on their way to a model.</para>
    /// </summary>
    /// <param name="value">A value about to be interpolated into one line.</param>
    private static string Field(string value) =>
        LineSafeText.ContainsControlCharacter(value) ? DebugQuote.Quote(value) : value;
}
