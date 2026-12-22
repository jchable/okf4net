// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OKF4net.Internal;
using OKF4net.Yaml;

namespace OKF4net.Cli;

/// <summary>One <see cref="Diagnostic"/>, projected for <c>--json</c> output.</summary>
internal sealed record DiagnosticJson(
    string Severity,
    string Code,
    string? Path,
    string? ConceptId,
    string? Field,
    string Message);

/// <summary>The full result of <c>okf validate --json</c>.</summary>
internal sealed record ValidateJsonResult(
    string Bundle,
    string AsOf,
    string EvaluatedAt,
    bool Conformant,
    int ConceptCount,
    int ErrorCount,
    int WarningCount,
    int InfoCount,
    IReadOnlyList<DiagnosticJson> Diagnostics);

/// <summary>One unparseable file, projected for <c>--json</c> output.</summary>
internal sealed record ParseErrorJson(string Path, string Message);

/// <summary>The full result of <c>okf info --json</c>.</summary>
internal sealed record InfoJsonResult(
    string Bundle,
    string? OkfVersion,
    int ConceptCount,
    int IndexFileCount,
    int LogFileCount,
    IReadOnlyDictionary<string, int> Types,
    int LinkCount,
    int BrokenLinkCount,
    IReadOnlyList<ParseErrorJson> ParseErrors)
{
    /// <summary>Skipped non-reserved Markdown files; omitted from JSON when zero.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int NonConceptFileCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? License { get; init; }

    /// <summary>Extension keys as YAML, which supports typed keys and values beyond JSON's types.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Extensions { get; init; }
}

/// <summary>The query <c>okf audit</c> applied, replayed for <c>--json</c> consumers.</summary>
internal sealed record AuditQueryJson(bool Stale, IReadOnlyList<string>? Trust, string? Status, string? Type, bool ReviewOutdated);

/// <summary>
/// Concept counts per trust tier (§5.3), over the whole bundle. The property
/// names are spelled out rather than left to the camelCase policy so one
/// document says <c>human-reviewed</c> everywhere: a consumer grouping findings
/// by tier can look the tier straight up in these counts. Declared weakest to
/// strongest, the same ladder order <c>query.trust</c> serializes in.
/// </summary>
internal sealed record TrustCountsJson(
    [property: JsonPropertyName("unverified")] int Unverified,
    [property: JsonPropertyName("machine-confirmed")] int MachineConfirmed,
    [property: JsonPropertyName("human-reviewed")] int HumanReviewed);

/// <summary>
/// Concept counts per lifecycle status (§5.4), over the whole bundle, in §5.4
/// order. These names need no override: the camelCase policy already emits the
/// vocabulary's own spelling for single-word statuses.
/// </summary>
internal sealed record StatusCountsJson(int Draft, int Stable, int Deprecated)
{
    /// <summary>Unknown statuses (v0.3 §5.4); omitted when zero.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Unknown { get; init; }
}

/// <summary>
/// One selected concept, projected for <c>--json</c> output. <c>lastVerifiedAt</c> and
/// <c>lastChangedAt</c> are the instants the audit compared (#156), in the emitted UTC form, or
/// null when unknown; <c>reviewOutdated</c> means complete events exist but none is current (§5.3).
/// </summary>
internal sealed record AuditFindingJson(
    string ConceptId,
    string Path,
    string? Type,
    string? Title,
    string Trust,
    string Status,
    string? StaleAfter,
    bool? Stale,
    string? LastVerifiedAt,
    string? LastChangedAt,
    bool ReviewOutdated)
{
    /// <summary>
    /// Present only for unknown statuses; a JSON null denotes a non-scalar raw value.
    /// A nullable JSON element distinguishes that explicit null from an omitted property.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? StatusRaw { get; init; }
}

/// <summary>The full result of <c>okf audit --json</c>.</summary>
internal sealed record AuditJsonResult(
    string Bundle,
    string AsOf,
    string EvaluatedAt,
    int ConceptCount,
    AuditQueryJson Query,
    TrustCountsJson Trust,
    StatusCountsJson Status,
    int StaleCount,
    IReadOnlyList<AuditFindingJson> Findings)
{
    /// <summary>Skipped non-reserved Markdown files in the whole bundle; omitted from JSON when zero.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int NonConceptFileCount { get; init; }

    /// <summary>Unreadable deadlines (v0.3 §5.5); omitted when zero.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int UnreadableStaleAfter { get; init; }
}

