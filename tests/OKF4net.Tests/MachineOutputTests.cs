// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OKF4net.Internal;

namespace OKF4net.Tests;

/// <summary>
/// Full-projection tests for the five machine outputs (design §5.1, §5.3):
/// each compares the ENTIRE document to a hand-derived expectation, so a
/// projected value that no field-by-field test asserted -- the round-1 hole
/// was <c>findings[].status</c> -- cannot drift, and a property that appears
/// or disappears fails the test. The expectations are derived from the
/// fixture files, the hand-verified text snapshots and the source lines that
/// project each value, never captured from a run: a captured expectation is
/// the tautology the update mode exists to refuse.
/// </summary>
public class MachineOutputTests
{
    private static readonly string AppendixA = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "appendix_a");
    private static readonly string OkfV02 = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v02");
    private static readonly string OkfV02Reserved = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v02_reserved");
    private static readonly string OkfV03 = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v03");

    /// <summary>The date every pinned invocation here evaluates at; before any fixture's <c>stale_after</c>.</summary>
    private const string AsOf = "2026-09-25";

    private static (int Code, string Out, string Err) Run(params string[] args) => TestPaths.Run(args);

    /// <summary>A path with forward slashes, the form the expectations are written in.</summary>
    private static string Fwd(string path) => path.Replace('\\', '/');

    /// <summary>
    /// The one normalisation <c>GoldenParityTests</c> applies to JSON output
    /// (<c>Audit_json_matches_golden</c>): on Windows the projected file paths
    /// carry native separators, escaped by the serializer as the two-character
    /// sequence <c>\\</c>. Collapsed to <c>/</c> on the OUTPUT before parsing,
    /// so the expectations can be written once for every platform. The raw
    /// <c>bundle</c> string is asserted BEFORE this, so a projection that
    /// rewrote the argument's separators would still be caught.
    /// </summary>
    private static string NormalizeJsonPaths(string json) => json.Replace("\\\\", "/");

    [Theory]
    [InlineData("next quarter")]
    [InlineData("2020-13-01")]
    [InlineData("[2026-01-01]")]
    [InlineData("{a: b}")]
    public void An_unreadable_stale_after_is_listed_by_stale_and_shown_malformed(string deadline)
    {
        // v0.3 §5.5/§11.2, lot 5 design §4: worklist inclusion is not a stale verdict.
        using var tmp = new TempDir();
        tmp.Write("bad.md", $"---\ntype: Note\nstale_after: {deadline}\n---\n");
        tmp.Write("fresh.md", "---\ntype: Note\nstale_after: 2099-01-01\n---\n");
        tmp.Write("none.md", "---\ntype: Note\n---\n");
        tmp.Write("stale.md", "---\ntype: Note\nstale_after: 2026-01-01\n---\n");

        var text = Run("audit", tmp.Path, "--as-of", AsOf);
        Assert.Equal(0, text.Code);
        Assert.Contains("1 unreadable stale_after\n", text.Out);
        Assert.Contains("needs attention (2):", text.Out);
        Assert.Contains("bad  malformed-stale-after  unverified  stable", text.Out);
        var filtered = Run("audit", tmp.Path, "--as-of", AsOf, "--stale");
        Assert.Equal(0, filtered.Code);
        Assert.Contains("bad  malformed-stale-after  unverified  stable", filtered.Out);
        Assert.DoesNotContain("fresh  ", filtered.Out);
        Assert.DoesNotContain("none  ", filtered.Out);

        var result = Run("audit", tmp.Path, "--as-of", AsOf, "--stale", "--json");
        Assert.Equal(0, result.Code);
        using var json = JsonDocument.Parse(result.Out);
        Assert.Equal(1, json.RootElement.GetProperty("unreadableStaleAfter").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("staleCount").GetInt32());
        var findings = json.RootElement.GetProperty("findings").EnumerateArray().ToArray();
        Assert.Equal(["bad", "stale"], findings.Select(f => f.GetProperty("conceptId").GetString()));
        Assert.Equal(JsonValueKind.Null, findings[0].GetProperty("stale").ValueKind);
        Assert.True(findings[1].GetProperty("stale").GetBoolean());
        Assert.All(findings, f => Assert.False(f.TryGetProperty("statusRaw", out _)));

        tmp.Write("bad.md", "---\ntype: Note\n---\n");
        var clean = Run("audit", tmp.Path, "--as-of", AsOf, "--json");
        Assert.Equal(0, clean.Code);
        using var cleanJson = JsonDocument.Parse(clean.Out);
        Assert.False(cleanJson.RootElement.TryGetProperty("unreadableStaleAfter", out _));
        Assert.False(cleanJson.RootElement.GetProperty("status").TryGetProperty("unknown", out _));
        var cleanText = Run("audit", tmp.Path, "--as-of", AsOf);
        Assert.Equal(0, cleanText.Code);
        Assert.DoesNotContain("unreadable stale_after", cleanText.Out);
        Assert.DoesNotContain("  unknown", cleanText.Out);
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("Deprecated")]
    [InlineData("[deprecated]")]
    [InlineData("{a: b}")]
    public void A_status_filter_stable_excludes_unknown(string status)
    {
        using var tmp = new TempDir();
        tmp.Write("unknown.md", $"---\ntype: Note\nstatus: {status}\n---\n");
        tmp.Write("empty.md", "---\ntype: Note\nstatus: \"\"\n---\n");
        tmp.Write("absent.md", "---\ntype: Note\n---\n");

        var result = Run("audit", tmp.Path, "--status", "stable", "--json");
        Assert.Equal(0, result.Code);
        using var json = JsonDocument.Parse(result.Out);
        Assert.Equal(["absent", "empty"], json.RootElement.GetProperty("findings").EnumerateArray()
            .Select(f => f.GetProperty("conceptId").GetString()));
        Assert.Equal(2, json.RootElement.GetProperty("status").GetProperty("stable").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("status").GetProperty("unknown").GetInt32());
    }

    [Theory]
    [InlineData("archived", "archived")]
    [InlineData("Deprecated", "Deprecated")]
    [InlineData("[deprecated]", null)]
    [InlineData("{a: b}", null)]
    public void Status_unknown_filter_lists_unknown_with_the_raw_value(string status, string? raw)
    {
        using var tmp = new TempDir();
        tmp.Write("unknown.md", $"---\ntype: Note\nstatus: {status}\n---\n");
        tmp.Write("stable.md", "---\ntype: Note\n---\n");

        var result = Run("audit", tmp.Path, "--status", "unknown", "--json");
        Assert.Equal(0, result.Code);
        using var json = JsonDocument.Parse(result.Out);
        Assert.Equal("unknown", json.RootElement.GetProperty("query").GetProperty("status").GetString());
        var finding = Assert.Single(json.RootElement.GetProperty("findings").EnumerateArray());
        Assert.Equal("unknown", finding.GetProperty("status").GetString());
        Assert.Equal(raw, finding.GetProperty("statusRaw").GetString());
        var text = Run("audit", tmp.Path, "--status", "unknown");
        Assert.Equal(0, text.Code);
        Assert.Equal($"unknown  no-stale-after  unverified  unknown{(raw is null ? "" : $" ({raw})")}\n", text.Out);
    }

    [Theory]
    [InlineData("", "human-reviewed", false)]
    [InlineData("generated: {by: process:writer, at: 2026-07-04}\n", "human-reviewed", false)]
    [InlineData("generated: {by: process:writer, at: 2026-07-06}\n", "unverified", true)]
    [InlineData("generated: {by: process:writer}\n", "unverified", true)]
    public void lastVerifiedAt_is_the_latest_event(string generation, string tier, bool outdated)
    {
        // §5.2: latest instant, neither list end; use history when none is current.
        using var tmp = new TempDir();
        tmp.Write("note.md", "---\ntype: Note\n" + generation + "verified:\n" +
            "  - {by: human:ada, at: 2026-07-05T11:00:00+02:00}\n" +
            "  - {by: human:bob, at: 2026-07-05T10:00:00Z}\n" +
            "  - {by: process:bot, at: 2026-07-01}\n---\n");
        var result = Run("audit", tmp.Path, "--type", "Note", "--json");
        Assert.Equal(0, result.Code);
        using var json = JsonDocument.Parse(result.Out);
        var finding = Assert.Single(json.RootElement.GetProperty("findings").EnumerateArray());
        Assert.Equal("2026-07-05T10:00:00Z", finding.GetProperty("lastVerifiedAt").GetString());
        Assert.Equal(tier, finding.GetProperty("trust").GetString());
        Assert.Equal(outdated, finding.GetProperty("reviewOutdated").GetBoolean());
    }

    /// <summary>The <c>bundle</c> property as projected, before any normalisation: the argument verbatim.</summary>
    private static void AssertRawBundle(string expectedArgument, string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        Assert.Equal(expectedArgument, doc.RootElement.GetProperty("bundle").GetString());
    }

    [Fact]
    public void Validate_json_projects_v03_corpus_diagnostics()
    {
        var r = Run("validate", OkfV03, "--as-of", AsOf, "--json");
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        using var json = JsonDocument.Parse(r.Out);
        var result = json.RootElement;
        Assert.Equal(OkfV03, result.GetProperty("bundle").GetString());
        Assert.Equal("2026-09-25T00:00:00Z", result.GetProperty("evaluatedAt").GetString());
        Assert.True(result.GetProperty("conformant").GetBoolean());
        Assert.Equal(4, result.GetProperty("conceptCount").GetInt32());
        Assert.Equal(0, result.GetProperty("errorCount").GetInt32());
        Assert.Equal(5, result.GetProperty("warningCount").GetInt32());
        Assert.Equal(0, result.GetProperty("infoCount").GetInt32());

        var diagnostics = result.GetProperty("diagnostics").EnumerateArray().Select(d =>
        {
            Assert.Equal("warning", d.GetProperty("severity").GetString());
            return (d.GetProperty("code").GetString(), Fwd(Path.GetRelativePath(OkfV03, d.GetProperty("path").GetString()!)),
                d.GetProperty("conceptId").GetString(), d.GetProperty("field").GetString());
        }).ToArray();
        Assert.Equal(5, diagnostics.Length);
        Assert.Contains(("MissingType", "notes.md", null, "type"), diagnostics);
        Assert.Contains(("FrontmatterPathMissing", "metrics/legacy.md", "metrics/legacy", "sources[0].resource"), diagnostics);
        Assert.Contains(("ConceptStale", "metrics/old.md", "metrics/old", "stale_after"), diagnostics);
        Assert.Contains(("StatusUnknown", "pending.md", "pending", "status"), diagnostics);
        Assert.Contains(("StaleAfterInvalid", "pending.md", "pending", "stale_after"), diagnostics);
    }

    [Fact]
    public void Info_json_projects_v03_corpus_membership_links_and_metadata()
    {
        var r = Run("info", OkfV03, "--json");
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        AssertRawBundle(OkfV03, r.Out);

        // §3 and §6.4: four concept files, four body links and three field edges.
        // §8.1: version and metadata come from the root index.
        var expected = $$"""
        {
          "bundle": "{{Fwd(OkfV03)}}",
          "okfVersion": "0.3",
          "conceptCount": 4,
          "indexFileCount": 1,
          "logFileCount": 1,
          "types": { "Attested Computation": 1, "Metric": 2, "Note": 1 },
          "linkCount": 7,
          "brokenLinkCount": 0,
          "parseErrors": [],
          "nonConceptFileCount": 1,
          "title": "Café Sales Bundle",
          "description": "Sales definitions and a sample computation.",
          "license": "CC-BY-4.0",
          "extensions": "x-owner: retail\n"
        }
        """;
        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Audit_json_projects_v03_corpus_verification_and_freshness()
    {
        var r = Run("audit", OkfV03, "--as-of", AsOf, "--json");
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        AssertRawBundle(OkfV03, r.Out);

        // §5.2–§5.5: the latest check on old predates the edit. The absent
        // and future deadlines stay off the worklist; the malformed one is selected.
        var b = Fwd(OkfV03);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conceptCount": 4,
          "query": { "stale": true, "trust": null, "status": null, "type": null, "reviewOutdated": false },
          "trust": { "unverified": 2, "machine-confirmed": 1, "human-reviewed": 1 },
          "status": { "draft": 0, "stable": 1, "deprecated": 2, "unknown": 1 },
          "staleCount": 1,
          "nonConceptFileCount": 1,
          "unreadableStaleAfter": 1,
          "findings": [
            { "conceptId": "metrics/old", "path": "{{b}}/metrics/old.md", "type": "Metric", "title": "Old Sales", "trust": "unverified", "status": "deprecated", "staleAfter": "2026-09-25", "stale": true, "lastVerifiedAt": "2026-09-23T00:00:00Z", "lastChangedAt": "2026-09-24T00:00:00Z", "reviewOutdated": true },
            { "conceptId": "pending", "path": "{{b}}/pending.md", "type": "Note", "title": "Pending Review", "trust": "unverified", "status": "unknown", "statusRaw": "retired", "staleAfter": "next-week", "stale": null, "lastVerifiedAt": null, "lastChangedAt": null, "reviewOutdated": false }
          ]
        }
        """;
        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Graph_dot_projects_v03_corpus_edges()
    {
        var r = Run("graph", OkfV03, "--dot");
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        var edges = r.Out.Split('\n')[2..^2];
        Assert.Equal(5, edges.Length);
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "  \"metrics/Café Sales\" -> \"pending\";",
                "  \"metrics/Café Sales\" -> \"metrics/old\";",
                "  \"metrics/legacy\" -> \"metrics/Café Sales\";",
                "  \"metrics/legacy\" -> \"metrics/old\";",
                "  \"metrics/old\" -> \"metrics/Café Sales\";",
            },
            edges.ToHashSet(StringComparer.Ordinal));
    }

    [Fact]
    public void V03_corpus_resolves_replacements_computation_and_log_days()
    {
        var bundle = Bundle.Load(OkfV03);
        var cafe = ConceptId.Parse("metrics/Café Sales");
        Assert.Equal(new ReplacementResult(cafe, ReplacementReason.Followed), bundle.ReplacementOf(ConceptId.Parse("metrics/legacy")));
        var computation = Assert.IsType<Concept>(bundle.Get(cafe));
        Assert.Equal(new SanctionedComputation(ComputationSource.Inline, "SELECT 2 AS sales;", null), computation.Document.Computation());
        Assert.Equal(Freshness.Fresh, computation.Document.Frontmatter.Lifecycle.FreshnessAt(new FixedClock(new DateOnly(2026, 9, 25)).Now));

        var log = ChangeLog.Parse(File.ReadAllText(Path.Combine(OkfV03, "log.md")));
        Assert.Equal(["2026-09-24", "2026-09-01"], log.Days.Select(day => day.Date));
        Assert.All(log.Days, day => Assert.Single(day.Entries));
    }

    [Fact]
    public void Validate_json_projects_a_conformant_bundle_completely()
    {
        var r = Run("validate", AppendixA, "--as-of", AsOf, "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(AppendixA, r.Out);

        var b = Fwd(AppendixA);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conformant": true,
          "conceptCount": 4,
          "errorCount": 0,
          "warningCount": 8,
          "infoCount": 0,
          "diagnostics": [
            { "severity": "warning", "code": "LegacyTimestamp", "path": "{{b}}/datasets/sales.md", "conceptId": "datasets/sales", "field": "timestamp", "message": "`timestamp` is a legacy field; prefer `generated.at`" },
            { "severity": "warning", "code": "MissingRecommendedField", "path": "{{b}}/tables/customers.md", "conceptId": "tables/customers", "field": "resource", "message": "missing recommended frontmatter field `resource`" },
            { "severity": "warning", "code": "MissingRecommendedField", "path": "{{b}}/tables/customers.md", "conceptId": "tables/customers", "field": "tags", "message": "missing recommended frontmatter field `tags`" },
            { "severity": "warning", "code": "LegacyTimestamp", "path": "{{b}}/tables/customers.md", "conceptId": "tables/customers", "field": "timestamp", "message": "`timestamp` is a legacy field; prefer `generated.at`" },
            { "severity": "warning", "code": "LegacyTimestamp", "path": "{{b}}/tables/orders.md", "conceptId": "tables/orders", "field": "timestamp", "message": "`timestamp` is a legacy field; prefer `generated.at`" },
            { "severity": "warning", "code": "MissingRecommendedField", "path": "{{b}}/tables/users.md", "conceptId": "tables/users", "field": "description", "message": "missing recommended frontmatter field `description`" },
            { "severity": "warning", "code": "MissingRecommendedField", "path": "{{b}}/tables/users.md", "conceptId": "tables/users", "field": "resource", "message": "missing recommended frontmatter field `resource`" },
            { "severity": "warning", "code": "MissingRecommendedField", "path": "{{b}}/tables/users.md", "conceptId": "tables/users", "field": "tags", "message": "missing recommended frontmatter field `tags`" }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Validate_json_projects_a_non_conformant_bundle_completely()
    {
        // The opposite case for every verdict-bearing field: conformant false,
        // errorCount non-zero, warningCount zero, diagnostics without a
        // conceptId or field (these findings apply to the reserved files as a whole).
        // The broken index's message is the YAML 1.2 reader's:
        // `title: [unterminated` leaves a flow sequence open, found at the end of
        // the block, line 2 of the frontmatter (the old parser said line 1).
        var r = Run("validate", OkfV02Reserved, "--as-of", AsOf, "--json");
        Assert.Equal(1, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(OkfV02Reserved, r.Out);

        var b = Fwd(OkfV02Reserved);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conformant": false,
          "conceptCount": 1,
          "errorCount": 3,
          "warningCount": 0,
          "infoCount": 0,
          "diagnostics": [
            { "severity": "error", "code": "UnparseableIndex", "path": "{{b}}/broken/index.md", "conceptId": null, "field": null, "message": "unparseable index.md: Invalid YAML in frontmatter: YAML error at line 2: a flow collection is not closed: its ']' or '}' is missing" },
            { "severity": "error", "code": "IndexHasFrontmatter", "path": "{{b}}/sub/index.md", "conceptId": null, "field": null, "message": "index.md must not contain frontmatter (§8)" },
            { "severity": "error", "code": "LogDateInvalid", "path": "{{b}}/log.md", "conceptId": null, "field": null, "message": "log date heading is not ISO-8601 `YYYY-MM-DD`: \"not-a-date\"" }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Validate_json_projects_an_info_diagnostic_completely()
    {
        // The two projections above both carry infoCount 0, so a projection
        // that returned a constant 0 passed every test (an external review's
        // mutation survived). A broken cross-link is the one diagnostic the
        // validator reports as info (Validate.cs: "Broken cross-links are
        // permitted; report them as info only"): Diagnostic(Severity.Info,
        // path: null, concept: the source, "link target does not resolve to
        // a concept in the bundle: " + the link's target as written,
        // DiagnosticCode.BrokenLink), with no field. The concept carries
        // every recommended field so nothing else is reported, and a
        // conformant bundle with a non-zero infoCount still exits 0.
        using var tmp = new TempDir();
        tmp.Write(
            "a.md",
            "---\ntype: Note\ntitle: A\ndescription: d\nresource: https://example.com/a\ntags: [x]\n---\n\nSee [gone](/missing.md).\n");

        var r = Run("validate", tmp.Path, "--as-of", AsOf, "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(tmp.Path, r.Out);

        var expected = $$"""
        {
          "bundle": "{{Fwd(tmp.Path)}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conformant": true,
          "conceptCount": 1,
          "errorCount": 0,
          "warningCount": 0,
          "infoCount": 1,
          "diagnostics": [
            { "severity": "info", "code": "BrokenLink", "path": null, "conceptId": "a", "field": null, "message": "link target does not resolve to a concept in the bundle: /missing.md" }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Validate_json_projects_a_malformed_generated_completely()
    {
        // #271: a `generated` that is not a mapping (§5.2) is reported as
        // Diagnostic(Severity.Warning, concept.Path, concept.Id, "generated must
        // be a `{by, at}` mapping", DiagnosticCode.GeneratedMalformed, "generated"),
        // the counterpart of VerifiedMalformed. The concept carries every
        // recommended field, so it is the only diagnostic; a warning keeps the
        // bundle conformant and the exit code 0.
        using var tmp = new TempDir();
        tmp.Write(
            "a.md",
            "---\ntype: Note\ntitle: A\ndescription: d\nresource: https://example.com/a\ntags: [x]\ngenerated: \"by: human:me at: 2026-07-27\"\n---\n\nBody.\n");

        var r = Run("validate", tmp.Path, "--as-of", AsOf, "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(tmp.Path, r.Out);

        var b = Fwd(tmp.Path);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conformant": true,
          "conceptCount": 1,
          "errorCount": 0,
          "warningCount": 1,
          "infoCount": 0,
          "diagnostics": [
            { "severity": "warning", "code": "GeneratedMalformed", "path": "{{b}}/a.md", "conceptId": "a", "field": "generated", "message": "generated must be a `{by, at}` mapping" }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Info_json_projects_appendix_a_completely()
    {
        var r = Run("info", AppendixA, "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(AppendixA, r.Out);

        var expected = $$"""
        {
          "bundle": "{{Fwd(AppendixA)}}",
          "okfVersion": null,
          "conceptCount": 4,
          "indexFileCount": 0,
          "logFileCount": 1,
          "types": { "BigQuery Dataset": 1, "BigQuery Table": 3 },
          "linkCount": 5,
          "brokenLinkCount": 0,
          "parseErrors": []
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Info_json_projects_the_opposite_cases_completely()
    {
        // okfVersion present, a broken link, a parse error, an index file and
        // no log file: the opposite of every appendix_a value above.
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\nokf_version: \"0.2\"\n---\n\n# Root\n");
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: d\n---\n\nSee [b](/b.md) and [gone](/missing.md).\n");
        tmp.Write("b.md", "---\ntype: Note\ntitle: B\ndescription: d\n---\n\nbody\n");
        tmp.Write("bad.md", "---\ntype: Note\nk: *a\n---\nbody\n");

        var r = Run("info", tmp.Path, "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(tmp.Path, r.Out);

        // The parse error's message is DERIVED: aliases are YAML now (they used to
        // be refused as unsupported by the old subset parser), and `*a` is refused
        // because the document defines no anchor `a` (YAML 1.2.2 §3.2.2.2): the
        // composer's "alias *a has no anchor", wrapped by
        // YamlParseException.FormatMessage with the frontmatter line (the alias is
        // on line 2 of the frontmatter), then by OkfDocument.Parse's "Invalid YAML
        // in frontmatter: " prefix. Not read from r.Out.
        var expected = $$"""
        {
          "bundle": "{{Fwd(tmp.Path)}}",
          "okfVersion": "0.2",
          "conceptCount": 2,
          "indexFileCount": 1,
          "logFileCount": 0,
          "types": { "Note": 2 },
          "linkCount": 2,
          "brokenLinkCount": 1,
          "parseErrors": [
            { "path": "{{Fwd(Path.Combine(tmp.Path, "bad.md"))}}", "message": "Invalid YAML in frontmatter: YAML error at line 2: alias *a has no anchor" }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Audit_json_projects_a_stale_finding_completely()
    {
        var r = Run("audit", OkfV02, "--as-of", "2099-06-01", "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(OkfV02, r.Out);

        var b = Fwd(OkfV02);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2099-06-01",
          "evaluatedAt": "2099-06-01T00:00:00Z",
          "conceptCount": 2,
          "query": { "stale": true, "trust": null, "status": null, "type": null, "reviewOutdated": false },
          "trust": { "unverified": 1, "machine-confirmed": 0, "human-reviewed": 1 },
          "status": { "draft": 0, "stable": 1, "deprecated": 0, "unknown": 1 },
          "staleCount": 1,
          "findings": [
            { "conceptId": "metrics/dau", "path": "{{b}}/metrics/dau.md", "type": "Metric", "title": "Daily Active Users", "trust": "human-reviewed", "status": "stable", "staleAfter": "2099-01-01T00:00:00Z", "stale": true, "lastVerifiedAt": "2026-07-03T00:00:00Z", "lastChangedAt": "2026-07-01T00:00:00Z", "reviewOutdated": false }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Audit_json_projects_an_empty_stale_query_completely()
    {
        // Same bundle before anything is stale: staleCount 0, findings empty,
        // the counts unchanged -- they are bundle-wide, not query-scoped.
        var r = Run("audit", OkfV02, "--as-of", AsOf, "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);

        var expected = $$"""
        {
          "bundle": "{{Fwd(OkfV02)}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conceptCount": 2,
          "query": { "stale": true, "trust": null, "status": null, "type": null, "reviewOutdated": false },
          "trust": { "unverified": 1, "machine-confirmed": 0, "human-reviewed": 1 },
          "status": { "draft": 0, "stable": 1, "deprecated": 0, "unknown": 1 },
          "staleCount": 0,
          "findings": []
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Audit_json_projects_a_filtered_query_completely()
    {
        // Every query field non-null at once; --stale is off because a filter
        // is a report over the selection, so `dau` is listed for its trust and
        // still reported stale at this date.
        var r = Run("audit", OkfV02, "--as-of", "2099-06-01", "--status", "stable", "--type", "Metric", "--trust", "human-reviewed", "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);

        var b = Fwd(OkfV02);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2099-06-01",
          "evaluatedAt": "2099-06-01T00:00:00Z",
          "conceptCount": 2,
          "query": { "stale": false, "trust": ["human-reviewed"], "status": "stable", "type": "Metric", "reviewOutdated": false },
          "trust": { "unverified": 1, "machine-confirmed": 0, "human-reviewed": 1 },
          "status": { "draft": 0, "stable": 1, "deprecated": 0, "unknown": 1 },
          "staleCount": 1,
          "findings": [
            { "conceptId": "metrics/dau", "path": "{{b}}/metrics/dau.md", "type": "Metric", "title": "Daily Active Users", "trust": "human-reviewed", "status": "stable", "staleAfter": "2099-01-01T00:00:00Z", "stale": true, "lastVerifiedAt": "2026-07-03T00:00:00Z", "lastChangedAt": "2026-07-01T00:00:00Z", "reviewOutdated": false }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Audit_json_projects_distinct_categories_with_asymmetric_counts()
    {
        // okf_v02 only ever yields stable / human-reviewed, with zeros in the
        // other buckets, so a projection that permuted the vocabularies would
        // pass the three tests above. Here every count differs from its
        // neighbours: trust 1/2/0, status 2/0/1.
        using var tmp = new TempDir();
        tmp.Write("d1.md", "---\ntype: Note\ntitle: D1\nstatus: draft\nverified:\n  - { by: process:bot, at: 2026-06-01T00:00:00Z }\n---\n\nbody\n");
        tmp.Write("d2.md", "---\ntype: Note\ntitle: D2\nstatus: draft\nverified:\n  - { by: process:bot, at: 2026-06-01T00:00:00Z }\n---\n\nbody\n");
        tmp.Write("e.md", "---\ntype: Note\ntitle: E\nstatus: deprecated\n---\n\nbody\n");

        var r = Run("audit", tmp.Path, "--as-of", AsOf, "--status", "draft", "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(tmp.Path, r.Out);

        var b = Fwd(tmp.Path);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conceptCount": 3,
          "query": { "stale": false, "trust": null, "status": "draft", "type": null, "reviewOutdated": false },
          "trust": { "unverified": 1, "machine-confirmed": 2, "human-reviewed": 0 },
          "status": { "draft": 2, "stable": 0, "deprecated": 1 },
          "staleCount": 0,
          "findings": [
            { "conceptId": "d1", "path": "{{b}}/d1.md", "type": "Note", "title": "D1", "trust": "machine-confirmed", "status": "draft", "staleAfter": null, "stale": false, "lastVerifiedAt": "2026-06-01T00:00:00Z", "lastChangedAt": null, "reviewOutdated": false },
            { "conceptId": "d2", "path": "{{b}}/d2.md", "type": "Note", "title": "D2", "trust": "machine-confirmed", "status": "draft", "staleAfter": null, "stale": false, "lastVerifiedAt": "2026-06-01T00:00:00Z", "lastChangedAt": null, "reviewOutdated": false }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Audit_json_review_dates_keep_fractional_seconds_so_the_comparison_is_reproducible()
    {
        // #156: a review at 10:00:00.1Z and a change at 10:00:00.9Z are different instants and
        // `reviewOutdated` is true; the two dates must not both print as 10:00:00Z. A whole-second
        // stamp keeps its historical spelling, and a trailing zero of a fraction is dropped.
        using var tmp = new TempDir();
        tmp.Write("frac.md", "---\ntype: Note\ntitle: F\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T10:00:00.9Z }\nverified:\n  - { by: human:ada, at: 2026-07-05T10:00:00.1Z }\n---\n\nbody\n");
        tmp.Write("whole.md", "---\ntype: Note\ntitle: W\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T10:00:00.50Z }\nverified:\n  - { by: human:ada, at: 2026-07-05T10:00:00Z }\n---\n\nbody\n");

        var r = Run("audit", tmp.Path, "--as-of", AsOf, "--review-outdated", "--json");
        Assert.Equal(0, r.Code);

        var json = NormalizeJsonPaths(r.Out);
        Assert.Contains("\"lastVerifiedAt\":\"2026-07-05T10:00:00.1Z\",\"lastChangedAt\":\"2026-07-05T10:00:00.9Z\",\"reviewOutdated\":true", json);
        Assert.Contains("\"lastVerifiedAt\":\"2026-07-05T10:00:00Z\",\"lastChangedAt\":\"2026-07-05T10:00:00.5Z\",\"reviewOutdated\":true", json);
    }

    [Fact]
    public void Audit_json_keeps_last_changed_at_null_for_generated_without_at_despite_legacy_timestamp()
    {
        using var tmp = new TempDir();
        tmp.Write("note.md", "---\ntype: Note\ngenerated: {by: agent/1}\ntimestamp: 2020-01-01\nverified: {by: human:ada, at: 2021-01-01}\n---\n");
        var result = Run("audit", tmp.Path, "--review-outdated", "--json");
        Assert.Equal(0, result.Code);
        using var json = JsonDocument.Parse(result.Out);
        var finding = Assert.Single(json.RootElement.GetProperty("findings").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, finding.GetProperty("lastChangedAt").ValueKind);
        Assert.True(finding.GetProperty("reviewOutdated").GetBoolean());
    }

    [Fact]
    public void Audit_json_projects_a_review_outdated_query_completely()
    {
        // #156, hand-derived. `changed` was regenerated after its latest stamp (the human one at
        // 10:00, not the earlier process one): outdated. `legacy` has no `generated` and falls back to
        // the legacy `timestamp` (Appendix B.1), later than its review: outdated. `offset` changed at 12:00+02:00 =
        // 10:00Z, the instant of its review: not strictly later, kept out. `unreadable` has one
        // stamp whose `at` does not read and one that does (09:00Z), before its change: outdated, its
        // latest readable stamp counting. `never` has no stamp: no review to be outdated.
        using var tmp = new TempDir();
        tmp.Write("changed.md", "---\ntype: Note\ntitle: C\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T11:00:00Z }\nverified:\n  - { by: human:ada, at: 2026-07-05T10:00:00Z }\n  - { by: process:bot, at: 2026-07-01T00:00:00Z }\n---\n\nbody\n");
        tmp.Write("legacy.md", "---\ntype: Note\ntitle: L\ntimestamp: 2026-07-09T00:00:00Z\nverified:\n  - { by: human:ada, at: 2026-07-08T00:00:00Z }\n---\n\nbody\n");
        tmp.Write("offset.md", "---\ntype: Note\ntitle: O\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T12:00:00+02:00 }\nverified:\n  - { by: human:ada, at: 2026-07-05T10:00:00Z }\n---\n\nbody\n");
        tmp.Write("unreadable.md", "---\ntype: Note\ntitle: U\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T10:00:00Z }\nverified:\n  - { by: human:ada, at: last tuesday }\n  - { by: process:bot, at: 2026-07-05T09:00:00Z }\n---\n\nbody\n");
        tmp.Write("never.md", "---\ntype: Note\ntitle: N\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T10:00:00Z }\n---\n\nbody\n");

        var r = Run("audit", tmp.Path, "--as-of", AsOf, "--review-outdated", "--json");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        AssertRawBundle(tmp.Path, r.Out);

        var b = Fwd(tmp.Path);
        var expected = $$"""
        {
          "bundle": "{{b}}",
          "asOf": "2026-09-25",
          "evaluatedAt": "2026-09-25T00:00:00Z",
          "conceptCount": 5,
          "query": { "stale": false, "trust": null, "status": null, "type": null, "reviewOutdated": true },
          "trust": { "unverified": 4, "machine-confirmed": 0, "human-reviewed": 1 },
          "status": { "draft": 0, "stable": 5, "deprecated": 0 },
          "staleCount": 0,
          "findings": [
            { "conceptId": "changed", "path": "{{b}}/changed.md", "type": "Note", "title": "C", "trust": "unverified", "status": "stable", "staleAfter": null, "stale": false, "lastVerifiedAt": "2026-07-05T10:00:00Z", "lastChangedAt": "2026-07-05T11:00:00Z", "reviewOutdated": true },
            { "conceptId": "legacy", "path": "{{b}}/legacy.md", "type": "Note", "title": "L", "trust": "unverified", "status": "stable", "staleAfter": null, "stale": false, "lastVerifiedAt": "2026-07-08T00:00:00Z", "lastChangedAt": "2026-07-09T00:00:00Z", "reviewOutdated": true },
            { "conceptId": "unreadable", "path": "{{b}}/unreadable.md", "type": "Note", "title": "U", "trust": "unverified", "status": "stable", "staleAfter": null, "stale": false, "lastVerifiedAt": "2026-07-05T09:00:00Z", "lastChangedAt": "2026-07-05T10:00:00Z", "reviewOutdated": true }
          ]
        }
        """;

        JsonShape.AssertEquivalent(expected, NormalizeJsonPaths(r.Out));
    }

    [Fact]
    public void Passages_jsonl_projects_every_property_in_order()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\ntitle: Orders\ntags: [sales, daily]\nstatus: deprecated\n"
            + "generated: {by: pipeline, at: 2026-01-02T00:00:00Z}\n"
            + "verified: [{by: human:ada, at: 2026-01-01T00:00:00Z}]\n"
            + "superseded_by: b.md\nstale_after: 2000-01-01T02:00:00.0000001+02:00\n---\n\n# Schema\r\nfirst\r\n# Schema\r\nsecond\n");
        const string note = "symbols \u0001\u0085\u202E\U0001F600";
        tmp.Write("b.md", "---\ntype: Note\nstatus: retired\nstale_after: [unknown]\n---\n\n" + note + "\n");

        var r = Run("passages", tmp.Path);
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        Assert.EndsWith("\n", r.Out, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', r.Out);

        string[] propertyOrder =
        [
            "format", "id", "sectionId", "conceptId", "ordinal", "headings", "text", "embedText", "embedHash", "oversize",
            "type", "title", "tags", "trust", "reviewOutdated", "status", "statusKnown",
            "staleAfter", "staleAfterEpochMs", "staleAfterMalformed", "statusRaw", "stale", "supersededBy", "replacementId",
        ];
        (string Text, string ExpectedJson)[] expected =
        [
            Deprecated("# Schema\nfirst\n", "a#schema", 0),
            Deprecated("# Schema\nsecond", "a#schema.2", 1),
            (note, ExpectedPassage("b#", "b", 0, [], note, "b\n\n" + note, "Note", null, [],
                false, "unknown", false, null, null, "retired", null, null, null)),
        ];

        var lines = LfLines.Split(r.Out);
        Assert.Equal(expected.Length, lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            JsonShape.AssertEquivalent(expected[i].ExpectedJson, lines[i]);
            using var line = JsonDocument.Parse(lines[i]);
            var passage = line.RootElement;
            Assert.Equal(propertyOrder, passage.EnumerateObject().Select(property => property.Name));
            Assert.Equal(expected[i].Text, passage.GetProperty("text").GetString());
            Assert.Equal(Hash(passage.GetProperty("embedText").GetString()!), passage.GetProperty("embedHash").GetString());
        }

        static (string Text, string ExpectedJson) Deprecated(string text, string id, int ordinal) =>
            (text, ExpectedPassage(id, "a", ordinal, ["Schema"], text, "Orders > Schema\n\n" + text, "Metric", "Orders",
                ["sales", "daily"], true, "deprecated", true, "2000-01-01T00:00:00.0000001Z", 946684800001,
                null, true, "b.md", "b"));

        static string ExpectedPassage(
            string id, string conceptId, int ordinal, string[] headings, string text, string embedText, string type,
            string? title, string[] tags, bool reviewOutdated, string status, bool statusKnown,
            string? staleAfter, long? staleAfterEpochMs, string? statusRaw, bool? stale, string? supersededBy, string? replacementId) =>
            JsonSerializer.Serialize(new
            {
                format = "okf-passages/1",
                id,
                sectionId = id,
                conceptId,
                ordinal,
                headings,
                text,
                embedText,
                embedHash = Hash(embedText),
                oversize = false,
                type,
                title,
                tags,
                trust = "unverified",
                reviewOutdated,
                status,
                statusKnown,
                staleAfter,
                staleAfterEpochMs,
                staleAfterMalformed = stale is null,
                statusRaw,
                stale,
                supersededBy,
                replacementId,
            });

        static string Hash(string text) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>
    /// The restricted DOT grammar <c>WriteGraphDot</c> emits: header, the
    /// fixed <c>rankdir</c> line, one edge statement per link, a closing
    /// brace, nothing else. This is the guarantee -- Graphviz is not installed
    /// in CI and is not invoked; a document this grammar accepts that
    /// Graphviz would reject is outside what the test can promise.
    /// </summary>
    private static readonly Regex DotEdgeLine = new(
        "^  \"[^\"]+\" -> \"[^\"]+\"( \\[style=dashed, color=red\\])?;$",
        RegexOptions.CultureInvariant);

    [Fact]
    public void Graph_dot_follows_the_restricted_grammar_with_the_expected_edge_set()
    {
        // Three concepts: one with a resolved link and two broken ones, one
        // linked-to with no outgoing link, one isolated. Edge ORDER is not
        // asserted -- it is presentation (design §1); the SET is, and so is
        // its size, so an edge emitted twice cannot hide in a set. The second
        // broken target is NESTED (`does/not/exist`): the test this one
        // replaced used that shape, and without it an implementation that
        // kept only the last segment of a broken target passed the whole
        // suite (an external review's mutation survived).
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\n---\n\nSee [b](/b.md), [gone](/missing.md) and [deep](/does/not/exist.md).\n");
        tmp.Write("b.md", "---\ntype: Note\ntitle: B\n---\n\nno links\n");
        tmp.Write("c.md", "---\ntype: Note\ntitle: C\n---\n\nisolated\n");

        var r = Run("graph", tmp.Path, "--dot");
        Assert.Equal(0, r.Code);
        Assert.EndsWith("}\n", r.Out, StringComparison.Ordinal);

        var lines = r.Out.Split('\n');
        Assert.Equal("", lines[^1]); // the trailing newline
        Assert.Equal("digraph okf {", lines[0]);
        Assert.Equal("  rankdir=LR; node [shape=box, fontsize=10];", lines[1]);
        Assert.Equal("}", lines[^2]);

        var edges = lines[2..^2];
        Assert.Equal(3, edges.Length);
        Assert.All(edges, line => Assert.Matches(DotEdgeLine, line));
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "  \"a\" -> \"b\";",
                "  \"a\" -> \"missing\" [style=dashed, color=red];",
                "  \"a\" -> \"does/not/exist\" [style=dashed, color=red];",
            },
            edges.ToHashSet(StringComparer.Ordinal));
    }

    [Fact]
    public void Graph_dot_is_deterministic_across_runs()
    {
        var first = Run("graph", AppendixA, "--dot");
        var second = Run("graph", AppendixA, "--dot");
        Assert.Equal(0, first.Code);
        Assert.Equal(first.Out, second.Out);
    }

    [Fact]
    public void Graph_projects_field_edges_and_marks_them_in_text()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\nresource: /b.md\nsources: [{ resource: /void.md }]\n---\n\n[c](/c.md) [gone](/missing.md)\n");
        tmp.Write("b.md", "---\ntype: Note\n---\n");
        tmp.Write("c.md", "---\ntype: Note\n---\n");

        var dot = Run("graph", tmp.Path, "--dot");
        Assert.Equal(0, dot.Code);
        Assert.Empty(dot.Err);
        Assert.Equal(
            "digraph okf {\n  rankdir=LR; node [shape=box, fontsize=10];\n" +
            "  \"a\" -> \"c\";\n  \"a\" -> \"missing\" [style=dashed, color=red];\n  \"a\" -> \"b\";\n}\n",
            dot.Out);

        var graph = Run("graph", tmp.Path);
        Assert.Equal(0, graph.Code);
        Assert.Empty(graph.Err);
        Assert.Equal("a\n  -> c\n  -x missing\n  -> b (resource)\n", graph.Out);
    }

    [Fact]
    public void Parse_lists_body_links_only_when_frontmatter_has_a_path_field()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\nresource: /b.md\n---\n[c](/c.md)\n");
        var result = Run("parse", Path.Combine(tmp.Path, "a.md"));
        Assert.Equal(0, result.Code);
        Assert.EndsWith("\nlinks (1):\n  [Absolute] c -> /c.md\n", result.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// The one text line the design keeps under direct test (§5.1): it carries
    /// two counts, and a rewording that drops the second silently loses the
    /// broken-link information. Spacing is presentation and is not asserted.
    /// </summary>
    private static readonly Regex LinksLine = new(@"^links:\s+(\d+) internal \((\d+) broken\)$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    [Fact]
    public void Info_links_line_reports_both_counts()
    {
        var r = Run("info", AppendixA);
        Assert.Equal(0, r.Code);
        var m = LinksLine.Match(r.Out);
        Assert.True(m.Success, "no `links: N internal (M broken)` line in:\n" + r.Out);
        Assert.Equal("5", m.Groups[1].Value);
        Assert.Equal("0", m.Groups[2].Value);
    }

    [Fact]
    public void Info_links_line_counts_a_broken_link()
    {
        // A broken link is still a link: `linkCount` sums LinksFrom, which
        // includes unresolved targets (JsonOutput.WriteInfo), so one broken
        // link reads `1 internal (1 broken)` -- verified by execution.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\n---\n\n[gone](/missing.md)\n");

        var r = Run("info", tmp.Path);
        Assert.Equal(0, r.Code);
        var m = LinksLine.Match(r.Out);
        Assert.True(m.Success, r.Out);
        Assert.Equal("1", m.Groups[1].Value);
        Assert.Equal("1", m.Groups[2].Value);
    }
}
