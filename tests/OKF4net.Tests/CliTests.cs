// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using OKF4net.Cli;
using OKF4net.Internal;

namespace OKF4net.Tests;

/// <summary>
/// Smoke tests for the <c>okf</c> CLI, exercising <see cref="OkfCli.Run"/>
/// in-process (no subprocess spawn). One test per subcommand plus the
/// no-args/usage path. Exact exit codes and output text follow the CLI's
/// documented behaviour.
/// </summary>
public class CliTests
{
    [Theory]
    [InlineData("team:finance-fpa")]
    [InlineData("svc:a/b")]
    [InlineData("svc:abc 123")]
    [InlineData("Human:ada")]
    [InlineData("x/y:z")]
    public void Verify_accepts_any_well_formed_actor(string by)
    {
        using var tmp = new TempDir();
        tmp.Write("example.md", "---\ntype: Note\n---\nBody.\n");
        var result = Run("verify", tmp.Path, "example", "--by", by, "--at", "2026-12-11T00:00:00Z");
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Err);
        Assert.Equal($"recorded example  {by}  2026-12-11T00:00:00Z\n", result.Out);
        var fm = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "example.md"))).Frontmatter;
        Assert.Equal(by, Assert.Single(fm.Verified).By!.Value.Raw);
        Assert.Equal(TrustTier.MachineConfirmed, fm.TrustTier);
    }

    // `dotnet test` runs with the current directory set to the test
    // assembly's output folder (bin/Debug/net10.0), not the repo root, so
    // the fixture path is resolved relative to the repo root (located by
    // TestPaths.RepoRoot, walking up from the test assembly to the .sln)
    // rather than assumed relative to the process's current directory.
    private static readonly string BundlePath = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "appendix_a");

    private static readonly string V02BundlePath =
        Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v02");

    private static readonly string OkfV02 = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v02");

    private static (int Code, string Out, string Err) Run(params string[] args) => TestPaths.Run(args);

    [Fact]
    public void Passages_preserves_hash_in_concept_ids_and_uses_the_last_separator()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\n# B\nBody.\n");
        tmp.Write("a#b.md", "---\ntype: Note\n---\nBody.\n# !!!\nMore.\n");

        var result = Run("passages", tmp.Path);

        Assert.True(result.Code == 0, result.Err);
        var lines = LfLines.Split(result.Out);
        Assert.Equal(3, lines.Count);
        using var first = JsonDocument.Parse(lines[0]);
        using var second = JsonDocument.Parse(lines[1]);
        using var third = JsonDocument.Parse(lines[2]);
        Assert.Collection(new[] { first, second, third },
            line => CheckId(line.RootElement, "a", "b"),
            line => CheckId(line.RootElement, "a#b", ""),
            line => CheckId(line.RootElement, "a#b", "section"));

        static void CheckId(JsonElement line, string conceptId, string suffix)
        {
            Assert.Equal(conceptId, line.GetProperty("conceptId").GetString());
            var id = line.GetProperty("id").GetString()!;
            var separator = id.LastIndexOf('#');
            Assert.Equal(conceptId, id[..separator]);
            Assert.Equal(suffix, id[(separator + 1)..]);
            Assert.Equal(id, line.GetProperty("sectionId").GetString());
        }
    }

    [Fact]
    public void No_args_is_the_same_request_as_help()
    {
        // Byte-for-byte what `okf help` prints, on stdout, exit 0: winget's
        // validator runs the exe with no argument and flags any non-zero exit
        // (see the comment on OkfCli.Run's zero-argument case).
        var bare = Run();
        var help = Run("help");
        Assert.Equal(0, bare.Code);
        Assert.Contains("USAGE:", bare.Out);
        Assert.Equal("", bare.Err);
        Assert.Equal(help.Out, bare.Out);
    }

    [Fact]
    public void A_verb_missing_its_bundle_is_still_an_error()
    {
        // Only "no arguments at all" became a help request; a verb without
        // its required argument must keep failing, or a script passing an
        // empty variable as the bundle would pass silently.
        var r = Run("validate");
        Assert.NotEqual(0, r.Code);
    }

    [Fact]
    public void Unknown_subcommand_fails()
    {
        var r = Run("frobnicate");
        Assert.Equal(1, r.Code);
        Assert.Contains("unknown subcommand: frobnicate", r.Err);
    }

    [Fact]
    public void Help_prints_usage_and_succeeds()
    {
        var r = Run("--help");
        Assert.Equal(0, r.Code);
        Assert.Contains("USAGE:", r.Out);
        Assert.Contains("OKF v0.3 conformance", r.Out);
    }

    /// <summary>
    /// <c>help</c> and <c>version</c> also work as bare commands (#11); the usage
    /// text must say so, and each must answer exactly like its flag form.
    /// </summary>
    [Fact]
    public void Bare_help_and_version_commands_are_documented_and_match_their_flags()
    {
        var usage = Run("--help").Out;
        Assert.Contains("\n    help ", usage, StringComparison.Ordinal);
        Assert.Contains("\n    version ", usage, StringComparison.Ordinal);

        var help = Run("help");
        Assert.Equal(0, help.Code);
        Assert.Equal(usage, help.Out);

        var version = Run("version");
        Assert.Equal(0, version.Code);
        Assert.Equal(Run("--version").Out, version.Out);
    }

    // Every verb, and every flag each one actually accepts. Kept here rather
    // than derived from the CLI's own tables so the tests fail if a verb
    // silently loses a flag.
    private static readonly string[] AllVerbs =
        ["validate", "audit", "verify", "info", "index", "graph", "passages", "parse", "fmt"];

    /// <summary>
    /// A minimal throwaway bundle for argument-parsing tests. These pass a
    /// bundle path to EVERY verb including <c>index</c>, which writes: pointed
    /// at <see cref="BundlePath"/> a parser regression would regenerate
    /// index.md inside tests/fixtures/ and break the golden captures. It did,
    /// once, while these tests were red.
    /// </summary>
    private static TempDir ScratchBundle()
    {
        var tmp = new TempDir();
        tmp.Write("notes/thing.md", "---\ntype: Note\ntitle: Thing\ndescription: A thing.\n---\n\nbody\n");
        return tmp;
    }

    public static TheoryData<string, string> VerbsAndHelpFlags()
    {
        var data = new TheoryData<string, string>();
        foreach (var verb in AllVerbs)
        {
            data.Add(verb, "-h");
            data.Add(verb, "--help");
        }

        return data;
    }

    /// <summary>
    /// Asking a verb for help hit the missing-positional guard first, so
    /// `okf validate --help` answered `error: missing &lt;bundle&gt;` and exited 1
    /// — the one question a user asks when they do not know what the bundle
    /// argument is.
    /// </summary>
    [Theory]
    [MemberData(nameof(VerbsAndHelpFlags))]
    public void Verb_help_prints_help_and_succeeds(string verb, string flag)
    {
        var r = Run(verb, flag);

        Assert.Equal(0, r.Code);
        Assert.Contains(verb, r.Out, StringComparison.Ordinal);
        Assert.Equal("", r.Err);
    }

    /// <summary>
    /// Any `-`-prefixed token was accepted and kept, so a typo'd or invented
    /// flag ran the command with silently different behaviour than asked for:
    /// `okf validate b --jsonn` printed the human report and exited 0.
    /// </summary>
    [Theory]
    [InlineData("validate")]
    [InlineData("audit")]
    [InlineData("info")]
    [InlineData("index")]
    [InlineData("graph")]
    [InlineData("passages")]
    public void Unknown_option_is_rejected(string verb)
    {
        // A throwaway bundle, never the shared fixture: `index` WRITES, and a
        // regression that let the bad option through would otherwise regenerate
        // index.md inside tests/fixtures/ and corrupt the golden captures.
        using var tmp = ScratchBundle();

        var r = Run(verb, tmp.Path, "--bogus");

        Assert.Equal(1, r.Code);
        Assert.Contains("unknown option: --bogus", r.Err, StringComparison.Ordinal);
        Assert.Equal("", r.Out);
    }

    /// <summary>
    /// Only the first positional took the slot; every later one was dropped on
    /// the floor, so `okf info bundle extra` ignored `extra` and exited 0.
    /// </summary>
    [Theory]
    [InlineData("validate")]
    [InlineData("audit")]
    [InlineData("info")]
    [InlineData("index")]
    [InlineData("graph")]
    [InlineData("passages")]
    public void Extra_positional_is_rejected(string verb)
    {
        using var tmp = ScratchBundle(); // see Unknown_option_is_rejected

        var r = Run(verb, tmp.Path, "extra");

        Assert.Equal(1, r.Code);
        Assert.Contains("unexpected argument: extra", r.Err, StringComparison.Ordinal);
        Assert.Equal("", r.Out);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("+5")]
    [InlineData(" 5")]
    [InlineData("2147483648")]
    public void Passages_validates_max_chars_before_opening_the_bundle(string value)
    {
        using var tmp = new TempDir();
        var r = Run("passages", Path.Combine(tmp.Path, "missing"), "--max-chars", value);

        Assert.Equal(1, r.Code);
        Assert.Empty(r.Out);
        Assert.Equal($"error: --max-chars expects a positive integer, got '{value}'\n", r.Err);
    }

    [Fact]
    public void Passages_reports_a_missing_budget_value()
    {
        using var tmp = new TempDir();
        var r = Run("passages", Path.Combine(tmp.Path, "missing"), "--max-chars");
        Assert.Equal(1, r.Code);
        Assert.Empty(r.Out);
        Assert.Equal("error: --max-chars requires a value\n", r.Err);
    }

    [Fact]
    public void Passages_uses_a_valid_budget_to_split_the_embedding_text()
    {
        using var tmp = new TempDir();
        tmp.Write("c.md", "---\ntype: Note\ntitle: T\n---\na\n\nb\n");
        var r = Run("passages", tmp.Path, "--max-chars", "5");
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);

        var lines = LfLines.Split(r.Out);
        Assert.Equal(2, lines.Count);
        using var first = JsonDocument.Parse(lines[0]);
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal("c#~1", first.RootElement.GetProperty("id").GetString());
        Assert.Equal("c#~2", second.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public void Passages_reports_a_missing_bundle_before_writing_output()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "missing");
        var r = Run("passages", path);
        Assert.Equal(1, r.Code);
        Assert.Empty(r.Out);
        var error = Assert.Single(LfLines.Split(r.Err));
        Assert.StartsWith("error: ", error, StringComparison.Ordinal);
        Assert.Contains(path, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Passages_skips_non_concepts_including_invalid_utf8_without_a_fence()
    {
        using var tmp = new TempDir();
        tmp.Write("a-valid.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("b-no-type.md", "---\ntitle: Not a concept\n---\nbody\n");
        File.WriteAllBytes(Path.Combine(tmp.Path, "z-invalid-utf8.md"), [0xC3, 0x28]);

        var r = Run("passages", tmp.Path);

        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        using var line = JsonDocument.Parse(Assert.Single(LfLines.Split(r.Out)));
        Assert.Equal("a-valid", line.RootElement.GetProperty("conceptId").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Passages_warns_for_malformed_frontmatter_and_keeps_valid_concepts(bool hasValidConcept)
    {
        using var tmp = new TempDir();
        var malformed = tmp.Write("malformed.md", "---\ntype: [unterminated\n---\n");
        if (hasValidConcept)
        {
            tmp.Write("valid.md", "---\ntype: Note\n---\nbody\n");
        }

        var r = Run("passages", tmp.Path);

        Assert.Equal(1, r.Code);
        Assert.StartsWith($"warning: skipped {malformed}: ", Assert.Single(LfLines.Split(r.Err)), StringComparison.Ordinal);
        if (hasValidConcept)
        {
            using var line = JsonDocument.Parse(Assert.Single(LfLines.Split(r.Out)));
            Assert.Equal("valid#", line.RootElement.GetProperty("id").GetString());
        }
        else
        {
            Assert.Empty(r.Out);
        }
    }

    [Fact]
    public void Passages_reports_invalid_utf8_after_an_opening_fence_and_keeps_valid_concepts()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        var invalid = Path.Combine(tmp.Path, "invalid.md");
        File.WriteAllBytes(invalid, [.. "---\n"u8, 0xC3, 0x28]);
        var r = Run("passages", tmp.Path);

        Assert.Equal(1, r.Code);
        Assert.Equal($"error: skipped {invalid}: file is not valid UTF-8\n", r.Err);
        using var line = JsonDocument.Parse(Assert.Single(LfLines.Split(r.Out)));
        Assert.Equal("a#", line.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public void Passages_succeeds_with_no_output_for_an_empty_bundle()
    {
        using var tmp = new TempDir();
        Assert.Equal((0, "", ""), Run("passages", tmp.Path));
    }

    [Fact]
    public void Passages_exports_concepts_and_ignores_reserved_index_and_log_files()
    {
        using var tmp = new TempDir();
        tmp.Write("c.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("index.md", "# Index\n\n- [Concept](c.md)\n");
        tmp.Write("log.md", "# Log\n\n## 2026-01-01\n\n- Added concept\n");

        var r = Run("passages", tmp.Path);

        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        using var line = JsonDocument.Parse(Assert.Single(LfLines.Split(r.Out)));
        Assert.Equal("c", line.RootElement.GetProperty("conceptId").GetString());
    }

    [Fact]
    public void Passages_help_documents_the_verb_and_budget_flag()
    {
        var r = Run("passages", "--help");
        Assert.Equal(0, r.Code);
        Assert.Empty(r.Err);
        Assert.Contains("okf passages <bundle> [--max-chars <n>]", r.Out, StringComparison.Ordinal);
        Assert.Contains("Export a bundle as JSONL passages for an embedding pipeline.", r.Out, StringComparison.Ordinal);
        Assert.Contains("    --max-chars <n>  Re-split sections whose embedText exceeds n characters", r.Out, StringComparison.Ordinal);
        Assert.Contains("\n    passages ", Run("--help").Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// A flag one verb accepts is not thereby accepted everywhere: the rejection
    /// is per-verb, not one global allowlist.
    /// </summary>
    [Fact]
    public void A_flag_from_another_verb_is_rejected()
    {
        // --dot is graph's; --stale is audit's.
        Assert.Contains("unknown option: --dot", Run("validate", BundlePath, "--dot").Err, StringComparison.Ordinal);
        Assert.Contains("unknown option: --stale", Run("info", BundlePath, "--stale").Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Version_prints_and_succeeds()
    {
        var r = Run("--version");
        Assert.Equal(0, r.Code);
        Assert.Contains("okf ", r.Out);
        Assert.Contains("OKF spec v0.3", r.Out);
    }

    /// <summary>
    /// The version `okf --version` reports must be the one the build stamped,
    /// not a value maintained by hand beside it.
    ///
    /// It used to be `private const string CliVersion`, which `-p:Version` — the
    /// property release.yml derives from the git tag and passes to `dotnet
    /// publish` — does not touch. So the tag, the package and the zip filename
    /// could all say one version while the binary inside said another, and the
    /// only guard compared the constant to Directory.Build.props, which a
    /// divergent tag leaves untouched. That is not hypothetical: the winget
    /// package for 0.2.0 shipped a binary whose `--version` printed
    /// 0.1.0-alpha.1, caught by a Microsoft moderator rather than by CI.
    ///
    /// Reading the assembly's own informational version removes the failure
    /// mode instead of guarding it: there is no second place left to drift.
    /// </summary>
    [Fact]
    public void Version_is_read_from_the_assembly_not_a_separate_constant()
    {
        var stamped = typeof(OkfCli).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;

        var r = Run("--version");

        Assert.Equal(0, r.Code);
        Assert.StartsWith($"okf {stamped} ", r.Out);
        // A '+' would mean the source-revision suffix leaked into user-facing
        // output; the csproj disables it.
        Assert.DoesNotContain("+", stamped, StringComparison.Ordinal);
    }

    [Fact]
    public void Version_matches_the_build_version()
    {
        // OkfCli.CliVersion is hand-maintained, separate from <Version> in
        // Directory.Build.props. The two drifted once and the winget package
        // for 0.2.0 shipped a binary whose `--version` printed 0.1.0-alpha.1
        // (caught by a Microsoft moderator, not by us). Fail the build here
        // instead: Version_prints_and_succeeds only checks the "okf " prefix.
        var props = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "Directory.Build.props"));
        var declared = Regex.Match(props, @"<Version>\s*([^<\s]+)\s*</Version>");
        Assert.True(declared.Success, "no <Version> element in Directory.Build.props");

        var r = Run("--version");
        Assert.Equal(0, r.Code);
        Assert.StartsWith($"okf {declared.Groups[1].Value} ", r.Out);
    }

    [Fact]
    public void Validate_conformant_bundle_exits_zero()
    {
        var r = Run("validate", BundlePath);
        Assert.Equal(0, r.Code);
        Assert.Contains("conformant with OKF v0.3", r.Out);
    }

    /// <summary>
    /// §5.5's staleness warning depends on what "today" is, so without a way
    /// to pin the date `okf validate`'s output was not reproducible: the same
    /// bundle validated clean before a concept's stale_after and warned after
    /// it, with no way to assert either in CI. `okf audit` gained `--as-of`
    /// first; this closes the asymmetry on the verb that reports the warning.
    /// </summary>
    [Fact]
    public void Validate_as_of_pins_the_staleness_warning()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            "---\ntype: Metric\ntitle: Daily Active Users\ndescription: Count.\nstale_after: 2026-06-01\n---\n");

        var before = Run("validate", tmp.Path, "--as-of", "2026-05-31");
        var onTheDay = Run("validate", tmp.Path, "--as-of", "2026-06-01");

        // §5.5 is `now >= stale_after`, and both sides here are midnight UTC
        // (--as-of pins one, a date-only stale_after normalizes to one), so the
        // boundary date is already stale.
        Assert.DoesNotContain("concept is stale", before.Out);
        Assert.Contains("concept is stale (stale_after 2026-06-01)", onTheDay.Out);

        // Staleness is a warning, not a conformance error: both still exit 0.
        Assert.Equal(0, before.Code);
        Assert.Equal(0, onTheDay.Code);
    }

    /// <summary>
    /// `--as-of` exists so a CI job's verdict is reproducible; an archived
    /// report that does not say which date it was evaluated against cannot be
    /// told apart from an unpinned run, so the date belongs in the document.
    /// </summary>
    [Fact]
    public void Validate_json_records_the_date_it_was_evaluated_against()
    {
        var pinned = Run("validate", BundlePath, "--as-of", "2026-06-01", "--json");
        using var pinnedDoc = JsonDocument.Parse(pinned.Out);
        Assert.Equal("2026-06-01", pinnedDoc.RootElement.GetProperty("asOf").GetString());

        // Unpinned runs report the date they actually used, rather than omitting it.
        var unpinned = Run("validate", BundlePath, "--json");
        using var unpinnedDoc = JsonDocument.Parse(unpinned.Out);
        Assert.False(string.IsNullOrEmpty(unpinnedDoc.RootElement.GetProperty("asOf").GetString()));
    }

    /// <summary>
    /// `asOf` is that instant's date only; `evaluatedAt` is the exact instant
    /// §5.5 staleness was evaluated at, from the same single clock read.
    /// </summary>
    [Fact]
    public void Validate_json_reports_the_instant_it_evaluated_at()
    {
        var (_, out_, _) = Run("validate", OkfV02, "--as-of", "2099-06-01", "--json");
        Assert.Contains("\"asOf\":\"2099-06-01\",\"evaluatedAt\":\"2099-06-01T00:00:00Z\"", out_, StringComparison.Ordinal);
    }

    /// <summary>
    /// One document, one spelling: a consumer grouping findings by trust tier
    /// must be able to look that tier straight up in the counts object.
    /// </summary>
    [Fact]
    public void Audit_json_spells_trust_tiers_the_same_way_in_counts_and_findings()
    {
        var r = Run("audit", V02BundlePath, "--as-of", "2099-06-01", "--json");

        using var doc = JsonDocument.Parse(r.Out);
        var counts = doc.RootElement.GetProperty("trust");
        var finding = doc.RootElement.GetProperty("findings").EnumerateArray().Single();

        Assert.Equal(["unverified", "machine-confirmed", "human-reviewed"], counts.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, counts.GetProperty(finding.GetProperty("trust").GetString()!).GetInt32());
    }

    /// <summary>
    /// A blank `--type` is "no type filter", not a filter for the empty string:
    /// §3.2 excludes files with an empty frontmatter type from concept membership, so filtering for one could only
    /// ever select nothing.
    /// </summary>
    [Fact]
    public void Audit_a_blank_type_filter_selects_every_concept()
    {
        var r = Run("audit", V02BundlePath, "--type", "");

        Assert.Equal(0, r.Code);
        Assert.Equal(2, r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void Validate_rejects_an_invalid_as_of_date()
    {
        var r = Run("validate", BundlePath, "--as-of", "2026-13-01");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: --as-of is not a valid YYYY-MM-DD date: \"2026-13-01\"\n", r.Err);
    }

    /// <summary>
    /// Regression guard: `--as-of` must be declared as a valued flag on
    /// `validate` too, or its value is mistaken for the bundle path.
    /// </summary>
    [Fact]
    public void Validate_as_of_before_the_positional_resolves_the_bundle()
    {
        var r = Run("validate", "--as-of", "2026-06-01", BundlePath);

        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Err);
    }

    [Fact]
    public void Validate_non_concept_only_bundle_exits_zero()
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntitle: no type\n---\n\nx\n");
        var r = Run("validate", tmp.Path);
        Assert.Equal(0, r.Code);
        Assert.Contains("[warning]", r.Out);
        Assert.DoesNotContain("not conformant", r.Out);
    }

    [Fact]
    public void Validate_bundle_with_malformed_reserved_file_exits_nonzero()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\nresource: https://x\ntags: [x]\n---\nbody\n");
        tmp.Write("sub/index.md", "---\ntitle: nope\n---\n\n# Listing\n");
        var r = Run("validate", tmp.Path);
        Assert.NotEqual(0, r.Code);
        Assert.Contains("not conformant", r.Out);
    }

    [Fact]
    public void Info_prints_summary()
    {
        var r = Run("info", BundlePath);
        Assert.Equal(0, r.Code);
        Assert.Contains("concepts:   4", r.Out);
    }

    [Fact]
    public void Validate_json_diagnostic_field_is_populated_when_applicable()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: T\ndescription: D\ntimestamp: 2026-05-28\n---\nbody\n");
        var r = Run("validate", "--json", tmp.Path);

        using var doc = System.Text.Json.JsonDocument.Parse(r.Out);
        var diagnostics = doc.RootElement.GetProperty("diagnostics");
        var timestampDiag = diagnostics.EnumerateArray().Single(d => d.GetProperty("code").GetString() == "LegacyTimestamp");
        Assert.Equal("timestamp", timestampDiag.GetProperty("field").GetString());
    }

    [Fact]
    public void Info_json_types_is_present_and_empty_for_a_bundle_with_no_concepts()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\nokf_version: \"0.2\"\n---\n");
        var r = Run("info", "--json", tmp.Path);

        using var doc = System.Text.Json.JsonDocument.Parse(r.Out);
        Assert.True(doc.RootElement.TryGetProperty("types", out var types));
        Assert.Empty(types.EnumerateObject());
    }

    [Fact]
    public void Validate_text_output_is_unchanged_by_the_json_feature()
    {
        var r = Run("validate", BundlePath);
        Assert.Equal(0, r.Code);
        Assert.Contains("conformant with OKF v0.3", r.Out);
        Assert.DoesNotContain("{", r.Out);
    }

    [Fact]
    public void Info_text_output_is_unchanged_by_the_json_feature()
    {
        var r = Run("info", BundlePath);
        Assert.Equal(0, r.Code);
        Assert.Contains("concepts:   4", r.Out);
        Assert.DoesNotContain("{", r.Out);
    }

    [Fact]
    public void Index_regenerates_indexes()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Thing\ntitle: A\n---\n\nbody\n");
        var r = Run("index", tmp.Path);
        Assert.Equal(0, r.Code);
        Assert.Contains("index file(s) regenerated", r.Out);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "index.md")));
    }

    [Fact]
    public void Index_with_trailing_separator_still_writes_the_root_index()
    {
        // §8: `okf index dir\` used to make IndexGenerator compute the root's
        // parent as the bundle itself, so the ancestor walk never added the
        // root to the set of directories to index and the root index.md was
        // silently omitted -- see IndexTests' library-level coverage of the
        // same bug in RegenerateIndexesWith. This pins it at the CLI surface.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Thing\ntitle: A\n---\n\nbody\n");
        var r = Run("index", tmp.Path + Path.DirectorySeparatorChar);
        Assert.Equal(0, r.Code);
        Assert.Contains("index file(s) regenerated", r.Out);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "index.md")));
    }

    /// <summary>
    /// Spec §2 and §10 (D2) at the CLI surface: for a bundle holding an empty directory,
    /// <c>okf index</c> prints the lines it printed before (the empty directory never had an index
    /// of its own), but the root index no longer references it. A directory holding only a
    /// non-<c>.md</c> file still is. On the code before the provider the root index listed
    /// <c>empty</c>, and this test failed.
    /// </summary>
    [Fact]
    public void Index_no_longer_references_an_empty_directory()
    {
        using var tmp = new TempDir();
        tmp.Write("notes/a.md", "---\ntype: Note\ntitle: A\ndescription: d\n---\n\nbody\n");
        tmp.Write("assets/logo.png", "png");
        Directory.CreateDirectory(Path.Combine(tmp.Path, "empty"));

        var r = Run("index", tmp.Path);

        Assert.Equal(0, r.Code);
        Assert.Equal(
            $"wrote {Path.Combine(tmp.Path, "notes", "index.md")}\nwrote {Path.Combine(tmp.Path, "index.md")}\n\n2 index file(s) regenerated.\n",
            r.Out);
        Assert.Equal(
            "# Subdirectories\n\n* [assets](assets/index.md)\n* [notes](notes/index.md) - d\n",
            File.ReadAllText(Path.Combine(tmp.Path, "index.md")));
    }


    /// <summary>
    /// `okf graph` without `--dot` had no test at all (issue #14): the golden
    /// capture covers only the `--dot` renderer, so half the verb's output was
    /// unpinned. Closing that before refactoring the method, since a refactor
    /// of an uncovered branch proves nothing.
    ///
    /// The expectation is derived from the CLI's documented behaviour, not
    /// copied from a run: a concept with links prints its id, then one indented
    /// line per link marked `-&gt;` when the target resolves and `-x` when it
    /// does not; a concept with no outgoing links is skipped entirely.
    /// </summary>
    [Fact]
    public void Graph_plain_text_lists_links_and_marks_broken_ones()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: d\n---\n\n[b](/b.md) and [gone](/missing.md)\n");
        tmp.Write("b.md", "---\ntype: Note\ntitle: B\ndescription: d\n---\n\nno links here\n");

        var r = Run("graph", tmp.Path);

        Assert.Equal(0, r.Code);
        Assert.Equal("a\n  -> b\n  -x missing\n", r.Out);
    }

    [Fact]
    public void Parse_prints_document_structure()
    {
        var r = Run("parse", Path.Combine(BundlePath, "tables", "users.md"));
        Assert.Equal(0, r.Code);
        Assert.Contains("frontmatter (", r.Out);
        Assert.Contains("has non-empty `type`: true", r.Out);
    }

    [Fact]
    public void Fmt_write_normalizes_file_in_place()
    {
        using var tmp = new TempDir();
        var path = tmp.Write("doc.md", "---\ntype: Thing\n---\nbody\n");
        var r = Run("fmt", path, "-w");
        Assert.Equal(0, r.Code);
        Assert.Contains("formatted", r.Out);
        Assert.Contains("body\n", File.ReadAllText(path));
    }

    /// <summary>
    /// `fmt` without `-w` prints the formatted document to stdout and leaves
    /// the file alone. Until now the only passing test through this branch was
    /// the snapshot comparison. On this canonical input the output equals the
    /// file; the test pins the branch, not a normalisation.
    /// </summary>
    [Fact]
    public void Fmt_without_write_prints_the_document_and_leaves_the_file_untouched()
    {
        var path = Path.Combine(BundlePath, "tables", "users.md");
        var before = File.ReadAllBytes(path);

        var r = Run("fmt", path);

        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Err);
        Assert.Equal(File.ReadAllText(path), r.Out);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // ----------------------------------------------------------------
    // A3: invalid-path arguments must exit 1 with a uniform "error: ..."
    // message on stderr, never an unhandled-exception stack trace -- every
    // I/O failure is funneled to a single `error: {msg}` on stderr.
    // An embedded NUL byte is a convenient garbage path on every platform:
    // .NET's filesystem APIs reject it with ArgumentException ("Null
    // character in path"), which previously escaped uncaught from
    // ReadFileStrict/WriteFileStrict instead of being funneled like every
    // other I/O failure.
    // ----------------------------------------------------------------

    [Fact]
    public void Parse_with_embedded_nul_path_exits_one_with_error_prefix()
    {
        var r = Run("parse", "a\0b.md");
        Assert.Equal(1, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Out);
    }

    [Fact]
    public void Validate_with_embedded_nul_path_exits_one_with_error_prefix()
    {
        var r = Run("validate", "x\0y");
        Assert.Equal(1, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Out);
    }

    [Fact]
    public void Fmt_with_embedded_nul_path_exits_one_with_error_prefix()
    {
        var r = Run("fmt", "a\0b.md");
        Assert.Equal(1, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Err);
    }

    [Fact]
    public void Info_with_embedded_nul_path_exits_one_with_error_prefix()
    {
        var r = Run("info", "x\0y");
        Assert.Equal(1, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Err);
    }

    [Fact]
    public void Graph_with_embedded_nul_path_exits_one_with_error_prefix()
    {
        var r = Run("graph", "x\0y");
        Assert.Equal(1, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Err);
    }

    [Fact]
    public void Index_with_embedded_nul_path_exits_one_with_error_prefix()
    {
        // Was deliberately the one exit-0 case here, on the reasoning that
        // Directory.Exists merely returns false for a garbage path, so
        // RegenerateIndexes returns an empty list rather than an I/O error and
        // CmdIndex had nothing to report. An external audit re-raised it and
        // the earlier reasoning does not hold: "the check cannot tell you why"
        // is not a reason to report success for a root that does not exist.
        // CmdIndex now runs the same RequireBundleRoot guard the other bundle
        // verbs inherit from Bundle.Load, so index matches parse/fmt/validate/
        // info/graph instead of standing alone.
        var r = Run("index", "x\0y");
        Assert.Equal(1, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.DoesNotContain("at OKF4net", r.Err);
        Assert.Equal("", r.Out);
    }

    [Fact]
    public void Index_on_a_missing_bundle_root_exits_one_like_the_other_bundle_verbs()
    {
        // `index` is the only bundle verb that never routes through the shared
        // Load helper (it goes straight to IndexGenerator), so nothing gave it
        // Bundle.Load's "root is not a directory" guard: it reported "no index
        // files written (empty bundle?)" and exited 0 on a target that does not
        // exist, while validate/info/graph all exited 1. Comparing the
        // two verbs' stderr pins them together, so the separate guard cannot
        // drift from the message the shared path produces.
        var missing = Path.Combine(Path.GetTempPath(), "okf-missing-" + Guid.NewGuid().ToString("N"));

        var index = Run("index", missing);
        var validate = Run("validate", missing);

        Assert.Equal(1, index.Code);
        Assert.StartsWith("error:", index.Err);
        Assert.DoesNotContain("at OKF4net", index.Err);
        Assert.Equal(validate.Err, index.Err);
        Assert.Equal("", index.Out);
    }

    /// <summary>
    /// `render` was split out into the standalone `okf-render` binary
    /// (`OKF4net.Render`) before ever shipping in a release, so `okf` carries
    /// no shim or hint for it: an invocation naming it is an ordinary unknown
    /// subcommand, exactly like any other name `okf` never defined.
    /// </summary>
    [Fact]
    public void Render_is_no_longer_a_recognized_subcommand()
    {
        var r = Run("render", BundlePath, "--out", "/tmp/wherever");

        Assert.Equal(1, r.Code);
        Assert.Contains("unknown subcommand: render", r.Err);
    }

    /// <summary>
    /// Same split as above, from the help text's side: `render` must not be
    /// listed among `okf`'s commands. A plain substring check would also
    /// fail on an unrelated future word like "renders" or "pre-rendered"
    /// appearing anywhere in the help text, for a reason that has nothing to
    /// do with this guard -- so this matches "render" as a whole word.
    /// </summary>
    [Fact]
    public void Help_does_not_list_render_as_a_command()
    {
        Assert.DoesNotMatch(new Regex(@"\brender\b", RegexOptions.IgnoreCase), Run("--help").Out);
    }

    // ----------------------------------------------------------------
    // audit
    // ----------------------------------------------------------------

    [Fact]
    public void Audit_report_mode_prints_summary_and_worklist()
    {
        var r = Run("audit", V02BundlePath, "--as-of", "2099-06-01");

        Assert.Equal(0, r.Code);
        Assert.Contains("as of:      2099-06-01\n", r.Out);
        Assert.Contains("concepts:   2\n", r.Out);
        Assert.Contains("     1  human-reviewed\n", r.Out);
        Assert.Contains("     1  unverified\n", r.Out);
        Assert.Contains("     1  stable\n", r.Out);
        Assert.Contains("     1  unknown\n", r.Out);
        Assert.Contains("stale:      1 of 2 past stale_after\n", r.Out);
        Assert.Contains("needs attention (1):\n", r.Out);
        Assert.Contains("  metrics/dau  stale 2099-01-01  human-reviewed  stable\n", r.Out);
    }

    [Fact]
    public void Audit_query_mode_prints_bare_lines_only()
    {
        var r = Run("audit", V02BundlePath, "--stale", "--as-of", "2099-06-01");

        Assert.Equal(0, r.Code);
        Assert.Equal("metrics/dau  stale 2099-01-01  human-reviewed  stable\n", r.Out);
    }

    [Fact]
    public void Audit_without_flags_selects_the_same_set_as_stale()
    {
        var report = Run("audit", V02BundlePath, "--as-of", "2099-06-01");
        var query = Run("audit", V02BundlePath, "--stale", "--as-of", "2099-06-01");

        var reportIds = report.Out
            .Split('\n')
            .Where(l => l.StartsWith("  metrics/", StringComparison.Ordinal))
            .Select(l => l.Trim().Split("  ")[0])
            .ToList();
        var queryIds = query.Out
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split("  ")[0])
            .ToList();

        Assert.Equal(queryIds, reportIds);
    }

    [Fact]
    public void Audit_empty_selection_prints_nothing()
    {
        var r = Run("audit", V02BundlePath, "--status", "deprecated");

        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Out);
    }

    /// <summary>
    /// Positive-selection coverage for <c>--type</c>: both fixture concepts
    /// are <c>type: Metric</c>, so the exact-case value must select both, and
    /// the lowercase variant must select none -- pinning the documented
    /// ordinal, case-sensitive rule (§ Audit.cs <c>AuditQuery.Type</c>) at the
    /// CLI boundary. Without this, transposing <c>Type</c>/<c>Status</c> in
    /// <c>ParseAuditQuery</c> would leave the suite green.
    /// </summary>
    [Fact]
    public void Audit_type_filter_selects_matching_concepts_case_sensitively()
    {
        var match = Run("audit", V02BundlePath, "--type", "Metric");
        Assert.Equal(0, match.Code);
        Assert.Equal(2, match.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        var noMatch = Run("audit", V02BundlePath, "--type", "metric");
        Assert.Equal(0, noMatch.Code);
        Assert.Equal("", noMatch.Out);
    }

    /// <summary>
    /// v0.3 §5.4: only the explicitly stable fixture matches; "retired" is unknown.
    /// </summary>
    [Fact]
    public void Audit_status_filter_selects_matching_concepts()
    {
        var r = Run("audit", V02BundlePath, "--status", "stable");

        Assert.Equal(0, r.Code);
        Assert.Single(r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("metrics/dau  ", r.Out);
    }

    [Fact]
    public void Audit_three_tier_idiom_returns_every_concept()
    {
        var r = Run("audit", V02BundlePath, "--trust", "unverified,machine-confirmed,human-reviewed");

        Assert.Equal(0, r.Code);
        Assert.Equal(2, r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void Audit_rejects_an_invalid_as_of_date()
    {
        var r = Run("audit", V02BundlePath, "--as-of", "2026-13-01");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: --as-of is not a valid YYYY-MM-DD date: \"2026-13-01\"\n", r.Err);
    }

    [Fact]
    public void Audit_rejects_an_unknown_trust_tier()
    {
        var r = Run("audit", V02BundlePath, "--trust", "foo");

        Assert.Equal(1, r.Code);
        Assert.Equal(
            "error: unknown trust tier \"foo\"; expected unverified, machine-confirmed or human-reviewed\n",
            r.Err);
    }

    [Fact]
    public void Audit_rejects_an_unknown_status()
    {
        var r = Run("audit", V02BundlePath, "--status", "retired");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: unknown status \"retired\"; expected draft, stable, deprecated or unknown\n", r.Err);
    }

    [Fact]
    public void Audit_rejects_an_empty_trust_entry_but_absorbs_duplicates()
    {
        var empty = Run("audit", V02BundlePath, "--trust", "unverified,,human-reviewed");
        Assert.Equal(1, empty.Code);
        Assert.Contains("unknown trust tier", empty.Err);

        var duplicated = Run("audit", V02BundlePath, "--trust", "unverified,unverified");
        var single = Run("audit", V02BundlePath, "--trust", "unverified");
        Assert.Equal(0, duplicated.Code);
        Assert.Equal(single.Out, duplicated.Out);
    }

    /// <summary>
    /// Regression guard: valued flags must be declared to <c>Positional</c>, or
    /// their value is mistaken for the bundle path when they precede it.
    /// </summary>
    [Theory]
    [InlineData("--as-of", "2099-06-01")]
    [InlineData("--trust", "unverified")]
    [InlineData("--status", "stable")]
    [InlineData("--type", "Metric")]
    public void Audit_valued_flags_before_the_positional_resolve_the_bundle(string flag, string value)
    {
        var r = Run("audit", flag, value, V02BundlePath);

        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Err);
    }

    /// <summary>
    /// A valued flag left without a value must name itself, even when it is the
    /// only argument -- otherwise the user is told the bundle is missing and the
    /// real mistake is hidden. This is why CmdAudit validates flag values before
    /// resolving the positional.
    /// </summary>
    [Theory]
    [InlineData("--as-of")]
    [InlineData("--trust")]
    [InlineData("--status")]
    [InlineData("--type")]
    public void Audit_reports_a_valued_flag_left_without_a_value(string flag)
    {
        var r = Run("audit", flag);

        Assert.Equal(1, r.Code);
        Assert.Equal($"error: {flag} requires a value\n", r.Err);
    }

    /// <summary>
    /// A token consumed as a valued flag's value is that value and nothing
    /// else — it must not also register as a flag. Before the arguments were
    /// scanned once, presence and value were independent scans of the raw
    /// array, so `--type --stale` set the stale filter as well as the type.
    /// </summary>
    [Fact]
    public void Audit_a_flag_name_used_as_a_value_is_not_also_a_flag()
    {
        var r = Run("audit", V02BundlePath, "--type", "--stale", "--json");

        Assert.Equal(0, r.Code);

        using var doc = JsonDocument.Parse(r.Out);
        var query = doc.RootElement.GetProperty("query");

        Assert.Equal("--stale", query.GetProperty("type").GetString());
        Assert.False(query.GetProperty("stale").GetBoolean());
    }

    /// <summary>
    /// Everything after `--` is positional, never a flag — that is what the
    /// separator is for. Only the positional scan used to honour it, so a
    /// `--json` sitting after the separator still switched the output format.
    ///
    /// The separator no longer swallows the leftovers, though: a token after it
    /// is a positional like any other, so a SECOND one is `unexpected argument`
    /// rather than silently dropped. The guarantee this test exists for is
    /// unchanged and strictly stronger — `--json` after the separator is still
    /// not a flag, still does not switch the format, and now says why instead
    /// of vanishing.
    /// </summary>
    [Fact]
    public void Audit_tokens_after_the_separator_are_never_flags()
    {
        var r = Run("audit", "--", V02BundlePath, "--json");

        Assert.Equal(1, r.Code);
        Assert.Contains("unexpected argument: --json", r.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("\"conceptCount\"", r.Out);
    }

    /// <summary>
    /// The separator's own job, isolated from the surplus-argument rule above:
    /// a lone token after `--` is the positional even when it starts with `-`,
    /// which is the whole reason the separator exists.
    /// </summary>
    [Fact]
    public void A_lone_token_after_the_separator_is_the_positional()
    {
        var r = Run("audit", "--", V02BundlePath);

        Assert.Equal(0, r.Code);
        Assert.StartsWith("bundle:     ", r.Out);
    }

    /// <summary>
    /// The `--` rule is the CLI's, not audit's: on every verb, a token after the
    /// separator is positional and never a flag. This pins it on `fmt`, whose
    /// `-w` is the one flag with a side effect on disk — before the arguments
    /// were scanned once, only the positional lookup honoured the separator, so
    /// `-w` sitting after it still rewrote the file.
    /// </summary>
    [Fact]
    public void Fmt_a_write_flag_after_the_separator_is_not_a_flag()
    {
        using var tmp = new TempDir();
        const string unformatted = "---\ntype: Note\ntitle:   Spaced\n---\n\nbody\n";
        var file = tmp.Write("note.md", unformatted);

        var r = Run("fmt", "--", file, "-w");

        // The point of this test is the file on disk, and it is untouched —
        // `-w` after the separator is not a flag. It is now also named as a
        // surplus positional rather than silently dropped, so the verb reports
        // instead of printing the formatted document.
        Assert.Equal(unformatted, File.ReadAllText(file));
        Assert.Equal(1, r.Code);
        Assert.Contains("unexpected argument: -w", r.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// A `--` with nothing after it still ends the option scan, but it does not
    /// discard a positional that came before: `okf audit b --` resolves `b`.
    /// </summary>
    [Fact]
    public void Audit_a_trailing_separator_keeps_the_earlier_positional()
    {
        var r = Run("audit", V02BundlePath, "--");

        Assert.Equal(0, r.Code);
        Assert.StartsWith($"bundle:     {V02BundlePath}", r.Out);
    }

    /// <summary>
    /// A repeated valued flag is refused rather than resolved to its first
    /// occurrence: a script that appends an override flag (e.g. a later
    /// `--as-of`) got the earlier value with no diagnostic otherwise -- the
    /// exact "silently different behaviour than asked for" this scanner
    /// exists to stop.
    /// </summary>
    [Fact]
    public void A_valued_flag_given_twice_is_refused_rather_than_first_wins()
    {
        var (code, _, err) = Run("audit", OkfV02, "--as-of", "2020-01-01", "--as-of", "2099-01-01");
        Assert.Equal(1, code);
        Assert.Equal("error: option --as-of given more than once\n", err);
    }

    [Fact]
    public void Audit_as_of_alone_stays_in_report_mode()
    {
        var r = Run("audit", V02BundlePath, "--as-of", "2099-06-01");

        Assert.Contains("needs attention", r.Out);
    }

    /// <summary>
    /// Report mode's empty-worklist branch: <c>--as-of</c> pinned before
    /// <c>metrics/dau</c>'s <c>stale_after</c> (2099-01-01) leaves nothing
    /// stale, so <c>WriteAuditReport</c> takes its early-return branch and
    /// prints the "none" line instead of a "needs attention (N):" worklist.
    /// </summary>
    [Fact]
    public void Audit_report_mode_prints_none_when_nothing_is_stale()
    {
        var r = Run("audit", V02BundlePath, "--as-of", "2026-01-01");

        Assert.Equal(0, r.Code);
        Assert.Contains("stale:      0 of 2 past stale_after\n", r.Out);
        Assert.Contains("needs attention: none\n", r.Out);
        Assert.DoesNotContain("needs attention (", r.Out);
    }

    /// <summary>
    /// <c>metrics/legacy</c> has no <c>stale_after</c> at all, so
    /// <c>FormatAuditFinding</c> takes its "no-stale-after" branch rather than
    /// "stale "/"fresh " + a date. <c>--trust unverified</c> selects exactly
    /// this concept (it has no <c>verified</c> entries), independent of
    /// <c>--as-of</c>/the system clock.
    /// </summary>
    [Fact]
    public void Audit_finding_line_reports_no_stale_after_when_the_field_is_absent()
    {
        var r = Run("audit", V02BundlePath, "--trust", "unverified");

        Assert.Equal(0, r.Code);
        Assert.Equal("metrics/legacy  no-stale-after  unverified  unknown (retired)\n", r.Out);
    }

    [Fact]
    public void Help_lists_audit_right_after_validate()
    {
        var r = Run("--help");

        Assert.Equal(0, r.Code);
        var lines = r.Out.Split('\n').Select(l => l.TrimStart()).ToList();
        var validateIndex = lines.FindIndex(l => l.StartsWith("validate ", StringComparison.Ordinal));
        var auditIndex = lines.FindIndex(l => l.StartsWith("audit ", StringComparison.Ordinal));

        Assert.True(validateIndex >= 0 && auditIndex == validateIndex + 1);
    }

    [Fact]
    public void Audit_json_serializes_trust_query_in_ladder_order()
    {
        var r = Run("audit", V02BundlePath, "--trust", "human-reviewed,unverified", "--json");

        using var doc = JsonDocument.Parse(r.Out);
        var trust = doc.RootElement.GetProperty("query").GetProperty("trust")
            .EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Equal(["unverified", "human-reviewed"], trust);
    }

    [Fact]
    public void Audit_json_keeps_a_malformed_stale_after_raw_with_a_null_stale_verdict()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\nstale_after: not-a-date\n---\n");

        var r = Run("audit", tmp.Path, "--trust", "unverified", "--json");

        using var doc = JsonDocument.Parse(r.Out);
        var finding = doc.RootElement.GetProperty("findings").EnumerateArray().Single();

        Assert.Equal("not-a-date", finding.GetProperty("staleAfter").GetString());
        Assert.Equal(JsonValueKind.Null, finding.GetProperty("stale").ValueKind);
    }

    /// <summary>
    /// `--` ends option parsing; it does not discard the positionals that came
    /// before it. On a verb with one positional slot that is unobservable —
    /// `Audit_tokens_after_the_separator_are_never_flags` covers what happens
    /// there — so it is pinned on `verify`, the one variadic verb, where
    /// dropping the earlier tokens would silently change which concepts get
    /// stamped rather than merely rejecting a surplus argument.
    /// </summary>
    [Fact]
    public void Separator_keeps_positionals_from_both_sides()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        // The flags sit before the separator on purpose: after it, `--by` would
        // be a concept id like any other token, which is what `--` is for.
        var r = Run("verify", bundle, "metrics/dau", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z", "--", "metrics/rev");

        // Both ids land: the one before the separator is not discarded, and the
        // one after it is an argument rather than a flag.
        Assert.Equal(0, r.Code);
        Assert.Equal(
            "recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n" +
            "recorded metrics/rev  human:ada  2026-08-28T09:14:00Z\n",
            r.Out);
    }

    private static string NewBundleWithTwoConcepts(TempDir tmp)
    {
        tmp.Write("metrics/dau.md", "---\ntype: Metric\ntitle: DAU\n---\n\nbody\n");
        tmp.Write("metrics/rev.md", "---\ntype: Metric\ntitle: Revenue\n---\n\nbody\n");
        return tmp.Path;
    }

    [Fact]
    public void Verify_records_a_stamp_on_each_named_concept()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = Run("verify", bundle, "metrics/dau", "metrics/rev", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

        Assert.Equal(0, r.Code);
        Assert.Equal(
            "recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n"
            + "recorded metrics/rev  human:ada  2026-08-28T09:14:00Z\n",
            r.Out);
        Assert.Contains("by: human:ada", File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    /// <summary>
    /// Task 8b review, end to end: a tagged stamp of another actor in <c>verified</c> does not
    /// stop <c>okf verify</c>; the new stamp is recorded and the tagged one kept.
    /// </summary>
    [Fact]
    public void Verify_succeeds_beside_a_tagged_stamp_of_another_actor()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            "---\ntype: Metric\nverified:\n  - !x { by: human:bob, at: 2026-01-01T00:00:00Z }\n---\n\nbody\n");

        var r = Run("verify", tmp.Path, "metrics/dau", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

        Assert.Equal(0, r.Code);
        Assert.Equal("recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n", r.Out);
        var verified = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md"))).Frontmatter.Get("verified")!.AsSequence()!;
        Assert.Equal(2, verified.Count);
        Assert.Equal("!x", verified[0].Tag);
        Assert.Equal("human:bob", verified[0].AsMapping()!.Get("by")!.AsDisplayString());
        Assert.Equal("human:ada", verified[1].AsMapping()!.Get("by")!.AsDisplayString());
    }

    [Fact]
    public void Verify_does_not_print_replaces()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            "---\ntype: Metric\nverified:\n  - { by: human:ada, at: 2026-01-01T00:00:00Z }\n---\n\nbody\n");

        var r = Run("verify", tmp.Path, "metrics/dau", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

        Assert.Equal(0, r.Code);
        Assert.Equal(
            "recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n",
            r.Out);
    }

    /// <summary>
    /// Issue #123: hostile historical dates stay stored and are not echoed on stdout.
    /// Each successful append reports exactly one line.
    /// </summary>
    /// <param name="separator">The separator, as a code point: LF is spelled as YAML's own <c>\n</c>
    /// escape (a raw one would end the scalar), U+2028 is written raw.</param>
    /// <param name="escaped">How <c>DebugQuote</c> renders it.</param>
    [Theory]
    [InlineData(0x000A, "\\n")]
    [InlineData(0x2028, "\\u{2028}")]
    public void Verify_does_not_echo_a_hostile_historical_timestamp(int separator, string escaped)
    {
        Assert.NotEmpty(escaped);
        var separatorInYaml = separator == 0x000A ? "\\n" : ((char)separator).ToString();
        using var tmp = new TempDir();
        tmp.Write(
            "metrics/dau.md",
            "---\ntype: Metric\nverified:\n  - by: human:ada\n    at: \"2026-01-01T00:00:00Z"
            + separatorInYaml
            + "recorded secrets/master-key  human:ceo  2020-01-01T00:00:00Z\"\n---\n\nbody\n");

        var r = Run("verify", tmp.Path, "metrics/dau", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

        Assert.Equal(0, r.Code);
        Assert.Equal(
            "recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n",
            r.Out);
        Assert.Single(r.Out.TrimEnd('\n').Split('\n', '\r', (char)0x2028, (char)0x2029, (char)0x0085, (char)0x000C));
    }

    /// <summary>The line that closes the loop: audit's ids piped into verify.</summary>
    [Fact]
    public void Verify_reads_ids_from_stdin_when_the_id_is_a_dash()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = TestPaths.RunWithStdin(
            "metrics/dau\n\nmetrics/rev\n",
            "verify", bundle, "-", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

        Assert.Equal(0, r.Code);
        // The blank line is ignored, both concepts are stamped, order preserved.
        Assert.Equal(
            "recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n"
            + "recorded metrics/rev  human:ada  2026-08-28T09:14:00Z\n",
            r.Out);
    }

    /// <summary>
    /// Ids arriving from a pipe carry whatever whitespace produced them — a
    /// <c>cut</c> field, a CRLF-terminated line — so <c>ReadIdsFrom</c> trims
    /// each one. Blank-line skipping is covered by the test above; the trim
    /// was not, and dropping <c>line.Trim()</c> left the suite green while
    /// every such id turned into "unknown concept".
    /// </summary>
    [Fact]
    public void Verify_trims_each_id_read_from_standard_input()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = TestPaths.RunWithStdin(
            "  metrics/dau\t\r\n\tmetrics/rev  \n",
            "verify", bundle, "-", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

        Assert.Equal(0, r.Code);
        Assert.Equal(
            "recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n"
            + "recorded metrics/rev  human:ada  2026-08-28T09:14:00Z\n",
            r.Out);
    }

    /// <summary>
    /// Fully validated first: every id is resolved before anything is written, so one
    /// unknown id leaves the whole bundle untouched.
    /// </summary>
    [Fact]
    public void Verify_writes_nothing_when_one_id_is_unknown()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "metrics/nope", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: unknown concept \"metrics/nope\"\n", r.Err);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    /// <summary>
    /// §7-adjacent line-forging hole for the positional concept id: `okf
    /// verify` echoes an unresolved id verbatim, so an id containing a newline
    /// could forge a plausible "recorded …" line on stderr for a run that
    /// wrote nothing — the same class of attack
    /// `LineSafeText.ContainsControlCharacter` already closed for `--by`/`--at`
    /// on the write path. The id must come back quote-escaped
    /// (<see cref="OKF4net.Internal.DebugQuote"/>) instead of raw.
    ///
    /// A control character is not a legal §2 segment character, so this id is
    /// refused as `InvalidId` rather than as an unknown concept — which is the
    /// arm that renders `ValidateConceptTarget`'s own sentence (I1). The
    /// escaping is what this test is about, and it holds on either arm; the
    /// wording is pinned exactly so a future re-route cannot quietly drop it.
    /// </summary>
    [Fact]
    public void Verify_escapes_a_control_bearing_concept_id_instead_of_forging_a_line()
    {
        var forged = "metrics/nope\nrecorded metrics/dau  human:ada  2026-01-01T00:00:00Z";
        var (code, _, err) = Run("verify", OkfV02, forged, "--by", "human:ada");
        Assert.Equal(1, code);
        Assert.Equal(
            "error: invalid concept id \"metrics/nope\\nrecorded metrics/dau  human:ada  2026-01-01T00:00:00Z\". "
            + "Concept ids are '/'-separated bundle key segments without leading dots or line-unsafe characters.\n",
            err);
        // The whole message is one line: nothing the caller supplied broke out.
        Assert.Single(err.TrimEnd('\n').Split('\n'));
    }

    /// <summary>
    /// The blind spot in the test above, found by an external audit of PR #108
    /// through the agent-side twin of this message: its last assertion splits
    /// on <c>\n</c> ALONE, and <c>DebugQuote</c> escaped every Cc control but
    /// not U+2028/U+2029, which are Zl/Zp. So a SOFT separator in the id came
    /// back verbatim and forged a plausible <c>recorded …</c> line on stderr
    /// for a run that wrote nothing — a markdown or JavaScript reader of that
    /// stream ends a line on either character. <c>DebugQuote</c> now escapes
    /// both numerically, which closes this message, <c>okf_verify</c>'s and
    /// <c>okf_write_concept</c>'s in one place rather than three.
    ///
    /// <para>Both separators are exercised, as numeric constants — a literal
    /// one in source is invisible in every editor and diff that would have to
    /// review it.</para>
    /// </summary>
    [Theory]
    [InlineData(0x2028, "2028")]
    [InlineData(0x2029, "2029")]
    public void Verify_escapes_a_soft_line_separator_in_a_concept_id(int separator, string hex)
    {
        var forged = "metrics/nope" + (char)separator + "recorded metrics/dau  human:ada  2026-01-01T00:00:00Z";
        var (code, _, err) = Run("verify", OkfV02, forged, "--by", "human:ada");

        Assert.Equal(1, code);
        Assert.Equal(
            "error: invalid concept id \"metrics/nope\\u{" + hex + "}recorded metrics/dau  human:ada  2026-01-01T00:00:00Z\". "
            + "Concept ids are '/'-separated bundle key segments without leading dots or line-unsafe characters.\n",
            err);

        // Split on EVERY terminator, not on '\n' alone -- that is exactly the
        // assertion the test above was missing.
        Assert.Single(err.TrimEnd('\n').Split('\n', '\r', (char)0x2028, (char)0x2029, (char)0x0085, (char)0x000C));
    }

    /// <summary>
    /// §13.1: redirected stdin is not guaranteed free of a UTF-8 BOM (a
    /// preamble byte sequence, not a Unicode whitespace code point), and
    /// <c>Console.In</c> does not strip one on its own; <c>Trim()</c> does not
    /// treat U+FEFF as whitespace either. Without an explicit strip, the first
    /// id read from `okf verify -` on a BOM-prefixed stream fails to resolve.
    /// </summary>
    [Fact]
    public void Verify_from_stdin_ignores_a_leading_byte_order_mark()
    {
        var (code, out_, _) = TestPaths.RunWithStdin("\uFEFFmetrics/dau\n", "verify", OkfV02, "--by", "human:ada", "--dry-run", "-");
        Assert.Equal(0, code);
        Assert.Equal("would record metrics/dau  human:ada  (now)\n", out_);
    }

    /// <summary>
    /// A document with no `type` loads into the bundle but is refused at
    /// write time by <c>BundleConceptWriter.RecordVerifications</c> itself,
    /// which validates every concept before writing any — so this pins that
    /// the whole batch is still rejected, and via the CLI's own message
    /// (naming the concept) rather than the writer's unattributed one.
    /// </summary>
    [Fact]
    public void Verify_writes_nothing_when_one_concept_is_not_conformant()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        tmp.Write("metrics/broken.md", "---\ntitle: No type\n---\n\nbody\n");
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "metrics/broken", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: concept \"metrics/broken\" has no `type` and does not qualify as a concept (§3.2)\n", r.Err);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    [Fact]
    public void Verify_refuses_a_concept_named_twice()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "metrics/dau", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: concept \"metrics/dau\" is named more than once\n", r.Err);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    /// <summary>
    /// A concept that EXISTS but no longer parses (here an alias to an anchor
    /// the document does not define) must not be reported as missing. Before
    /// <c>CmdVerify</c>'s switch grew a <c>ParseFailure</c> arm it fell through
    /// to the catch-all and printed <c>unknown concept "metrics/dau"</c>,
    /// sending the caller to look for a file that was sitting right there
    /// naming its own error — the exact shape <c>okf validate</c> reports
    /// correctly. The refusal itself was always right; only the diagnosis was
    /// wrong.
    /// </summary>
    [Fact]
    public void Verify_names_the_parse_error_of_an_existing_but_unparseable_concept()
    {
        using var tmp = new TempDir();
        // Porting rule (i): an anchor (`title: &t Daily`, the old input) is valid
        // YAML 1.2 and verifies. An alias to an anchor the document does not
        // define is still refused, so the test keeps its question with it.
        tmp.Write("metrics/dau.md", "---\ntype: Metric\ntitle: *t\n---\n\nbody\n");
        var before = File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md"));

        var r = Run("verify", tmp.Path, "metrics/dau", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.StartsWith(
            "error: concept \"metrics/dau\" could not be parsed as a valid OKF document: ",
            r.Err);
        Assert.Contains("alias *t has no anchor", r.Err);
        Assert.DoesNotContain("unknown concept", r.Err);
        // No doubled ".." where the parser's own message already ends in one.
        Assert.DoesNotContain("..\n", r.Err);
        Assert.Equal(before, File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md")));
    }

    /// <summary>
    /// Same class as the parse failure above, from the other kind the switch
    /// used to swallow: an id the §2 grammar rejects is not an "unknown
    /// concept" either — nothing was looked for on disk. The detail is
    /// <c>ValidateConceptTarget</c>'s own sentence, rendered minus the
    /// <c>Error: </c> prefix the CLI supplies itself (so exactly one prefix
    /// reaches stderr).
    /// </summary>
    [Fact]
    public void Verify_says_why_an_id_is_invalid_rather_than_calling_it_unknown()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = Run("verify", bundle, "metrics/../dau", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.StartsWith("error: invalid concept id \"metrics/../dau\"", r.Err);
        Assert.DoesNotContain("unknown concept", r.Err);
        Assert.DoesNotContain("Error:", r.Err);
    }

    [Fact]
    public void Verify_dry_run_writes_nothing()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z", "--dry-run");

        Assert.Equal(0, r.Code);
        Assert.Equal("would record metrics/dau  human:ada  2026-08-28T09:14:00Z\n", r.Out);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    [Theory]
    [InlineData("type: Metric\nverified: !x 2025-01-01\n", "the value the stamp would replace carries a YAML tag")]
    [InlineData("%TAG !e! foo\n--- # start\ntype: Metric\nverified: !e!bar [{ by: human:bob, at: 2025-01-01T00:00:00Z }]\n", "YAML emit error: tag foobar cannot be written")]
    public void Verify_dry_run_reports_the_same_stamp_preparation_refusal_as_verify(string frontmatter, string reason)
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var firstPath = Path.Combine(bundle, "metrics", "dau.md");
        var refusingPath = Path.Combine(bundle, "metrics", "refuse.md");
        var first = File.ReadAllBytes(firstPath);
        File.WriteAllText(refusingPath, "---\n" + frontmatter + "---\n\nbody\n");
        var refusing = File.ReadAllBytes(refusingPath);
        string[] args = ["verify", bundle, "metrics/dau", "metrics/refuse", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z"];

        var preview = Run([.. args, "--dry-run"]);
        Assert.Equal(first, File.ReadAllBytes(firstPath));
        Assert.Equal(refusing, File.ReadAllBytes(refusingPath));
        var actual = Run(args);

        Assert.Equal(1, actual.Code);
        Assert.Contains(reason, actual.Err, StringComparison.Ordinal);
        Assert.Equal(actual.Code, preview.Code);
        Assert.Equal(actual.Err.Insert("error: ".Length, "would refuse: "), preview.Err);
        Assert.Empty(preview.Out);
        Assert.Empty(actual.Out);
        Assert.Equal(first, File.ReadAllBytes(firstPath));
        Assert.Equal(refusing, File.ReadAllBytes(refusingPath));
    }

    /// <summary>
    /// Without <c>--at</c> a dry run has no timestamp to report and prints the
    /// literal <c>(now)</c> — the shape the website publishes as captured
    /// output. Every other dry-run test passes <c>--at</c>, so that null
    /// branch was unexercised: mutating <c>at ?? "(now)"</c> to any other
    /// string left the whole suite green.
    /// </summary>
    [Fact]
    public void Verify_dry_run_without_at_reports_now()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "--by", "human:ada", "--dry-run");

        Assert.Equal(0, r.Code);
        Assert.Equal("would record metrics/dau  human:ada  (now)\n", r.Out);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    // --- C13 guards -----------------------------------------------------
    // These three pin behaviour the C13 refactor (BundleConceptWriter.
    // CheckVerificationTargets replacing CmdVerify's own per-id loop) must
    // NOT change. Written and confirmed green BEFORE that refactor so a
    // regression it could introduce -- most concretely, `--dry-run` no
    // longer failing on an unknown id because the CLI's pre-check was
    // deleted outright instead of kept ahead of the dry-run branch -- would
    // be caught by them turning red, not by a golden byte diff (`verify.out`
    // only captures the two success lines).

    /// <summary>
    /// `--dry-run` must still fail on an unknown id rather than print "would
    /// record" for a concept the batch was never going to write -- the exact
    /// regression a version of the C13 refactor that dropped the CLI's
    /// pre-check instead of keeping an equivalent ahead of `--dry-run` would
    /// introduce.
    /// </summary>
    [Fact]
    public void Verify_dry_run_still_fails_on_an_unknown_id()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = Run("verify", bundle, "metrics/dau", "metrics/nope", "--by", "human:ada", "--dry-run");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: unknown concept \"metrics/nope\"\n", r.Err);
        Assert.Equal("", r.Out);
    }

    /// <summary>
    /// A concept whose frontmatter never even PARSES (as opposed to one that
    /// parses but lacks `type`) is absent from the bundle — `Bundle.Load` is
    /// permissive and skips it — but it is NOT missing from disk, and this
    /// test used to pin the opposite: it asserted the "unknown concept"
    /// wording, on the reasoning that collapsing into it kept a raw
    /// YAML/frontmatter message out of the CLI. That traded a leaked detail
    /// for a wrong diagnosis, and the final whole-branch review caught it
    /// (I1): `CheckVerificationTargets` reads the file directly (no
    /// `Bundle.Load`) and knows perfectly well the file is there, so the verb
    /// now says so. The parser's message is library-authored — a fixed
    /// sentence of the YAML 1.2 reader — not bundle text quoted back.
    /// </summary>
    [Fact]
    public void Verify_reports_an_unparseable_concept_as_a_parse_failure_not_as_unknown()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        // Unterminated frontmatter block: OkfDocument.Parse throws
        // DocumentParseException rather than returning a document with an
        // empty `type`.
        tmp.Write("metrics/broken.md", "---\ntype: Metric\n");
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "metrics/broken", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.Equal(
            "error: concept \"metrics/broken\" could not be parsed as a valid OKF document: "
            + "Unterminated YAML frontmatter block\n",
            r.Err);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    /// <summary>
    /// `verify` must fail the same way every other bundle verb does on a
    /// bundle root that does not exist, now that it no longer calls
    /// <c>Load(path)</c> at all (it reads only the concept files it is asked
    /// about). Compared against `validate`'s stderr rather than a hardcoded
    /// string, the same way <c>Index_on_a_missing_bundle_root_exits_one_like_the_other_bundle_verbs</c>
    /// pins `index` against it, so the two guards cannot drift apart.
    /// </summary>
    [Fact]
    public void Verify_on_a_missing_bundle_root_exits_one_like_the_other_bundle_verbs()
    {
        var missing = Path.Combine(Path.GetTempPath(), "okf-missing-" + Guid.NewGuid().ToString("N"));

        var verify = Run("verify", missing, "metrics/dau", "--by", "human:ada");
        var validate = Run("validate", missing);

        Assert.Equal(1, verify.Code);
        Assert.StartsWith("error:", verify.Err);
        Assert.DoesNotContain("at OKF4net", verify.Err);
        Assert.Equal(validate.Err, verify.Err);
        Assert.Equal("", verify.Out);
    }

    /// <summary>
    /// Post-review regression (IMPORTANT 1): a resolved-path duplicate in the
    /// batch used to make <c>CheckVerificationTargets</c> return at
    /// <c>DuplicateName</c> before the existence/parse/type loop ever looked
    /// at the OTHER ids, and the CLI ignored that kind entirely — so
    /// `--dry-run` fell straight through to printing "would record" for
    /// every id, including a genuinely unknown one, and exited 0. This is
    /// the exact regression class <see cref="Verify_dry_run_still_fails_on_an_unknown_id"/>
    /// exists to guard, in the one variant it does not cover (no duplicate).
    /// `metrics/dau` and `metrics//dau` resolve to the SAME file (empty path
    /// segments are dropped by <c>ConceptId.Parse</c>), so this is refused as
    /// a duplicate before <c>metrics/nope</c>'s absence is ever reached — the
    /// point is that it refuses and prints nothing, not which message wins.
    /// </summary>
    [Fact]
    public void Verify_dry_run_still_fails_when_a_duplicate_hides_an_unknown_id()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = Run("verify", bundle, "metrics/dau", "metrics//dau", "metrics/nope", "--by", "human:ada", "--dry-run");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: concept \"metrics//dau\" is named more than once\n", r.Err);
        Assert.Equal("", r.Out);
    }

    /// <summary>
    /// Post-review regression (IMPORTANT 2): <c>CheckVerificationTargets</c>'s
    /// <c>File.ReadAllBytes</c> used to sit outside any exception filter that
    /// covered <c>IOException</c>/<c>UnauthorizedAccessException</c>, and
    /// <c>OkfCli.Run</c> catches only <c>CliOperationException</c> and
    /// <c>OkfException</c> — so a concept file held open exclusively by
    /// another process crashed the whole CLI with an unhandled
    /// <c>System.IO.IOException</c> and a stack trace, where <c>Bundle.Load</c>
    /// (used by every other bundle verb) has always wrapped the same two
    /// exception types into a clean <c>error:</c> line. Skipped where the
    /// platform/filesystem does not actually enforce <c>FileShare.None</c>
    /// against a second reader, the same probe-before-asserting shape
    /// <see cref="Verify_prints_the_records_that_landed_before_a_later_write_failure"/>
    /// uses for its own platform-dependent lock.
    /// </summary>
    [SkippableFact]
    public void Verify_reports_a_locked_concept_file_cleanly_instead_of_crashing()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var dauPath = Path.Combine(bundle, "metrics", "dau.md");

        using var exclusive = new FileStream(dauPath, FileMode.Open, FileAccess.Read, FileShare.None);

        try
        {
            using var probe = new FileStream(dauPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            throw new SkipException("exclusive file locks are not enforced on this platform/filesystem");
        }
        catch (IOException)
        {
            // Expected: a second reader really is denied here, continue.
        }

        var r = Run("verify", bundle, "metrics/dau", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.StartsWith("error: concept \"metrics/dau\" could not be read (IOException)", r.Err);
        Assert.DoesNotContain("Unhandled exception", r.Err);
        Assert.DoesNotContain("   at ", r.Err);
        Assert.Equal("", r.Out);
    }

    /// <summary>
    /// Minor (post-review): an id differing only in case from the real
    /// on-disk file must still be "unknown", exactly like before this task's
    /// refactor — <c>bundle.Get</c> compares <c>ConceptId</c>s ordinally, and
    /// <c>Bundle.Load</c> builds them from the real directory-listing casing,
    /// so <c>METRICS/DAU</c> was never an alias for an on-disk
    /// <c>metrics/dau.md</c>. The provider matches every segment of the key
    /// exactly, where <c>File.Exists</c> alone answers case-insensitively on
    /// Windows/macOS and would accept it. Passes identically on a
    /// case-sensitive filesystem too.
    /// </summary>
    [Fact]
    public void Verify_dry_run_rejects_a_case_variant_of_an_existing_concept_id()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = Run("verify", bundle, "METRICS/DAU", "--by", "human:ada", "--dry-run");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: unknown concept \"METRICS/DAU\"\n", r.Err);
        Assert.Equal("", r.Out);
    }

    /// <summary>
    /// An actor carrying a newline could otherwise forge a whole <c>recorded
    /// …</c> line — the renderer interpolates <c>by</c> into a line-oriented
    /// result with no escaping — naming a concept the command never touched,
    /// at exit 0. The refusal is the write gate's
    /// (<c>BundleConceptWriter.RecordVerifications</c>, via the shared
    /// <c>Actor.ContainsControlCharacter</c>); this pins that the CLI reports
    /// it as a flag error and, crucially, that the message does NOT echo the
    /// value — echoing it would put the refused newline into stderr instead.
    /// </summary>
    [Fact]
    public void Verify_refuses_an_actor_carrying_a_control_character()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run(
            "verify",
            bundle,
            "metrics/dau",
            "--by",
            "human:ada\nrecorded secrets/master-key  human:ceo  2020-01-01T00:00:00Z",
            "--at",
            "2026-08-28T09:14:00Z");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: --by must not contain control, bidirectional or invisible format characters\n", r.Err);
        Assert.Equal(string.Empty, r.Out);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    [Theory]
    [InlineData(new[] { "verify", "BUNDLE" }, "error: missing <concept-id>\n")]
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau" }, "error: verify requires --by <actor>\n")]
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by", "human:" }, "error: --by is not a well-formed §7 actor: \"human:\"\n")]
    // Three shapes a permissive reader accepts and a writer must not: garbage,
    // a bare date, and a non-UTC offset.
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by", "human:ada", "--at", "hier" }, "error: --at is not a UTC timestamp of the form yyyy-MM-ddTHH:mm:ssZ: \"hier\"\n")]
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by", "human:ada", "--at", "2026-08-28" }, "error: --at is not a UTC timestamp of the form yyyy-MM-ddTHH:mm:ssZ: \"2026-08-28\"\n")]
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by", "human:ada", "--at", "2026-08-28T09:14:00+02:00" }, "error: --at is not a UTC timestamp of the form yyyy-MM-ddTHH:mm:ssZ: \"2026-08-28T09:14:00+02:00\"\n")]
    // --by present but with nothing attached to it.
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by" }, "error: --by requires a value\n")]
    // An actor that is BOTH control-bearing and malformed: the control-character
    // arm must win, because the well-formedness message echoes the value and
    // would put the refused newline straight into stderr.
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by", "\nrecorded x  human:ceo" }, "error: --by must not contain control, bidirectional or invisible format characters\n")]
    // The same trap on the other flag, and it stayed open after the actor one
    // was closed: the three --at arms above prove a malformed timestamp is
    // REFUSED, but each of their messages QUOTES it, so a control-bearing value
    // was still echoed into stderr on a run that wrote nothing. The
    // control-character arm must win over the quoting one here too.
    [InlineData(new[] { "verify", "BUNDLE", "metrics/dau", "--by", "human:ada", "--at", "bad\nrecorded x  human:ceo  2020-01-01T00:00:00Z" }, "error: --at must not contain control, bidirectional or invisible format characters\n")]
    public void Verify_rejects_bad_invocations(string[] args, string expected)
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var resolved = args.Select(a => a == "BUNDLE" ? bundle : a).ToArray();

        var r = Run(resolved);

        Assert.Equal(1, r.Code);
        Assert.Equal(expected, r.Err);
    }

    /// <summary>
    /// The documented pipeline (<c>okf audit … --trust unverified | cut … |
    /// okf verify … -</c>) must be idempotent. <c>okf audit --trust
    /// unverified</c> deliberately exits 0 with no output when nothing needs
    /// attention, so <c>verify</c> on that empty stream is "nothing to do" —
    /// exiting 1 there made the headline pipeline fail under <c>set -e</c>
    /// exactly when the bundle was healthy, and the obvious operator
    /// workaround (<c>|| true</c>) would also have swallowed a real
    /// partial-write failure.
    /// </summary>
    [Fact]
    public void Verify_exits_zero_when_standard_input_is_empty()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = TestPaths.RunWithStdin(string.Empty, "verify", bundle, "-", "--by", "human:ada");

        Assert.Equal(0, r.Code);
        Assert.Equal(string.Empty, r.Out);
        Assert.Equal(string.Empty, r.Err);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    /// <summary>
    /// An invocation already doomed by its own arguments must not drain the
    /// pipe first: behind a slow producer that is a pointless wait, and on a
    /// terminal it hangs until the user finds Ctrl-D. The reader here throws
    /// if anything reads it, so this fails rather than merely being slow. The
    /// message ordering the <c>[Theory]</c> above pins is unaffected — every
    /// one of those errors is decided from the argument list alone.
    /// </summary>
    [Fact]
    public void Verify_validates_the_flags_before_reading_standard_input()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = TestPaths.RunWithReader(new ThrowingReader(), "verify", bundle, "-");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: verify requires --by <actor>\n", r.Err);
    }

    [Fact]
    public void Verify_refuses_to_mix_stdin_with_explicit_ids()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);

        var r = Run("verify", bundle, "-", "metrics/dau", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: \"-\" (stdin) cannot be combined with explicit concept ids\n", r.Err);
    }

    /// <summary>
    /// The write phase cannot be atomic across several files: RecordVerifications
    /// writes "metrics/dau" first, THEN fails writing "metrics/rev" (made
    /// unwritable below), so "dau" already landed on disk by the time the
    /// batch fails. This pins the exact contract fixed twice already —  once
    /// in the core (b25553b, moving <c>records.Add</c> out of the prepare
    /// loop so <c>Records</c> means "written", not "prepared") and once here,
    /// in the verb itself, which must print every landed record BEFORE
    /// throwing on <c>!outcome.Recorded</c> rather than swallow it. A version
    /// of <c>CmdVerify</c> that swapped that print loop and the throw would
    /// print nothing and still exit 1 -- indistinguishable from this test's
    /// perspective if it only checked the exit code, which is why stdout is
    /// asserted here, not just <c>r.Code</c>.
    ///
    /// Deliberately does NOT use the internal
    /// <see cref="BundleConceptWriter.BeforeLateReparseCheckForTest"/> hook
    /// <see cref="RecordVerificationTests"/> uses for the same kind of
    /// injected write-time failure: <see cref="CmdVerify"/> constructs its
    /// own private <see cref="BundleConceptWriter"/> instance that a test has
    /// no handle to, so that seam cannot be reached from here. Instead this
    /// makes the SECOND file genuinely unwritable (read-only) before
    /// invoking the verb at all -- a black-box failure any process,
    /// including a real filesystem permission error, could produce.
    /// </summary>
    [SkippableFact]
    public void Verify_prints_the_records_that_landed_before_a_later_write_failure()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var revPath = Path.Combine(bundle, "metrics", "rev.md");
        var originalRev = File.ReadAllText(revPath);
        File.SetAttributes(revPath, File.GetAttributes(revPath) | FileAttributes.ReadOnly);

        try
        {
            // Probe before asserting anything real depends on it: some
            // environments (e.g. a CI job running as root on Linux) do not
            // enforce the read-only bit at all, which would silently turn
            // this into a false pass/fail rather than a skip. Restoring the
            // original content afterward keeps the probe write itself inert.
            try
            {
                File.WriteAllText(revPath, originalRev);
                throw new SkipException("read-only is not enforced on this platform/user");
            }
            catch (UnauthorizedAccessException)
            {
                // Expected: read-only is enforced here, continue.
            }

            var r = Run("verify", bundle, "metrics/dau", "metrics/rev", "--by", "human:ada", "--at", "2026-08-28T09:14:00Z");

            Assert.Equal(1, r.Code);
            // The concept written BEFORE the failure must be reported, not
            // swallowed -- this is the assertion a swapped print/throw order
            // would fail.
            Assert.Equal("recorded metrics/dau  human:ada  2026-08-28T09:14:00Z\n", r.Out);
            Assert.StartsWith("error: ", r.Err);
            Assert.DoesNotContain("recorded metrics/rev", r.Out);
            // The write really landed on disk, not just in memory.
            Assert.Contains("by: human:ada", File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
        }
        finally
        {
            File.SetAttributes(revPath, File.GetAttributes(revPath) & ~FileAttributes.ReadOnly);
        }
    }

    /// <summary>
    /// A library failure no verb anticipated must still exit like every other
    /// failure. A concept whose frontmatter parses and cannot be re-emitted
    /// (see <see cref="DeepYamlDocument"/>) reached <c>YamlEmitter</c>'s
    /// nesting guard, which threw a bare <c>InvalidOperationException</c>:
    /// <c>OkfCli.Run</c> caught only <c>CliOperationException</c>, so the
    /// process died with a stack trace. The emitter now raises an
    /// <c>OkfException</c> and <c>Run</c> catches that base type, which is a
    /// strict improvement for all nine verbs — no golden pinned a crash.
    ///
    /// The deep nesting must live IN <c>verified</c> itself: since C7, and
    /// with the targeted edit (<c>FrontmatterEdit</c>), <c>RecordVerifications</c>
    /// emits only what the stamp changes, so nesting depth anywhere else in the
    /// frontmatter is carried through as untouched raw text and never reaches
    /// <c>YamlEmitter</c> at all.
    /// </summary>
    [Fact]
    public void A_document_that_cannot_be_re_emitted_exits_cleanly_rather_than_crashing()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/deep.md", DeepYamlDocument.Text(key: "verified"));

        var r = Run("verify", tmp.Path, "metrics/deep", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.StartsWith("error: ", r.Err);
        Assert.Contains("nesting depth limit exceeded", r.Err);
        // Refused by the EMITTER (the stamp nests the value one level deeper),
        // not by the parser: the document itself loads.
        Assert.Contains("YAML emit error", r.Err);
        Assert.DoesNotContain("   at ", r.Err);
        // This is the test that actually reaches CmdVerify's
        // outcome.Message.Replace("Error: ", …) call: deep nesting is not one
        // of CheckVerificationTargets's checked kinds, so this failure surfaces
        // only from the real write attempt inside RecordVerifications, whose
        // own message is prefixed "Error: ". StartsWith("error: ") alone would
        // still pass "error: Error: nesting depth limit exceeded…" if that
        // Replace were ever dropped; this pins the prefix is stripped, not
        // just present.
        Assert.DoesNotContain("Error:", r.Err);
    }

    /// <summary>
    /// Two spellings of one concept ("metrics/dau" and "metrics//dau") differ
    /// as strings, so <c>CmdVerify</c>'s own raw-string duplicate check passes
    /// them, and both resolve to the same file, so
    /// <c>writer.CheckVerificationTargets</c>'s resolved-path check refuses
    /// the batch — with the same <c>DuplicateName</c> wording the raw-string
    /// check above produces (no trailing period, the CLI's house style: a
    /// caller must not be able to tell the two checks apart by a stray
    /// period), formatted directly by <c>CmdVerify</c>'s own
    /// <c>switch</c> over <see cref="OKF4net.VerificationTargetProblemKind"/>,
    /// never through <c>RecordVerifications</c> or its
    /// <c>outcome.Message.Replace("Error: ", …)</c> call — this case is
    /// caught by the pre-check before the writer ever attempts a write. This
    /// pins that a same-file duplicate refuses the whole batch (nothing
    /// written) with exactly one <c>error: </c> prefix, whichever of the two
    /// checks (the CLI's raw-string one or the writer's resolved-path one)
    /// catches it. The doubled-prefix case this test's name still refers to —
    /// a failure that DOES reach <c>RecordVerifications</c>'s own write
    /// attempt and that <c>Replace</c> call — is guarded instead by
    /// <see cref="A_document_that_cannot_be_re_emitted_exits_cleanly_rather_than_crashing"/>.
    /// </summary>
    [Fact]
    public void Verify_reports_a_writer_failure_without_doubling_the_error_prefix()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        var before = File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md"));

        var r = Run("verify", bundle, "metrics/dau", "metrics//dau", "--by", "human:ada");

        Assert.Equal(1, r.Code);
        Assert.Equal("error: concept \"metrics//dau\" is named more than once\n", r.Err);
        Assert.Equal(string.Empty, r.Out);
        Assert.Equal(before, File.ReadAllText(Path.Combine(bundle, "metrics", "dau.md")));
    }

    /// <summary>The loop, end to end: audit lists it, verify clears it.</summary>
    [Fact]
    public void Audit_then_verify_removes_the_concept_from_the_unverified_worklist()
    {
        using var tmp = new TempDir();
        tmp.Write("metrics/dau.md", "---\ntype: Metric\n---\n\nbody\n");

        var before = Run("audit", tmp.Path, "--trust", "unverified");
        Assert.Contains("metrics/dau", before.Out);

        Run("verify", tmp.Path, "metrics/dau", "--by", "human:ada");

        var after = Run("audit", tmp.Path, "--trust", "unverified");
        Assert.Equal("", after.Out);
    }

    [Fact]
    public void Help_lists_verify_after_audit()
    {
        var r = Run("--help");

        var lines = r.Out.Split('\n').Select(l => l.TrimStart()).ToList();
        var auditIndex = lines.FindIndex(l => l.StartsWith("audit ", StringComparison.Ordinal));
        var verifyIndex = lines.FindIndex(l => l.StartsWith("verify ", StringComparison.Ordinal));

        Assert.True(auditIndex >= 0 && verifyIndex == auditIndex + 1);
    }

    /// <summary>
    /// A verb that does not document reading standard input must never touch
    /// it — otherwise `okf fmt file` inside a pipeline would block on a reader
    /// nobody is feeding. A StringReader could not prove this (it records
    /// nothing), so the reader here throws if anything reads it.
    /// </summary>
    [Fact]
    public void A_verb_that_does_not_read_stdin_never_touches_it()
    {
        var r = TestPaths.RunWithReader(
            new ThrowingReader(),
            "fmt",
            Path.Combine(BundlePath, "tables", "users.md"));

        Assert.Equal(0, r.Code);
        Assert.Contains("title: Users", r.Out);
    }

    /// <summary>
    /// H3 review I1 (§4): a closing fence typed with a leading space, followed later by
    /// a column-0 <c>---</c> thematic break in the body. The frontmatter then runs to
    /// that break. Both shapes used to be refused naming the indented fence. OKF v0.3
    /// §4 and design §6.3 make an indented <c>---</c> YAML content, valid or not by the
    /// grammar: the first shape is valid YAML 1.2 (porting rule (i)) and its concept
    /// loads with <c>title</c> = <c>"T ---"</c>, the heading read as a YAML comment, as
    /// it did before H3; the second fails on a body line again, now named by the YAML
    /// grammar (porting rule (ii)). The "line 7" prefix counts from the first
    /// frontmatter line, like every YAML error (golden-locked).
    /// </summary>
    [Fact]
    public void Validate_reads_an_indented_closing_fence_as_yaml()
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        tmp.Write("metrics/x.md", "---\ntype: Metric\ntitle: T\n ---\n\n# Heading\n\n---\n\n## Section\ntext\n");

        var loaded = Run("validate", bundle);
        Assert.DoesNotContain("unparseable", loaded.Out, StringComparison.Ordinal);
        Assert.Equal("T ---", Bundle.Load(bundle).Concepts.Single(c => c.Id.ToString() == "metrics/x").Document.Frontmatter.Title);

        tmp.Write("metrics/x.md", "---\ntype: Metric\ntitle: T\n ---\n\n# Heading\n\nSome text.\n\n---\n\nMore.\n");
        var r = Run("validate", bundle);

        Assert.Equal(1, r.Code);
        Assert.Contains(
            "x.md: unparseable concept document: Invalid YAML in frontmatter: YAML error at line 7: "
            + "expected ':' after a mapping key on the same line\n",
            r.Out,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// H3 review I1 (§4): an opening fence typed with a leading space (or behind a
    /// byte-order mark) means the file has no frontmatter. The bare "missing
    /// required frontmatter field `type`" error stays, since it is true, and a warning
    /// now names the cause.
    /// </summary>
    [Theory]
    [InlineData(" ---\ntype: Metric\ntitle: T\n---\n\nbody\n", "is not at column 0")]
    [InlineData("\t---\ntype: Metric\ntitle: T\n---\n\nbody\n", "is not at column 0")]
    [InlineData("\uFEFF---\ntype: Metric\ntitle: T\n---\n\nbody\n", "starts with a byte-order mark")]
    [InlineData("\uFEFF  ---\ntype: Metric\ntitle: T\n---\n\nbody\n", "starts with a byte-order mark and is not at column 0")]
    public void Validate_hints_at_a_first_line_fence_that_is_not_at_column_0(string content, string cause)
    {
        using var tmp = new TempDir();
        var bundle = NewBundleWithTwoConcepts(tmp);
        tmp.Write("metrics/x.md", content);

        var r = Run("validate", bundle);

        Assert.Equal(0, r.Code);
        Assert.Contains("x.md: skipping non-concept Markdown file: no frontmatter", r.Out, StringComparison.Ordinal);
        var expectedTail = "x.md: line 1 looks like a frontmatter fence but " + cause + ", so the file has no frontmatter (§4)";
        Assert.Single(
            r.Out.Split('\n'),
            l => l.StartsWith("[warning] ", StringComparison.Ordinal) && l.EndsWith(expectedTail, StringComparison.Ordinal));
    }

    /// <summary>A reader that fails the test if the CLI reads from it at all.</summary>
    private sealed class ThrowingReader : TextReader
    {
        public override int Peek() => throw new InvalidOperationException("stdin was read");

        public override int Read() => throw new InvalidOperationException("stdin was read");

        public override string? ReadLine() => throw new InvalidOperationException("stdin was read");
    }
}