/// <summary>One <c>okf passages</c> JSONL line, in format property order.</summary>
internal sealed record PassageJson(
    string Format,
    string Id,
    string SectionId,
    string ConceptId,
    int Ordinal,
    IReadOnlyList<string> Headings,
    string Text,
    string EmbedText,
    string EmbedHash,
    bool Oversize,
    string? Type,
    string? Title,
    IReadOnlyList<string> Tags,
    string Trust,
    bool ReviewOutdated,
    string Status,
    bool StatusKnown,
    string? StaleAfter,
    long? StaleAfterEpochMs,
    bool StaleAfterMalformed,
    string? StatusRaw,
    bool? Stale,
    string? SupersededBy,
    string? ReplacementId);

/// <summary>
/// Source-generated <see cref="JsonSerializerContext"/> for every
/// <c>--json</c> and <c>passages</c> output type. Required because the CLI is
/// published Native AOT (<c>PublishAot</c>): reflection-based
/// <see cref="JsonSerializer.Serialize{T}(T, JsonSerializerOptions?)"/>
/// without a context is not trim-safe and some of its reflection APIs do
/// not work under Native AOT at all. camelCase property names.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ValidateJsonResult))]
[JsonSerializable(typeof(InfoJsonResult))]
[JsonSerializable(typeof(AuditJsonResult))]
[JsonSerializable(typeof(PassageJson))]
internal partial class CliJsonContext : JsonSerializerContext
{
}

