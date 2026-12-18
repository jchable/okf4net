// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // pins the obsolete path-based projections (lot D): the strings they always were, until their removal

using OKF4net.Providers;

namespace OKF4net.Tests;

/// <summary>
/// Conformance-checking tests, exercised rule-by-rule against
/// <c>BundleValidator.Validate</c>. Each test targets exactly one
/// diagnostic-producing rule and asserts its exact severity and message
/// shape: only true §11.1 violations -- unparseable frontmatter
/// and reserved files that fail to follow their §8/§9 structure
/// (malformed/unreadable `index.md`/`log.md`) -- are <see cref="Severity.Error"/>;
/// everything else is <see cref="Severity.Warning"/> or <see cref="Severity.Info"/>.
/// </summary>
public class ValidateTests
{
    [Theory]
    [InlineData("", "\n")]
    [InlineData("```md\n# Hidden\n```\n\n", "\n")]
    [InlineData("    # Indented\n\n", "\n")]
    [InlineData("<!--\n# Comment\n-->\n\n", "\r\n")]
    [InlineData("<div>\n# HTML\n</div>\n\n", "\r")]
    [InlineData("> # Quoted\n\n", "\n")]
    [InlineData("* # Nested\n\n", "\n")]
    [InlineData("\uFEFF<!--\n# Comment\n-->\n\n", "\r\n")]
    public void An_index_body_with_entries_and_no_section_heading_warns(string prefix, string lineEnd)
    {
        using var tmp = new TempDir();
        const string entry = "* [A](a.md) - First.\n";
        tmp.Write("index.md", (prefix + entry).Replace("\n", lineEnd, StringComparison.Ordinal));
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: First.\n---\n");
        // A real ATX or setext heading groups entries. Prose and hidden entries do not need a heading.
        tmp.Write("atx/index.md", "## Section ###\r" + entry.Replace("\n", "\r", StringComparison.Ordinal));
        tmp.Write("setext/index.md", "Section\r\n=======\r\n" + entry.Replace("\n", "\r\n", StringComparison.Ordinal));
        tmp.Write("empty/index.md", "Intro prose.\n\n```md\n" + entry + "```\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diagnostic = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexMissingSectionHeading);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal(Path.Combine(tmp.Path, "index.md"), diagnostic.Path);
        Assert.Null(diagnostic.Field);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void A_non_link_index_entry_before_the_first_section_warns_for_both_problems()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "* Entry\n\n# Section\n* [Title](a.md) - D\n");
        tmp.Write("a.md", "---\ntype: Note\n---\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Contains(report.Of(Severity.Warning), d => d.Code == DiagnosticCode.IndexMissingSectionHeading);
        Assert.Contains(report.Of(Severity.Warning), d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    [Fact]
    public void An_index_entry_before_the_first_section_heading_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "* [A](a.md) - First.\n\n# Later section\n\n* [A](a.md) - Grouped.\n");
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: First.\n---\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diagnostic = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexMissingSectionHeading);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal(Path.Combine(tmp.Path, "index.md"), diagnostic.Path);
        Assert.True(report.IsConformant);
    }

