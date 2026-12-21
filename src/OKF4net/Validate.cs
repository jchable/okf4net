// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net;

/// <summary>
/// Conformance checking against OKF v0.3 §11.1.
///
/// A bundle is <b>conformant</b> if frontmatter blocks parse as mappings and
/// reserved files follow their structure when present. Non-reserved Markdown files
/// without a non-empty <c>type</c> are skipped with a warning (§3.2).
/// Everything else is soft guidance: consumers MUST NOT reject a bundle for
/// missing optional fields, unknown types/keys, broken links, or missing
/// <c>index.md</c> files.
///
/// Accordingly, <see cref="BundleValidator.Validate"/> reports only true §11.1
/// violations as <see cref="Severity.Error"/>; all softer issues are
/// <see cref="Severity.Warning"/> or <see cref="Severity.Info"/>.
/// </summary>
public enum Severity
{
    /// <summary>A §11.1 conformance violation.</summary>
    Error,

    /// <summary>A soft-guidance deviation (the bundle is still conformant).</summary>
    Warning,

    /// <summary>Informational note (e.g. a broken but permitted cross-link).</summary>
    Info,
}

/// <summary>
/// Stable, machine-readable identifier for a specific
/// <see cref="BundleValidator.Validate"/> finding, independent of the
/// human-readable <see cref="Diagnostic.Message"/> text (which may be
/// reworded without notice). One member per distinct diagnostic
/// <see cref="BundleValidator.Validate"/> and <see cref="BundleValidator.ValidateReservedAsync"/>
/// can emit -- see each member's doc comment for the corresponding message
/// and, where applicable, the <see cref="Diagnostic.Field"/> it pairs with.
/// </summary>
public enum DiagnosticCode
{
    /// <summary>A concept document's frontmatter could not be parsed.</summary>
    UnparseableDocument,

    /// <summary>A non-concept Markdown file is skipped, with a warning (OKF v0.3 §3.2, §11.1).</summary>
    MissingType,

    /// <summary>Frontmatter is missing a recommended field (<c>title</c>/<c>description</c>/<c>resource</c>/<c>tags</c>).</summary>
    MissingRecommendedField,

    /// <summary><c>generated</c> is present but missing its required <c>by</c>.</summary>
    GeneratedMissingBy,

    /// <summary><c>generated.by</c> is not a well-formed §7 actor.</summary>
    GeneratedInvalidActor,

    /// <summary><c>generated.at</c> could not be read as a timestamp at all.</summary>
    GeneratedInvalidDate,

    /// <summary>A <c>verified</c> entry is missing its required <c>by</c>.</summary>
    VerifiedMissingBy,

    /// <summary><c>verified.by</c> is not a well-formed §7 actor.</summary>
    VerifiedInvalidActor,

    /// <summary><c>verified.at</c> could not be read as a timestamp at all.</summary>
    VerifiedInvalidDate,

    /// <summary>A <c>verified</c> list entry is not a <c>{by, at}</c> mapping.</summary>
    VerifiedEntryNotMapping,

    /// <summary><c>verified</c> is neither a <c>{by, at}</c> mapping nor a list of them.</summary>
    VerifiedMalformed,

    /// <summary>A <c>sources</c> list entry is not a mapping.</summary>
    SourceEntryNotMapping,

    /// <summary><c>sources</c> is neither a list of entries nor a single mapping.</summary>
    SourcesMalformed,

    /// <summary>A <c>sources</c> entry is missing its required <c>resource</c>.</summary>
    SourceMissingResource,

    /// <summary>
    /// A <c>sources</c> entry's <c>last_modified</c> could not be read as a
    /// v0.3 §5 timestamp. A full date is accepted as midnight UTC without warning;
    /// other accepted values are RFC 3339 date-times with an offset.
    /// </summary>
    SourceInvalidLastModified,

    /// <summary>
    /// A <c>usage_window</c> <c>from</c> bound could not be read as a v0.3 §5 timestamp
    /// -- either the shared, top-level <c>usage_window.from</c> or a
    /// <c>sources[].usage_window.from</c> per-entry override (§5.1); the
    /// <see cref="Diagnostic.Field"/> (<c>usage_window.from</c> vs.
    /// <c>sources.usage_window.from</c>) tells the two positions apart. The
    /// full-date form is accepted as midnight UTC without warning, as are
    /// RFC 3339 date-times with an offset.
    /// </summary>
    UsageWindowInvalidFrom,

    /// <summary>
    /// A <c>usage_window</c> <c>to</c> bound could not be read as a v0.3 §5 timestamp
    /// -- either the shared, top-level <c>usage_window.to</c> or a
    /// <c>sources[].usage_window.to</c> per-entry override (§5.1); the
    /// <see cref="Diagnostic.Field"/> (<c>usage_window.to</c> vs.
    /// <c>sources.usage_window.to</c>) tells the two positions apart. The
    /// full-date form is accepted as midnight UTC without warning, as are
    /// RFC 3339 date-times with an offset.
    /// </summary>
    UsageWindowInvalidTo,

    /// <summary><c>status</c> is present but not a scalar.</summary>
    StatusNotScalar,

    /// <summary><c>status</c> is a scalar but not one of <c>draft</c>/<c>stable</c>/<c>deprecated</c>.</summary>
    StatusUnknown,

    /// <summary><c>stale_after</c> could not be read as a timestamp at all.</summary>
    StaleAfterInvalid,

    /// <summary>
    /// Retained for compatibility; no longer emitted since v0.3 lot 4.
    /// Full dates are conformant (midnight UTC); date-times without an offset
    /// receive the field's invalid-date diagnostic and yield no instant.
    /// </summary>
    LegacyDateOnlyTimestamp,

    /// <summary>
    /// Retained for compatibility; no longer emitted since v0.3 lot 4.
    /// Spellings outside the two v0.3 §5 forms receive the field's invalid-date
    /// diagnostic and yield no instant.
    /// </summary>
    NonIso8601Timestamp,

    /// <summary>The concept is past its <c>stale_after</c> instant.</summary>
    ConceptStale,

    /// <summary>The body uses the legacy <c># Citations</c> heading instead of the <c>sources</c> frontmatter field (Appendix B.1).</summary>
    LegacyCitations,

    /// <summary>Frontmatter uses the legacy <c>timestamp</c> field instead of <c>generated.at</c> (Appendix B.1).</summary>
    LegacyTimestamp,

    /// <summary>A §10 Attested Computation is missing its required <c>runtime</c>.</summary>
    ComputationMissingRuntime,

    /// <summary>A §10 <c>parameters</c> entry is missing its required <c>name</c>.</summary>
    ComputationParameterMissingName,

    /// <summary>A §10 Attested Computation declares neither an inline <c>Computation</c> section nor a <c>computation:</c> path.</summary>
    ComputationMissingBody,

    /// <summary>A §10 Attested Computation declares both an inline <c>Computation</c> section and a <c>computation:</c> path.</summary>
    ComputationAmbiguous,

    /// <summary>§10 <c>executor.receipt</c> is present but neither a list of field names nor a single scalar.</summary>
    ExecutorReceiptInvalid,

    /// <summary>§10 <c>attester.resource</c> is present but empty.</summary>
    AttesterResourceEmpty,

    /// <summary>A §6.2 path-valued frontmatter field does not resolve to an existing file.</summary>
    FrontmatterPathMissing,

    /// <summary>A §6.2 path-valued frontmatter field resolves outside the bundle root.</summary>
    FrontmatterPathUnsafe,

    /// <summary>A reserved <c>index.md</c> could not be read or parsed (§8, §11.1).</summary>
    UnparseableIndex,

    /// <summary>A non-root <c>index.md</c> declares frontmatter, which §8 reserves for the bundle-root index only.</summary>
    IndexHasFrontmatter,

    /// <summary>Former diagnostic for extra frontmatter in the root index. OKF v0.3 §8.1 permits it.</summary>
    [Obsolete("Root index metadata and extension keys are permitted in OKF v0.3 §8.1.")]
    RootIndexExtraFrontmatter,