/// <summary>Builds and writes the <c>--json</c> output for <c>validate</c>, <c>info</c> and <c>audit</c>.</summary>
internal static class JsonOutput
{
    /// <summary>Writes <c>okf validate --json</c>'s result to <paramref name="stdout"/> as a single line-terminated JSON document.</summary>
    /// <param name="stdout">Where the document is written.</param>
    /// <param name="bundlePath">The bundle path, echoed as given on the command line.</param>
    /// <param name="evaluatedAt">
    /// The exact instant staleness (§5.5) was evaluated at — the single clock
    /// read the caller took, and the whole point of <c>--as-of</c>. Without it
    /// in the document, an archived report cannot be told apart from an
    /// unpinned run, so the reproducibility the flag buys is not visible in
    /// the artefact itself. <c>asOf</c> is this instant's date only.
    /// </param>
    /// <param name="bundle">The validated bundle.</param>
    /// <param name="report">The validator's findings.</param>
    internal static void WriteValidate(
        TextWriter stdout,
        string bundlePath,
        DateTimeOffset evaluatedAt,
        Bundle bundle,
        ValidationReport report)
    {
        var diagnostics = report.Diagnostics
            .Select(d => new DiagnosticJson(
                Diagnostic.SeverityText(d.Severity),
                d.Code.ToString(),
                d.Path,
                d.Concept?.ToString(),
                d.Field,
                d.Message))
            .ToList();

        var result = new ValidateJsonResult(
            bundlePath,
            DateOnly.FromDateTime(evaluatedAt.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            OkfTimestamp.FormatUtc(evaluatedAt.UtcDateTime),
            report.IsConformant,
            bundle.Count,
            report.ErrorCount,
            report.WarningCount,
            report.Of(Severity.Info).Count(),
            diagnostics);

        stdout.Write(JsonSerializer.Serialize(result, CliJsonContext.Default.ValidateJsonResult));
        stdout.Write("\n");
    }

    /// <summary>Writes <c>okf info --json</c>'s result to <paramref name="stdout"/> as a single line-terminated JSON document.</summary>
    internal static void WriteInfo(TextWriter stdout, string bundlePath, Bundle bundle)
    {
        var byType = BuildTypeHistogram(bundle);

        var totalLinks = 0;
        foreach (var c in bundle.Concepts)
        {
            totalLinks += bundle.LinksFrom(c.Id).Count;
        }

        var parseErrors = bundle.ParseProblems
            .Select(p => new ParseErrorJson(bundle.DisplayPath(p), p.Error))
            .ToList();

        var result = new InfoJsonResult(
            bundlePath,
            bundle.OkfVersion,
            bundle.Count,
            bundle.IndexKeys.Count,
            bundle.LogKeys.Count,
            byType,
            totalLinks,
            bundle.BrokenLinks().Count,
            parseErrors)
        {
            NonConceptFileCount = bundle.NonConceptFiles.Count,
            Title = bundle.Metadata.Title,
            Description = bundle.Metadata.Description,
            License = bundle.Metadata.License,
            Extensions = FormatExtensions(bundle.Metadata),
        };

        stdout.Write(JsonSerializer.Serialize(result, CliJsonContext.Default.InfoJsonResult));
        stdout.Write("\n");
    }

    /// <summary>Formats the same extension mapping for both forms of <c>info</c>.</summary>
    internal static string? FormatExtensions(BundleMetadata metadata)
    {
        if (metadata.Extensions.IsEmpty)
        {
            return null;
        }

        try
        {
            return YamlEmitter.EmitEscapingInvisible(metadata.Extensions);
        }
        catch (YamlEmitException)
        {
            // Some YAML depends on source directives, and the emitter also bounds display size.
            return "# Extension metadata could not be displayed; see the root index.md.\n";
        }
    }

    /// <summary>Writes <c>okf audit --json</c>'s result to <paramref name="stdout"/> as a single line-terminated JSON document.</summary>
    internal static void WriteAudit(TextWriter stdout, string bundlePath, AuditQuery query, AuditReport report)
    {
        // Serialized in ladder order, never in the order the user typed them:
        // IReadOnlySet has no guaranteed order, and the document must be
        // reproducible. Written as a statement rather than a ternary so the
        // nullable analysis narrows `Trust` through the pattern -- it does not
        // narrow a property across the arms of a conditional.
        List<string>? trustQuery = null;
        if (query.Trust is { } selectedTiers)
        {
            trustQuery = AuditVocabulary.TrustTiersInOrder
                .Where(selectedTiers.Contains)
                .Select(AuditVocabulary.Name)
                .ToList();
        }

        var findings = report.Findings
            .Select(f => new AuditFindingJson(
                f.Id.ToString(),
                f.Path,
                f.Type,
                f.Title,
                AuditVocabulary.Name(f.Trust),
                AuditVocabulary.Name(f.Lifecycle.Status),
                f.Lifecycle.StaleAfterRaw,
                f.Freshness == Freshness.Unreadable ? null : f.IsStale,
                f.LastVerifiedAt is { } verified ? OkfTimestamp.FormatInstantUtc(verified) : null,
                f.LastChangedAt is { } changed ? OkfTimestamp.FormatInstantUtc(changed) : null,
                f.IsReviewOutdated)
            {
                StatusRaw = f.Lifecycle.Status == ConceptStatus.Unknown
                    ? JsonSerializer.SerializeToElement(f.StatusRaw, CliJsonContext.Default.String)
                    : null,
            })
            .ToList();

        var result = new AuditJsonResult(
            bundlePath,
            report.AsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            OkfTimestamp.FormatUtc(report.EvaluatedAt.UtcDateTime),
            report.ConceptCount,
            new AuditQueryJson(
                query.StaleOnly,
                trustQuery,
                query.Status is { } status ? AuditVocabulary.Name(status) : null,
                query.Type,
                query.ReviewOutdatedOnly),
            new TrustCountsJson(
                report.TrustCounts[TrustTier.Unverified],
                report.TrustCounts[TrustTier.MachineConfirmed],
                report.TrustCounts[TrustTier.HumanReviewed]),
            new StatusCountsJson(
                report.StatusCounts[ConceptStatus.Draft],
                report.StatusCounts[ConceptStatus.Stable],
                report.StatusCounts[ConceptStatus.Deprecated])
            {
                Unknown = report.StatusCounts[ConceptStatus.Unknown],
            },
            report.StaleCount,
            findings)
        {
            NonConceptFileCount = report.NonConceptFileCount,
            UnreadableStaleAfter = report.UnreadableStaleAfterCount,
        };

        stdout.Write(JsonSerializer.Serialize(result, CliJsonContext.Default.AuditJsonResult));
        stdout.Write("\n");
    }

    /// <summary>Writes one passage JSONL line to standard output.</summary>
    internal static void WritePassage(TextWriter stdout, Passage passage)
    {
        var projection = new PassageJson(
            PassageExport.FormatVersion,
            passage.Id,
            passage.SectionId,
            passage.ConceptId.ToString(),
            passage.Ordinal,
            passage.Headings,
            passage.Text,
            passage.EmbedText,
            passage.EmbedHash,
            passage.Oversize,
            passage.Type,
            passage.Title,
            passage.Tags,
            AuditVocabulary.Name(passage.Trust),
            passage.ReviewOutdated,
            AuditVocabulary.Name(passage.Status),
            passage.StatusKnown,
            passage.StaleAfter is { } deadline ? OkfTimestamp.FormatFixedUtc(deadline) : null,
            passage.StaleAfterEpochMs,
            passage.StaleAfterMalformed,
            passage.StatusRaw,
            passage.Stale,
            passage.SupersededBy,
            passage.ReplacementId?.ToString());

        stdout.Write(JsonSerializer.Serialize(projection, CliJsonContext.Default.PassageJson));
        stdout.Write('\n');
    }

    /// <summary>Counts concepts by frontmatter <c>type</c> (a missing type counts as <c>"(none)"</c>), sorted ordinally by type name.</summary>
    internal static SortedDictionary<string, int> BuildTypeHistogram(Bundle bundle)
    {
        var byType = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in bundle.Concepts)
        {
            var t = c.Document.StoredFrontmatter.Type ?? "(none)";
            byType[t] = byType.GetValueOrDefault(t) + 1;
        }

        return byType;
    }
}