    [Theory]
    [InlineData("bob")]
    [InlineData(":x")]
    [InlineData("x:")]
    [InlineData("a b:c/d")]
    public void A_malformed_source_author_is_warned(string author)
    {
        using var tmp = new TempDir();
        tmp.Write("example.md", $"---\ntype: Note\nsources: {{resource: 'https://example.com', author: '{author}'}}\n---\nBody.\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        var diagnostic = Assert.Single(report.Diagnostics, d => d.Code.ToString() == "SourceInvalidAuthor");
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("sources.author", diagnostic.Field);
        Assert.True(report.IsConformant);
    }

    [Theory]
    [InlineData("team:finance-fpa")]
    [InlineData("svc:a/b")]
    [InlineData("svc:abc 123")]
    [InlineData("Human:ada")]
    [InlineData("x/y:z")]
    public void Every_actor_field_accepts_well_formed_schemes(string actor)
    {
        using var tmp = new TempDir();
        tmp.Write("example.md", $"---\ntype: Note\ngenerated: {{by: '{actor}', at: 2026-12-11}}\nverified: {{by: '{actor}', at: 2026-12-11}}\nsources: {{resource: 'https://example.com', author: '{actor}'}}\n---\nBody.\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.DoesNotContain(report.Diagnostics, d => d.Code is DiagnosticCode.GeneratedInvalidActor or DiagnosticCode.VerifiedInvalidActor || d.Code.ToString() == "SourceInvalidAuthor");
    }

    [Fact]
    public void ToString_ignores_Code_and_Field()
    {
        var withField = new Diagnostic(Severity.Warning, "a.md", null, "msg", DiagnosticCode.LegacyTimestamp, "timestamp");
        var withoutField = new Diagnostic(Severity.Warning, "a.md", null, "msg", DiagnosticCode.LegacyTimestamp);
        Assert.Equal("[warning] a.md: msg", withField.ToString());
        Assert.Equal(withField.ToString(), withoutField.ToString());
    }

    [Fact]
    public void Unparseable_frontmatter_is_an_error()
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntype: [unterminated\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Single(bundle.ParseErrors);

        var report = BundleValidator.Validate(bundle);
        var diag = Assert.Single(report.Of(Severity.Error));
        Assert.StartsWith("unparseable concept document: ", diag.Message);
        Assert.Equal(DiagnosticCode.UnparseableDocument, diag.Code);
        Assert.False(report.IsConformant);
        Assert.Equal(1, report.ErrorCount);
    }

    [Fact]
    public void Unparseable_index_is_an_error()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\nbody\n");
        tmp.Write("broken/index.md", "---\ntitle: [unterminated\n---\n\n# Listing\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diag = Assert.Single(report.Of(Severity.Error), d => d.Code == DiagnosticCode.UnparseableIndex);
        Assert.StartsWith("unparseable index.md: ", diag.Message);
        Assert.False(report.IsConformant);
    }

    [Fact]
    public void Unreadable_index_bytes_are_an_error()
    {
        // A distinct code path from Unparseable_index_is_an_error above: this
        // exercises the DecoderFallbackException branch (invalid UTF-8 bytes
        // that never reach OkfDocument.Parse), not the YAML-parse-failure
        // branch. Same raw-bytes technique as
        // OkfValidateChangesTests.ChangesSince_skips_a_non_utf8_log_file_with_a_note_instead_of_throwing.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\nbody\n");
        Directory.CreateDirectory(Path.Combine(tmp.Path, "broken"));
        File.WriteAllBytes(Path.Combine(tmp.Path, "broken", "index.md"), [0x23, 0x20, 0xFF, 0xFE, 0x0A]);
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diag = Assert.Single(report.Of(Severity.Error), d => d.Code == DiagnosticCode.UnparseableIndex);
        Assert.StartsWith("index.md could not be read: ", diag.Message);
        Assert.False(report.IsConformant);
    }

    [Fact]
    public void Unreadable_log_bytes_are_an_error()
    {
        // ChangeLog.Parse never throws, so this DecoderFallbackException
        // branch (invalid UTF-8 bytes) is the only way DiagnosticCode
        // .UnparseableLog can fire in practice -- there is no analogous
        // "malformed but decodable" parse-failure branch for log.md the way
        // there is for index.md's YAML frontmatter.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\nbody\n");
        File.WriteAllBytes(Path.Combine(tmp.Path, "log.md"), [0x23, 0x20, 0xFF, 0xFE, 0x0A]);
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diag = Assert.Single(report.Of(Severity.Error), d => d.Code == DiagnosticCode.UnparseableLog);
        Assert.StartsWith("log.md could not be read: ", diag.Message);
        Assert.False(report.IsConformant);
    }

    [Fact]
    public void Missing_type_is_a_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntitle: No Type\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diag = Assert.Single(report.Diagnostics);
        Assert.Equal(Severity.Warning, diag.Severity);
        Assert.Equal("skipping non-concept Markdown file: missing or empty frontmatter field `type`", diag.Message);
        Assert.Equal(DiagnosticCode.MissingType, diag.Code);
        Assert.Equal("type", diag.Field);
        Assert.True(report.IsConformant);
    }

    /// <summary>
    /// H3 review I1 (§4): when a concept has no frontmatter block and its first line,
    /// with a leading U+FEFF and leading spaces/tabs removed, is a fence, a warning
    /// names the cause next to the <see cref="DiagnosticCode.MissingType"/> warning.
    /// </summary>
    [Theory]
    [InlineData(" ---\ntype: M\n---\nbody\n", "line 1 looks like a frontmatter fence but is not at column 0, so the file has no frontmatter (§4)")]
    [InlineData("  ---  \ntype: M\n---\nbody\n", "line 1 looks like a frontmatter fence but is not at column 0, so the file has no frontmatter (§4)")]
    [InlineData("\uFEFF---\ntype: M\n---\nbody\n", "line 1 looks like a frontmatter fence but starts with a byte-order mark, so the file has no frontmatter (§4)")]
    [InlineData("\uFEFF\t---\ntype: M\n---\nbody\n", "line 1 looks like a frontmatter fence but starts with a byte-order mark and is not at column 0, so the file has no frontmatter (§4)")]
    [InlineData(" ---", "line 1 looks like a frontmatter fence but is not at column 0, so the file has no frontmatter (§4)")]
    public void A_first_line_fence_off_column_0_gets_a_hint(string content, string message)
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", content);
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var hint = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.FrontmatterFenceNotAtColumn0);
        Assert.Equal(Severity.Warning, hint.Severity);
        Assert.Equal(message, hint.Message);
        Assert.Null(hint.Field);
        Assert.Contains(report.Diagnostics, d => d.Code == DiagnosticCode.MissingType);
    }

    [Theory]
    [InlineData("index.md", "\uFEFF---", "starts with a byte-order mark")]
    [InlineData("nested/index.md", "\uFEFF\t---", "starts with a byte-order mark and is not at column 0")]
    public void An_index_fence_preceded_by_a_bom_gets_the_same_hint_as_a_concept(string path, string opening, string cause)
    {
        using var tmp = new TempDir();
        tmp.Write(path, opening + "\r\ntitle: Hidden title\r\n---\r\n\r\n# Contents\r\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var hint = Assert.Single(report.Diagnostics);
        Assert.Equal(DiagnosticCode.FrontmatterFenceNotAtColumn0, hint.Code);
        Assert.Equal(Severity.Warning, hint.Severity);
        Assert.Equal(BundleKey.Parse(path), hint.Key);
        Assert.Null(hint.Field);
        Assert.Equal($"line 1 looks like a frontmatter fence but {cause}, so the file has no frontmatter (§4)", hint.Message);
        Assert.Null(bundle.Metadata.Title);
        Assert.True(report.IsConformant);
    }

    /// <summary>
    /// No hint where line 1 is not a displaced fence: ordinary text, a real fence, an
    /// empty frontmatter block whose BODY starts with an indented <c>---</c> (line 1 is
    /// the real opening fence there), or a displaced line that is not exactly a fence.
    /// </summary>
    [Theory]
    [InlineData("# Title\n\nbody\n")]
    [InlineData("---\ntype: M\n---\nbody\n")]
    [InlineData("---\n---\n ---\nbody\n")]
    [InlineData(" ----\ntype: M\n---\nbody\n")]
    [InlineData(" --- x\ntype: M\n---\nbody\n")]
    [InlineData("\u00A0---\ntype: M\n---\nbody\n")]
    [InlineData("")]
    public void No_fence_hint_without_a_displaced_first_line_fence(string content)
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", content);
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.FrontmatterFenceNotAtColumn0);
    }

    [Fact]
    public void Empty_type_string_is_a_warning()
    {
        // OKF v0.3 §3.2: an explicit empty type is a non-concept, with one warning.
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntype: \"\"\ntitle: T\ndescription: D\ntimestamp: 2026-05-28\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(DiagnosticCode.MissingType, diagnostic.Code);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
    }

    [Fact]
    public void Missing_recommended_fields_are_warnings()
    {
        // title/description/resource/tags are soft guidance.
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntype: Note\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.True(report.IsConformant);
        var warnings = report.Of(Severity.Warning).ToList();
        Assert.Contains(warnings, d => d.Message == "missing recommended frontmatter field `title`" && d.Code == DiagnosticCode.MissingRecommendedField && d.Field == "title");
        Assert.Contains(warnings, d => d.Message == "missing recommended frontmatter field `description`" && d.Code == DiagnosticCode.MissingRecommendedField && d.Field == "description");
        Assert.Contains(warnings, d => d.Message == "missing recommended frontmatter field `resource`" && d.Code == DiagnosticCode.MissingRecommendedField && d.Field == "resource");
        Assert.Contains(warnings, d => d.Message == "missing recommended frontmatter field `tags`" && d.Code == DiagnosticCode.MissingRecommendedField && d.Field == "tags");
        Assert.DoesNotContain(warnings, d => d.Message.Contains("`timestamp`"));
    }

    /// <summary>
    /// §4.1 qualifies `resource` where it recommends it: "A URI that uniquely
    /// identifies the underlying asset the concept describes. Absent for
    /// concepts that describe abstract ideas rather than physical resources."
    /// A §10 Attested Computation is the one concept the spec itself both
    /// names normatively (§10.1: "a standalone concept of
    /// `type: Attested Computation`") and shows without a `resource` in every
    /// example it gives (§10.2, and all of Appendix A's). Warning there says a
    /// well-formed concept is deficient, so it is suppressed -- narrowly, and
    /// only for that type, because §4.1 leaves the type vocabulary open and no
    /// syntactic test decides "abstract" in general (S4.1-8 in
    /// docs/spec-conformance/).
    /// </summary>
    [Fact]
    public void Attested_computation_is_not_warned_for_a_missing_resource()
    {
        using var tmp = new TempDir();
        tmp.Write("c/rev.md", "---\ntype: Attested Computation\nruntime: bigquery\ntitle: T\ndescription: D\ntags: [x]\n---\n# Computation\n\n```sql\nSELECT 1\n```\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Of(Severity.Warning), d => d.Field == "resource");
    }

    /// <summary>
    /// The other half of S4.1-8: the suppression is keyed on the §10 type and
    /// nothing else. A concept that is equally abstract but carries any other
    /// `type` still gets the warning, because §4.1's carve-out is stated in
    /// terms of meaning and only §10.1 supplies a type name to key on.
    /// </summary>
    [Fact]
    public void A_non_computation_concept_is_still_warned_for_a_missing_resource()
    {
        using var tmp = new TempDir();
        tmp.Write("m/rev.md", "---\ntype: Metric\ntitle: T\ndescription: D\ntags: [x]\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.Contains(report.Of(Severity.Warning), d => d.Field == "resource" && d.Code == DiagnosticCode.MissingRecommendedField);
    }

    /// <summary>
    /// OKF v0.3 §11.2: null, empty text and an empty list count as absent,
    /// including for the §4.1 abstract-computation resource exemption.
    /// Empty mappings, false and zero remain present and keep their warning.
    /// </summary>
    [Theory]
    [InlineData("resource: \"\"", false)]
    [InlineData("resource: null", false)]
    [InlineData("resource:", false)]
    [InlineData("resource: []", false)]
    [InlineData("resource: {}", true)]
    [InlineData("resource: false", true)]
    [InlineData("resource: 0", true)]
    public void An_attested_computation_warns_only_for_a_present_unusable_resource(string resourceLine, bool warns)
    {
        using var tmp = new TempDir();
        tmp.Write("c/rev.md", $"---\ntype: Attested Computation\nruntime: bigquery\ntitle: T\ndescription: D\ntags: [x]\n{resourceLine}\n---\n# Computation\n\n```sql\nSELECT 1\n```\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.Equal(warns, report.Of(Severity.Warning).Any(d => d.Field == "resource" && d.Code == DiagnosticCode.MissingRecommendedField));
    }

    /// <summary>
    /// <see cref="Frontmatter.RecommendedFieldsFor"/> is the single definition
    /// of the §4.1 carve-out the validator loop above now delegates to --
    /// pinned directly here, independent of <c>BundleValidator</c>, so the two
    /// stay in sync.
    /// </summary>
    [Fact]
    public void RecommendedFieldsFor_omits_resource_for_an_attested_computation_without_the_key()
    {
        var fm = OkfDocument.Parse("---\ntype: Attested Computation\nruntime: python\n---\n").Frontmatter;
        Assert.DoesNotContain("resource", Frontmatter.RecommendedFieldsFor(fm));
        var withEmpty = OkfDocument.Parse("---\ntype: Attested Computation\nresource: {}\n---\n").Frontmatter;
        Assert.Contains("resource", Frontmatter.RecommendedFieldsFor(withEmpty));
    }

    [Fact]
    public void Empty_recommended_field_values_are_also_warnings()
    {
        // An explicit but empty value (empty string) is treated the same as
        // an absent one.
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntype: Note\ntitle: \"\"\ndescription: D\ntimestamp: 2026-05-28\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.Contains(report.Of(Severity.Warning), d => d.Message == "missing recommended frontmatter field `title`");
    }

    [Fact]
    public void Nonempty_recommended_fields_produce_no_warning_for_them()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "ok.md",
            "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\ntimestamp: 2026-05-28\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Diagnostics, d => d.Message.Contains("recommended"));
    }

    [Fact]
    public void Non_iso_timestamp_is_a_warning()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "bad.md",
            "---\ntype: Note\ntitle: T\ndescription: D\ntimestamp: not-a-date\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Of(Severity.Info), d => d.Message.Contains("timestamp"));
        Assert.Contains(report.Of(Severity.Warning), d => d.Message.Contains("timestamp", StringComparison.Ordinal));
    }

    [Fact]
    public void Iso_timestamp_produces_no_warning()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "ok.md",
            "---\ntype: Note\ntitle: T\ndescription: D\ntimestamp: 2026-05-28T00:00:00Z\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Diagnostics, d => d.Message.Contains("ISO-8601") && d.Message.Contains("timestamp"));
    }

    [Fact]
    public void Nonroot_index_with_frontmatter_is_an_error()
    {
        // frontmatter is only permitted in the bundle-root index.md.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\nbody\n");
        tmp.Write("sub/index.md", "---\ntitle: nope\n---\n\n# Listing\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diag = Assert.Single(report.Of(Severity.Error));
        Assert.Equal("index.md must not contain frontmatter (§8)", diag.Message);
        Assert.Equal(DiagnosticCode.IndexHasFrontmatter, diag.Code);
        Assert.False(report.IsConformant);
    }

    [Fact]
    public void Root_index_frontmatter_with_only_okf_version_is_clean()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("index.md", "---\nokf_version: \"0.2\"\n---\n\n# Listing\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Diagnostics, d => d.Message.Contains("index.md"));
    }

    /// <summary>
    /// End to end: the YAML 1.2 reader keeps a tag outside the core schema on the
    /// key (design §6.1), so a tagged key on disk is another key than
    /// <c>okf_version</c>, beside it or alone: a bundle extension (v0.3 §8.1).
    /// </summary>
    [Theory]
    [InlineData("---\nokf_version: \"0.2\"\n!x other: 1\n---\n\n# Listing\n")]
    [InlineData("---\n!x okf_version: \"0.2\"\n---\n\n# Listing\n")]
    [InlineData("---\nokf_version: \"0.2\"\n!x okf_version: \"0.2\"\n---\n\n# Listing\n")]
    public void Root_index_frontmatter_with_a_tagged_key_is_conformant(string index)
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", index);
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.True(report.IsConformant);
        Assert.Equal(DiagnosticCode.CustomYamlTag, Assert.Single(report.Diagnostics).Code);
        Assert.Equal("!x", Assert.Single(bundle.Metadata.Extensions.Entries).Key.Tag);
    }

    [Fact]
    public void Index_with_no_frontmatter_produces_no_diagnostic()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("index.md", "# Listing\n\n* [a](a.md)\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Diagnostics, d => d.Message.Contains("index.md"));
    }

    /// <summary>
    /// #258: a log that opens with a <c>---</c> thematic break (not frontmatter: the region
    /// up to the next <c>---</c> is no YAML mapping) still has every date heading checked —
    /// a heading inside that region included.
    /// </summary>
    [Fact]
    public void A_log_opening_with_a_thematic_break_still_has_its_date_headings_checked()
    {
        using var tmp = new TempDir();
        tmp.Write("log.md", "---\n## 2026-13-45\n* a\n---\n## 2026-07-21\n* b\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.LogDateInvalid);
        Assert.Equal("log date heading is not ISO-8601 `YYYY-MM-DD`: \"2026-13-45\"", diag.Message);
        Assert.Contains(report.Of(Severity.Error), d => d.Code == DiagnosticCode.LogHasFrontmatter);
    }

    [Theory]
    [InlineData("log.md", "type: Log\nnotes: |\n  ## not-a-date")]
    [InlineData("nested/log.md", "{}")]
    [InlineData("nested/log.md", "# YAML comment looks like a log title\n## not-a-date\ntype: Log")]
    public void A_log_with_frontmatter_is_an_error_and_the_block_is_ignored(string path, string yaml)
    {
        using var tmp = new TempDir();
        var text = $"---\n{yaml}\n---\n\n## 2026-07-21\n* b\n";
        tmp.Write(path, text);
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.False(report.IsConformant);
        Assert.Equal(DiagnosticCode.LogHasFrontmatter, Assert.Single(report.Diagnostics).Code);
        var log = ChangeLog.Parse(text);
        Assert.Null(log.Title);
        Assert.Equal("2026-07-21", Assert.Single(log.Days).Date);
    }

    [Fact]
    public void A_log_with_a_non_mapping_envelope_is_an_error_even_when_its_body_is_readable()
    {
        using var tmp = new TempDir();
        tmp.Write("log.md", "---\n# comment only\n---\n## 2026-07-21\n* Entry\n");
        tmp.Write("list/log.md", "---\n- one\n- two\n---\n## 2026-07-21\n* Entry\n");
        tmp.Write("scalar/log.md", "\uFEFF---\r123\r---\r## 2026-07-21\r* Entry\r");
        tmp.Write("invalid/log.md", "---\nbroken: [\n---\n## 2026-07-21\n* Entry\n");
        tmp.Write("empty/log.md", "---\n---\n## 2026-07-21\n* Entry\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var frontmatterErrors = report.Of(Severity.Error).Where(d => d.Code == DiagnosticCode.LogHasFrontmatter);
        Assert.Equal(5, frontmatterErrors.Count());
    }

    [Fact]
    public void Out_of_order_duplicate_and_ungrouped_entries_warn()
    {
        using var tmp = new TempDir();
        tmp.Write("log.md", "# Log\n\n* Orphan.\n\n"
            + "## 2026-07-20\n* Old.\n\n## 2026-07-21\n* New.\n\n## 2026-07-20\n* Duplicate.\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.True(report.IsConformant);
        Assert.Equal(
            [DiagnosticCode.LogDayOutOfOrder, DiagnosticCode.LogDateDuplicate, DiagnosticCode.LogEntryOutsideDay],
            report.Of(Severity.Warning).Select(d => d.Code).Order());
    }

    [Theory]
    [InlineData("meridian_transit")]
    [InlineData("acme_retail")]
    public void The_migrated_bundle_logs_have_no_log_errors(string name)
    {
        var path = Path.Combine(TestPaths.RepoRoot(), "bundles", name);
        var report = BundleValidator.Validate(Bundle.Load(path), new FixedClock(new DateOnly(2026, 12, 18)));

        Assert.DoesNotContain(report.Of(Severity.Error), d => Path.GetFileName(d.Path) == "log.md");
        Assert.StartsWith("# Bundle history", File.ReadAllText(Path.Combine(path, "log.md")), StringComparison.Ordinal);
        if (name == "acme_retail")
        {
            Assert.Equal(4, report.Diagnostics.Count);
            Assert.All(report.Diagnostics, diagnostic =>
            {
                Assert.Equal(Severity.Warning, diagnostic.Severity);
                Assert.Equal(DiagnosticCode.MissingRecommendedField, diagnostic.Code);
                Assert.Equal("resource", diagnostic.Field);
            });
        }
    }

    [Theory]
    [InlineData("bundles/meridian_transit", 4)]
    [InlineData("bundles/attestation_containers_demo", 1)]
    [InlineData("bundles/ga4", 0)]
    [InlineData("samples/second-brain/bundle", 5)]
    public void The_sample_bundle_declares_0_3_and_has_only_its_expected_warnings(string relativePath, int warnings)
    {
        var bundle = Bundle.Load(Path.Combine(TestPaths.RepoRoot(), relativePath));
        var report = BundleValidator.Validate(bundle, new FixedClock(new DateOnly(2026, 12, 18)));

        Assert.Equal("0.3", bundle.OkfVersion); // §8.1
        Assert.True(report.IsConformant);
        Assert.Equal(warnings, report.Diagnostics.Count);
        Assert.All(report.Diagnostics, diagnostic =>
        {
            Assert.Equal(Severity.Warning, diagnostic.Severity);
            Assert.Equal(DiagnosticCode.MissingRecommendedField, diagnostic.Code);
            Assert.Equal("resource", diagnostic.Field);
        });
    }

    [Theory]
    [InlineData("computations/capped-fare", "attester.resource", "attesters/fare_cap.py")]
    [InlineData("computations/capped-fare", "sources[0].resource", "policies/fare-capping.md")]
    [InlineData("computations/daily-ridership", "attester.resource", "attesters/ridership_shape.py")]
    [InlineData("computations/daily-ridership", "sources[0].resource", "policies/trip-counting.md")]
    [InlineData("computations/daily-ridership", "sources[1].resource", "tables/trips.md")]
    [InlineData("metrics/capped-fare", "sources[0].resource", "policies/fare-capping.md")]
    [InlineData("metrics/daily-ridership", "sources[0].resource", "policies/trip-counting.md")]
    public void Meridian_path_fields_resolve_from_the_root_without_the_legacy_fallback(string id, string field, string path)
    {
        var bundle = Bundle.Load(Path.Combine(TestPaths.RepoRoot(), "bundles", "meridian_transit"));
        var conceptId = ConceptId.Parse(id);
        var concept = Assert.Single(bundle.Concepts, c => c.Id.Equals(conceptId));
        var resource = Assert.Single(concept.Document.FrontmatterResources(), r => r.Field == field);

        Assert.Equal("/" + path, resource.RawPath); // §6.2, §12.1
        Assert.True(bundle.TryResolveResourceKey(concept, resource.RawPath, out var key, out var status));
        Assert.Equal(ResourceResolutionStatus.Resolved, status);
        Assert.Equal(BundleKey.Parse(path), key);
    }

    /// <summary>
    /// The adversarial review's log: a lone CR ends the block's last line, so the block closes
    /// at the next <c>---</c> line, as <see cref="OkfDocument.Parse"/> closes it. The later
    /// thematic break is log content, and the invalid day before it is reported.
    /// </summary>
    [Fact]
    public void A_lone_cr_before_the_closing_fence_hides_no_log_date_heading()
    {
        using var tmp = new TempDir();
        tmp.Write("log.md", "---\ntitle: x\r---\r\n# Log\n\n## not-a-date\n- hidden entry\n\n---\n\n## 2026-01-01\n- visible\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.LogDateInvalid);
        Assert.Equal("log date heading is not ISO-8601 `YYYY-MM-DD`: \"not-a-date\"", diag.Message);
    }

    [Fact]
    public void Invalid_log_date_heading_is_an_error()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\nbody\n");
        tmp.Write("log.md", "# Log\n\n## not-a-date\n* **Update**: did a thing.\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var diag = Assert.Single(report.Of(Severity.Error));
        Assert.Equal("log date heading is not ISO-8601 `YYYY-MM-DD`: \"not-a-date\"", diag.Message);
        Assert.Equal(DiagnosticCode.LogDateInvalid, diag.Code);
        Assert.False(report.IsConformant);
    }

    [Fact]
    public void Valid_log_date_heading_produces_no_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("log.md", "# Log\n\n## 2026-05-22\n* **Update**: did a thing.\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.DoesNotContain(report.Diagnostics, d => d.Message.Contains("log date"));
    }

    [Fact]
    public void Broken_link_is_info_not_error_or_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nSee [missing](/does/not/exist.md).\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.True(report.IsConformant);
        var diag = Assert.Single(report.Of(Severity.Info));
        Assert.Equal(
            "link target does not resolve to a concept in the bundle: /does/not/exist.md",
            diag.Message);
        Assert.Equal(DiagnosticCode.BrokenLink, diag.Code);
    }

    [Fact]
    public void ErrorCount_and_WarningCount_reflect_only_their_own_severity()
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntitle: No Type\n---\nbody\n"); // OKF v0.3 §3.2: 1 warning, no concept checks.
        tmp.Write("log.md", "# Log\n\n## nope\n* x\n"); // 1 more error (invalid log date, now Error instead of Warning)
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.False(report.IsConformant);
    }

    [Theory]
    [InlineData("2026-05-28", true)]
    [InlineData("2026-05-28T00:00:00Z", true)]
    [InlineData("2026-05-28T00:00:00", true)]
    [InlineData("2026-05-28 00:00:00", true)]
    [InlineData("not-a-date", false)]
    [InlineData("2026/05/28", false)]
    [InlineData("2026-13-01", false)]
    public void IsIso8601DateTime_splits_on_T_or_space_then_checks_the_date_part(string s, bool expected)
        // IsIso8601DateTime: split on 'T' or ' ', then delegate to the
        // date-only ISO check on the date part.
        => Assert.Equal(expected, BundleValidator.IsIso8601DateTime(s));

    [Fact]
    public void Appendix_a_bundle_is_conformant_with_only_soft_diagnostics()
    {
        // The Appendix A example is conformant (no errors), but under v0.2 it
        // still carries soft diagnostics: customers.md lacks resource/tags,
        // and all three concepts carry the legacy `timestamp` field (Info).
        using var tmp = new TempDir();
        tmp.Write(
            "datasets/sales.md",
            "---\n" +
            "type: BigQuery Dataset\n" +
            "title: Sales\n" +
            "description: All sales-related tables for the retail business.\n" +
            "resource: https://console.cloud.google.com/bigquery?p=acme&d=sales\n" +
            "tags: [sales]\n" +
            "timestamp: 2026-05-28T00:00:00Z\n" +
            "---\n\n" +
            "The sales dataset contains transactional tables, including\n" +
            "[orders](/tables/orders.md) and [customers](/tables/customers.md).\n");
        tmp.Write(
            "tables/orders.md",
            "---\n" +
            "type: BigQuery Table\n" +
            "title: Orders\n" +
            "description: One row per completed customer order.\n" +
            "resource: https://console.cloud.google.com/bigquery?p=acme&d=sales&t=orders\n" +
            "tags: [sales, orders]\n" +
            "timestamp: 2026-05-28T00:00:00Z\n" +
            "---\n\n" +
            "# Schema\n\n" +
            "Part of the [sales dataset](/datasets/sales.md). FK to [customers](/tables/customers.md).\n");
        tmp.Write(
            "tables/customers.md",
            "---\n" +
            "type: BigQuery Table\n" +
            "title: Customers\n" +
            "description: One row per customer.\n" +
            "timestamp: 2026-05-28T00:00:00Z\n" +
            "---\n\n" +
            "Linked from [orders](/tables/orders.md).\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        Assert.True(report.IsConformant);
        Assert.Equal(0, report.ErrorCount);
    }

    private static ValidationReport ValidateConcept(string frontmatter, IOkfClock? clock = null)
    {
        using var tmp = new TempDir();
        tmp.Write("c.md", $"---\n{frontmatter}---\nbody\n");
        return BundleValidator.Validate(Bundle.Load(tmp.Path), clock);
    }

    [Fact]
    public void The_validator_no_longer_says_treated_as_stable()
    {
        var report = ValidateConcept("type: T\nstatus: archived\n");
        var diagnostic = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.StatusUnknown);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.DoesNotContain("treated as stable", diagnostic.Message);
        Assert.Contains("excluded", diagnostic.Message);
        Assert.Contains("current knowledge", diagnostic.Message);
    }

    [Theory]
    [InlineData("[2026-01-01]")]
    [InlineData("{a: b}")]
    [InlineData("{}")]
    public void A_non_scalar_stale_after_is_warned_with_the_field_code(string yaml)
    {
        var report = ValidateConcept($"type: T\nstale_after: {yaml}\n");
        var diagnostic = Assert.Single(report.Diagnostics, d => d.Field == "stale_after");
        Assert.Equal(DiagnosticCode.StaleAfterInvalid, diagnostic.Code);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
    }

    private static bool HasWarning(ValidationReport r, string needle)
        => r.Of(Severity.Warning).Any(d => d.Message.Contains(needle, StringComparison.Ordinal));

    [Fact]
    public void Missing_resource_and_tags_now_warn()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\n");
        Assert.True(HasWarning(r, "missing recommended frontmatter field `resource`"));
        Assert.True(HasWarning(r, "missing recommended frontmatter field `tags`"));
        Assert.True(r.IsConformant); // all Warning, no Error
    }

    [Fact]
    public void Generated_without_by_warns_but_stays_conformant()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated: {at: '2026-07-27'}\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("generated is missing required `by`") && d.Code == DiagnosticCode.GeneratedMissingBy && d.Field == "generated.by");
        Assert.True(r.IsConformant);
    }

    [Theory]
    [InlineData("generated: \"by: human:me at: 2026-07-27\"\n")] // the #271 case: a quoted scalar
    [InlineData("generated: human:me\n")]
    [InlineData("generated: [human:me]\n")]
    [InlineData("generated:\n  - by: human:me\n")]
    public void Generated_not_a_mapping_warns_but_stays_conformant(string generated)
    {
        // #271: Trust.ParseGenerated reads only a mapping, so before this code a
        // non-mapping `generated` (§5.2: "a { by, at } mapping") was dropped silently.
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" + generated);
        var d = Assert.Single(r.Diagnostics, d => d.Code == DiagnosticCode.GeneratedMalformed);
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.Equal("generated must be a `{by, at}` mapping", d.Message);
        Assert.Equal("generated", d.Field);
        Assert.DoesNotContain(r.Diagnostics, x => x.Code is DiagnosticCode.GeneratedMissingBy or DiagnosticCode.GeneratedInvalidActor);
        Assert.True(r.IsConformant);
    }

    [Theory]
    [InlineData("")]               // absent
    [InlineData("generated:\n")]   // explicit null, like `verified:`
    [InlineData("generated: ''\n")] // empty text is absent (v0.3 §11.2)
    [InlineData("generated: {by: 'human:me', at: '2026-07-27T00:00:00Z'}\n")]
    [InlineData("generated: {at: '2026-07-27T00:00:00Z'}\n")] // GeneratedMissingBy's case, not this one
    public void Generated_absent_null_or_mapping_is_not_malformed(string generated)
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" + generated);
        Assert.DoesNotContain(r.Diagnostics, d => d.Code == DiagnosticCode.GeneratedMalformed);
    }

    [Theory]
    [InlineData("generated: {by: , at: '2026-07-27T00:00:00Z'}\n", DiagnosticCode.GeneratedMissingBy)]
    [InlineData("generated: {by: [human:me], at: '2026-07-27T00:00:00Z'}\n", DiagnosticCode.GeneratedMissingBy)]
    [InlineData("generated: {by: '', at: '2026-07-27T00:00:00Z'}\n", DiagnosticCode.GeneratedMissingBy)] // v0.3 §11.2
    public void Generated_mapping_without_a_usable_by_is_already_reported(string generated, DiagnosticCode expected)
    {
        // #271 (b): a mapping with no non-empty `by` was already covered by the existing
        // codes; GeneratedMalformed is for the shape of `generated` itself only.
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" + generated);
        Assert.Contains(r.Of(Severity.Warning), d => d.Code == expected && d.Field == "generated.by");
        Assert.DoesNotContain(r.Diagnostics, d => d.Code == DiagnosticCode.GeneratedMalformed);
    }

    [Fact]
    public void GeneratedMalformed_is_appended_after_every_earlier_code()
    {
        // New members are appended, never inserted: a consumer compares codes by value.
        // (The codes appended after this one are pinned by FrontmatterSyntaxDiagnosticsTests.)
        Assert.Equal((int)DiagnosticCode.KeyNotPortable + 1, (int)DiagnosticCode.GeneratedMalformed);
    }

    [Fact]
    public void Malformed_actor_warns_strictly()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated: {by: bob, at: '2026-07-27'}\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("generated.by is not a valid §7 actor") && d.Code == DiagnosticCode.GeneratedInvalidActor && d.Field == "generated.by");
    }

    [Fact]
    public void Verified_list_entry_not_a_mapping_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified: [human:ada]\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("verified entry is not a `{by, at}` mapping") && d.Code == DiagnosticCode.VerifiedEntryNotMapping && d.Field == "verified");
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Verified_bare_scalar_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified: notamapping\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("verified must be") && d.Code == DiagnosticCode.VerifiedMalformed && d.Field == "verified");
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Unknown_status_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstatus: archived\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("unknown status") && d.Code == DiagnosticCode.StatusUnknown && d.Field == "status");
    }

    [Fact]
    public void Non_scalar_status_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstatus: [draft]\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("status is not a scalar") && d.Code == DiagnosticCode.StatusNotScalar && d.Field == "status");
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Stale_concept_warns_using_injected_clock()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '2026-01-01'\n",
            new FixedClock(new DateOnly(2026, 7, 27)));
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("concept is stale") && d.Code == DiagnosticCode.ConceptStale && d.Field == "stale_after");
    }

    [Fact]
    public void A_year_one_stale_after_is_read_by_the_staleness_path_not_skipped()
    {
        // Review of PR #108: 0001-01-01T00:00:00Z is a valid four-digit §5
        // timestamp. The §5 seam used to call it unreadable (year 1 doubled as
        // the "no date part" sentinel), so lifecycle evaluation silently
        // skipped it: no staleness verdict, and a "could not be read" warning
        // on a value that reads perfectly well. Driven through the public
        // surface that consumes stale_after, not through the seam alone.
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '0001-01-01T00:00:00Z'\n",
            new FixedClock(new DateOnly(2026, 7, 27)));

        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.ConceptStale && d.Field == "stale_after");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.StaleAfterInvalid);
    }

    [Fact]
    public void Source_without_resource_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources:\n  - title: no resource\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("source entry is missing required `resource`") && d.Code == DiagnosticCode.SourceMissingResource && d.Field == "sources.resource");
    }

    [Fact]
    public void Sources_list_entry_not_a_mapping_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources: [just-a-string]\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("source entry is not a mapping") && d.Code == DiagnosticCode.SourceEntryNotMapping && d.Field == "sources");
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Source_last_modified_bad_date_warns()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources:\n  - resource: https://x\n    last_modified: not-a-date\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("source last_modified ") && d.Message.Contains("is not an RFC 3339 date-time with an offset or a full date (§5)") && d.Code == DiagnosticCode.SourceInvalidLastModified && d.Field == "sources.last_modified");
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Well_formed_verified_status_sources_produce_none_of_the_new_warnings()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "status: stable\n" +
            "verified:\n  - by: human:ada\n    at: '2026-07-27'\n" +
            "sources:\n  - resource: https://x\n    last_modified: '2026-07-27'\n");
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("verified entry is not"));
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("verified must be"));
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("status is not a scalar"));
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("source entry is not a mapping"));
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("sources must be a list"));
        Assert.DoesNotContain(r.Diagnostics, d => d.Code == DiagnosticCode.SourceInvalidLastModified);
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Legacy_timestamp_is_a_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ntimestamp: '2026-05-28'\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("timestamp", StringComparison.Ordinal) && d.Code == DiagnosticCode.LegacyTimestamp && d.Field == "timestamp");
        Assert.DoesNotContain(r.Of(Severity.Info), d => d.Message.Contains("timestamp", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bundle_declaring_0_2_is_silent()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\nokf_version: \"0.2\"\n---\n# Index\n");

        Assert.Empty(BundleValidator.Validate(Bundle.Load(tmp.Path)).Diagnostics);
    }

    [Fact]
    public void A_bundle_declaring_0_3_is_silent()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\nokf_version: \"0.3\"\n---\n# Index\n");

        Assert.Empty(BundleValidator.Validate(Bundle.Load(tmp.Path)).Diagnostics);
    }

    [Fact]
    public void A_bundle_declaring_an_unknown_future_version_warns()
    {
        AssertUnknownVersionWarns("9.9");
    }

    [Fact]
    public void A_bundle_declaring_0_1_warns()
    {
        AssertUnknownVersionWarns("0.1");
    }

    private static void AssertUnknownVersionWarns(string version)
    {
        // §12 asks consumers to keep reading a bundle whose version they do not recognize.
        using var tmp = new TempDir();
        tmp.Write("index.md", $"---\nokf_version: \"{version}\"\n---\n# Index\n");
        tmp.Write("c.md", "---\ntype: T\ntitle: X\ndescription: D\nresource: https://example.com\ntags: [a]\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var r = BundleValidator.Validate(bundle);

        Assert.Single(bundle.Concepts);
        var diagnostic = Assert.Single(r.Diagnostics, d => d.Code == DiagnosticCode.UnsupportedOkfVersion);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("okf_version", diagnostic.Field);
        Assert.Contains($"declared okf_version \"{version}\"", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("consuming best-effort as v0.3", diagnostic.Message, StringComparison.Ordinal);
        Assert.True(r.IsConformant);
    }

    [Fact]
    public void Attested_computation_missing_runtime_warns_but_stays_conformant()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md", "---\ntype: Attested Computation\n# Computation absent + pas de computation:\n---\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.True(report.IsConformant);                                   // Errors are reserved for §11.1 violations.
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("runtime") && d.Code == DiagnosticCode.ComputationMissingRuntime && d.Field == "runtime");
        var missing = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.ComputationMissingBody);
        Assert.Equal(Severity.Warning, missing.Severity);
        Assert.Equal("attested computation has no computation (inline Computation section or 'computation:' path)", missing.Message);
    }

    [Fact]
    public void Both_inline_and_path_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\ncomputation: ./x.sql\n---\n# Computation\n\n```\nSELECT 1\n```\n");
        tmp.Write("c/x.sql", "SELECT 1\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("both inline and") && d.Code == DiagnosticCode.ComputationAmbiguous && d.Field == "computation");
    }

    [Fact]
    public void Attester_present_with_no_resource_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\nattester: {}\n---\n# Computation\n\n```\nSELECT 1\n```\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("attester.resource") && d.Code == DiagnosticCode.AttesterResourceEmpty && d.Field == "attester.resource");
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Absent_attester_does_not_warn()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\n---\n# Computation\n\n```\nSELECT 1\n```\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.DoesNotContain(report.Diagnostics, d => d.Message.Contains("attester.resource"));
    }

    [Fact]
    public void Broken_frontmatter_path_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\nexecutor: { resource: ./missing.md, receipt: [job_id] }\n---\n# Computation\n\n```\nSELECT 1\n```\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("not found") && d.Code == DiagnosticCode.FrontmatterPathMissing && d.Field == "executor.resource");
    }

    [Fact]
    public void A_bare_path_beside_the_concept_has_no_missing_path_diagnostic()
    {
        using var tmp = new TempDir();
        tmp.Write("computations/rev.md", "---\ntype: Attested Computation\ntitle: R\ndescription: D\nruntime: python\ncomputation: query.sql\n---\n");
        tmp.Write("computations/query.sql", "SELECT 1");
        tmp.Write("index.md", "---\ntype: Index\ntitle: I\ndescription: D\n---\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.DoesNotContain(report.Diagnostics, x => x.Code == DiagnosticCode.FrontmatterPathMissing);
    }

    [Fact]
    public void A_rooted_path_is_missing_even_if_a_sibling_file_exists()
    {
        using var tmp = new TempDir();
        tmp.Write("computations/rev.md", "---\ntype: Attested Computation\ntitle: R\ndescription: D\nruntime: python\ncomputation: /query.sql\n---\n");
        tmp.Write("computations/query.sql", "SELECT 1");
        tmp.Write("index.md", "---\ntype: Index\ntitle: I\ndescription: D\n---\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        var d = Assert.Single(report.Diagnostics, x => x.Code == DiagnosticCode.FrontmatterPathMissing);
        Assert.EndsWith("not found", d.Message);
    }

    [Fact]
    public void A_backslash_rooted_path_is_unsafe_on_every_os()
    {
        using var tmp = new TempDir();
        tmp.Write("computations/rev.md", "---\ntype: Attested Computation\ntitle: R\ndescription: D\nruntime: python\ncomputation: \\query.sql\n---\n");
        tmp.Write("computations/query.sql", "SELECT 1");
        tmp.Write("index.md", "---\ntype: Index\ntitle: I\ndescription: D\n---\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        var d = Assert.Single(report.Diagnostics, x => x.Code == DiagnosticCode.FrontmatterPathUnsafe);
        Assert.EndsWith("escapes the bundle", d.Message);
        Assert.DoesNotContain(report.Diagnostics, x => x.Code == DiagnosticCode.FrontmatterPathMissing);
    }

    /// <summary>
    /// A value that resolves to the bundle root, or ends with <c>/</c>, names no object: the
    /// validator reports it as <c>dev</c> did (its filesystem resolver asked <c>File.Exists</c>
    /// of a directory, or of a path ending with a separator, and got <c>false</c>) — a
    /// <see cref="DiagnosticCode.FrontmatterPathMissing"/> with no hint, even with a file
    /// present under the same name. A value climbing above the root stays
    /// <see cref="DiagnosticCode.FrontmatterPathUnsafe"/>.
    /// </summary>
    [Theory]
    [InlineData("p.md", "/", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", ".", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", "./", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", "sub/..", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("sub/q.md", "../", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("sub/q.md", "./", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", "references/", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", "references/a.sql/", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", "/references/a.sql/", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("sub/q.md", "../references/a.sql/", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("sub/q.md", "references/a.sql/", DiagnosticCode.FrontmatterPathMissing)]
    [InlineData("p.md", "../", DiagnosticCode.FrontmatterPathUnsafe)]
    [InlineData("p.md", "../references/a.sql/", DiagnosticCode.FrontmatterPathUnsafe)]
    [InlineData("sub/q.md", "../../", DiagnosticCode.FrontmatterPathUnsafe)]
    public void A_path_naming_the_root_or_a_prefix_is_missing_and_one_above_the_root_unsafe(string concept, string raw, DiagnosticCode expected)
    {
        using var tmp = new TempDir();
        tmp.Write(concept, $"---\ntype: Note\ntitle: T\ndescription: D\nresource: '{raw}'\n---\n");
        tmp.Write("references/a.sql", "SELECT 1");
        tmp.Write("sub/references/a.sql", "SELECT 1"); // a concept-relative twin: still no hint
        var bundle = Bundle.Load(tmp.Path);
        var d = Assert.Single(BundleValidator.Validate(bundle).Diagnostics, x => x.Code is DiagnosticCode.FrontmatterPathMissing or DiagnosticCode.FrontmatterPathUnsafe);
        Assert.Equal(expected, d.Code);
        var verdict = expected == DiagnosticCode.FrontmatterPathMissing ? "not found" : "escapes the bundle";
        Assert.Equal($"frontmatter path 'resource' → '{raw}' {verdict}", d.Message);

        bundle.TryResolveResourceKey(bundle.Concepts.Single(), raw, out _, out var status);
        Assert.Equal(expected == DiagnosticCode.FrontmatterPathMissing ? ResourceResolutionStatus.Missing : ResourceResolutionStatus.Unsafe, status);
    }

    /// <summary>
    /// A value holding U+0000 is unsafe whatever follows it: <c>Path.GetFullPath</c> threw on it
    /// on <c>dev</c>, even when a later <c>..</c> cancelled the segment. The YAML double-quoted
    /// <c>\0</c> escape is what lets such a value through the frontmatter parser.
    /// </summary>
    [Theory]
    [InlineData("\\0/..", "\0/..")]
    [InlineData("/\\0/..", "/\0/..")]
    [InlineData("\\0/../references/a.sql", "\0/../references/a.sql")]
    public void A_value_holding_a_nul_is_unsafe_even_when_a_later_dotdot_cancels_it(string yamlEscaped, string raw)
    {
        using var tmp = new TempDir();
        tmp.Write("p.md", $"---\ntype: Note\ntitle: T\ndescription: D\nresource: \"{yamlEscaped}\"\n---\n");
        tmp.Write("references/a.sql", "SELECT 1");
        var bundle = Bundle.Load(tmp.Path);
        var d = Assert.Single(BundleValidator.Validate(bundle).Diagnostics, x => x.Code is DiagnosticCode.FrontmatterPathMissing or DiagnosticCode.FrontmatterPathUnsafe);
        Assert.Equal(DiagnosticCode.FrontmatterPathUnsafe, d.Code);
        Assert.Equal($"frontmatter path 'resource' → '{raw}' escapes the bundle", d.Message);

        bundle.TryResolveResourceKey(bundle.Concepts.Single(), raw, out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Unsafe, status);
        Assert.Null(key);
    }

    /// <summary>
    /// The <c>h_comp</c> case of the differential run: a trailing <c>/</c> on an Attested
    /// Computation's <c>computation</c> and <c>attester.resource</c> is
    /// <see cref="DiagnosticCode.FrontmatterPathMissing"/> for each field, as on <c>dev</c>,
    /// although both files exist.
    /// </summary>
    [Fact]
    public void A_trailing_slash_on_a_computation_and_its_attester_is_missing()
    {
        using var tmp = new TempDir();
        tmp.Write("computations/trail.md", "---\ntype: Attested Computation\ntitle: T\ndescription: D\nruntime: python\ncomputation: 'references/q.sql/'\nattester:\n  resource: 'attesters/a.py/'\n---\n");
        tmp.Write("references/q.sql", "SELECT 1");
        tmp.Write("attesters/a.py", "pass\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Equal(
            [("attester.resource", "frontmatter path 'attester.resource' → 'attesters/a.py/' not found"), ("computation", "frontmatter path 'computation' → 'references/q.sql/' not found")],
            report.Diagnostics.Where(x => x.Code == DiagnosticCode.FrontmatterPathMissing).Select(x => (x.Field!, x.Message)).Order());
        Assert.DoesNotContain(report.Diagnostics, x => x.Code == DiagnosticCode.FrontmatterPathUnsafe);
    }

    /// <summary>
    /// A trailing <c>/</c> does not lift the provider's guard: a prefix reached through a
    /// junction is still refused, so the field stays
    /// <see cref="DiagnosticCode.FrontmatterPathUnsafe"/> (on <c>dev</c> too, through its
    /// reparse-point check), whether the junction is on the way or is the prefix itself.
    /// </summary>
    [SkippableTheory]
    [InlineData("/linked/secret.sql/")]
    [InlineData("/linked/")]
    public void A_trailing_slash_through_a_junction_is_still_unsafe(string raw)
    {
        using var tmp = new TempDir();
        using var external = new TempDir();
        tmp.Write("p.md", $"---\ntype: Note\ntitle: T\ndescription: D\nresource: '{raw}'\n---\n");
        external.Write("secret.sql", "SELECT 1\n");
        Skip.IfNot(tmp.TryCreateJunctionToExternalDir("linked", external.Path), "no junction/symlink privilege on this machine");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        var d = Assert.Single(report.Diagnostics, x => x.Code is DiagnosticCode.FrontmatterPathMissing or DiagnosticCode.FrontmatterPathUnsafe);
        Assert.Equal(DiagnosticCode.FrontmatterPathUnsafe, d.Code);
    }

    [Fact]
    public void Parameter_without_name_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\nparameters:\n  - type: integer\n    required: true\n---\n# Computation\n\n```\nSELECT 1\n```\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("missing") && d.Message.Contains("name") && d.Code == DiagnosticCode.ComputationParameterMissingName && d.Field == "parameters");
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void The_validator_warns_for_a_malformed_computation_and_an_ignored_receipt_item()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md", "---\ntype: Attested Computation\nruntime: bigquery\n" +
            "computation: [/refs/query.sql]\nexecutor: {receipt: [job_id, {field: result}]}\n" +
            "---\n# Computation\n\n```sql\nSELECT 1\n```\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning
            && d.Code == DiagnosticCode.ComputationMalformed && d.Field == "computation");
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning
            && d.Code == DiagnosticCode.ExecutorReceiptItemIgnored && d.Field == "executor.receipt");
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Executor_receipt_scalar_is_one_field_without_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\nexecutor: { receipt: nope }\n---\n# Computation\n\n```\nSELECT 1\n```\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        // OKF v0.3 §10.2, §11.2: one receipt field is a list of one.
        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.ExecutorReceiptInvalid);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Unsafe_frontmatter_path_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\ncomputation: ../../../outside.sql\n---\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("escapes the bundle") && d.Code == DiagnosticCode.FrontmatterPathUnsafe && d.Field == "computation");
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Fake_heading_inside_earlier_fence_still_warns_no_computation()
    {
        // A heading-like line inside an earlier, unrelated fenced block must
        // not be mistaken for the real "# Computation" heading -- if it
        // were, the unrelated fence's own closing ``` would be misread as
        // opening "the computation", and trailing prose would be extracted
        // and validated as if it were the sanctioned computation instead of
        // correctly triggering the "no computation" warning.
        using var tmp = new TempDir();
        tmp.Write("c/comp.md",
            "---\ntype: Attested Computation\nruntime: bigquery\n---\nSome intro text.\n\n```\n# Computation\n```\n\nSELECT ordinary_body_text\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("no computation"));
    }

    [Fact]
    public void Generated_invalid_date_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated: {by: 'human:bob', at: 'not-a-date'}\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("generated.at ") && d.Message.Contains("is not an RFC 3339 date-time with an offset or a full date (§5)") && d.Code == DiagnosticCode.GeneratedInvalidDate && d.Field == "generated.at");
    }

    [Fact]
    public void Verified_invalid_actor_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified:\n  - by: notanactor\n    at: '2026-07-27'\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("verified.by is not a valid §7 actor") && d.Code == DiagnosticCode.VerifiedInvalidActor && d.Field == "verified.by");
    }

    [Fact]
    public void Verified_invalid_date_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified:\n  - by: 'human:bob'\n    at: 'not-a-date'\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("verified.at ") && d.Message.Contains("is not an RFC 3339 date-time with an offset or a full date (§5)") && d.Code == DiagnosticCode.VerifiedInvalidDate && d.Field == "verified.at");
    }

    [Fact]
    public void Sources_malformed_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources: not-a-list\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("sources must be a list of entries") && d.Code == DiagnosticCode.SourcesMalformed && d.Field == "sources");
    }

    [Fact]
    public void Usage_window_invalid_from_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nusage_window: {from: 'not-a-date', to: '2026-07-27'}\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("usage_window from ") && d.Message.Contains("is not an RFC 3339 date-time with an offset or a full date (§5)") && d.Code == DiagnosticCode.UsageWindowInvalidFrom && d.Field == "usage_window.from");
    }

    [Fact]
    public void Usage_window_invalid_to_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nusage_window: {from: '2026-07-27', to: 'not-a-date'}\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("usage_window to ") && d.Message.Contains("is not an RFC 3339 date-time with an offset or a full date (§5)") && d.Code == DiagnosticCode.UsageWindowInvalidTo && d.Field == "usage_window.to");
    }

    [Fact]
    public void Legacy_citations_warns()
    {
        using var tmp = new TempDir();
        tmp.Write("c.md", "---\ntype: T\ntitle: X\ndescription: D\nresource: https://x\ntags: [a]\n---\n\nbody text\n\n# Citations\n\n[1] Some citation\n");
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        Assert.Contains(report.Diagnostics, d => d.Message.Contains("# Citations") && d.Code == DiagnosticCode.LegacyCitations);
    }

    [Fact]
    public void Stale_after_invalid_date_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: 'not-a-date'\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("stale_after ") && d.Message.Contains("is not an RFC 3339 date-time with an offset or a full date (§5)") && d.Code == DiagnosticCode.StaleAfterInvalid && d.Field == "stale_after");
    }

    [Fact]
    public void Verified_missing_by_warns()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified:\n  - at: '2026-07-27'\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Message.Contains("verified entry is missing `by`") && d.Code == DiagnosticCode.VerifiedMissingBy && d.Field == "verified.by");
    }

    [Fact]
    public void A_conformant_instant_stale_after_produces_no_temporal_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '2099-01-01T00:00:00Z'\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.StaleAfterInvalid);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_date_only_stale_after_produces_no_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '2099-01-01'\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.StaleAfterInvalid);
        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "stale_after");
    }

    [Fact]
    public void A_zoneless_datetime_stale_after_warns_as_invalid()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '2099-01-01T12:00:00'\n");

        Assert.Contains(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.StaleAfterInvalid && d.Field == "stale_after");
    }

    [Fact]
    public void A_date_only_generated_at_produces_no_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated:\n  by: tool:okfgen\n  at: '2026-01-01'\n");

        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "generated.at");
    }

    [Fact]
    public void A_date_only_verified_at_produces_no_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified:\n  - { by: human:ada, at: '2026-01-01' }\n");

        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "verified.at");
    }

    [Fact]
    public void A_conformant_generated_at_produces_no_temporal_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated:\n  by: tool:okfgen\n  at: '2026-01-01T00:00:00Z'\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.GeneratedInvalidDate);
    }

    [Fact]
    public void A_truly_malformed_stale_after_is_still_invalid_not_legacy()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: 'not-a-date'\n");

        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.StaleAfterInvalid);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Theory]
    [InlineData("2026-06-30T14:00:00Z", true)]
    [InlineData("2026-06-30T14:00:00+02:00", true)]
    [InlineData("2026-06-30", true)]
    [InlineData("2026-06-30T14:00:00", false)]
    [InlineData("not-a-date", false)]
    public void IsConformantInstant_recognises_only_the_section_5_form(string raw, bool expected)
        => Assert.Equal(expected, BundleValidator.IsConformantInstant(raw));

    // §5.1 makes `last_modified` a timestamp-valued key and `usage_window` a
    // "{ from, to } datetime range", so §5's rule covers all three. They were
    // checked against `YYYY-MM-DD`, which rejected the conformant form outright
    // — a false positive on correct data, the mirror of the stale_after bug.

    [Fact]
    public void A_conformant_instant_last_modified_produces_no_warning()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources:\n  - resource: https://x\n    last_modified: '2026-06-30T14:00:00Z'\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.SourceInvalidLastModified);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_date_only_last_modified_produces_no_warning()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources:\n  - resource: https://x\n    last_modified: '2026-06-30'\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.SourceInvalidLastModified);
        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "sources.last_modified");
    }

    [Fact]
    public void A_malformed_last_modified_is_still_invalid_not_legacy()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources:\n  - resource: https://x\n    last_modified: not-a-date\n");

        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.SourceInvalidLastModified);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_conformant_instant_usage_window_produces_no_warning()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nusage_window: {from: '2026-06-01T00:00:00Z', to: '2026-06-30T00:00:00Z'}\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidFrom);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidTo);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_date_only_usage_window_produces_no_warning()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nusage_window: {from: '2026-06-01', to: '2026-06-30'}\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidFrom);
        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "usage_window.from");
        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "usage_window.to");
    }

    [Fact]
    public void A_malformed_usage_window_bound_is_still_invalid_not_legacy()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nusage_window: {from: 'not-a-date', to: '2026-06-30T00:00:00Z'}\n");

        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidFrom);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidTo);
        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "usage_window.from");
    }

    // §5.1's per-entry usage_window override (a sources[] entry carrying its
    // own usage_window) routes its bounds through the same CheckTemporal
    // classifier as the shared, top-level usage_window -- reusing
    // UsageWindowInvalidFrom/…To, with Field distinguishing
    // "sources.usage_window.from"/".to" from the shared "usage_window.from"/
    // ".to". No new DiagnosticCode member.

    [Fact]
    public void A_conformant_instant_per_entry_usage_window_produces_no_warning()
    {
        // A false-positive guard, not proof the feature works: this test
        // asserts only absences, so it passes against pre-change code too --
        // deleting the whole per-entry validation block fails the other five
        // tests in this group and leaves this one green. Its job is to catch a
        // future over-eager warning on conformant input; do not count it as
        // coverage that the override is validated at all.
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "sources:\n  - resource: https://x\n    usage_window: {from: '2026-01-01T00:00:00Z'}\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidFrom);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.NonIso8601Timestamp);
    }

    [Fact]
    public void A_date_only_per_entry_usage_window_from_produces_no_warning()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "sources:\n  - resource: https://x\n    usage_window: {from: '2026-01-01'}\n");

        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.UsageWindowInvalidFrom);
        Assert.DoesNotContain(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp && d.Field == "sources.usage_window.from");
    }

    [Fact]
    public void A_non_rfc3339_spelling_per_entry_usage_window_from_warns_as_invalid()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "sources:\n  - resource: https://x\n    usage_window: {from: '2026-1-1T00:00:00Z'}\n");

        Assert.Contains(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.UsageWindowInvalidFrom && d.Field == "sources.usage_window.from");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void An_unreadable_per_entry_usage_window_from_warns_invalid()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "sources:\n  - resource: https://x\n    usage_window: {from: 'not-a-date'}\n");

        Assert.Contains(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.UsageWindowInvalidFrom && d.Field == "sources.usage_window.from");
        // The message label is the third hand-copied literal at the call site
        // and the only one no other assertion pins. Asserted in FULL, not by
        // Contains: the shared position's message
        // ("usage_window from could not be read…") is a suffix of this one, so
        // a substring check would pass with either label.
        Assert.Contains(r.Of(Severity.Warning),
            d => d.Message == "source usage_window from \"not-a-date\" is not an RFC 3339 date-time with an offset or a full date (§5)");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void An_unreadable_per_entry_usage_window_to_warns_invalid()
    {
        // Pins the *identity* of the `to` call site, distinct from the
        // `from` one above: the two blocks in BundleValidator.Validate are
        // hand-copied literals (code, field, label) sitting right next to
        // each other, so nothing else catches a copy-paste swap between
        // them (e.g. UsageWindowInvalidFrom / "sources.usage_window.from"
        // accidentally reused for the `to` bound). Without this test that
        // exact mutation passes the whole suite.
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "sources:\n  - resource: https://x\n    usage_window: {to: 'not-a-date'}\n");

        Assert.Contains(r.Of(Severity.Warning),
            d => d.Code == DiagnosticCode.UsageWindowInvalidTo && d.Field == "sources.usage_window.to");
        // Pins the label too, in FULL (see the `from` case above for why a
        // Contains would not discriminate): with Code and Field asserted but
        // not the label, swapping this call site's "source usage_window to"
        // for the `from` wording leaves the whole suite green, and a bad `to`
        // bound then reports a message naming `from`.
        Assert.Contains(r.Of(Severity.Warning),
            d => d.Message == "source usage_window to \"not-a-date\" is not an RFC 3339 date-time with an offset or a full date (§5)");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void Bad_bounds_in_both_the_shared_and_per_entry_usage_window_yield_two_diagnostics_distinguished_by_field()
    {
        // Proves the reuse of UsageWindowInvalidFrom is safe: a bad shared
        // usage_window.from and a bad per-entry sources.usage_window.from in
        // the same document must not collapse into one finding, nor be
        // mistaken for each other -- Field is what tells them apart.
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\n" +
            "usage_window: {from: 'not-a-date'}\n" +
            "sources:\n  - resource: https://x\n    usage_window: {from: 'also-not-a-date'}\n");

        var invalidFromDiagnostics = r.Of(Severity.Warning).Where(d => d.Code == DiagnosticCode.UsageWindowInvalidFrom).ToList();
        Assert.Equal(2, invalidFromDiagnostics.Count);
        Assert.Contains(invalidFromDiagnostics, d => d.Field == "usage_window.from");
        Assert.Contains(invalidFromDiagnostics, d => d.Field == "sources.usage_window.from");
    }

    [Theory]
    [InlineData("2026-01-01T25:00:00Z")]  // hour out of range
    [InlineData("2026-01-01T00:61:00Z")]  // minute out of range
    public void A_generated_at_with_a_good_date_but_a_bad_time_is_invalid_not_legacy(string at)
    {
        // The date part alone used to decide this, so a broken time slipped past
        // GeneratedInvalidDate and was mislabelled "a legacy date-only value" —
        // which it is not. All six §5 keys must agree on malformed vs legacy.
        var r = ValidateConcept($"type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated: {{by: 'human:bob', at: '{at}'}}\n");

        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.GeneratedInvalidDate && d.Field == "generated.at");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_verified_at_with_a_good_date_but_a_bad_time_is_invalid_not_legacy()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nverified:\n  - by: 'human:bob'\n    at: '2026-01-01T25:00:00Z'\n");

        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.VerifiedInvalidDate && d.Field == "verified.at");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    // OKF v0.3 §5: only RFC 3339 date-time and full-date forms are readable.

    [Fact]
    public void A_non_rfc3339_spelling_stale_after_warns_as_invalid()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '2026-6-3T14:00:00Z'\n");

        Assert.Contains(r.Of(Severity.Warning),
            d => d.Message.Contains("stale_after \"2026-6-3T14:00:00Z\" is not an RFC 3339 date-time with an offset or a full date (§5)")
                 && d.Code == DiagnosticCode.StaleAfterInvalid && d.Field == "stale_after");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_lowercase_z_generated_at_produces_no_warning()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\ngenerated:\n  by: tool:okfgen\n  at: '2026-06-30T14:00:00z'\n");

        Assert.DoesNotContain(r.Diagnostics, d => d.Field == "generated.at");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.GeneratedInvalidDate);
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_basic_offset_last_modified_warns_as_invalid()
    {
        var r = ValidateConcept(
            "type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nsources:\n  - resource: https://x\n    last_modified: '2026-06-30T14:00:00+0200'\n");

        Assert.Contains(r.Of(Severity.Warning),
            d => d.Message.Contains("source last_modified \"2026-06-30T14:00:00+0200\" is not an RFC 3339 date-time with an offset or a full date (§5)")
                 && d.Code == DiagnosticCode.SourceInvalidLastModified && d.Field == "sources.last_modified");
        Assert.DoesNotContain(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    [Fact]
    public void A_non_rfc3339_stale_after_is_malformed_and_warns()
    {
        var lc = Lifecycle.From(null, "2026-6-3T14:00:00Z");
        Assert.True(lc.StaleAfterMalformed);
        Assert.Null(lc.StaleAfter);

        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '2026-6-3T14:00:00Z'\n");
        Assert.Contains(r.Of(Severity.Warning), d => d.Code == DiagnosticCode.StaleAfterInvalid && d.Field == "stale_after");
    }

    [Fact]
    public void An_unreadable_value_names_the_two_rfc3339_forms()
    {
        var r = ValidateConcept("type: T\ntitle: X\ndescription: D\nresource: R\ntags: [a]\nstale_after: '20200630T140000Z'\n");

        var d = Assert.Single(r.Of(Severity.Warning), x => x.Code == DiagnosticCode.StaleAfterInvalid);
        Assert.Equal("stale_after \"20200630T140000Z\" is not an RFC 3339 date-time with an offset or a full date (§5)", d.Message);
        Assert.DoesNotContain("ISO", d.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_log_date_heading_stays_a_bare_date_not_an_instant()
    {
        // §9: "Date headings MUST use ISO 8601 `YYYY-MM-DD` form." The §5
        // instant rule does NOT reach into the changelog, and ChangeLog.IsIsoDate
        // is shared with it — this pins that the §5 fix left §9 alone.
        using var tmp = new TempDir();
        tmp.Write("c.md", "---\ntype: T\ntitle: X\ndescription: D\nresource: https://x\ntags: [a]\n---\nbody\n");
        tmp.Write("log.md", "# Changelog\n\n## 2026-05-15\n\n* **Initialization**: Created structure.\n");

        var r = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(r.Diagnostics, d => d.Code == DiagnosticCode.LogDateInvalid);
        Assert.DoesNotContain(r.Diagnostics, d => d.Code == DiagnosticCode.LegacyDateOnlyTimestamp);
    }

    // ---------------------------------------------------------------------
    // §8: "Entries SHOULD include the description from the linked concept's
    // frontmatter." Until these, the validator never read an index body at all:
    // ValidateReserved returned early for any index.md without frontmatter, which
    // is every well-formed one. A hand-written index could omit every description
    // and nothing would say so. (IndexGenerator does include them, which is why
    // the conformance report marked S8-3 Implemented — for generation, not for
    // validation.)
    // ---------------------------------------------------------------------

    private const string DescribedConcept =
        "---\ntype: Metric\ntitle: Revenue\ndescription: Recognized revenue for a period.\nresource: https://x\ntags: [x]\n---\nbody\n";

    [Fact]
    public void Index_entry_omitting_the_linked_concepts_description_is_a_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n* [Revenue](revenue.md)\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
        Assert.Equal(Severity.Warning, diag.Severity);
        Assert.Contains("revenue.md", diag.Message, StringComparison.Ordinal);
        // A SHOULD: warned, never a conformance failure (§11.1).
        Assert.True(report.IsConformant);
    }

    /// <summary>
    /// Presence is what is checked, not a verbatim copy. §8's own illustration is
    /// "<c>- short description of item 1</c>", and upstream samples routinely
    /// shorten: acme_retail's metrics index reads "Recognized revenue per Acme's
    /// FY2026 policy." against a longer frontmatter description. Demanding an exact
    /// match would warn on the spec's own sample practice.
    /// </summary>
    [Fact]
    public void Index_entry_carrying_a_shortened_description_is_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n* [Revenue](revenue.md) - Revenue, recognized.\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>
    /// An inline code span is text the reader sees, so under a presence check it
    /// counts as a description. This pins a real subtlety running the validator over
    /// <c>bundles/attestation_containers_demo</c> surfaced: its entries read
    /// <c>- [greeting.md](greeting.md) — `runtime: python`</c>, and the first cut of
    /// this check measured presence on the code-blanked line, where that span is
    /// spaces — so it flagged an entry that plainly carries text. Link structure is
    /// still read from the code-blanked line, so a link written inside a code span is
    /// never mistaken for an entry.
    /// </summary>
    [Fact]
    public void Index_entry_whose_description_is_inline_code_is_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n* [Revenue](revenue.md) — `runtime: postgres`\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>A link written inside an inline code span is source text, not an index entry.</summary>
    [Fact]
    public void A_link_inside_inline_code_is_not_an_index_entry()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n* `[Revenue](revenue.md)`\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>A concept with no <c>description</c> has nothing to include, so its entry cannot omit one.</summary>
    [Fact]
    public void Index_entry_for_a_concept_without_a_description_is_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("tables/users.md", "---\ntype: Table\ntitle: Users\n---\nbody\n");
        tmp.Write("tables/index.md", "# Tables\n\n* [Users](users.md)\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>
    /// §8 speaks of "the linked <b>concept's</b> frontmatter". A link to a
    /// subdirectory index, a script, or the reserved <c>log.md</c> points at
    /// something with no frontmatter description, so the rule does not reach it.
    /// </summary>
    [Fact]
    public void Index_entries_linking_to_non_concepts_are_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("attesters/check.py", "def attest(**_):\n    return {}\n");
        tmp.Write("log.md", "# Log\n\n## 2026-09-14\n* **Update**: x.\n");
        tmp.Write("index.md", "# Contents\n\n* [metrics](metrics/index.md)\n* [check.py](attesters/check.py)\n* [log](log.md)\n");
        tmp.Write("metrics/index.md", "# Metrics\n\n* [Revenue](revenue.md) - Revenue.\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>The root index resolves relative to the bundle root, and an absolute (<c>/</c>) link does too (§6.1).</summary>
    [Fact]
    public void Root_index_and_absolute_links_are_resolved_like_concept_links()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("index.md", "# Contents\n\n* [Revenue](metrics/revenue.md)\n* [Revenue again](/metrics/revenue.md)\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Equal(2, report.Diagnostics.Count(d => d.Code == DiagnosticCode.IndexEntryMissingDescription));
    }

    // ---------------------------------------------------------------------
    // §5.1: `id` "SHOULD be present when the body cites the source", and §4.2
    // makes footnotes the citation mechanism ("Per-claim attribution to external
    // sources uses markdown footnotes keyed to `sources` entries"). A footnote
    // reference with no matching `sources[].id` is a citation that attributes to
    // nothing. The conformance report classed this N/A as producer guidance, but
    // the validator already checks producer-authored content (generated.by,
    // status, actors) — this is checkable the same way.
    // ---------------------------------------------------------------------

    [Fact]
    public void Footnote_citing_a_source_with_no_matching_id_is_a_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n" +
            "sources:\n  - { id: policy, resource: https://example.com/policy }\n---\n" +
            "Revenue is recognized on delivery.[^policy] Returns net out.[^returns]\n\n" +
            "[^policy]: Revenue policy\n[^returns]: Returns policy\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
        Assert.Equal(Severity.Warning, diag.Severity);
        Assert.Contains("returns", diag.Message, StringComparison.Ordinal);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Footnote_matching_a_source_id_is_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n" +
            "sources:\n  - { id: policy, resource: https://example.com/policy }\n---\n" +
            "Revenue is recognized on delivery.[^policy]\n\n[^policy]: Revenue policy\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
    }

    /// <summary>
    /// The false positive this rule must not produce: <c>[^a-z]</c> is a negated
    /// character class, and it is ordinary inside a regex or a SQL pattern. A
    /// fenced block or an inline code span is source text, never a citation. The
    /// scan reuses LinkScanner's code-free view of the body rather than a second
    /// implementation of "skip code".
    /// </summary>
    [Fact]
    public void Footnote_syntax_inside_code_is_not_a_citation()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" +
            "Match with `[^a-z]` inline.\n\n```sql\nSELECT * FROM t WHERE code SIMILAR TO '[^0-9]+'\n```\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
    }

    /// <summary>
    /// A definition line (<c>[^key]: …</c>) is not a citation, only the reference in
    /// running text is. A definition nothing refers to is dead markdown, not an
    /// unattributed claim.
    /// </summary>
    [Fact]
    public void A_footnote_definition_alone_is_not_a_citation()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" +
            "No claim cites anything here.\n\n[^orphan]: An unused definition\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
    }

    /// <summary>
    /// §8 shows an entry as <c>* [Title](relative-url) - description</c>: something to
    /// follow. An entry naming a file in inline code gives a reader nothing to open —
    /// the drift a hand-written <c>attesters/index.md</c> actually had. §8 states the
    /// format by example rather than by rule, so this is a heuristic warning.
    /// </summary>
    [Fact]
    public void Index_list_item_that_is_not_a_link_is_a_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("attesters/index.md", "# Attesters\n\n* `fare_cap.py` - checks the per-trip split\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
        Assert.Equal(Severity.Warning, diag.Severity);
        Assert.Contains("fare_cap.py", diag.Message, StringComparison.Ordinal);
        Assert.True(report.IsConformant);
    }

    /// <summary>
    /// An item that opens with inline code does not start with a link, even when a link
    /// follows — the code span is visible text, not whitespace — so it is not an entry
    /// whose description is checked. It does contain a link a reader can follow, so it
    /// is not warned as having none either.
    /// </summary>
    [Fact]
    public void Index_list_item_opening_with_inline_code_before_a_link_is_not_an_entry()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n* `rev` [Revenue](revenue.md)\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// Raised in review of #99: an item that renders a link without opening on one — a
    /// bold link, an icon before the link — gives a reader something to follow, so it is
    /// not warned as having no link. Only an item with no link at all is.
    /// </summary>
    [Theory]
    [InlineData("# Metrics\n\n* **[Revenue](revenue.md)** - Revenue, recognized.\n")]
    [InlineData("# Metrics\n\n* ![icon](icon.png) [Revenue](revenue.md) - Revenue, recognized.\n")]
    [InlineData("# Metrics\n\n* Revenue, recognized:\n  [Revenue](revenue.md)\n")]
    [InlineData("# Metrics\n\n* ## [Revenue](revenue.md)\n")]
    public void Index_list_item_containing_a_link_anywhere_is_not_warned_as_having_none(string index)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", index);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// Raised by Copilot on #101: a block quote starts a new block, so it does not continue
    /// the item above it, and a link inside it is not the item's.
    /// </summary>
    [Fact]
    public void A_block_quote_after_an_index_item_is_not_part_of_it()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n* plain file\n> [Revenue](revenue.md)\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
        Assert.Contains("plain file", diag.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A prose line that opens with inline code and a dash is not a list item: the code
    /// span is text, not the indentation it becomes once blanked.
    /// </summary>
    [Fact]
    public void A_line_opening_with_inline_code_and_a_dash_is_not_a_list_item()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "# Bundle\n\n`okf validate` - run it before publishing.\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// A reference link is a link everywhere a link counts: to a missing concept it is a
    /// broken link, and to an existing one it records a backlink.
    /// </summary>
    [Fact]
    public void A_reference_link_counts_for_broken_links_and_backlinks()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/margin.md",
            "---\ntype: Metric\ntitle: Margin\ndescription: D\nresource: https://x\ntags: [x]\n---\n" +
            "Built on [revenue][rev] and [cost].\n\n[rev]: revenue.md\n[cost]: /metrics/cost.md\n");

        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);

        var broken = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.BrokenLink);
        Assert.Contains("/metrics/cost.md", broken.Message, StringComparison.Ordinal);
        Assert.Contains(ConceptId.Parse("metrics/margin"), bundle.Backlinks(ConceptId.Parse("metrics/revenue")));
    }

    /// <summary>
    /// An index entry may open on a reference link (§8 is about what the entry links to,
    /// not how): its description is checked like an inline entry's, and it is not warned
    /// as having no link.
    /// </summary>
    [Theory]
    [InlineData("# Metrics\n\n* [Revenue][rev] - Revenue, recognized.\n\n[rev]: revenue.md\n", false)]
    [InlineData("# Metrics\n\n* [Revenue][rev]\n\n[rev]: revenue.md\n", true)]
    [InlineData("# Metrics\n\n* [rev]\n\n[rev]: revenue.md\n", true)]
    public void Index_entry_opening_on_a_reference_link_is_an_entry(string index, bool missingDescription)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", index);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
        Assert.Equal(missingDescription, report.Diagnostics.Any(d => d.Code == DiagnosticCode.IndexEntryMissingDescription));
    }

    [Fact]
    public void Index_entry_with_only_separators_has_no_description()
    {
        using var tmp = new TempDir();
        tmp.Write("x.md", DescribedConcept);
        tmp.Write("index.md", "* [X](x.md) --\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>
    /// Found by review of #105: a link may cross a line ending, in an index item as
    /// anywhere else, so an entry whose link text or destination wraps is still an entry
    /// with its description, and an item holding such a link is not warned as having none.
    /// </summary>
    [Theory]
    [InlineData("# Metrics\n\n* [Revenue,\n  recognized](revenue.md) - Revenue, recognized.\n")]
    [InlineData("# Metrics\n\n* [Revenue](\n  revenue.md) - Revenue, recognized.\n")]
    [InlineData("# Metrics\n\n* See [Revenue,\n  recognized](revenue.md).\n")]
    public void Index_item_whose_link_crosses_a_line_ending_has_that_link(string index)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", index);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code is DiagnosticCode.IndexEntryNotALink or DiagnosticCode.IndexEntryMissingDescription);
    }

    [Fact]
    public void Index_list_items_that_start_with_a_link_are_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("attesters/fare_cap.py", "def attest(**_):\n    return {}\n");
        tmp.Write("attesters/index.md", "# Attesters\n\n* [fare_cap.py](fare_cap.py) - checks the per-trip split\n- [Sub](sub/)\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// <c>* * *</c> and <c>- - -</c> open like a list item but are thematic breaks, and
    /// prose paragraphs and list items inside a fence are not entries at all.
    /// </summary>
    [Fact]
    public void Thematic_breaks_prose_and_fenced_lists_in_an_index_are_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "# Bundle\n\nSome prose about this bundle.\n\n* * *\n\n- - -\n\n```\n* not an entry\n```\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// The rule reads index files only. A concept body is free to use plain bullet
    /// lists (§4.2).
    /// </summary>
    [Fact]
    public void Plain_bullets_in_a_concept_body_are_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n* plain\n* bullets\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// §4.2 gives <c># Examples</c> and <c># Schema</c> a conventional meaning, because
    /// structure aids agent retrieval. A heading that plainly holds examples under
    /// another name — <c># Worked example</c>, the drift a fare-cap policy actually
    /// had — reads fine and retrieves worse.
    /// </summary>
    [Theory]
    [InlineData("# Worked example", "Examples")]
    [InlineData("# Example", "Examples")]
    [InlineData("# examples", "Examples")]
    [InlineData("## Examples", "Examples")]
    [InlineData("# Table schema", "Schema")]
    [InlineData("# Schemas", "Schema")]
    [InlineData("# `Worked example`", "Examples")]
    [InlineData("# The `schema` table", "Schema")]
    public void A_variant_of_a_conventional_heading_is_a_warning(string heading, string conventional)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" + heading + "\n\ntext\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
        Assert.Equal(Severity.Warning, diag.Severity);
        Assert.Contains(heading.TrimStart('#', ' '), diag.Message, StringComparison.Ordinal);
        Assert.Contains("# " + conventional, diag.Message, StringComparison.Ordinal);
        Assert.True(report.IsConformant);
    }

    [Theory]
    [InlineData("# Examples")]
    [InlineData("# Schema")]
    [InlineData("# Usage")]
    [InlineData("# Counterexamples")]
    [InlineData("# `Examples`\n\n## Example with a cap")]
    public void Conventional_and_unrelated_headings_are_not_warned(string heading)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" + heading + "\n\ntext\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
    }

    /// <summary>
    /// Once the document carries the conventional heading, a further heading mentioning
    /// examples is a subsection (<c>## Example with a cap</c>), not a missing one.
    /// </summary>
    [Fact]
    public void A_related_heading_beside_the_conventional_one_is_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" +
            "# Examples\n\n## Example with a cap\n\ntext\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
    }

    /// <summary>
    /// Raised by Copilot on #101: a heading is read as it renders, so the raw HTML in
    /// <c># &lt;span&gt;Examples&lt;/span&gt;</c> neither hides the conventional heading nor
    /// lends a heading the words of a tag or comment.
    /// </summary>
    [Theory]
    [InlineData("# <span>Examples</span>\n\n## Example with a cap\n")]
    [InlineData("# Glossary <!-- schema -->\n")]
    public void Raw_html_in_a_heading_is_not_its_text(string body)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", MetricFrontmatter + body);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
    }

    /// <summary>
    /// Raised by Copilot on #101: a heading inside a block quote or a list item is a heading
    /// all the same (an indented one under a list item always was), so it is held to §4.2.
    /// </summary>
    [Theory]
    [InlineData("> # Worked example\n")]
    [InlineData("* # Worked example\n")]
    [InlineData("- item\n\n  > ## Worked example\n")]
    public void A_heading_inside_a_container_is_a_heading(string body)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", MetricFrontmatter + body);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diag = Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
        Assert.Contains("# Worked example\"", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_heading_inside_a_fence_is_not_a_heading()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" +
            "```python\n# Example: call attest()\n```\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
    }

    /// <summary>
    /// A heading inside an HTML comment or a quoted fence is not part of the concept's
    /// structure, so it is not held to §4.2.
    /// </summary>
    [Theory]
    [InlineData("<!--\n# Worked example\n-->\n")]
    [InlineData("> ```\n> # Worked example\n> ```\n")]
    public void A_heading_inside_raw_html_or_quoted_code_is_not_a_heading(string body)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" + body);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
    }

    /// <summary>
    /// <c># Computation</c> is deliberately not part of this rule. A heading that merely
    /// mentions a computation is ordinary prose structure (acme_retail's
    /// <c># Why no attested computation</c>), and an Attested Computation whose heading
    /// is misspelled already gets <see cref="DiagnosticCode.ComputationMissingBody"/>.
    /// </summary>
    [Fact]
    public void Headings_mentioning_a_computation_are_not_warned()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md",
            "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n" +
            "# Why no attested computation\n\ntext\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.NonConventionalHeading);
    }

    private const string MetricFrontmatter = "---\ntype: Metric\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\n";

    /// <summary>
    /// Footnote syntax that markdown does not render as a footnote must not be read as a
    /// citation: a backslash-escaped bracket, an indented code block, and a
    /// double-backtick span (which the one-character code toggle used to leave visible).
    /// Raised by Copilot on #98.
    /// </summary>
    [Theory]
    [InlineData("Match \\[^a-z] literally.\n")]
    [InlineData("A pattern:\n\n    SIMILAR TO '[^0-9]+'\n")]
    [InlineData("Use `` [^x] `` as the class.\n")]
    [InlineData("Use `` a`[^x] `` as the class.\n")]
    [InlineData("An escaped \\` is literal, so `[^x]` is a span.\n")]
    [InlineData("A span `crossing a line\n[^x]` is still code.\n")]
    [InlineData("* ```\n  [^x]\n  ```\n")]
    [InlineData("<!--\n[^x]\n-->\n")]
    [InlineData("A note <!-- see [^x] --> in passing.\n")]
    [InlineData("> ```\n> [^x]\n> ```\n")]
    [InlineData("[ref]: /url[^x]\n")]
    [InlineData("[a]: /one\n[b]: /two '[^x]'\n")]
    [InlineData("[ref]:\n  /url\n  \"a title\n  citing [^x]\"\n")]
    public void Footnote_syntax_markdown_does_not_render_as_a_footnote_is_not_a_citation(string body)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", MetricFrontmatter + body);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
    }

    /// <summary>
    /// The escape and code rules must not swallow real citations: a reference after an
    /// escaped backslash (<c>\\[^k]</c> is a literal backslash, then a footnote), and one
    /// in a list item's indented continuation paragraph.
    /// </summary>
    [Theory]
    [InlineData("A path C:\\\\[^k] cites.\n")]
    [InlineData("The span `C:\\` ends at its backslash, so this cites.[^k] Then `more`.\n")]
    [InlineData("> A quoted claim.[^k]\n")]
    [InlineData("> \tA claim after a quote marker and a tab.[^k]\n")]
    [InlineData("[ref]: /url not a title, so this is prose.[^k]\n")]
    [InlineData("A paragraph first.\n[ref]: /url[^k]\n")]
    [InlineData("[^note]: A footnote definition that itself cites.[^k]\n")]
    [InlineData("A <b>bold</b> claim.[^k] <!-- a note -->\n")]
    [InlineData("* An item.\n\n    Its continuation cites this.[^k]\n")]
    public void Real_citations_next_to_those_forms_are_still_citations(string body)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", MetricFrontmatter + body);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
    }

    /// <summary>
    /// A list item continues onto the following indented line, so a description wrapped
    /// there is still the entry's description. Raised by Copilot on #98.
    /// </summary>
    [Theory]
    [InlineData("# Metrics\n\n* [Revenue](revenue.md)\n  Recognized revenue.\n")]
    [InlineData("# Metrics\n\n* [Revenue](revenue.md) -\n  Recognized revenue.\n")]
    public void Index_entry_whose_description_wraps_onto_the_next_line_is_not_warned(string index)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", index);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>
    /// The wrapped-description allowance ends where the item does: the next item, a blank
    /// line, or a heading is not a continuation.
    /// </summary>
    [Theory]
    [InlineData("# Metrics\n\n* [Revenue](revenue.md)\n* [Other](other.md) - other\n")]
    [InlineData("# Metrics\n\n* [Revenue](revenue.md)\n\nSome prose after the list.\n")]
    [InlineData("# Metrics\n\n* [Revenue](revenue.md)\n# Next section\n")]
    [InlineData("# Metrics\n\n* [Revenue](revenue.md)\n```text\nfoo\n```\nSome prose after a fence.\n")]
    public void What_follows_an_entry_without_a_description_is_not_its_description(string index)
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", index);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
    }

    /// <summary>
    /// A tab after the list marker is as much a list item as a space (CommonMark §5.2), so
    /// the entry is read and its missing description reported. Raised by Copilot on #98.
    /// </summary>
    [Fact]
    public void Index_entry_with_a_tab_after_its_marker_is_an_entry()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/revenue.md", DescribedConcept);
        tmp.Write("metrics/index.md", "# Metrics\n\n*\t[Revenue](revenue.md)\n-\t`notes.txt`\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryMissingDescription);
        Assert.Single(report.Diagnostics, d => d.Code == DiagnosticCode.IndexEntryNotALink);
    }

    /// <summary>
    /// Raised by Copilot on #98: a fence opened with four backticks is not closed by an
    /// inner three-backtick line, so footnote syntax after it is still code.
    /// </summary>
    [Fact]
    public void Footnote_syntax_inside_a_longer_fence_is_not_a_citation()
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", MetricFrontmatter + "````markdown\n```\nA claim.[^k]\n```\n[^k]: a source\n````\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.DoesNotContain(report.Diagnostics, d => d.Code == DiagnosticCode.CitationMissingSourceId);
    }

    [Theory]
    [InlineData("stale_after", "stale_after: VALUE", DiagnosticCode.StaleAfterInvalid)]
    [InlineData("generated.at", "generated: {by: 'human:ada', at: VALUE}", DiagnosticCode.GeneratedInvalidDate)]
    [InlineData("verified.at", "verified: [{by: 'human:ada', at: VALUE}]", DiagnosticCode.VerifiedInvalidDate)]
    [InlineData("sources.last_modified", "sources: [{resource: 'https://x', last_modified: VALUE}]", DiagnosticCode.SourceInvalidLastModified)]
    [InlineData("usage_window.from", "usage_window: {from: VALUE}", DiagnosticCode.UsageWindowInvalidFrom)]
    [InlineData("usage_window.to", "usage_window: {to: VALUE}", DiagnosticCode.UsageWindowInvalidTo)]
    [InlineData("sources.usage_window.from", "sources: [{resource: 'https://x', usage_window: {from: VALUE}}]", DiagnosticCode.UsageWindowInvalidFrom)]
    [InlineData("sources.usage_window.to", "sources: [{resource: 'https://x', usage_window: {to: VALUE}}]", DiagnosticCode.UsageWindowInvalidTo)]
    public void A_date_only_value_draws_no_warning(string field, string yaml, DiagnosticCode code)
    {
        foreach (var value in new[] { "2099-01-01", "'2099-01-01'" })
        {
            var r = ValidateConcept("type: T\n" + yaml.Replace("VALUE", value) + "\n");
            Assert.DoesNotContain(r.Diagnostics, d => d.Field == field || d.Code == code);
            Assert.DoesNotContain(r.Diagnostics, d => d.Code is DiagnosticCode.LegacyDateOnlyTimestamp or DiagnosticCode.NonIso8601Timestamp);
        }
    }

    [Theory]
    [InlineData("stale_after", "stale_after", "stale_after: VALUE", DiagnosticCode.StaleAfterInvalid)]
    [InlineData("generated.at", "generated.at", "generated: {by: 'human:ada', at: VALUE}", DiagnosticCode.GeneratedInvalidDate)]
    [InlineData("verified.at", "verified.at", "verified: [{by: 'human:ada', at: VALUE}]", DiagnosticCode.VerifiedInvalidDate)]
    [InlineData("sources.last_modified", "source last_modified", "sources: [{resource: 'https://x', last_modified: VALUE}]", DiagnosticCode.SourceInvalidLastModified)]
    [InlineData("usage_window.from", "usage_window from", "usage_window: {from: VALUE}", DiagnosticCode.UsageWindowInvalidFrom)]
    [InlineData("usage_window.to", "usage_window to", "usage_window: {to: VALUE}", DiagnosticCode.UsageWindowInvalidTo)]
    [InlineData("sources.usage_window.from", "source usage_window from", "sources: [{resource: 'https://x', usage_window: {from: VALUE}}]", DiagnosticCode.UsageWindowInvalidFrom)]
    [InlineData("sources.usage_window.to", "source usage_window to", "sources: [{resource: 'https://x', usage_window: {to: VALUE}}]", DiagnosticCode.UsageWindowInvalidTo)]
    public void An_unreadable_value_warns_with_the_field_code(string field, string label, string yaml, DiagnosticCode code)
    {
        const string raw = "2026-06-30T14:00:00";
        var r = ValidateConcept("type: T\n" + yaml.Replace("VALUE", "'" + raw + "'") + "\n");
        var d = Assert.Single(r.Diagnostics, d => d.Field == field);
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.Equal(code, d.Code);
        Assert.Equal($"{label} \"{raw}\" is not an RFC 3339 date-time with an offset or a full date (§5)", d.Message);
    }
}