    /// <summary>The bundle-root <c>index.md</c> declares an <c>okf_version</c> this build does not recognize.</summary>
    UnsupportedOkfVersion,

    /// <summary>A reserved <c>log.md</c> could not be read (§9, §11.1).</summary>
    UnparseableLog,

    /// <summary>A <c>log.md</c> date heading is not ISO-8601 <c>YYYY-MM-DD</c> (§9).</summary>
    LogDateInvalid,

    /// <summary>A cross-link target does not resolve to a concept in the bundle (§6; permitted, reported as <see cref="Severity.Info"/>).</summary>
    BrokenLink,

    // Appended rather than inserted: existing members keep their numeric values,
    // so a consumer compiled against an earlier build still reads the same code.

    /// <summary>
    /// An <c>index.md</c> entry links to a concept that has a <c>description</c>, but
    /// the entry carries no description text (§8: "Entries SHOULD include the
    /// description from the linked concept's frontmatter"). Presence is checked, not
    /// a verbatim copy.
    /// </summary>
    IndexEntryMissingDescription,

    /// <summary>
    /// The body cites a footnote whose key matches no <c>sources[].id</c> (§5.1: an
    /// <c>id</c> "SHOULD be present when the body cites the source"; §4.2 makes
    /// footnotes keyed to <c>sources</c> the citation mechanism).
    /// </summary>
    CitationMissingSourceId,

    /// <summary>
    /// A list item in an <c>index.md</c> contains no link (§8 shows each entry as
    /// <c>* [Title](relative-url) - description</c>). §8 states the format by example
    /// rather than by rule, so this is a heuristic.
    /// </summary>
    IndexEntryNotALink,

    /// <summary>
    /// A concept heading names examples or a schema without using the conventional
    /// <c># Examples</c> or <c># Schema</c> heading §4.2 says SHOULD be used when
    /// applicable, and the document carries no conventional one. A heuristic: it
    /// matches the words, not the meaning.
    /// </summary>
    NonConventionalHeading,

    /// <summary>
    /// A concept has no frontmatter block, yet its first line would be a fence
    /// (<c>---</c> plus optional spaces or tabs) once a leading byte-order mark and
    /// leading spaces or tabs are removed. §4 delimits the frontmatter with <c>---</c>
    /// "on its own line", read here as column 0 (<see cref="OkfDocument.Parse"/>), so
    /// the file has no frontmatter. A <see cref="Severity.Warning"/> naming the likely
    /// cause, reported next to the <see cref="MissingType"/> warning it explains.
    /// </summary>
    FrontmatterFenceNotAtColumn0,

    /// <summary>
    /// A <c>.md</c> name the load accepted, which the portable profile
    /// (<see cref="Providers.BundleKeyPolicy.Strict"/>) would have refused: a reserved Windows
    /// device name, a trailing dot or space, a character Windows forbids, a decomposed
    /// Unicode form, or a sibling that differs only by case or Unicode form
    /// (<see cref="Bundle.PortabilityIssues"/>). A <see cref="Severity.Warning"/>: OKF §11.1
    /// imposes no naming constraint, so the bundle stays conformant, but the name would not
    /// survive every filesystem.
    /// </summary>
    KeyNotPortable,

    /// <summary>
    /// <c>generated</c> is present but is not a <c>{by, at}</c> mapping (§5.2: "<c>generated</c>:
    /// a <c>{ by, at }</c> mapping"), e.g. a scalar such as <c>generated: "by: human:me"</c>, or a
    /// list. Such a value carries no provenance a reader can use (<see cref="Trust.ParseGenerated"/>
    /// reads only a mapping), so it is reported rather than dropped silently; the counterpart of
    /// <see cref="VerifiedMalformed"/>. An explicit null (<c>generated:</c>) is not reported, like
    /// <c>verified:</c>; a mapping that lacks <c>by</c> is <see cref="GeneratedMissingBy"/>.
    /// </summary>
    GeneratedMalformed,

    /// <summary>
    /// The first line is <c>---</c> followed by spaces or tabs, so it is not the opening fence
    /// (v0.3 §4: "a line that is exactly <c>---</c>") and the file has no frontmatter. Reported
    /// for a non-concept and for the bundle-root <c>index.md</c>. A first line that also starts with
    /// blanks or a byte-order mark is <see cref="FrontmatterFenceNotAtColumn0"/> instead.
    /// </summary>
    FrontmatterFenceTrailingBlanks,

    /// <summary>
    /// A value read as text (<c>type</c>, <c>title</c>, a tag, an actor, <c>okf_version</c>, ...)
    /// is written so that YAML 1.2 reads a number or a boolean: v0.3 §4, "Producers SHOULD quote
    /// values that look like numbers or booleans". The text read may differ from the text written
    /// (<c>007</c> is read as <c>7</c>). One finding per value, <see cref="Diagnostic.Field"/>
    /// naming its field.
    /// </summary>
    ScalarNotText,

    /// <summary>
    /// The frontmatter carries a tag outside the YAML 1.2 core schema (v0.3 §4: "Producers SHOULD
    /// NOT use custom YAML tags"). One finding per distinct tag of a document.
    /// </summary>
    CustomYamlTag,

    /// <summary>
    /// The frontmatter has a <c>&lt;&lt;</c> key. The YAML 1.2 core schema (v0.3 §4) has no merge
    /// key: <c>&lt;&lt;</c> is an ordinary key, and nothing is merged. One finding per document.
    /// </summary>
    MergeKey,

    /// <summary>
    /// The frontmatter has a <c>%YAML</c> directive of a version other than 1.2. It is read as
    /// YAML 1.2 with the core schema all the same (v0.3 §4).
    /// </summary>
    YamlVersionDirective,

    /// <summary>A Markdown file is not valid UTF-8. An exact opening frontmatter fence makes this a conformance error (v0.3 §3.2, §4, §11.1).</summary>
    NotUtf8,

    /// <summary>A <c>verified</c> entry is missing its required <c>at</c> (v0.3 §11.2 rule 3).</summary>
    VerifiedMissingAt,

    /// <summary>A parameter is missing its required <c>type</c> (v0.3 §10.2, §11.2 rule 3).</summary>
    ComputationParameterMissingType,

    /// <summary>A present <c>required</c> flag is not a boolean; the parameter is treated as required (v0.3 §10.2).</summary>
    ComputationParameterRequiredNotBoolean,

    /// <summary>A <c>sources[].author</c> value is not a well-formed actor (v0.3 §7).</summary>
    SourceInvalidAuthor,

    /// <summary>A well-formed actor uses a case variant of a defined scheme, which is a different, non-human scheme (v0.3 §7).</summary>
    ActorSchemeCaseVariant,

    /// <summary><c>superseded_by</c> is present without a readable single path (OKF v0.3 §5.4).</summary>
    SupersededByNotAPath,

    /// <summary><c>superseded_by</c> is set on a concept whose status is not deprecated (OKF v0.3 §5.4).</summary>
    SupersededByWithoutDeprecated,

    /// <summary>A replacement path names an absent or non-concept target (OKF v0.3 §5.4).</summary>
    SupersededByTargetInvalid,

    /// <summary>Following a replacement path would revisit a concept (OKF v0.3 §5.4).</summary>
    SupersededByCycle,

    /// <summary>A source resource is read as a scope descriptor (OKF v0.3 §5.1, §6.2).</summary>
    SourceScopeDescriptor,

    /// <summary>A present <c>computation</c> value must be a YAML string naming the computation file (v0.3 §10.3).</summary>
    ComputationMalformed,

    /// <summary>A present non-scalar entry in the <c>executor.receipt</c> list was ignored (v0.3 §10.2, §11.2).</summary>
    ExecutorReceiptItemIgnored,

    /// <summary>A bundle metadata field is a nonempty sequence or a mapping where text is expected (v0.3 §8.1).</summary>
    BundleMetadataNotText,

    /// <summary>The bundle license resolves neither to a file in the bundle nor to SPDX expression syntax (v0.3 §8.1).</summary>
    InvalidBundleLicense,

