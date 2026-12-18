// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // the obsolete synchronous tool methods are the subject (#152): kept one version, bridged over a provider that completes synchronously
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Attestation;

namespace OKF4net.Tests.Agents;

/// <summary>
/// Tests for the write-side <see cref="OkfBundleTools"/> tools:
/// <see cref="OkfBundleTools.WriteConcept"/>, <see cref="OkfBundleTools.AppendLog"/>,
/// and <see cref="OkfBundleTools.RegenerateIndexes"/>. Mirrors the
/// <c>TempDir</c> fixture-copy pattern used by <see cref="OkfBundleToolsTests"/>
/// so these tests never touch <c>tests/fixtures/</c> directly (every write
/// happens against a throwaway copy of appendix_a).
/// </summary>
public class OkfWriteToolsTests
{
    [Fact]
    public async Task An_old_human_review_is_not_current_after_okf_write_concept()
    {
        using var tmp = new TempDir();
        var yaml = ValidFrontmatter + "generated: {at: 2020-01-01}\nverified: [{by: human:ada, at: 2021-01-01}]\n";
        tmp.Write("note.md", $"---\n{yaml}---\nBefore.\n");
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc) };
        var functions = tools.GetTools(OkfToolMode.ReadWrite).OfType<AIFunction>().ToDictionary(f => f.Name);
        await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "note" });
        var result = await functions["okf_write_concept"].InvokeAsync(new AIFunctionArguments
        {
            ["conceptId"] = "note",
            ["frontmatterYaml"] = yaml,
            ["body"] = "After.",
        });
        Assert.StartsWith("Written", result!.ToString());
        var fm = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "note.md"))).Frontmatter;
        Assert.Equal("2026-12-16T10:00:00Z", fm.GeneratedAt);
        Assert.Null(fm.Generated?.By);
        Assert.Single(fm.Verified);
        Assert.Empty(fm.CurrentVerified);
        Assert.Equal(TrustTier.Unverified, fm.TrustTier);
        Assert.DoesNotContain("as is", functions["okf_write_concept"].JsonSchema.ToString(), StringComparison.Ordinal);
        Assert.Contains("generated.at", functions["okf_write_concept"].Description, StringComparison.Ordinal);
    }

    // v0.3 §11.2 rule 1, through the actual model-facing write tool.
    [Theory]
    [InlineData(null, true)]
    [InlineData("\"\"", true)]
    [InlineData("~", true)]
    [InlineData("[]", true)]
    [InlineData("{}", false)]
    [InlineData("{by: 'human:ada', at: '2026-01-01'}", false)]
    public async Task Write_tool_auto_stamp_generated_uses_the_shared_absence_rule(string? value, bool absent)
    {
        using var tmp = new TempDir();
        var tools = new OkfBundleTools(tmp.Path)
        {
            UtcNow = () => new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc),
        };
        var functions = tools.GetTools(OkfToolMode.ReadWrite).OfType<AIFunction>().ToDictionary(f => f.Name);
        var yaml = ValidFrontmatter + (value is null ? "" : $"generated: {value}\n");
        tmp.Write("note.md", $"---\n{yaml}---\nBefore.\n");
        await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "note" });
        var result = await functions["okf_write_concept"].InvokeAsync(new AIFunctionArguments
        {
            ["conceptId"] = "note",
            ["frontmatterYaml"] = yaml,
            ["body"] = "Body.\n",
        });
        Assert.StartsWith("Written", result!.ToString());
        var fm = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "note.md"))).Frontmatter;
        if (absent)
        {
            Assert.Equal(BundleConceptWriter.DefaultProducerActor, fm.Generated?.By?.Raw);
            Assert.Equal("2026-12-11T00:00:00Z", fm.GeneratedAt);
        }
        else
        {
            Assert.Equal("2026-12-11T00:00:00Z", fm.GeneratedAt);
            Assert.Equal(OKF4net.Yaml.YamlValue.Parse(value!).AsMapping()!.Get("by")?.AsDisplayString(), fm.Generated?.By?.Raw);
        }
    }

    private const string ValidFrontmatter =
        "type: BigQuery Table\n"
        + "title: Refunds\n"
        + "description: One row per refund.\n"
        + "timestamp: 2026-07-22T00:00:00Z\n";

    /// <summary>
    /// U+2028 LINE SEPARATOR, written as a numeric constant on purpose: a
    /// literal one in source is invisible in every editor and diff that would
    /// have to review the payload, exactly as
    /// <c>Internal/LineSafeText.cs</c> says of its own two. Same convention
    /// (and same reason) as <see cref="OkfComputationToolsTests"/>'s copy.
    /// </summary>
    private const char LineSeparator = (char)0x2028;

    /// <summary>
    /// Every terminator <c>OkfBundleTools.OneLine</c> folds, beyond <c>\r</c>.
    /// Splitting an assertion's input on all of them is what makes "one line"
    /// mean what it says: an LF-only split cannot see a forged line that a
    /// markdown or JavaScript splitter downstream would. U+000B (VT) is
    /// deliberately absent -- <c>ReplaceLineEndings</c> does not fold it, and
    /// no such splitter treats it as a break.
    /// </summary>
    private static readonly char[] EveryLineTerminator =
        ['\n', '\r', LineSeparator, (char)0x2029, (char)0x0085, (char)0x000C];

    private static readonly string BundlePath = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "appendix_a");

    private static OkfBundleTools NewToolsOverFixtureCopy(TempDir tmp)
    {
        CopyDirectory(BundlePath, tmp.Path);
        return new OkfBundleTools(tmp.Path);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
        }

        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }
    }

    // ---------------------------------------------------------------
    // WriteConcept
    // ---------------------------------------------------------------

    [Fact]
    public void WriteConcept_valid_write_creates_file_and_invalidates_cache()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        Assert.Equal(4, tools.GetBundle().Count);

        var result = tools.WriteConcept("tables/refunds", ValidFrontmatter, "# Refunds\n\nBody text.\n");

        Assert.Contains("Written", result);
        Assert.Contains("new", result);
        Assert.Contains("okf_regenerate_indexes", result);
        var path = Path.Combine(tmp.Path, "tables", "refunds.md");
        Assert.True(File.Exists(path));
        Assert.Equal(5, tools.GetBundle().Count);
    }

    [Fact]
    public void WriteConcept_overwrite_reports_updated_not_new()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var first = tools.WriteConcept("tables/refunds", ValidFrontmatter, "Body.\n");
        var second = tools.WriteConcept("tables/refunds", ValidFrontmatter, "Body v2.\n");

        Assert.Contains("new", first);
        Assert.Contains("updated", second);
        Assert.DoesNotContain("(new,", second);
    }

    [Fact]
    public void WriteConcept_missing_description_fails_validation_and_writes_nothing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var frontmatterMissingDescription =
            "type: BigQuery Table\ntitle: Refunds\ntimestamp: 2026-07-22T00:00:00Z\n";

        var result = tools.WriteConcept("tables/refunds", frontmatterMissingDescription, "Body.\n");

        Assert.Contains("Missing", result);
        Assert.Contains("description", result);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "refunds.md")));
        Assert.Equal(4, tools.GetBundle().Count);
    }

    [Fact]
    public void WriteConcept_reserved_id_tables_index_is_refused()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/index", ValidFrontmatter, "Body.\n");

        Assert.Contains("reserved", result, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "index.md")));
    }

    [Fact]
    public void WriteConcept_reserved_id_log_is_refused()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var logPath = Path.Combine(tmp.Path, "log.md");
        var before = File.ReadAllText(logPath);

        var result = tools.WriteConcept("log", ValidFrontmatter, "Body.\n");

        Assert.Contains("reserved", result, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, File.ReadAllText(logPath));
    }

    [Fact]
    public void WriteConcept_reserved_id_is_refused_case_insensitively_tables_Index()
    {
        // Windows/macOS filesystems are case-insensitive: "tables/Index" would
        // otherwise silently write over/beside tables/index.md.
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/Index", ValidFrontmatter, "Body.\n");

        Assert.Contains("reserved", result, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "Index.md")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "index.md")));
    }

    [Fact]
    public void WriteConcept_reserved_id_is_refused_case_insensitively_docs_LOG()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("docs/LOG", ValidFrontmatter, "Body.\n");

        Assert.Contains("reserved", result, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "docs", "LOG.md")));
    }

    [Fact]
    public void WriteConcept_invalid_yaml_frontmatter_reports_line_number_and_writes_nothing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var badYaml = "type: BigQuery Table\ntags: [sales, orders\n";

        var result = tools.WriteConcept("tables/refunds", badYaml, "Body.\n");

        // Porting rule (ii): the YAML 1.2 reader finds the open flow sequence
        // unterminated at the end of the text, line 3 (the old parser said line 2).
        Assert.Contains("line 3", result);
        Assert.Contains("a flow collection is not closed", result);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "refunds.md")));
    }

    /// <summary>
    /// v0.3 §4: producers MUST NOT write duplicate keys. Frontmatter YAML handed to the
    /// writer with two equal keys is refused by the reader, naming the key and both lines,
    /// and nothing is written (row 4-5 of the 2026-11-30 gap report, whose evidence wrote
    /// both <c>title</c> lines to disk).
    /// </summary>
    [Fact]
    public void WriteConcept_frontmatter_with_a_duplicate_key_is_refused_and_writes_nothing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var duplicated = "type: BigQuery Table\ntitle: a\ntitle: b\ndescription: d\n";

        var result = tools.WriteConcept("tables/refunds", duplicated, "Body.\n");

        Assert.Contains("line 3: duplicate mapping key \"title\" (first at line 2)", result, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "refunds.md")));
    }

    [Fact]
    public void WriteConcept_path_traversal_id_is_refused()
    {
        // The bundle sits one level below the temp directory, so "../x" would land in a directory
        // this test owns. Putting the bundle at the temp root made the target `%TEMP%\x.md`, a
        // file a developer's machine can already hold, which failed the assertion for a reason
        // unrelated to the refusal.
        using var tmp = new TempDir();
        var bundleRoot = Path.Combine(tmp.Path, "bundle");
        CopyDirectory(BundlePath, bundleRoot);
        var tools = new OkfBundleTools(bundleRoot);

        var result = tools.WriteConcept("../x", ValidFrontmatter, "Body.\n");

        Assert.Contains("Error", result);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "x.md")));
    }

    // A junction/symlink placed INSIDE the bundle (e.g. bundleRoot/linked)
    // can point at an arbitrary external directory. The lexical containment
    // check (IsWithinBundleRoot) alone would accept "linked/x" -- it still
    // resolves to a path string under bundleRoot -- but the OS follows the
    // reparse point the moment WriteConcept actually touches disk
    // (Directory.CreateDirectory/File.WriteAllText), escaping the bundle.
    // See OkfBundleToolsTests for the Browse counterpart. Requires
    // reparse-point-creation privilege (a Windows junction via mklink /J
    // needs none; the Directory.CreateSymbolicLink fallback does) and, when
    // neither mechanism is available, SKIPS via Xunit.SkippableFact so the run
    // summary shows it. It used to return early on
    // TryCreateJunctionToExternalDir's bool instead, which counted as PASSED
    // while verifying nothing.
    [SkippableFact]
    public void WriteConcept_refuses_to_write_through_a_junction_and_leaves_the_external_dir_empty()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        using var external = new TempDir();

        Skip.IfNot(tmp.TryCreateJunctionToExternalDir("linked", external.Path), "no junction/symlink privilege on this machine");

        var result = tools.WriteConcept("linked/x", ValidFrontmatter, "Body.\n");

        Assert.Contains("Error", result);
        Assert.Empty(Directory.GetFiles(external.Path));
    }

    // The junction test above covers a reparse-point ANCESTOR directory;
    // this covers the target FILE itself being a reparse point (e.g. an
    // existing "concept" that is actually a planted symlink to an external
    // file). HasReparsePointAncestor only walks directory ancestors of the
    // target path -- it never inspects the leaf path itself -- so
    // WriteConcept has a separate ReparsePoints.IsReparsePoint(targetPath)
    // check for this case; without it, File.WriteAllText would follow the
    // link and silently overwrite the external file. Requires
    // symlink-creation privilege and skips itself (Skip.IfNot on
    // TryCreateFileSymlinkToExternalFile's bool return) when unavailable.
    [SkippableFact]
    public void WriteConcept_refuses_to_overwrite_a_target_that_is_itself_a_symlink()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        using var external = new TempDir();
        var externalFile = external.Write("secret.md", "do not touch\n");

        Skip.IfNot(tmp.TryCreateFileSymlinkToExternalFile("tables/x.md", externalFile), "no symlink privilege on this machine");

        var result = tools.WriteConcept("tables/x", ValidFrontmatter, "Body.\n");

        Assert.Contains("Error", result);
        Assert.Equal("do not touch\n", File.ReadAllText(externalFile));
    }

    // Finding 2 (P1 review): ValidateConceptTarget's reparse-point checks
    // run BEFORE the write, so a concurrent local actor could in principle
    // substitute a path component with a symlink/junction in the gap
    // between that check and the later File.WriteAllText -- a classic
    // check-then-write (TOCTOU). This is a documented, residual limitation
    // that is NOT fully closed (see ValidateConceptTarget's and
    // WriteValidatedContentLocked's XML doc remarks) -- but
    // WriteValidatedContentLocked re-runs the same reparse-point checks
    // again immediately before the write, narrowing the window. This test
    // proves that late re-check is load-bearing: using the internal
    // BeforeLateReparseCheckForTest hook, it deterministically substitutes
    // the target's freshly-created parent directory with a junction to an
    // external directory at exactly the point such a race would need to
    // land -- a substitution the EARLIER check could never have caught,
    // since "linked" did not exist yet when ValidateConceptTarget ran.
    // Requires junction/symlink privilege; probes for it up front (without
    // mutating anything the real assertion depends on) and skips cleanly if
    // unavailable, per the other reparse-point tests' pattern.
    [SkippableFact]
    public void WriteConcept_late_reparse_recheck_catches_a_substitution_planted_after_the_early_check()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        using var external = new TempDir();

        Skip.IfNot(tmp.TryCreateJunctionToExternalDir("privilege-probe", external.Path), "no junction/symlink privilege on this machine");

        Directory.Delete(Path.Combine(tmp.Path, "privilege-probe"));

        tools.BeforeLateReparseCheckForTest = () =>
        {
            // "linked" was just created as a REAL, empty directory by
            // WriteValidatedContentLocked's Directory.CreateDirectory call
            // (ValidateConceptTarget ran earlier, when "linked" did not
            // exist at all, so it had nothing to reject). Swap it out for a
            // junction to an external directory right before the late
            // re-check runs, simulating a concurrent local substitution
            // landing in that narrow window.
            Directory.Delete(Path.Combine(tmp.Path, "linked"));
            Assert.True(tmp.TryCreateJunctionToExternalDir("linked", external.Path));
        };

        var result = tools.WriteConcept("linked/x", ValidFrontmatter, "Body.\n");

        Assert.Contains("Error", result);
        Assert.Contains("reparse point", result, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(external.Path));
    }

    [Fact]
    public void WriteConcept_null_concept_id_reports_error_without_throwing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept(null!, ValidFrontmatter, "Body.\n");

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WriteConcept_embedded_null_in_concept_id_reports_error_without_throwing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/a\0b", ValidFrontmatter, "Body.\n");

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WriteConcept_null_frontmatter_reports_error_without_throwing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/refunds", null!, "Body.\n");

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WriteConcept_embedded_null_in_frontmatter_reports_error_without_throwing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/refunds", "type: X\0", "Body.\n");

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WriteConcept_null_body_reports_error_without_throwing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/refunds", ValidFrontmatter, null!);

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WriteConcept_embedded_null_in_body_reports_error_without_throwing()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/refunds", ValidFrontmatter, "a\0b");

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WriteConcept_non_mapping_frontmatter_is_rejected()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("tables/refunds", "- a\n- b\n", "Body.\n");

        Assert.Contains("mapping", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteConcept_writes_utf8_without_bom_and_lf_endings()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        tools.WriteConcept("tables/refunds", ValidFrontmatter, "Body.\n");

        var bytes = File.ReadAllBytes(Path.Combine(tmp.Path, "tables", "refunds.md"));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var text = File.ReadAllText(Path.Combine(tmp.Path, "tables", "refunds.md"));
        Assert.DoesNotContain("\r\n", text);
    }

    [Fact]
    public void WriteConcept_creates_new_subdirectory_when_needed()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.WriteConcept("reports/q1", ValidFrontmatter, "Body.\n");

        Assert.Contains("Written", result);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "reports", "q1.md")));
    }

    [Fact]
    public void WriteConcept_auto_stamps_generated_when_absent()
    {
        using var tmp = new TempDir();
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 7, 27, 10, 0, 0, DateTimeKind.Utc) };

        var result = tools.WriteConcept("metrics/dau", "type: Metric\ntitle: DAU\ndescription: Daily active users.", "Body.");
        Assert.StartsWith("Written", result);

        var doc = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md")));
        var gen = doc.Frontmatter.Generated;
        Assert.NotNull(gen);
        Assert.Equal(BundleConceptWriter.DefaultProducerActor, gen!.Value.By!.Value.Raw);
        Assert.Equal("2026-07-27T10:00:00Z", gen.Value.At);
    }

    [Fact]
    public void WriteConcept_keeps_generated_by_and_refreshes_at()
    {
        using var tmp = new TempDir();
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 7, 27, 10, 0, 0, DateTimeKind.Utc) };

        tools.WriteConcept("metrics/dau",
            "type: Metric\ntitle: DAU\ndescription: D\ngenerated: {by: human:ada, at: 2020-01-01T00:00:00Z}", "Body.");

        var doc = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md")));
        Assert.Equal("human:ada", doc.Frontmatter.Generated!.Value.By!.Value.Raw);
        Assert.Equal("2026-07-27T10:00:00Z", doc.Frontmatter.Generated.Value.At);
    }

    // ---------------------------------------------------------------
    // AppendLog
    // ---------------------------------------------------------------

    [Fact]
    public void AppendLog_creates_log_when_missing()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Path);
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 7, 22, 0, 0, 0, DateTimeKind.Utc) };

        var result = tools.AppendLog("Creation", "Bootstrapped the bundle.");

        Assert.Contains("2026-07-22", result);
        var logPath = Path.Combine(tmp.Path, "log.md");
        Assert.True(File.Exists(logPath));
        var text = File.ReadAllText(logPath);
        Assert.Contains("## 2026-07-22", text);
        Assert.Contains("**Creation**: Bootstrapped the bundle.", text);
    }

    [Fact]
    public void AppendLog_twice_same_day_yields_two_entries_under_one_date()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        tools.UtcNow = () => new DateTime(2026, 7, 22, 0, 0, 0, DateTimeKind.Utc);

        tools.AppendLog("Update", "First change.");
        tools.AppendLog("Update", "Second change.");

        var text = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        var changeLog = ChangeLog.Parse(text);
        var day = Assert.Single(changeLog.Days, d => d.Date == "2026-07-22");
        Assert.Equal(2, day.Entries.Count);
        Assert.Equal("First change.", day.Entries[0].Text);
        Assert.Equal("Second change.", day.Entries[1].Text);
    }

    [Fact]
    public void AppendLog_on_existing_log_inserts_new_day_at_head()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        tools.UtcNow = () => new DateTime(2026, 7, 22, 0, 0, 0, DateTimeKind.Utc);

        tools.AppendLog("Update", "A newer change.");

        var text = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        var changeLog = ChangeLog.Parse(text);
        Assert.Equal("2026-07-22", changeLog.Days[0].Date);
        Assert.Equal("2026-05-28", changeLog.Days[1].Date);
        Assert.Equal("Directory Update Log", changeLog.Title);
    }

    /// <summary>
    /// Final review, I-2, through <c>okf_append_log</c>: a log opening with a fenced block that
    /// cannot be read as frontmatter is refused by the writer, and the tool surfaces that as its
    /// usual <c>Error:</c> text, one folded line, the file left byte for byte.
    /// </summary>
    [Fact]
    public async Task AppendLogAsync_surfaces_the_refusal_of_a_log_whose_leading_block_cannot_be_read()
    {
        using var tmp = new TempDir();
        const string Log = "---\ntitle: Change log\ndescription: Note: something\n---\n\n# Log\n\n## 2026-07-21\n* First.\n";
        var logPath = tmp.Write("log.md", Log);
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 7, 22, 0, 0, 0, DateTimeKind.Utc) };

        var result = await tools.AppendLogAsync("Update", "Second.");

        Assert.Equal(
            "Error: log.md opens with a fenced block that cannot be read as frontmatter, so nothing was written; "
            + "fix the block so that it reads as a YAML mapping, or remove it, then append again.",
            result);
        Assert.Single(result.Split(EveryLineTerminator));
        Assert.Equal(Log, File.ReadAllText(logPath));
    }

    [Fact]
    public void AppendLog_invalidates_cache()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        _ = tools.GetBundle();

        tools.AppendLog("Update", "Something changed.");

        // A fresh log.md must not break bundle (re)loading, and the write
        // path must have gone through InvalidateBundle so the next
        // GetBundle() reflects a reload rather than a stale cache.
        Assert.Equal(4, tools.GetBundle().Count);
    }

    [Theory]
    [InlineData(null, "text")]
    [InlineData("", "text")]
    [InlineData("   ", "text")]
    [InlineData("kind\0x", "text")]
    [InlineData("kind\nx", "text")]
    [InlineData("kind\rx", "text")]
    [InlineData("Update", null)]
    [InlineData("Update", "")]
    [InlineData("Update", "   ")]
    [InlineData("Update", "text\0x")]
    [InlineData("Update", "text\nx")]
    [InlineData("Update", "text\rx")]
    public void AppendLog_rejects_invalid_arguments_without_throwing(string? kind, string? text)
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var logPath = Path.Combine(tmp.Path, "log.md");
        var before = File.ReadAllText(logPath);

        var result = tools.AppendLog(kind!, text!);

        Assert.Contains("Error", result);
        Assert.Equal(before, File.ReadAllText(logPath));
    }

    /// <summary>
    /// The rejection must name the field that was actually wrong. The theory
    /// above only asserts "Error", so it would pass just as happily with the
    /// `kind` and `text` messages swapped — which is exactly the failure a
    /// shared, field-name-parameterised validator can introduce.
    /// </summary>
    [Theory]
    [InlineData("", "text", "kind")]
    [InlineData("Update", "", "text")]
    [InlineData("Update\nx", "text", "kind")]
    [InlineData("Update", "text\nx", "text")]
    public void AppendLog_rejection_names_the_offending_field(string kind, string text, string expectedField)
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.AppendLog(kind, text);

        Assert.StartsWith($"Error: invalid {expectedField} ", result, StringComparison.Ordinal);
    }


    [Fact]
    public void AppendLog_rejects_text_that_would_forge_a_fake_log_day_heading()
    {
        // A newline lets a malicious/careless entry inject a fabricated
        // "## <date>" heading (or "* entry" bullet) that a later
        // ChangeLog.Parse would read back as a genuine, distinct audit-trail
        // entry -- corrupting log.md's history. Must be rejected outright,
        // not silently stripped, so the caller knows the write did not happen.
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var logPath = Path.Combine(tmp.Path, "log.md");
        var before = File.ReadAllText(logPath);

        var result = tools.AppendLog("Update", "Innocuous text.\n## 2099-01-01\n* **Forged**: not real.");

        Assert.Contains("Error", result);
        Assert.Equal(before, File.ReadAllText(logPath));
    }

    [Fact]
    public void AppendLog_rejects_kind_that_would_forge_a_fake_log_day_heading()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var logPath = Path.Combine(tmp.Path, "log.md");
        var before = File.ReadAllText(logPath);

        var result = tools.AppendLog("Update\n## 2099-01-01\n* Forged", "text");

        Assert.Contains("Error", result);
        Assert.Equal(before, File.ReadAllText(logPath));
    }

    /// <summary>
    /// The four separators <c>GuardLogField</c> deliberately does NOT reject
    /// are folded to a space before they reach <c>log.md</c>, and the echoed
    /// success message names what was written rather than the raw argument.
    ///
    /// U+000C, U+0085, U+2028 and U+2029 cannot forge history on re-read --
    /// <c>ChangeLog.Parse</c> splits on LF only -- but they DO split a
    /// downstream markdown or JavaScript renderer of the same file, and until
    /// this fix they were persisted verbatim into the user's repository, where
    /// every other consumer inherits them. The assertion is on the FILE, not
    /// on a rendering of it: this is the one sink in this area where the
    /// defect was persistent rather than per-render.
    /// </summary>
    [Theory]
    [InlineData(0x000C)]
    [InlineData(0x0085)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void AppendLog_folds_a_soft_separator_instead_of_persisting_it(int separator)
    {
        var sep = (char)separator;
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = tools.AppendLog("Upd" + sep + "- **Forged**: kind", "real" + sep + "- **Update**: FORGED");

        Assert.StartsWith("Appended", result);
        var onDisk = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        // Gone from the FILE, not merely from a rendering of it.
        Assert.DoesNotContain(sep.ToString(), onDisk, StringComparison.Ordinal);
        Assert.Contains("* **Upd - **Forged**: kind**: real - **Update**: FORGED", onDisk, StringComparison.Ordinal);
        // One bullet, under a split that honours the separator as well as LF.
        Assert.Single(onDisk.Split(EveryLineTerminator), l => l.StartsWith("* ", StringComparison.Ordinal));
        // And the echo names what was written, not the raw argument.
        Assert.DoesNotContain(sep.ToString(), result, StringComparison.Ordinal);
    }

    /// <summary>
    /// The other half of the asymmetry that fold creates, pinned so it cannot
    /// be "simplified" into folding all six: <c>\n</c> and <c>\r</c> stay
    /// REFUSED, and no <c>log.md</c> is created at all. Those two are what
    /// <c>ChangeLog.Parse</c> splits on, so a caller who sent one would
    /// otherwise believe a forged-looking entry was recorded as written; it
    /// must learn the write did not happen.
    /// </summary>
    [Theory]
    [InlineData('\n')]
    [InlineData('\r')]
    public void AppendLog_still_refuses_a_hard_line_break_rather_than_folding_it(char separator)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = tools.AppendLog("Upd" + separator + "## 2099-01-01", "real" + separator + "* **Forged**: not real.");

        Assert.StartsWith("Error", result);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "log.md")), "log.md must not be created by a refused append");
    }

    /// <summary>
    /// The third treatment, and the boundary between all three: a control
    /// character (TAB excepted) or ANY bidirectional control character is
    /// REFUSED outright -- neither written nor echoed.
    ///
    /// <c>\n</c>/<c>\r</c> are refused because they split <c>log.md</c> on
    /// re-read (§9); U+000C/U+0085/U+2028/U+2029 are folded because they split
    /// only a downstream renderer and most callers cannot see them; the
    /// characters below are refused because none has a legitimate use in a log
    /// entry and each forges what a HUMAN reading the audit trail sees --
    /// <c>ESC[2K ESC[1A</c> rewrites the terminal line <c>cat log.md</c> just
    /// printed, backspace erases it, and every bidi control reorders the
    /// stored text on display. Folding them to a space would silently rewrite
    /// the caller's words; persisting them writes a rendering attack into the
    /// user's own repository.
    ///
    /// The bidi set is the whole class, not just the two overrides: an
    /// embedding (U+202B) or an isolate (U+2067) reorders a rendered line as
    /// effectively as U+202E, and the marks reorder a neutral run. Ordinary
    /// right-to-left TEXT needs none of them -- pinned by
    /// <see cref="AppendLog_still_accepts_ordinary_right_to_left_text"/>.
    ///
    /// Numeric constants, not literals: every payload here is invisible in
    /// every editor and diff that would have to review it -- the convention
    /// <c>Internal/LineSafeText.cs</c> sets.
    /// </summary>
    [Theory]
    [InlineData(0x001B)] // ESC -- forges appearance in a terminal
    [InlineData(0x0008)] // BACKSPACE -- erases what was already printed
    [InlineData(0x0007)] // BEL
    [InlineData(0x000B)] // VERTICAL TAB -- a control ReplaceLineEndings does NOT fold
    [InlineData(0x007F)] // DELETE
    [InlineData(0x061C)] // ARABIC LETTER MARK
    [InlineData(0x200E)] // LEFT-TO-RIGHT MARK
    [InlineData(0x200F)] // RIGHT-TO-LEFT MARK
    [InlineData(0x202A)] // LEFT-TO-RIGHT EMBEDDING
    [InlineData(0x202B)] // RIGHT-TO-LEFT EMBEDDING
    [InlineData(0x202C)] // POP DIRECTIONAL FORMATTING
    [InlineData(0x202D)] // LEFT-TO-RIGHT OVERRIDE
    [InlineData(0x202E)] // RIGHT-TO-LEFT OVERRIDE
    [InlineData(0x2066)] // LEFT-TO-RIGHT ISOLATE
    [InlineData(0x2067)] // RIGHT-TO-LEFT ISOLATE
    [InlineData(0x2068)] // FIRST STRONG ISOLATE
    [InlineData(0x2069)] // POP DIRECTIONAL ISOLATE
    public void AppendLog_refuses_a_control_character_or_a_bidi_control(int codePoint)
    {
        var c = (char)codePoint;
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);
        var logPath = Path.Combine(tmp.Path, "log.md");

        var kindRefusal = tools.AppendLog("Upd" + c + "ate", "an ordinary entry");

        Assert.StartsWith("Error: invalid kind", kindRefusal);
        // The refusal must not echo the payload back either: this string is
        // itself a tool result something may render.
        Assert.DoesNotContain(c.ToString(), kindRefusal, StringComparison.Ordinal);
        Assert.False(File.Exists(logPath), "log.md must not be created by a refused append");

        var textRefusal = tools.AppendLog("Update", "real" + c + "text");

        Assert.StartsWith("Error: invalid text", textRefusal);
        Assert.DoesNotContain(c.ToString(), textRefusal, StringComparison.Ordinal);
        Assert.False(File.Exists(logPath), "log.md must not be created by a refused append");
    }

    /// <summary>
    /// The other side of that boundary: refusing control characters must not
    /// cost an entry the ordinary non-ASCII it legitimately carries. Accents,
    /// CJK and a non-BMP emoji (a surrogate PAIR, which a char-by-char guard
    /// could misread) all reach both the file and the echo unchanged.
    /// </summary>
    [Fact]
    public void AppendLog_still_accepts_accents_cjk_and_a_non_bmp_emoji()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);
        const string Kind = "Mise à jour";
        var text = "Ajout du concept 日本語 " + char.ConvertFromUtf32(0x1F680) + " (fusée).";

        var result = tools.AppendLog(Kind, text);

        Assert.StartsWith("Appended", result);
        Assert.Contains(Kind, result, StringComparison.Ordinal);
        var onDisk = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        Assert.Contains("* **" + Kind + "**: " + text, onDisk, StringComparison.Ordinal);
    }

    /// <summary>
    /// Refusing the twelve bidi CONTROL characters must not refuse
    /// right-to-left TEXT, which is what a reader would actually write: Arabic
    /// and Hebrew letters carry their own strong direction and need no
    /// formatting character at all. This is the assertion that keeps the guard
    /// from being "widened" into a ban on RTL script.
    /// </summary>
    [Fact]
    public void AppendLog_still_accepts_ordinary_right_to_left_text()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);
        const string Kind = "تحديث";
        const string Text = "עדכון של מדד يومي.";

        var result = tools.AppendLog(Kind, Text);

        Assert.StartsWith("Appended", result);
        Assert.Contains(Kind, result, StringComparison.Ordinal);
        var onDisk = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        Assert.Contains("* **" + Kind + "**: " + Text, onDisk, StringComparison.Ordinal);
    }

    /// <summary>
    /// TAB is the one control character a log entry may carry, and it is kept
    /// VERBATIM rather than folded to a space.
    ///
    /// It is a control character, so reusing the shared predicate refused it
    /// -- a side effect of that reuse, not a decision anyone took. The
    /// decision is: accept it. Kept as-is rather than folded because this
    /// write only rewrites a caller's words when the character would
    /// otherwise break structure, and a tab cannot: <c>ChangeLog.Parse</c>
    /// splits on LF, a tab is not a line terminator, and it can never reach
    /// the START of a line (the writer always emits <c>* </c> or <c>* **</c>
    /// first), which is the only position where markdown would read it as an
    /// indented code block. The read side leaves it alone for the same reason.
    /// </summary>
    [Fact]
    public void AppendLog_accepts_a_tab_and_writes_it_verbatim()
    {
        var tab = (char)0x0009;
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = tools.AppendLog("Upd" + tab + "ate", "real" + tab + "text");

        Assert.StartsWith("Appended", result);
        var onDisk = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        // Not folded to a space: the tab is still there, in both fields.
        Assert.Contains("* **Upd" + tab + "ate**: real" + tab + "text", onDisk, StringComparison.Ordinal);
    }

    /// <summary>
    /// Post-audit re-review, Minor 3: "verbatim" above is exact only for an
    /// INTERIOR tab. <c>FoldLogField</c> is <c>value.Trim().ReplaceLineEndings(" ")</c>,
    /// and <c>Trim()</c> runs first, so a tab at either edge of a field is
    /// gone before the guard or the writer ever sees it — the same trimming
    /// an ordinary leading/trailing space has always had. Benign (whitespace
    /// only), but worth pinning so the doc comments' now-qualified claim
    /// stays true.
    /// </summary>
    [Fact]
    public void AppendLog_trims_a_leading_and_trailing_tab_like_a_leading_and_trailing_space()
    {
        var tab = (char)0x0009;
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = tools.AppendLog(tab + "Update" + tab, tab + "real text" + tab);

        Assert.StartsWith("Appended", result);
        var onDisk = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        Assert.Contains("* **Update**: real text", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain(tab.ToString(), onDisk, StringComparison.Ordinal);
    }

    // log.md always lives directly at BundleRoot, so HasReparsePointAncestor
    // gives no protection here (its walk starts at BundleRoot itself and
    // stops immediately). The real risk is log.md ITSELF being a planted
    // file symlink pointing at an external file: File.Exists/ReadAllBytes/
    // WriteAllText would all follow it and silently overwrite that external
    // file. Requires symlink-creation privilege and skips itself (Skip.IfNot on
    // TryCreateFileSymlinkToExternalFile's bool return) when unavailable.
    [SkippableFact]
    public void AppendLog_refuses_to_write_through_a_planted_log_md_symlink()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Path);
        var tools = new OkfBundleTools(tmp.Path);
        using var external = new TempDir();
        var externalFile = external.Write("secret.txt", "do not touch\n");

        Skip.IfNot(tmp.TryCreateFileSymlinkToExternalFile("log.md", externalFile), "no symlink privilege on this machine");

        var result = tools.AppendLog("Update", "Should not be written.");

        Assert.Contains("Error", result);
        Assert.Equal("do not touch\n", File.ReadAllText(externalFile));
    }

    /// <summary>
    /// <c>okf_append_log</c> reports a raw I/O failure as one line. Since lot B the log is
    /// written by <c>BundleConceptWriter.AppendLog</c>, whose <c>Error: {message}</c> is
    /// the exception's own text, and a .NET I/O message names the path: a bundle root whose
    /// directory name carries a soft line terminator (NTFS and POSIX both accept them in a
    /// name) would split the result in two lines, so the tool folds the writer's text, as
    /// its own <c>RunTool</c> did before the delegation. Here <c>log.md</c> is held open
    /// with <see cref="FileShare.None"/>, so the write fails with an I/O error that names
    /// the root. The terminators are numeric
    /// constants on purpose, like <see cref="LineSeparator"/>.
    /// </summary>
    [SkippableTheory]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    [InlineData(0x0085)]
    public void AppendLog_reports_an_io_failure_naming_a_path_with_a_soft_terminator_as_one_line(int separator)
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "a" + (char)separator + "b");
        FileStream? held = null;
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "log.md"), "# Log");
            held = new FileStream(Path.Combine(root, "log.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            Skip.If(true, "this file system refuses the terminator in a directory name");
        }

        string result;
        using (held)
        {
            result = new OkfBundleTools(root).AppendLog("Update", "entry");
        }

        Assert.StartsWith("Error: ", result, StringComparison.Ordinal);
        Assert.Contains("a b", result, StringComparison.Ordinal);
        Assert.Empty(result.Split(EveryLineTerminator).Skip(1));
    }

    // Mirrors WriteConcept_late_reparse_recheck_catches_a_substitution_planted_after_the_early_check
    // for AppendLog's own late re-check (added for TOCTOU-guard parity with
    // WriteConcept). AppendLog's early check runs before the write lock is
    // acquired, and in this test log.md does not exist yet at that point, so
    // the early check has nothing to reject. The BeforeLateReparseCheckForTest
    // hook then plants a file symlink at log.md, pointing at an external
    // file, right before AppendLog's late re-check runs inside the lock --
    // exactly the narrow window such a race would need to land in, which the
    // earlier check could never have caught. Requires symlink-creation
    // privilege; probes for it up front (without mutating anything the real
    // assertion depends on) and skips cleanly if unavailable, per the other
    // reparse-point tests' pattern.
    [SkippableFact]
    public void AppendLog_late_reparse_recheck_catches_a_substitution()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Path);
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 7, 22, 0, 0, 0, DateTimeKind.Utc) };
        using var external = new TempDir();
        var externalFile = external.Write("secret.txt", "do not touch\n");

        Skip.IfNot(tmp.TryCreateFileSymlinkToExternalFile("privilege-probe.txt", externalFile), "no symlink privilege on this machine");

        File.Delete(Path.Combine(tmp.Path, "privilege-probe.txt"));

        tools.BeforeLateReparseCheckForTest = () =>
        {
            // log.md did not exist when the early check (before the write lock)
            // ran, so it had nothing to reject. Plant a file symlink at
            // log.md right before the late re-check runs, simulating a
            // concurrent local substitution landing in that narrow window.
            Assert.True(tmp.TryCreateFileSymlinkToExternalFile("log.md", externalFile));
        };

        var result = tools.AppendLog("Update", "Should not be written.");

        Assert.Contains("Error", result);
        Assert.Contains("reparse point", result, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("do not touch\n", File.ReadAllText(externalFile));
    }

    [Fact]
    public void AppendLog_concurrent_calls_same_day_lose_no_entries()
    {
        // Proves the write-lock serialization around AppendLog's
        // read-modify-write: without it, two threads could both read the
        // same "before" log.md, each append their own entry to their own
        // in-memory copy, and whichever writes last would silently clobber
        // the other's entry (a lost update). With the lock, every one of
        // the 8 concurrent entries must survive.
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Path);
        var tools = new OkfBundleTools(tmp.Path) { UtcNow = () => new DateTime(2026, 7, 22, 0, 0, 0, DateTimeKind.Utc) };

        const int callCount = 8;
        Parallel.For(0, callCount, i => tools.AppendLog("Update", $"Entry {i}"));

        var text = File.ReadAllText(Path.Combine(tmp.Path, "log.md"));
        var changeLog = ChangeLog.Parse(text);
        var day = Assert.Single(changeLog.Days, d => d.Date == "2026-07-22");
        Assert.Equal(callCount, day.Entries.Count);
        for (var i = 0; i < callCount; i++)
        {
            Assert.Contains(day.Entries, e => e.Text == $"Entry {i}");
        }
    }

    // ---------------------------------------------------------------
    // RegenerateIndexes
    // ---------------------------------------------------------------

    [Fact]
    public void RegenerateIndexes_after_write_lists_new_concept_in_directory_index()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        tools.WriteConcept("tables/refunds", ValidFrontmatter, "Body.\n");

        var result = tools.RegenerateIndexes();

        Assert.Contains("tables/index.md", result);
        var tablesIndex = File.ReadAllText(Path.Combine(tmp.Path, "tables", "index.md"));
        Assert.Contains("Refunds", tablesIndex);
        Assert.Contains("refunds.md", tablesIndex);
    }

    [Fact]
    public void RegenerateIndexes_returns_relative_forward_slash_paths()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);

        var result = tools.RegenerateIndexes();

        Assert.DoesNotContain('\\', result);
        Assert.Contains("index.md", result);
    }

    /// <summary>
    /// The verb's own bullet list is a line-structured sink of exactly the
    /// same shape as <c>AppendLogFileChanges</c>'s <c>## {rel}</c> and
    /// <c>&gt; Skipped {rel}</c>: <c>rel</c> is a <c>Path.GetRelativePath</c>
    /// over a bundle path, and a directory name may carry a soft line
    /// terminator (NTFS and POSIX both accept U+2028 in a name). One index
    /// file must stay one <c>- </c> line under a split that honours those
    /// terminators, not just under an LF split.
    /// </summary>
    [Fact]
    public void RegenerateIndexes_bullet_cannot_be_forged_by_a_directory_name()
    {
        using var tmp = new TempDir();
        tmp.Write("sub" + LineSeparator + "- index.md" + LineSeparator + "dir/rev.md", "---\ntype: Metric\n---\n\nbody\n");
        tmp.Write("top.md", "---\ntype: Metric\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = tools.RegenerateIndexes();

        Assert.Contains("Regenerated 2 index file(s):", result, StringComparison.Ordinal);
        Assert.Equal(2, result.Split(EveryLineTerminator).Count(l => l.StartsWith("- ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Final review, I-1, through <c>okf_regenerate_indexes</c>: a root <c>index.md</c> whose first
    /// line is <c>---</c> followed by a blank opens no frontmatter, and is skipped as an unreadable
    /// root is (the tool runs the generator's silent-skip mode): the other indexes are written,
    /// the root keeps its bytes, <c>okf_version</c> included.
    /// </summary>
    [Fact]
    public async Task RegenerateIndexesAsync_leaves_a_root_index_whose_first_line_only_looks_like_a_fence_as_it_is()
    {
        using var tmp = new TempDir();
        const string Root = "--- \nokf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var rootPath = tmp.Write("index.md", Root);
        tmp.Write("a/x.md", "---\ntype: Note\ntitle: X\ndescription: x.\n---\n\nbody\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = await tools.RegenerateIndexesAsync();

        Assert.Contains("Regenerated 1 index file(s):", result, StringComparison.Ordinal);
        Assert.Contains("a/index.md", result, StringComparison.Ordinal);
        Assert.Equal(Root, File.ReadAllText(rootPath));
    }

    [Fact]
    public void RegenerateIndexes_invalidates_cache()
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        _ = tools.GetBundle();

        tools.RegenerateIndexes();

        // index.md files are not themselves concepts, so the count is
        // unaffected -- this asserts the call succeeds and a subsequent
        // GetBundle() still reflects a clean reload.
        Assert.Equal(4, tools.GetBundle().Count);
    }

    /// <summary>
    /// The PR #108 defect reached through a third tool. <c>okf_write_concept</c>
    /// is a pure delegate onto <c>BundleConceptWriter.WriteConcept</c>, whose
    /// invalid-id refusal is <c>ValidateConceptTarget</c>'s
    /// <c>DebugQuote</c>-quoted sentence — the SAME message
    /// <c>okf_verify</c> and the <c>okf verify</c> CLI verb render.
    /// <c>DebugQuote</c> escaped every Cc control but not U+2028/U+2029, which
    /// are Zl/Zp, so a soft separator in the id forged a second line in a
    /// refusal that wrote nothing. Fixed in <c>DebugQuote</c> itself rather
    /// than folded at each of the three renderers, which is why the assertion
    /// here is on the ESCAPE and not on a fold.
    ///
    /// <para>Nothing is written either way: the id never resolves to a path.</para>
    /// </summary>
    [Theory]
    [InlineData(0x2028, "2028")]
    [InlineData(0x2029, "2029")]
    public void WriteConcept_escapes_a_soft_line_separator_in_an_invalid_id(int separator, string hex)
    {
        using var tmp = new TempDir();
        var tools = NewToolsOverFixtureCopy(tmp);
        var forged = "tables/x" + (char)separator + "Written tables/payroll (created).";

        var result = tools.WriteConcept(forged, ValidFrontmatter, "body\n");

        Assert.Equal(
            "Error: invalid concept id \"tables/x\\u{" + hex + "}Written tables/payroll (created).\". "
            + "Concept ids are '/'-separated bundle key segments without leading dots or line-unsafe characters.",
            result);
        Assert.DoesNotContain(
            result.Split(EveryLineTerminator),
            line => line.TrimStart().StartsWith("Written ", StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>RunTool</c> is the catch-all every bundle-loading tool returns
    /// through, and it rendered the exception's message raw. That message is
    /// not library boilerplate: <c>BundleLoadException</c> interpolates the
    /// bundle ROOT into <c>bundle root is not a directory: {root}</c>, and a
    /// directory name may carry U+2028 on NTFS and POSIX alike with no
    /// privilege needed — so the one-line <c>Error:</c> report became two.
    ///
    /// <para>Reached by deleting the root after construction: the constructor
    /// requires it to exist and the tool reloads lazily, which is a real
    /// situation and not only a contrived one.</para>
    /// </summary>
    /// <summary>
    /// The forged payload is a plain <c>FORGED…</c> marker rather than a
    /// convincing <c>- displayable: yes</c> or <c>Written …</c> line, because
    /// this one has to survive being a real DIRECTORY NAME: Windows forbids
    /// <c>:</c> outright and treats <c>/</c> as a separator, so a lifelike
    /// payload either fails to create or silently becomes two nested
    /// directories. U+2028 itself is legal in a name on NTFS and POSIX alike,
    /// which is the property that matters. The load-bearing assertion is
    /// <see cref="Assert.Single{T}(System.Collections.Generic.IEnumerable{T})"/>
    /// over the split: the whole result is ONE line, whatever the attacker
    /// would have put on the second.
    /// </summary>
    private const string ForgedNameMarker = "FORGED-second-line";

    [Fact]
    public void A_bundle_load_failure_cannot_forge_a_line_through_the_catch_all()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "b" + LineSeparator + ForgedNameMarker);
        Directory.CreateDirectory(root);
        var tools = new OkfBundleTools(root);
        Directory.Delete(root);

        var result = tools.Search("anything");

        Assert.StartsWith("Error: ", result, StringComparison.Ordinal);
        Assert.DoesNotContain(
            result.Split(EveryLineTerminator),
            line => line.TrimStart().StartsWith(ForgedNameMarker, StringComparison.Ordinal));
        Assert.Single(result.Split(EveryLineTerminator));
    }

    /// <summary>
    /// <c>RunComputationAsync</c> does not go through <c>RunTool</c> — it is
    /// async and owns its own cancellation arms — so it carries a SECOND copy
    /// of that catch-all, which needed the same fold. <c>GetBundle()</c> is
    /// called inside its <c>try</c>, so the same deleted-root route reaches it.
    /// </summary>
    [Fact]
    public async Task A_bundle_load_failure_cannot_forge_a_line_through_the_async_catch_all()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "b" + LineSeparator + ForgedNameMarker);
        Directory.CreateDirectory(root);
        var tools = new OkfBundleTools(
            root,
            new AttestationOrchestrator(new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime>())));
        Directory.Delete(root);

        var result = await tools.RunComputationAsync("c/rev", new Dictionary<string, object?>());

        Assert.StartsWith("Error: ", result, StringComparison.Ordinal);
        Assert.DoesNotContain(
            result.Split(EveryLineTerminator),
            line => line.TrimStart().StartsWith(ForgedNameMarker, StringComparison.Ordinal));
        Assert.Single(result.Split(EveryLineTerminator));
    }
}