    /// <summary>A reserved <c>log.md</c> has a frontmatter mapping (OKF v0.3 §9, §11.1).</summary>
    LogHasFrontmatter,

    /// <summary>A valid <c>log.md</c> date is newer than the preceding valid date (§9).</summary>
    LogDayOutOfOrder,

    /// <summary>A valid <c>log.md</c> date has more than one heading (§9).</summary>
    LogDateDuplicate,

    /// <summary>A <c>log.md</c> entry appears before the first day heading (§9).</summary>
    LogEntryOutsideDay,

    /// <summary>An <c>index.md</c> body lists entries without a section heading (OKF v0.3 §8).</summary>
    IndexMissingSectionHeading,

    /// <summary>The Markdown container limit prevented inspection of the inline computation (OKF v0.3 §10.3).</summary>
    ComputationOutlineLimitReached,
}

/// <summary>
/// A single finding about a bundle. <see cref="Path"/> and
/// <see cref="Concept"/> are not mutually exclusive: for a concept-level
/// finding, <see cref="BundleValidator.Validate"/> typically sets both (the
/// concept's own file path alongside its id); a file-level or body-level
/// finding may set only <see cref="Path"/>, with <see cref="Concept"/> left
/// <see langword="null"/>. <see cref="Code"/> is a stable identifier
/// independent of <see cref="Message"/>'s exact wording; <see cref="Field"/>
/// names the specific frontmatter key involved, when the diagnostic is about
/// one (<see langword="null"/> for body-level or file-level findings).
/// </summary>
public sealed record Diagnostic(Severity Severity, string? Path, ConceptId? Concept, string Message, DiagnosticCode Code, string? Field = null)
{
    /// <summary>
    /// The key of the object the finding is about (spec §9): the concept's, the
    /// <c>index.md</c>'s or <c>log.md</c>'s, or the unparseable document's when the load gave
    /// it a key (<see cref="BundleParseError.Key"/>). <see langword="null"/> for a hand-built
    /// finding, for a name the load refused (by the key policy, by a collision, or because it
    /// is no key at all: such a name can share its display path with a real concept, so the
    /// path never decides the key), and for a finding about nothing in particular. An
    /// over-length <c>.md</c> name (past the key-length bound) does get a key: the genuine
    /// parsed <see cref="Providers.BundleKey"/> the load recorded with the problem.
    /// <see cref="Path"/> is the display path of the object
    /// (<see cref="Providers.BundleDisplayPath.Compose"/> under the bundle's location), the
    /// text the <c>validate</c> snapshots pin.
    /// </summary>
    public Providers.BundleKey? Key { get; init; }

    /// <summary>
    /// Renders as <c>[severity] path: message</c> or <c>[severity] concept:
    /// message</c> (falling back to a bare <c>[severity] message</c> if
    /// neither is set). Unaffected by <see cref="Code"/> or <see cref="Field"/>
    /// -- this is the exact text the `validate` snapshots pin.
    /// </summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(SeverityText(Severity)).Append("] ");
        if (Path is not null)
        {
            sb.Append(Path).Append(": ");
        }
        else if (Concept is not null)
        {
            sb.Append(Concept).Append(": ");
        }

        sb.Append(Message);
        return sb.ToString();
    }

    /// <summary>Lower-case severity label (<c>error</c>/<c>warning</c>/<c>info</c>).</summary>
    internal static string SeverityText(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        Severity.Info => "info",
        _ => severity.ToString(),
    };
}

/// <summary>
/// The result of validating a bundle.
/// </summary>
public sealed class ValidationReport
{
    /// <summary>All findings, in the order <see cref="BundleValidator.Validate"/> produced them.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>Creates a report over <paramref name="diagnostics"/>.</summary>
    public ValidationReport(IReadOnlyList<Diagnostic> diagnostics)
    {
        Diagnostics = diagnostics;
    }

    /// <summary>
    /// <c>true</c> if there are no <see cref="Severity.Error"/> diagnostics
    /// -- i.e. the bundle conforms to §11.1.
    /// </summary>
    public bool IsConformant => !Diagnostics.Any(d => d.Severity == Severity.Error);

    /// <summary>Diagnostics of a given severity.</summary>
    public IEnumerable<Diagnostic> Of(Severity severity) => Diagnostics.Where(d => d.Severity == severity);

    /// <summary>Count of error-level diagnostics.</summary>
    public int ErrorCount => Of(Severity.Error).Count();

    /// <summary>Count of warning-level diagnostics.</summary>
    public int WarningCount => Of(Severity.Warning).Count();
}

/// <summary>
/// Validates a loaded <see cref="Bundle"/> against §11.
/// </summary>
public static class BundleValidator
{
    private const string IndexFilename = "index.md";

    /// <summary>The tag of YAML 1.1's merge key, which the core schema does not have.</summary>
    private const string MergeTag = "tag:yaml.org,2002:merge";

    /// <summary>How many characters of a custom tag a message shows before cutting it.</summary>
    private const int ShownTagLength = 80;

    /// <summary>
    /// Validates a loaded bundle against §11, returning all findings.
    /// </summary>
    /// <param name="bundle">The loaded bundle to validate.</param>
    /// <param name="clock">Supplies "now" for staleness checks (§5.5); defaults to <see cref="SystemClock"/>.</param>
    /// <exception cref="BundleLoadException">A provider failure or raw storage error occurred while looking up or reading <c>index.md</c> or <c>log.md</c> (#247, #278).</exception>
    /// <exception cref="InvalidOperationException">The bundle has evictable bodies. Use <see cref="ValidateAsync"/>.</exception>
    public static ValidationReport Validate(Bundle bundle, IOkfClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.UsesEvictableBodies)
        {
            throw new InvalidOperationException("The concept body is not resident. Use ValidateAsync.");
        }

        return SyncBridge.RunCancellable(ct => ValidateAsync(bundle, clock, ct));
    }

    /// <summary>
    /// <see cref="Validate"/> without the blocking (#152): the same §11 findings, in the same order,
    /// the provider asked asynchronously for what it must still be asked (the existence of the
    /// §6.2 resources, <c>index.md</c> and <c>log.md</c>). There is ONE implementation: the
    /// synchronous method is this one through the non-blocking bridge.
    /// </summary>
    /// <param name="bundle">The loaded bundle to validate.</param>
    /// <param name="clock">Supplies "now" for staleness checks (§5.5); defaults to <see cref="SystemClock"/>.</param>
    /// <param name="ct">Cancels the validation: the call ends with an <see cref="OperationCanceledException"/>.</param>
    /// <exception cref="BundleLoadException">A provider failure or raw storage error occurred while looking up or reading <c>index.md</c> or <c>log.md</c> (#247, #278). A missing or unreadable file still gives an <see cref="DiagnosticCode.UnparseableIndex"/> or <see cref="DiagnosticCode.UnparseableLog"/> finding.</exception>
    /// <exception cref="BundleVersionMismatchException">A required object changed or disappeared on an evictable image.</exception>
    /// <exception cref="IOException">Storage could not supply a required object on an evictable image.</exception>
    /// <exception cref="System.Text.DecoderFallbackException">A required object on an evictable image could not be decoded as UTF-8.</exception>
    public static async ValueTask<ValidationReport> ValidateAsync(Bundle bundle, IOkfClock? clock = null, CancellationToken ct = default)
    {
        // Checked first, whatever the bundle holds: a bundle with nothing to ask its provider
        // (no §6.2 resource, index or log) reaches no other check of the token.
        ct.ThrowIfCancellationRequested();

        // One provider scope for the whole validation: the §6.2 path checks below ask the
        // provider about many keys, and a provider that supports it lists each directory once
        // for all of them, keeping nothing past this call.
        using var scope = ProviderScopes.Begin(bundle.Provider);
        var now = (clock ?? new SystemClock()).Now;
        var diagnostics = new List<Diagnostic>();

        // (1) Files whose frontmatter could not be parsed are conformance errors.
        var encodingErrors = new HashSet<BundleKey>();
        foreach (var problem in bundle.ParseProblems)
        {
            if (problem.Code == DiagnosticCode.NotUtf8 && problem.Key is { } key)
            {
                encodingErrors.Add(key);
            }

            diagnostics.Add(new Diagnostic(
                Severity.Error,
                bundle.DisplayPath(problem),
                null,
                $"unparseable concept document: {problem.Error}",
                problem.Code)
            {
                // The key the load gave the name, if it did: never recovered from the display
                // path, which a refused name can share with a real concept (spec §9).
                Key = problem.Key,
            });
        }

        // (1b) Names the load accepted but the portable profile would refuse (spec §2,
        // layer 3): a warning, since §11.1 imposes no naming constraint. A concept's is reported
        // among its own warnings below; any other `.md` (index.md, log.md, a document that did
        // not parse) here, under its display path.
        var notPortable = new Dictionary<BundleKey, string>();
        foreach (var issue in bundle.PortabilityIssues)
        {
            notPortable.TryAdd(issue.Key, issue.Reason);
        }

        if (notPortable.Count > 0)
        {
            var conceptKeys = bundle.Concepts.Select(c => c.Key).OfType<BundleKey>().ToHashSet();
            foreach (var issue in bundle.PortabilityIssues)
            {
                if (!conceptKeys.Contains(issue.Key))
                {
                    diagnostics.Add(new Diagnostic(
                        Severity.Warning,
                        BundleDisplayPath.Compose(bundle.Location, issue.Key),
                        null,
                        $"the name is not portable: {issue.Reason}",
                        DiagnosticCode.KeyNotPortable)
                    {
                        Key = issue.Key,
                    });
                }
            }
        }

        // OKF v0.3 §3.2 / §11.1: non-concepts receive no concept checks.
        // An encoding failure with an exact opening fence has already been reported above.
        foreach (var file in bundle.NonConceptFiles)
        {
            if (encodingErrors.Contains(file.Key))
            {
                continue;
            }

            var path = BundleDisplayPath.Compose(bundle.Location, file.Key);
            var reason = file.Reason switch
            {
                NonConceptReason.NoFrontmatter => "no frontmatter",
                NonConceptReason.NoType => "missing or empty frontmatter field `type`",
                NonConceptReason.NotUtf8 => "not valid UTF-8 and no opening frontmatter fence",
                _ => throw new InvalidOperationException("Unknown non-concept reason"),
            };
            diagnostics.Add(new Diagnostic(Severity.Warning, path, null,
                $"skipping non-concept Markdown file: {reason}",
                file.Reason == NonConceptReason.NotUtf8 ? DiagnosticCode.NotUtf8 : DiagnosticCode.MissingType,
                file.Reason == NonConceptReason.NotUtf8 ? null : "type")
            { Key = file.Key });
            if (file.DisplacedFenceCause is { } fenceCause)
            {
                diagnostics.Add(DisplacedFenceWarning(path, file.Key, fenceCause));
            }

            if (file.FenceHasTrailingBlanks)
            {
                diagnostics.Add(new Diagnostic(Severity.Warning, path, null,
                    "line 1 is `---` followed by spaces or tabs, so the file has no frontmatter (v0.3 §4)",
                    DiagnosticCode.FrontmatterFenceTrailingBlanks)
                { Key = file.Key });
            }
        }

        // (2) Recommended fields of concepts are soft guidance.
        foreach (var concept in bundle.Concepts)
        {
            // Every finding added below is about this concept, under its own path: its key
            // is stamped once, at the end of the iteration (no display path is inverted).
            var firstOfConcept = diagnostics.Count;
            var fm = concept.Document.StoredFrontmatter;
            CheckFrontmatterSyntax(concept.Document, concept.Path, concept.Id, TextFields.NonTextScalars(fm.AsMapping()), diagnostics);

            if (concept.Key is { } conceptKey && notPortable.TryGetValue(conceptKey, out var portabilityReason))
            {
                diagnostics.Add(new Diagnostic(
                    Severity.Warning,
                    concept.Path,
                    concept.Id,
                    $"the name is not portable: {portabilityReason}",
                    DiagnosticCode.KeyNotPortable));
            }

            foreach (var field in Frontmatter.RecommendedFieldsFor(fm))
            {
                var value = Frontmatter.Present(fm.Get(field));

                if (value is null || value.IsEmptyValue)
                {
                    diagnostics.Add(new Diagnostic(
                        Severity.Warning,
                        concept.Path,
                        concept.Id,
                        $"missing recommended frontmatter field `{field}`",
                        DiagnosticCode.MissingRecommendedField,
                        field));
                }
            }

            // §5.2: `generated` is a `{ by, at }` mapping. Trust.ParseGenerated reads
            // nothing else, so any other non-null shape is reported here rather than
            // dropped silently (#271), as VerifiedMalformed does for `verified`.
            if (Frontmatter.Present(fm.Get("generated")) is not null and not YamlMapping)
            {
                diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "generated must be a `{by, at}` mapping", DiagnosticCode.GeneratedMalformed, "generated"));
            }

            var gen = fm.Generated;
            if (gen is { } g)
            {
                if (g.By is null)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "generated is missing required `by`", DiagnosticCode.GeneratedMissingBy, "generated.by"));
                }
                else if (!g.By.Value.IsWellFormed)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"generated.by is not a valid §7 actor: {DebugQuote.Quote(g.By.Value.Raw)}", DiagnosticCode.GeneratedInvalidActor, "generated.by"));
                }
                else
                {
                    CheckActorScheme(diagnostics, concept, g.By.Value, "generated.by");
                }

                if (g.At is { } gat)
                {
                    CheckTemporal(diagnostics, concept, gat, "generated.at", "generated.at", DiagnosticCode.GeneratedInvalidDate);
                }
            }

            // Validate raw mappings: typed accessors omit incomplete entries (§11.2).
            foreach (var mapping in YamlValue.AsList(fm.Get("verified")).OfType<YamlMapping>())
            {
                var stamp = Trust.ParseGenerated(mapping)!.Value;
                if (stamp.By is null)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "verified entry is missing `by`", DiagnosticCode.VerifiedMissingBy, "verified.by"));
                }
                else if (!stamp.By.Value.IsWellFormed)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"verified.by is not a valid §7 actor: {DebugQuote.Quote(stamp.By.Value.Raw)}", DiagnosticCode.VerifiedInvalidActor, "verified.by"));
                }
                else
                {
                    CheckActorScheme(diagnostics, concept, stamp.By.Value, "verified.by");
                }

                if (stamp.At is { } vat)
                {
                    CheckTemporal(diagnostics, concept, vat, "verified.at", "verified.at", DiagnosticCode.VerifiedInvalidDate);
                }
                else
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "verified entry is missing `at`", DiagnosticCode.VerifiedMissingAt, "verified.at"));
                }
            }

            var verifiedRaw = Frontmatter.Present(fm.Get("verified"));
            if (verifiedRaw is YamlSequence verifiedSeq)
            {
                foreach (var item in YamlValue.AsList(verifiedSeq))
                {
                    if (item is not YamlMapping)
                    {
                        diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "verified entry is not a `{by, at}` mapping", DiagnosticCode.VerifiedEntryNotMapping, "verified"));
                    }
                }
            }
            else if (verifiedRaw is not null and not YamlMapping)
            {
                diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "verified must be a `{by, at}` mapping or a list of them", DiagnosticCode.VerifiedMalformed, "verified"));
            }

            var sourcesRaw = Frontmatter.Present(fm.Get("sources"));
            if (sourcesRaw is YamlSequence sourcesSeq)
            {
                foreach (var item in YamlValue.AsList(sourcesSeq))
                {
                    if (item is not YamlMapping)
                    {
                        diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "source entry is not a mapping", DiagnosticCode.SourceEntryNotMapping, "sources"));
                    }
                }
            }
            else if (sourcesRaw is not null and not YamlMapping)
            {
                diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "sources must be a list of entries or a single mapping", DiagnosticCode.SourcesMalformed, "sources"));
            }

            foreach (var mapping in YamlValue.AsList(sourcesRaw).OfType<YamlMapping>())
            {
                if (Frontmatter.Present(mapping.Get("resource"))?.AsDisplayString() is null)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "source entry is missing required `resource`", DiagnosticCode.SourceMissingResource, "sources.resource"));
                }
                if (Frontmatter.Present(mapping.Get("last_modified"))?.AsDisplayString() is { } lastModified)
                {
                    CheckTemporal(diagnostics, concept, lastModified, "source last_modified", "sources.last_modified", DiagnosticCode.SourceInvalidLastModified);
                }

                if (Frontmatter.Present(mapping.Get("author"))?.AsDisplayString() is { } author)
                {
                    var actor = Actor.Parse(author);
                    if (!actor.IsWellFormed)
                    {
                        diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"source author is not a valid §7 actor: {DebugQuote.Quote(author)}", DiagnosticCode.SourceInvalidAuthor, "sources.author"));
                    }
                    else
                    {
                        CheckActorScheme(diagnostics, concept, actor, "sources.author");
                    }
                }

                if (Provenance.ParseUsageWindow(Frontmatter.Present(mapping.Get("usage_window"))) is { } suw)
                {
                    if (suw.From is { } suf)
                    {
                        CheckTemporal(diagnostics, concept, suf, "source usage_window from", "sources.usage_window.from", DiagnosticCode.UsageWindowInvalidFrom);
                    }

                    if (suw.To is { } sut)
                    {
                        CheckTemporal(diagnostics, concept, sut, "source usage_window to", "sources.usage_window.to", DiagnosticCode.UsageWindowInvalidTo);
                    }
                }
            }

            // §5.1: a source's `id` "SHOULD be present when the body cites the source",
            // and §4.2 makes footnotes keyed to `sources` entries the citation mechanism.
            // A footnote reference whose key matches no `sources[].id` is a claim that
            // attributes to nothing. LinkScanner skips fenced and inline code, so a regex
            // character class like `[^a-z]` is never mistaken for a citation.
            var sourceIds = fm.Sources
                .Select(s => s.Id)
                .Where(id => !string.IsNullOrEmpty(id))
                .ToHashSet(StringComparer.Ordinal);
            using (var body = bundle.UsesEvictableBodies
                ? new OkfDocument.BodyBuffer(await concept.Document.GetBodyAsync(ct).ConfigureAwait(false))
                : concept.Document.ReadBody())
            {
                foreach (var key in LinkScanner.ExtractFootnoteReferences(body.Text))
                {
                    if (!sourceIds.Contains(key))
                    {
                        diagnostics.Add(new Diagnostic(
                            Severity.Warning,
                            concept.Path,
                            concept.Id,
                            $"body cites footnote [^{key}] but no `sources` entry has id \"{key}\" (§5.1)",
                            DiagnosticCode.CitationMissingSourceId,
                            "sources.id"));
                    }
                }

                CheckConventionalHeadings(concept, body.Text, diagnostics);

                if (fm.UsageWindow is { } uw)
                {
                    if (uw.From is { } uf)
                    {
                        CheckTemporal(diagnostics, concept, uf, "usage_window from", "usage_window.from", DiagnosticCode.UsageWindowInvalidFrom);
                    }

                    if (uw.To is { } ut)
                    {
                        CheckTemporal(diagnostics, concept, ut, "usage_window to", "usage_window.to", DiagnosticCode.UsageWindowInvalidTo);
                    }
                }

                var statusRaw = Frontmatter.Present(fm.Get("status"));
                if (statusRaw is not null && statusRaw.AsDisplayString() is null)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "status is not a scalar `draft|stable|deprecated`", DiagnosticCode.StatusNotScalar, "status"));
                }

                var lc = fm.Lifecycle;
                if (!lc.StatusIsKnown && lc.StatusRaw is { } unknownStatus)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"unknown status {DebugQuote.Quote(unknownStatus)}; excluded from current knowledge filters (§5.4)", DiagnosticCode.StatusUnknown, "status"));
                }

                if (lc.StaleAfterRaw is { } staleAfterRaw)
                {
                    CheckTemporal(diagnostics, concept, staleAfterRaw, "stale_after", "stale_after", DiagnosticCode.StaleAfterInvalid);
                }
                else if (lc.StaleAfterIsNotScalar)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "stale_after is not a scalar RFC 3339 date-time with an offset or a full date (§5)", DiagnosticCode.StaleAfterInvalid, "stale_after"));
                }

                if (lc.IsStale(now))
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"concept is stale (stale_after {lc.StaleAfterRaw})", DiagnosticCode.ConceptStale, "stale_after"));
                }

                if (concept.Document.UsesLegacyCitations(body.Text))
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "body `# Citations` is legacy; move provenance to the `sources` frontmatter field", DiagnosticCode.LegacyCitations));
                }

                if (fm.Generated is null && fm.Timestamp is not null)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "`timestamp` is a legacy field; prefer `generated.at`", DiagnosticCode.LegacyTimestamp, "timestamp"));
                }

                // §10 Attested Computation: soft guidance only -- §10 is not part
                // of the §11.1 conformance floor, so a malformed Attested
                // Computation concept still stays conformant (Warning, never
                // Error).
                if (fm.IsAttestedComputation)
                {
                    var contract = fm.ComputationContract;
                    if (string.IsNullOrEmpty(contract.Runtime))
                    {
                        diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "attested computation missing required 'runtime'", DiagnosticCode.ComputationMissingRuntime, "runtime"));
                    }

                    foreach (var item in YamlValue.AsList(fm.Get("parameters")))
                    {
                        // v0.3 §11.2: a non-mapping entry lacks both required fields,
                        // and must explain why HasIgnoredParameters prevents execution.
                        var parameter = item as YamlMapping;
                        if (Frontmatter.Present(parameter?.Get("name"))?.AsDisplayString() is null)
                        {
                            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "parameter entry missing 'name'", DiagnosticCode.ComputationParameterMissingName, "parameters"));
                        }

                        if (Frontmatter.Present(parameter?.Get("type"))?.AsDisplayString() is null)
                        {
                            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "parameter entry missing 'type'", DiagnosticCode.ComputationParameterMissingType, "parameters"));
                        }

                        if (Frontmatter.Present(parameter?.Get("required")) is not null and not YamlBool)
                        {
                            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "parameter 'required' is not a boolean; treated as required", DiagnosticCode.ComputationParameterRequiredNotBoolean, "parameters.required"));
                        }
                    }

                    if (contract.HasMalformedComputation)
                    {
                        diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "'computation' must name a file when present", DiagnosticCode.ComputationMalformed, "computation"));
                    }
                    else
                    {
                        // v0.3 §10.3: inspect the body independently to warn about both forms being present.
                        var inlineCode = ComputationExtractor.ExtractInline(body.Text, out var containerLimitReached);
                        if (containerLimitReached && contract.ComputationPath is null)
                        {
                            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id,
                                "Markdown container nesting limit exceeded; cannot identify the inline computation", DiagnosticCode.ComputationOutlineLimitReached));
                        }
                        else if (contract.ComputationPath is null && inlineCode is null)
                        {
                            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "attested computation has no computation (inline Computation section or 'computation:' path)", DiagnosticCode.ComputationMissingBody));
                        }
                        else if (contract.ComputationPath is not null && inlineCode is not null)
                        {
                            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "computation specified both inline and via 'computation:'", DiagnosticCode.ComputationAmbiguous, "computation"));
                        }
                    }

                    if (contract.Executor is { HasIgnoredReceiptItems: true }
                        && fm.Get("executor") is YamlMapping executorMap)
                    {
                        diagnostics.Add(executorMap.Get("receipt") is YamlSequence
                            ? new Diagnostic(Severity.Warning, concept.Path, concept.Id, "executor.receipt has an ignored non-scalar item", DiagnosticCode.ExecutorReceiptItemIgnored, "executor.receipt")
                            : new Diagnostic(Severity.Warning, concept.Path, concept.Id, "executor.receipt is not a list of receipt field names or a single field name", DiagnosticCode.ExecutorReceiptInvalid, "executor.receipt"));
                    }

                    if (contract.Attester is { } attester && string.IsNullOrEmpty(attester.Resource))
                    {
                        diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, "attester.resource is empty", DiagnosticCode.AttesterResourceEmpty, "attester.resource"));
                    }
                }

            }

            // §6.2 path-valued frontmatter fields: a broken or bundle-escaping
            // path is soft guidance (never a §11.1 conformance error).
            foreach (var resource in concept.Document.FrontmatterResources())
            {
                if (resource.Kind == FrontmatterResourceKind.Url || resource.Field == "superseded_by")
                {
                    continue;
                }

                if (resource.Kind == FrontmatterResourceKind.ScopeDescriptor)
                {
                    diagnostics.Add(new Diagnostic(Severity.Info, concept.Path, concept.Id,
                        $"'{resource.Field}' is treated as a scope descriptor (§5.1); encode spaces as %20 for a path", DiagnosticCode.SourceScopeDescriptor, resource.Field));
                    continue;
                }

                var (_, resolutionStatus) = await bundle.ResolveResourceKeyAsync(concept, resource.RawPath, ct).ConfigureAwait(false);
                if (resolutionStatus == ResourceResolutionStatus.Missing)
                {
                    var message = $"frontmatter path '{resource.Field}' → '{resource.RawPath}' not found";
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, message, DiagnosticCode.FrontmatterPathMissing, resource.Field));
                }
                else if (resolutionStatus == ResourceResolutionStatus.Unsafe)
                {
                    diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"frontmatter path '{resource.Field}' → '{resource.RawPath}' escapes the bundle", DiagnosticCode.FrontmatterPathUnsafe, resource.Field));
                }
            }

            ValidateReplacement(bundle, concept, diagnostics);
            StampKey(diagnostics, firstOfConcept, concept.Key);
        }

        // (3) Reserved files must follow their structure when present.
        await ValidateReservedAsync(bundle, diagnostics, ct).ConfigureAwait(false);

        // OKF v0.3 §6.1 permits broken links to missing concept documents. Report them as info.
        foreach (var (source, raw) in bundle.BrokenLinks())
        {
            diagnostics.Add(new Diagnostic(
                Severity.Info,
                null,
                source,
                $"link target does not resolve to a concept in the bundle: {raw}",
                DiagnosticCode.BrokenLink)
            {
                // The source concept's key: a concept id is unique in the bundle.
                Key = bundle.Get(source)?.Key,
            });
        }

        return new ValidationReport(diagnostics);
    }

    private static void ValidateReplacement(Bundle bundle, Concept concept, List<Diagnostic> diagnostics)
    {
        const string field = "superseded_by";
        var frontmatter = concept.Document.StoredFrontmatter;
        if (Frontmatter.Present(frontmatter.Get(field)) is null)
        {
            return;
        }

        if (bundle.HasMalformedReplacementPath(concept))
        {
            Warn(DiagnosticCode.SupersededByNotAPath, "'superseded_by' must be a single path (§5.4)");
        }
        else if (frontmatter.Lifecycle.Status != ConceptStatus.Deprecated)
        {
            Warn(DiagnosticCode.SupersededByWithoutDeprecated, "'superseded_by' only names a replacement for a deprecated concept (§5.4)");
        }
        else
        {
            switch (bundle.ReplacementOf(concept.Id).Reason)
            {
                case ReplacementReason.Missing:
                    Warn(DiagnosticCode.SupersededByTargetInvalid, "'superseded_by' leads to a missing target (§5.4)");
                    break;
                case ReplacementReason.NotAConcept:
                    Warn(DiagnosticCode.SupersededByTargetInvalid, "'superseded_by' leads to a target that cannot serve as a concept (§5.4)");
                    break;
                case ReplacementReason.Cycle:
                    Warn(DiagnosticCode.SupersededByCycle, "following 'superseded_by' leads to a cycle (§5.4)");
                    break;
            }
        }

        void Warn(DiagnosticCode code, string message) =>
            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, message, code, field));
    }

    // v0.3 §7: other schemes remain valid and non-human, including case variants.
    private static void CheckActorScheme(List<Diagnostic> diagnostics, Concept concept, Actor actor, string field)
    {
        if (actor.Kind != ActorKind.Other)
        {
            return;
        }

        var scheme = actor.Raw.AsSpan(0, actor.Raw.IndexOf(':'));
        if (scheme.Equals("human", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("team", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("process", StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id,
                $"{field} uses a case variant of a defined §7 scheme: {DebugQuote.Quote(actor.Raw)}; it is a different scheme, non-human",
                DiagnosticCode.ActorSchemeCaseVariant, field));
        }
    }

    /// <summary>
    /// Sets <see cref="Diagnostic.Key"/> to <paramref name="key"/> on every finding from index
    /// <paramref name="first"/> on: the findings one concept, one <c>index.md</c> or one
    /// <c>log.md</c> iteration just added, all about that one object (spec §9). The key is
    /// the one the load gave the object, never recovered from a display path, which two
    /// distinct names can share. <see cref="Diagnostic.Path"/> is left as built, since the
    /// <c>validate</c> snapshots pin its text.
    /// </summary>
    private static void StampKey(List<Diagnostic> diagnostics, int first, BundleKey? key)
    {
        if (key is not { } stamped)
        {
            return;
        }

        for (var i = first; i < diagnostics.Count; i++)
        {
            diagnostics[i] = diagnostics[i] with { Key = stamped };
        }
    }

    // §4.2's conventional headings this heuristic watches for, each with the words that
    // mark a heading as holding that kind of section. `# Computation` is left out: a
    // heading that merely mentions a computation is ordinary structure (acme_retail's
    // `# Why no attested computation`), and an Attested Computation whose heading is
    // misspelled already gets ComputationMissingBody.
    private static readonly (string Conventional, System.Text.RegularExpressions.Regex Words)[] ConventionalHeadings =
    [
        ("Examples", new(@"\bexamples?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)),
        ("Schema", new(@"\bschemas?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)),
    ];

    /// <summary>
    /// Warns on a heading that names examples or a schema without the conventional
    /// <c># Examples</c>/<c># Schema</c> heading (§4.2) — unless the document already
    /// carries that heading, in which case a related one is a subsection of it.
    /// </summary>
    private static void CheckConventionalHeadings(Concept concept, ReadOnlySpan<char> body, List<Diagnostic> diagnostics)
    {
        var headings = LinkScanner.ExtractAtxHeadings(body);
        foreach (var (conventional, words) in ConventionalHeadings)
        {
            if (headings.Any(h => h.Level == 1 && string.Equals(h.Visible, conventional, StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var (level, text, visible) in headings)
            {
                if (!words.IsMatch(visible))
                {
                    continue;
                }

                diagnostics.Add(new Diagnostic(
                    Severity.Warning,
                    concept.Path,
                    concept.Id,
                    $"heading \"{new string('#', level)} {text}\" is not the conventional \"# {conventional}\" heading (§4.2)",
                    DiagnosticCode.NonConventionalHeading));
            }
        }
    }

    /// <summary>
    /// Warns on each <c>index.md</c> list item that contains no link at all (§8 shows
    /// every entry as <c>* [Title](relative-url) - description</c>). An item that renders
    /// a link without opening on one — <c>**[A](a.md)**</c>, an icon before the link —
    /// still gives a reader something to follow, and is not warned.
    /// </summary>
    private static void CheckIndexEntryStructure(string indexPath, string body, List<Diagnostic> diagnostics)
    {
        var headings = new List<OutlineHeading>();
        var items = LinkScanner.ExtractIndexListItems(body, headings);
        var firstSection = headings.FirstOrDefault(heading => heading.ContainerDepth == 0);
        if (firstSection is null
            ? items.Count != 0
            : items.Any(item => item.Line < firstSection.Line))
        {
            diagnostics.Add(new Diagnostic(
                Severity.Warning,
                indexPath,
                null,
                firstSection is null
                    ? "index body has entries but no section heading (§8)"
                    : "index body has entries before its first section heading (§8)",
                DiagnosticCode.IndexMissingSectionHeading));
        }

        foreach (var (link, text, containsLink, _) in items)
        {
            if (link is not null || containsLink)
            {
                continue;
            }

            diagnostics.Add(new Diagnostic(
                Severity.Warning,
                indexPath,
                null,
                $"index entry \"{text}\" contains no link (§8 lists entries as `* [Title](relative-url) - description`)",
                DiagnosticCode.IndexEntryNotALink));
        }
    }

    /// <summary>
    /// §8: "Entries SHOULD include the description from the linked concept's
    /// frontmatter." Warns for an entry that links to a concept which has a
    /// <c>description</c>, when the entry carries no description text at all.
    ///
    /// Deliberately a presence check, not a verbatim comparison: §8's own
    /// illustration is "<c>- short description of item 1</c>", and upstream samples
    /// routinely shorten, so demanding an exact copy would warn on the spec's own
    /// sample practice. An entry linking to something that is not a concept — a
    /// subdirectory's index, a script, the reserved <c>log.md</c> — has no linked
    /// concept frontmatter to include, so it is not checked.
    ///
    /// Entries resolve exactly as concept links do (§6.1), through
    /// <see cref="ConceptLink.Resolve"/> with the index's own location as the source,
    /// so a relative entry resolves from the index's directory and a <c>/</c> entry
    /// from the bundle root — no second implementation of link resolution.
    /// </summary>
    private static void CheckIndexEntryDescriptions(Bundle bundle, BundleKey indexKey, string indexPath, string body, List<Diagnostic> diagnostics)
    {
        ConceptId source;
        try
        {
            // `metrics/index.md` becomes `metrics/index`, whose parent is `metrics` --
            // the directory a relative entry resolves against. From the key, as the
            // display path was derived from it (spec §8): the same segments, validated the same way.
            source = ConceptId.FromKey(indexKey);
        }
        catch (ConceptIdException)
        {
            return;
        }

        foreach (var (link, description) in LinkScanner.ExtractIndexEntries(body))
        {
            if (description.Length != 0 || link.Resolve(source) is not { } target || bundle.Get(target) is not { } concept)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(concept.Document.StoredFrontmatter.Description))
            {
                continue;
            }

            diagnostics.Add(new Diagnostic(
                Severity.Warning,
                indexPath,
                null,
                $"index entry for \"{link.Target}\" omits the linked concept's description (§8)",
                DiagnosticCode.IndexEntryMissingDescription));
        }
    }

    /// <summary>Checks that reserved files (index.md and log.md) follow their structural rules when present (§8/§9).</summary>
    private static async ValueTask ValidateReservedAsync(Bundle bundle, List<Diagnostic> diagnostics, CancellationToken ct)
    {
        // One object per call: its findings carry the key the load gave it (spec §9), set
        // once here and never recovered from a display path.
        foreach (var key in bundle.IndexKeys)
        {
            var first = diagnostics.Count;
            await ValidateIndexAsync(bundle, key, diagnostics, ct).ConfigureAwait(false);
            StampKey(diagnostics, first, key);
        }

        foreach (var key in bundle.LogKeys)
        {
            var first = diagnostics.Count;
            await ValidateLogAsync(bundle, key, diagnostics, ct).ConfigureAwait(false);
            StampKey(diagnostics, first, key);
        }
    }

    /// <summary>Checks one <c>index.md</c> (§8, including version metadata in §8.1 and §12).</summary>
    private static async ValueTask ValidateIndexAsync(Bundle bundle, BundleKey key, List<Diagnostic> diagnostics, CancellationToken ct)
    {
        var path = BundleDisplayPath.Compose(bundle.Location, key);
        string text;
        try
        {
            text = (await bundle.ReadResourceTextAsync(key, null, ct).ConfigureAwait(false)).Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            // Only the file's own problems: a failure of the provider is a BundleLoadException,
            // none of these, and fails the validation (#247).
            diagnostics.Add(new Diagnostic(Severity.Error, path, null, $"index.md could not be read: {e.Message}", DiagnosticCode.UnparseableIndex));
            return;
        }

        OkfDocument doc;
        try
        {
            doc = OkfDocument.Parse(text);
        }
        catch (DocumentParseException e)
        {
            diagnostics.Add(new Diagnostic(Severity.Error, path, null, $"unparseable index.md: {e.Message}", DiagnosticCode.UnparseableIndex));
            return;
        }

        if (text.StartsWith('\uFEFF') && doc.DisplacedFirstLineFenceCause() is { } fenceCause)
        {
            diagnostics.Add(DisplacedFenceWarning(path, key, fenceCause));
        }

        // Check the entries even when the index has no frontmatter (§8).
        CheckIndexEntryDescriptions(bundle, key, path, doc.Body, diagnostics);
        CheckIndexEntryStructure(path, doc.Body, diagnostics);

        if (key.Segments.Count == 1)
        {
            await CheckRootIndexMetadataAsync(bundle, key, path, doc, diagnostics, ct).ConfigureAwait(false);
        }
        else if (doc.HasFrontmatterBlock)
        {
            diagnostics.Add(new Diagnostic(
                Severity.Error,
                path,
                null,
                "index.md must not contain frontmatter (§8)",
                DiagnosticCode.IndexHasFrontmatter));
        }
    }

    private static Diagnostic DisplacedFenceWarning(string path, BundleKey key, string cause) =>
        new(Severity.Warning, path, null,
            $"line 1 looks like a frontmatter fence but {cause}, so the file has no frontmatter (§4)",
            DiagnosticCode.FrontmatterFenceNotAtColumn0)
        { Key = key };

    /// <summary>Checks the shape of the known metadata keys and the two forms of license (v0.3 §8.1, §11.2).</summary>
    private static async ValueTask CheckRootIndexMetadataAsync(Bundle bundle, BundleKey key, string path, OkfDocument doc, List<Diagnostic> diagnostics, CancellationToken ct)
    {
        var frontmatter = doc.StoredFrontmatter.AsMapping();
        CheckFrontmatterSyntax(doc, path, null, TextFields.NonTextRootIndexScalars(frontmatter), diagnostics);
        foreach (var (field, value) in TextFields.RootIndex(frontmatter))
        {
            if (Frontmatter.Present(value) is YamlSequence or YamlMapping)
            {
                diagnostics.Add(new Diagnostic(
                    Severity.Warning,
                    path,
                    null,
                    $"`{field}` in root index.md should be text (v0.3 §8.1)",
                    DiagnosticCode.BundleMetadataNotText,
                    field));
            }
        }

        var declaredVersion = BundleMetadata.ReadText(frontmatter, "okf_version");
        // OKF v0.3 §8.1 and §12: accept known declarations and consume unknown versions best-effort.
        if (declaredVersion is not (null or OkfSpec.Version or "0.2"))
        {
            diagnostics.Add(new Diagnostic(
                Severity.Warning,
                path,
                null,
                $"declared okf_version {DebugQuote.Quote(declaredVersion)} is not supported; consuming best-effort as v{OkfSpec.Version}",
                DiagnosticCode.UnsupportedOkfVersion,
                "okf_version"));
        }

        if (Frontmatter.Present(frontmatter.Get("license")) is YamlString { Value: var license }
            && await bundle.ResolveRootIndexResourceAsync(key, license, ct).ConfigureAwait(false) != ResourceResolutionStatus.Resolved
            && !SpdxExpression.HasValidSyntax(license))
        {
            diagnostics.Add(new Diagnostic(
                Severity.Warning,
                path,
                null,
                "`license` should name a file in the bundle or be an SPDX expression (v0.3 §8.1)",
                DiagnosticCode.InvalidBundleLicense,
                "license"));
        }
    }

    /// <summary>
    /// The warnings about how a frontmatter is written (v0.3 §4, design 2026-11-30 lot 2 §6.7),
    /// the same for a concept and for the bundle-root <c>index.md</c>; <paramref name="nonText"/>
    /// is the file's own list of numbers and booleans read as text. All warnings: none changes the
    /// verdict. Every piece of bundle text a message shows is escaped or is a number or a boolean,
    /// so a finding stays one line.
    /// </summary>
    private static void CheckFrontmatterSyntax(
        OkfDocument document,
        string path,
        ConceptId? concept,
        IEnumerable<(string Field, YamlValue Value)> nonText,
        List<Diagnostic> diagnostics)
    {
        void Warn(DiagnosticCode code, string message, string? field = null) =>
            diagnostics.Add(new Diagnostic(Severity.Warning, path, concept, message, code, field));

        if (document.FirstLineIsFenceWithTrailingBlanks())
        {
            Warn(DiagnosticCode.FrontmatterFenceTrailingBlanks, "line 1 is `---` followed by spaces or tabs, so the file has no frontmatter (v0.3 §4)");
        }

        // The version is digits, a dot and digits; the reader refused any major but 1.
        if (document.YamlVersionDirective is { } version && version[(version.IndexOf('.') + 1)..].TrimStart('0') != "2")
        {
            var declared = YamlKeyComparer.Escape(version, YamlKeyComparer.ShownKeyLength);
            Warn(DiagnosticCode.YamlVersionDirective, $"the frontmatter declares `%YAML {declared}`; it is read as YAML 1.2 with the core schema (v0.3 §4)");
        }

        var (customTags, hasMergeKey) = SurveyTagsAndMergeKeys(document.StoredFrontmatter.AsMapping());
        foreach (var tag in customTags)
        {
            // A tag's %XX escapes can spell any character, line breaks included.
            Warn(DiagnosticCode.CustomYamlTag, $"the frontmatter carries the custom YAML tag \"{YamlKeyComparer.Escape(tag, ShownTagLength)}\", which producers SHOULD NOT use (v0.3 §4)");
        }

        if (hasMergeKey)
        {
            Warn(DiagnosticCode.MergeKey, "the YAML 1.2 core schema has no merge key: `<<` is read as an ordinary key (v0.3 §4)");
        }

        foreach (var (field, value) in nonText)
        {
            var kind = value is YamlBool ? "boolean" : "number";
            // A float never displays in scientific notation: cut one that runs to hundreds of digits.
            var shown = YamlKeyComparer.Escape(value.AsDisplayString()!, YamlKeyComparer.ShownKeyLength);
            Warn(DiagnosticCode.ScalarNotText, $"`{field}` is read as the {kind} {shown}, not as text; put the value in quotes to keep it as written (v0.3 §4)", field);
        }
    }

    /// <summary>
    /// One pass over a frontmatter, keys included: its distinct tags outside the core schema, in
    /// document order, and whether any mapping has a <c>&lt;&lt;</c> key (untagged, or tagged as
    /// YAML 1.1's merge key). An explicit stack, never a recursion: values nest up to the
    /// reader's bound, and keys can be collections. Each collection is entered once, so the walk
    /// is linear and ends on a value built in code that shares or holds itself.
    /// </summary>
    internal static (IReadOnlyList<string> CustomTags, bool HasMergeKey) SurveyTagsAndMergeKeys(YamlMapping frontmatter)
    {
        var tags = new List<string>();
        var hasMergeKey = false;

        // By reference first: the copies aliases make share one tag string, which is then
        // hashed once however many nodes carry it. By text second, for the report.
        var seenInstances = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var seenTags = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<YamlValue>();
        pending.Push(frontmatter);
        while (pending.TryPop(out var value))
        {
            if (value.Tag is { } tag && seenInstances.Add(tag) && seenTags.Add(tag))
            {
                tags.Add(tag);
            }

            // Children are pushed last first, so they are visited in document order.
            if (value is YamlSequence sequence && seenInstances.Add(sequence))
            {
                for (var i = sequence.Items.Count - 1; i >= 0; i--)
                {
                    pending.Push(sequence.Items[i]);
                }
            }
            else if (value is YamlMapping mapping && seenInstances.Add(mapping))
            {
                var entries = mapping.Entries;
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    hasMergeKey |= entries[i].Key is YamlString { Value: "<<", Tag: null or MergeTag };
                    pending.Push(entries[i].Value);
                    pending.Push(entries[i].Key);
                }
            }
        }

        return (tags, hasMergeKey);
    }

    // Reserved log diagnostics (OKF v0.3 §9 and §11.1).

    /// <summary>Checks one <c>log.md</c> (§9).</summary>
    private static async ValueTask ValidateLogAsync(Bundle bundle, BundleKey key, List<Diagnostic> diagnostics, CancellationToken ct)
    {
        var path = BundleDisplayPath.Compose(bundle.Location, key);
        string text;
        try
        {
            text = (await bundle.ReadResourceTextAsync(key, null, ct).ConfigureAwait(false)).Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            // As for index.md: a provider failure is not caught here (#247).
            diagnostics.Add(new Diagnostic(Severity.Error, path, null, $"log.md could not be read: {e.Message}", DiagnosticCode.UnparseableLog));
            return;
        }

        var log = ChangeLog.Parse(text);
        if (log.HasFrontmatter)
        {
            diagnostics.Add(new Diagnostic(
                Severity.Error, path, null, "log.md must not have frontmatter", DiagnosticCode.LogHasFrontmatter));
        }

        if (log.HasEntriesOutsideDays)
        {
            diagnostics.Add(new Diagnostic(
                Severity.Warning, path, null, "log entries appear outside a date section", DiagnosticCode.LogEntryOutsideDay));
        }

        var dates = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (var day in log.Days)
        {
            if (!ChangeLog.IsIsoDate(day.Date))
            {
                diagnostics.Add(new Diagnostic(
                    Severity.Error, path, null,
                    $"log date heading is not ISO-8601 `YYYY-MM-DD`: {DebugQuote.Quote(day.Date)}",
                    DiagnosticCode.LogDateInvalid));
                continue;
            }

            if (!dates.Add(day.Date))
            {
                diagnostics.Add(new Diagnostic(
                    Severity.Warning, path, null, $"duplicate log date heading: {day.Date}",
                    DiagnosticCode.LogDateDuplicate));
            }

            if (previous is not null && string.CompareOrdinal(day.Date, previous) > 0)
            {
                diagnostics.Add(new Diagnostic(
                    Severity.Warning, path, null, $"log date {day.Date} follows older date {previous}",
                    DiagnosticCode.LogDayOutOfOrder));
            }

            previous = day.Date;
        }
    }

    /// <summary>
    /// Light ISO-8601 datetime check: a <c>YYYY-MM-DD</c> date shape,
    /// optionally followed by <c>T&lt;time&gt;</c> with an optional zone.
    /// This is a permissive shape check retained for the legacy
    /// <c>timestamp</c> field (Appendix B.1).
    /// </summary>
    /// <remarks>
    /// It checks only the date shape and month/day ranges, so it accepts an impossible
    /// calendar date or a broken time. That is why the validator no longer uses
    /// it for §5 timestamp keys: those go through the shared internal
    /// <c>OkfTimestamp</c> classifier, which reads the whole value. Retained as
    /// public API for consumers that want the loose shape check.
    /// </remarks>
    /// <param name="s">The value to check.</param>
    public static bool IsIso8601DateTime(string s)
    {
        var sepIndex = s.IndexOfAny(['T', ' ']);
        var datePart = sepIndex >= 0 ? s[..sepIndex] : s;
        return ChangeLog.HasLegacyDateShape(datePart);
    }

    /// <summary>
    /// Whether the value is a representable RFC 3339 date-time with an offset or full date (OKF v0.3 §5).
    /// </summary>
    /// <param name="s">The raw frontmatter value.</param>
    public static bool IsConformantInstant(string s) => OkfTimestamp.IsConformant(s);

    /// <summary>Checks every §5 timestamp position with the shared parser and its field-specific warning code.</summary>
    private static void CheckTemporal(
        List<Diagnostic> diagnostics,
        Concept concept,
        string raw,
        string label,
        string field,
        DiagnosticCode invalidCode)
    {
        if (!OkfTimestamp.TryParse(raw, out _))
        {
            diagnostics.Add(new Diagnostic(Severity.Warning, concept.Path, concept.Id, $"{label} {DebugQuote.Quote(raw)} is not an RFC 3339 date-time with an offset or a full date (§5)", invalidCode, field));
        }
    }

}
