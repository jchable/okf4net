// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.RegularExpressions;
using OKF4net;
using OkfProducer.Cli;
using OkfProducer.CodeGraph.Roslyn;
using OkfProducer.Core.CodeGraph;
using OkfProducer.Core.Generation;
using OkfProducer.Core.Scanning;
using OkfProducer.Tests.Generation;
using OkfProducer.Tests.TestSupport;

namespace OkfProducer.Tests;

/// <summary>
/// §9's flag surface, driven through <see cref="OkfgenCli.Run"/> -- the shipped composition, in
/// process.
///
/// <para><b>Why these go through the CLI and not through a hand-assembled pipeline.</b> Twelve tasks
/// built the code stage; none of it was reachable from the binary, and three of its features shipped
/// dead for exactly that reason: nothing supplied <see cref="GenerateOptions.ExistingFrontmatter"/>,
/// so field preservation never ran outside a test; <see cref="GenerateOptions.Note"/> had no
/// consumer, so every degradation the run carefully reported was dropped; and a manifest handed to a
/// code-less run would have offered a licence to delete the whole <c>code/</c> family.
/// <c>ProducerFixture</c> re-assembles the pipeline from the same types and therefore cannot see any
/// of those -- they are properties of the wiring. These tests exercise the wiring.</para>
/// </summary>
public class CliTests
{
    /// <summary>The concept every "is the code stage running, and with what scope" assertion keys off.</summary>
    private const string RunConcept = "code/csharp/demo/widget/run";

    /// <summary>The type concept above it -- present whenever any of <c>Widget</c>'s members are.</summary>
    private const string WidgetConcept = "code/csharp/demo/widget";

    /// <summary>Declared <c>internal</c>, so it exists only under <c>--include-internal</c>.</summary>
    private const string HiddenConcept = "code/csharp/demo/hidden";

    /// <summary>Declared under <c>tests/</c>, so it exists only under <c>--include-tests</c>.</summary>
    private const string ProbeConcept = "code/csharp/probes/probe";

    [Fact]
    public void Without_a_repo_url_no_code_concept_carries_a_resource()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Null(Frontmatter(bundle, RunConcept).Get("resource"));
    }

    [Fact]
    public void A_repo_url_and_a_rev_put_a_permalink_on_a_code_concept()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--repo-url", "https://example.com/acme/demo", "--rev", "main");

        Assert.Equal(0, result.ExitCode);

        var resource = Frontmatter(bundle, RunConcept).Get("resource")?.AsDisplayString();
        Assert.NotNull(resource);
        Assert.StartsWith("https://example.com/acme/demo/blob/main/src/Widget.cs#L", resource, StringComparison.Ordinal);
    }

    [Fact]
    public void A_repo_url_alone_builds_the_permalink_against_the_checked_out_branch()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Commit(repo);

        // Named here rather than left to `init.defaultBranch`, so the expectation does not depend on
        // the machine's git configuration -- and with a `/` in it, which a forge's blob URL has to
        // keep as a separator.
        ProducerFixture.Git(repo, "checkout", "-q", "-b", "feature/permalinks");

        var result = Run("generate", "--repo", repo, "--out", bundle, "--repo-url", "https://example.com/acme/demo");

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith(
            "https://example.com/acme/demo/blob/feature/permalinks/src/Widget.cs#L",
            Frontmatter(bundle, RunConcept).Get("resource")?.AsDisplayString(),
            StringComparison.Ordinal);
        Assert.DoesNotContain("no branch name could be read", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void On_a_detached_head_a_repo_url_alone_emits_no_permalink_and_the_run_says_why()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        CommitAndDetach(repo);

        var withoutRev = Run("generate", "--repo", repo, "--out", bundle, "--repo-url", "https://example.com/acme/demo");

        Assert.Equal(0, withoutRev.ExitCode);
        Assert.Null(Frontmatter(bundle, RunConcept).Get("resource"));
        Assert.Contains("note: ", withoutRev.Error, StringComparison.Ordinal);
        Assert.Contains("detached HEAD", withoutRev.Error, StringComparison.Ordinal);

        // The other half, without which the assertions above would also hold for a build that never
        // emits a `resource` at all: the same detached checkout, with --rev supplied, does emit one.
        var second = Path.Combine(workspace.Path, "with-rev");
        var withRev = Run("generate", "--repo", repo, "--out", second, "--repo-url", "https://example.com/acme/demo", "--rev", "v1.2.3");

        Assert.Equal(0, withRev.ExitCode);
        Assert.Equal(
            "https://example.com/acme/demo/blob/v1.2.3/src/Widget.cs",
            Frontmatter(second, RunConcept).Get("resource")?.AsDisplayString()?.Split('#')[0]);
    }

    [Fact]
    public void Include_tests_is_what_brings_a_test_directory_into_the_bundle()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        AssertAbsent(bundle, ProbeConcept);

        var widened = Path.Combine(workspace.Path, "with-tests");
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", widened, "--include-tests").ExitCode);
        AssertPresent(widened, ProbeConcept);
    }

    [Fact]
    public void Include_internal_is_what_brings_an_internal_declaration_into_the_bundle()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        AssertAbsent(bundle, HiddenConcept);

        var widened = Path.Combine(workspace.Path, "with-internal");
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", widened, "--include-internal").ExitCode);
        AssertPresent(widened, HiddenConcept);
    }

    [Fact]
    public void Max_file_size_below_a_source_file_leaves_its_declarations_out()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var widgetBytes = new FileInfo(Path.Combine(repo, "src", "Widget.cs")).Length;
        Assert.True(widgetBytes > 1, "the fixture source is empty, so no cap can be set below it.");

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle, "--max-file-size", (widgetBytes - 1).ToString()).ExitCode);
        AssertAbsent(bundle, RunConcept);

        // The same run with a cap the file fits under does produce it -- so the assertion above is
        // about the cap and not about a fixture that declares nothing.
        var generous = Path.Combine(workspace.Path, "generous");
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", generous, "--max-file-size", widgetBytes.ToString()).ExitCode);
        AssertPresent(generous, RunConcept);
    }

    [Fact]
    public void Max_file_size_must_be_positive()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--max-file-size", "0");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--max-file-size", result.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(bundle) && Directory.EnumerateFileSystemEntries(bundle).Any(), "a rejected run must write nothing.");
    }

    [Fact]
    public void No_code_reproduces_the_pre_code_output_byte_for_byte()
    {
        // Inside git, so `overview`'s `generated.at` is stamped from the HEAD commit rather than the
        // wall clock: two runs a second apart would otherwise differ on that one field and this
        // comparison would flake for a reason that has nothing to do with --no-code.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Commit(repo);

        // --repo-url and --rev are passed deliberately: --no-code must disable the whole code stage,
        // not merely stop short of writing its concepts.
        var result = Run("generate", "--repo", repo, "--out", bundle, "--no-code", "--repo-url", "https://example.com/acme/demo", "--rev", "main");
        Assert.Equal(0, result.ExitCode);

        // The reference is built with the SAME --repo-url and --rev the CLI was given, not with
        // GenerateOptions.Default. `packages/*` and `docs/*` build their `resource` from those two
        // options as well as `code/*` does, so a default-options reference would now differ from the
        // run on every one of those concepts -- a difference about this test's own setup rather than
        // about --no-code, which is the only thing it is here to measure.
        var reference = Path.Combine(workspace.Path, "reference");
        var snapshot = new RepositoryScanner().Scan(repo);
        var options = GenerateOptions.Default with { RepoUrl = "https://example.com/acme/demo", Rev = "main" };
        new BundleWriter().Write(reference, new ConceptGenerator().Generate(snapshot, codeGraph: null, options), WritePolicy.RequireEmpty, repo);

        AssertSameBytes(reference, bundle);

        // Stated separately because the byte comparison would also pass if BOTH sides had grown a
        // manifest: a run that generates no code concept claims ownership of nothing and must leave
        // no licence to delete behind it.
        Assert.False(File.Exists(Path.Combine(bundle, GenerationManifest.FileName)));
    }

    [Fact]
    public void No_code_over_a_code_bundle_deletes_nothing_and_leaves_the_manifest_alone()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        var before = ProducerFixture.SnapshotFiles(bundle);
        Assert.Contains(before.Keys, k => k.StartsWith("code/", StringComparison.Ordinal));
        Assert.Contains(GenerationManifest.FileName, before.Keys);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--update", "--no-code");

        Assert.Equal(0, result.ExitCode);

        var after = ProducerFixture.SnapshotFiles(bundle);
        foreach (var (path, bytes) in before)
        {
            if (!path.StartsWith("code/", StringComparison.Ordinal) && path != GenerationManifest.FileName)
            {
                continue;
            }

            Assert.True(after.TryGetValue(path, out var now), $"'{path}' was deleted by a --no-code run.");
            Assert.True(bytes.AsSpan().SequenceEqual(now), $"'{path}' was rewritten by a --no-code run.");
        }
    }

    [Fact]
    public void A_manual_description_survives_the_next_update()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        const string Handwritten = "Written by a human, and not to be thrown away by the next generate.";

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        Assert.NotEqual(Handwritten, Frontmatter(bundle, RunConcept).Get("description")?.AsDisplayString());

        SetDescription(bundle, RunConcept, Handwritten, DescriptionResolver.ManualLabel);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--update");

        Assert.Equal(0, result.ExitCode);

        var frontmatter = Frontmatter(bundle, RunConcept);
        Assert.Equal(Handwritten, frontmatter.Get("description")?.AsDisplayString());
        Assert.Equal(DescriptionResolver.ManualLabel, frontmatter.Get(DescriptionResolver.NamespacedDescriptionSourceKey)?.AsDisplayString());
    }

    [Fact]
    public void A_reset_run_does_not_preserve_a_manual_description()
    {
        // The other side of the decision above, pinned so it stays a decision rather than an
        // accident: the existing-frontmatter reader is lazy, so supplying it under --reset would have
        // a "delete and recreate" run carry hand-written text across the deletion it was asked for.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        const string Handwritten = "Written by a human, and deliberately not carried across a --reset.";

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        SetDescription(bundle, RunConcept, Handwritten, DescriptionResolver.ManualLabel);

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle, "--reset").ExitCode);

        Assert.NotEqual(Handwritten, Frontmatter(bundle, RunConcept).Get("description")?.AsDisplayString());
    }

    [Fact]
    public void A_run_that_could_not_attribute_its_namespaces_says_so_on_stderr()
    {
        // The fixture repository declares a package (package.json) and C# containers, but no .csproj,
        // so no `Compile` item set can be read and §5.1's package -> namespace link cannot be
        // attributed. That degradation is exactly what GenerateOptions.Note exists to report, and
        // until this task nothing consumed it.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("note: no source-ownership map was supplied", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("no source-ownership map was supplied", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_that_capped_a_public_member_at_its_internal_container_says_so()
    {
        // The one deletion in this producer that nothing else can report. Scope filters on EFFECTIVE
        // visibility, so a `public` member of an `internal` type is out -- correct, since C# caps it
        // there -- but an earlier version emitted it, tagged `public`, and regenerating over such a
        // bundle PRUNES it. `BundleWriter`'s scope-narrowing guard cannot say so: it compares the
        // recorded scope FLAGS, and those are identical on both sides. It is the rule that narrowed.
        //
        // Measured before the note existed, on this exact shape: five concepts deleted, nothing
        // printed. A note rather than a refusal to prune, because the concepts really are out of scope
        // and keeping them would republish the internal API the flag was left off to exclude.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        WriteSource(repo, "src/Capped.cs", """
            namespace Demo;

            internal class Outer
            {
                /// <summary>Public, but nothing outside the assembly can reach it.</summary>
                public void Reachable() { }
            }
            """);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("1 declaration(s) are public in their own right but enclosed by an internal type", result.Error, StringComparison.Ordinal);
        Assert.Contains("Pass --include-internal to keep them", result.Error, StringComparison.Ordinal);

        // Counted once, and only for what the CAP removed: `Outer` is out by its own modifier, so it
        // must not be in the count -- an inflated number would send an operator looking for a
        // declaration the flag would not bring back.
        AssertAbsent(bundle, "code/csharp/demo/outer/reachable");
    }

    [Fact]
    public void A_run_that_capped_nothing_stays_silent_about_it()
    {
        // The other half, so the note cannot become one every run prints and nobody reads. The default
        // fixture has no internal container, so there is nothing to cap.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("enclosed by an internal type", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_bundle_declares_0_3_in_the_root_index_only()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var index = File.ReadAllText(Path.Combine(bundle, "index.md"));
        Assert.Contains("okf_version: \"0.3\"", index, StringComparison.Ordinal);
        Assert.Equal("0.3", OkfDocument.Parse(index).Frontmatter.Get("okf_version")?.AsString());
        Assert.DoesNotContain("okf_version", File.ReadAllText(Path.Combine(bundle, "packages", "index.md")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "Legacy editorial description.", "manual")]
    [InlineData(true, "Legacy editorial description.", "llm")]
    public void Update_reads_legacy_description_labels_and_writes_only_namespaced_keys(
        bool hasNewLabel, string description, string expectedLabel)
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        var path = ConceptPath(bundle, "code/csharp/demo/widget/run");
        var document = OkfDocument.Parse(File.ReadAllText(path));
        var frontmatter = document.Frontmatter;
        frontmatter.AsMapping().Remove("x-okfgen-description-source");
        frontmatter.Set("description_source", new OKF4net.Yaml.YamlString("manual"));
        if (hasNewLabel)
        {
            frontmatter.Set("x-okfgen-description-source", new OKF4net.Yaml.YamlString("llm"));
        }
        frontmatter.Set("description", new OKF4net.Yaml.YamlString(description));
        File.WriteAllText(path, document.Serialize());

        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle, "--update").ExitCode);

        var updated = Frontmatter(bundle, "code/csharp/demo/widget/run");
        Assert.Equal(description, updated.Description);
        Assert.Equal(expectedLabel, updated.Get("x-okfgen-description-source")?.AsString());
        Assert.Null(updated.Get("description_source"));
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle, "--check").ExitCode);
    }

    [Fact]
    public void Update_keeps_unowned_frontmatter_and_check_is_clean_on_repeated_runs()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Commit(repo);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var path = ConceptPath(bundle, "overview");
        const string unowned = """
            x-operator: { nested: [null, false, "001", { case: Keep }] } # editorial comment
            sources:
              - { resource: "https://example.test/a#b", x-extra: { reviewed: false } }
            verified: { by: "human:ada", at: "2020-01-02", x-proof: [one, two] }
            generated:
              by: okfgen/0.0.0
              at: "2020-01-01"
              engines: [legacy/1]
              x-editor: { note: "# keep: this", id: "0007" }
            revision: obsolete
            """;
        File.WriteAllText(path, "---\ntype: Old\n" + unowned + "\n---\n\nOld body.\n");
        const string root = "---\nokf_version: \"0.2\" # pinned\ntitle: My bundle\nx-root: { child: [false, \"001\"] }\n---\n";
        var index = Path.Combine(bundle, "index.md");
        File.WriteAllText(index, root + "\n# Old contents\n");

        var result = Run("generate", "--repo", repo, "--out", bundle, "--update");
        Assert.True(result.ExitCode == 0, result.Error);

        var actual = File.ReadAllText(path);
        var updated = OkfDocument.Parse(actual).Frontmatter;
        var old = OkfDocument.Parse("---\n" + unowned + "\n---\n").Frontmatter;
        foreach (var key in new[] { "x-operator", "sources", "verified" })
        {
            Assert.Equal(old.Get(key), updated.Get(key));
        }
        var generated = Assert.IsType<OKF4net.Yaml.YamlMapping>(updated.Get("generated"));
        Assert.Equal(old.Get("generated")?.AsMapping()?.Get("x-editor"), generated.Get("x-editor"));
        Assert.Contains("} # editorial comment", actual, StringComparison.Ordinal);
        Assert.Contains("x-editor: { note: \"# keep: this\", id: \"0007\" }", actual, StringComparison.Ordinal);
        Assert.Equal("Repository", updated.Type);
        Assert.Equal(GitRevision.HeadCommitInstant(repo), updated.GeneratedAt);
        Assert.Equal(GitRevision.HeadSha(repo), updated.Get("x-okfgen-revision")?.AsString());
        Assert.NotNull(generated.Get("x-okfgen-engines"));
        Assert.Null(updated.Get("revision"));
        Assert.Null(generated.Get("engines"));
        Assert.StartsWith(root, File.ReadAllText(index), StringComparison.Ordinal);

        for (var pass = 0; pass < 2; pass++)
        {
            var check = Run("generate", "--repo", repo, "--out", bundle, "--check");
            Assert.True(check.ExitCode == 0, check.Output + check.Error);
        }
        Assert.Equal(actual, File.ReadAllText(path));
    }

    [Fact]
    public void A_run_that_never_reached_roslyn_does_not_name_roslyn_as_having_produced_it()
    {
        // §6.2: `generated.by` is a determinism claim -- "these engine versions produced these bytes"
        // -- so naming an engine that did not run makes the claim false in the direction that matters,
        // by promising reproducibility against a tool the run never invoked.
        //
        // It was named unconditionally on every run that was not --no-code, which covers three cases
        // where Roslyn demonstrably never ran: --no-msbuild, a repository with no project file (this
        // fixture: a package.json and C# sources, no .csproj), and an exhausted --roslyn-timeout.
        // `ProducerFixture` had the rule right for its own capture -- "tree-sitter alone, because
        // tree-sitter alone ran" -- and the shipped CLI did not, which is why the golden could not
        // catch it.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);

        // Read off `generated.engines`, not `generated.by`: the engines used to be appended to the
        // actor, which §7 does not allow, so the list moved to a sibling key. `by` is now an actor and
        // says nothing about engines at all -- which is why this assertion had to move with it rather
        // than merely be adjusted.
        var generated = Frontmatter(bundle, "overview").Get("generated")?.AsMapping();
        var engines = generated?.Get("x-okfgen-engines")?.AsSequence()?.Select(i => i.AsDisplayString()).ToList();

        Assert.Equal(ConceptGenerator.ProducerActor, generated?.Get("by")?.AsDisplayString());
        Assert.NotNull(engines);
        Assert.Contains(engines, e => e!.StartsWith("tree-sitter/", StringComparison.Ordinal));
        Assert.DoesNotContain(engines, e => e!.StartsWith("roslyn/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-1", "must be a positive number of seconds")]
    // Zero is refused, and it used to be the one value where the accepted domain and the stated domain
    // disagreed: the guard rejected only `< 0` with a message saying the value must be POSITIVE, then
    // mapped 0 to "no budget" -- so an operator, or a wrapper script whose remaining budget had counted
    // down to zero, asked for the smallest possible bound and silently got the largest one. It reads as
    // absent only because the option's default was also 0; the option is nullable now, so the two are
    // distinguishable and zero is refused like any other non-positive budget.
    [InlineData("0", "must be a positive number of seconds")]
    // Above TimeSpan.MaxValue.TotalSeconds (~9.22e11). Accepted by the `>= 0` guard this used to have,
    // then thrown out of TimeSpan.FromSeconds as an unhandled OverflowException with a stack trace.
    [InlineData("1000000000000", "no larger than")]
    // Positive as a double, zero as a TimeSpan: under one tick (1e-7 s) it truncated to TimeSpan.Zero,
    // which TryCreateWithin refuses by contract -- an unhandled ArgumentOutOfRangeException from inside
    // the run. The guard tested the double's range; the value that reaches the API is a TimeSpan, and
    // those are two different ranges.
    [InlineData("0.00000001", "smaller than the smallest budget")]
    public void A_roslyn_budget_outside_the_expressible_range_is_refused_with_an_error_not_a_stack_trace(
        string value, string because)
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--roslyn-timeout", value);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(because, result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(bundle), $"'{value}' was refused but the run still created the bundle.");
    }

    [Theory]
    // The decimal point is '.', on every machine. Without a custom parser System.CommandLine converts a
    // double with the CURRENT culture and NumberStyles.AllowThousands, so this option meant different
    // things in different places: measured under de-DE, `1.5` parsed as 15 and `0.001` as 1 -- exit 0,
    // no diagnostic, a budget 10^n too large from the exact form the README documents -- while fr-FR
    // refused the same `1.5` outright. A multiplied budget changes which projects finish, so it changes
    // the emitted `## Calls` links, the containment links and `generated.engines`: the machine's locale
    // would have decided bundle content, which is what §6.2 pins determinism against.
    [InlineData("1,5")]
    [InlineData("1 000")]
    [InlineData("90s")]
    public void A_roslyn_budget_is_read_invariantly_so_a_separator_is_a_typo_and_not_a_grouping(string value)
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--roslyn-timeout", value);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("is not a number of seconds", result.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(bundle), $"'{value}' was refused but the run still created the bundle.");
    }

    [Fact]
    public void The_help_says_what_supplying_a_roslyn_budget_costs()
    {
        // The option is opt-in because it makes the emitted bundle a function of machine speed, and an
        // operator has to be able to read that BEFORE reaching for it -- so both halves of the warning
        // are pinned: that unbounded is the default, and that the abandonment is whole, not partial.
        //
        // This was called `No_roslyn_budget_is_the_default_and_...`, and the first half of that name
        // was a claim about BEHAVIOUR made entirely out of help text. Reading a sentence that says
        // "absent means unbounded" cannot show that absent means unbounded; the test below is what
        // does, by observing that a default run has no budget to run out of.
        var result = Run("generate", "--help");
        var help = Collapse(result.Output);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--roslyn-timeout", help, StringComparison.Ordinal);
        Assert.Contains("absent means unbounded", help, StringComparison.Ordinal);
        Assert.Contains("the stage is abandoned WHOLE, not truncated", help, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_with_no_roslyn_budget_never_abandons_the_stage_for_running_out_of_one()
    {
        // The behavioural half. "Absent means unbounded" is observable in one place -- the note the
        // abandonment prints -- so a default run must never carry it, however long the stage takes.
        // Asserted against the note's own text rather than a timing measurement, which would make the
        // test a function of the machine exactly as the option makes the bundle one.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("--roslyn-timeout of", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("ran out before the Roslyn stage finished", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_passes_on_a_bundle_that_matches_its_repository()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var before = ProducerFixture.SnapshotFiles(bundle);
        var result = Run("generate", "--repo", repo, "--out", bundle, "--check");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("No drift", result.Output, StringComparison.Ordinal);

        // The completeness report fires on --check too, and until round 2 nothing said so: `Report` was
        // passed into `Check` and none of this file's --check invocations asserted `run: `, so replacing
        // it with `_ => { }` was a production edit no assertion could break -- on the one path where
        // "the report must not change bundle bytes" is load-bearing. Asserted HERE rather than in a test
        // of its own, because the byte-for-byte comparison below is the other half of the same property:
        // the report is emitted, and the bundle is still untouched. stdout stays clear of it for the
        // same reason as on the ordinary path -- that is what a CI gate reads.
        Assert.Contains("run: ", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("run: ", result.Output, StringComparison.Ordinal);

        // --check reports, it does not repair: the bundle it was pointed at is untouched.
        var after = ProducerFixture.SnapshotFiles(bundle);
        Assert.Equal(before.Keys.OrderBy(k => k, StringComparer.Ordinal), after.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(before, entry => Assert.True(entry.Value.AsSpan().SequenceEqual(after[entry.Key]), $"--check rewrote '{entry.Key}'."));
    }

    [Fact]
    public void Check_fails_and_names_the_file_when_the_source_moved_on()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        WriteSource(repo, "src/Widget.cs", WidgetSource(AddedMember));

        var result = Run("generate", "--repo", repo, "--out", bundle, "--check");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("drift: code/csharp/demo/widget/added.md", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_says_one_thing_about_a_link_standing_where_a_concept_file_belongs()
    {
        // WHAT THE OPERATOR ACTUALLY READ, before this test existed, about one single path:
        //
        //   drift: code/csharp/demo/widget.md: produced by regenerating, but missing from the bundle.
        //   note:  'code/csharp/demo/widget.md' ... was neither copied nor compared
        //
        // Two lines contradicting each other. The suppression that fixes the second half lives in
        // OkfgenCli.Check (LinksSkipped minus LinksReportedAsDrift), so it needs a test that runs the
        // command -- CheckTests can only pin the two lists BundleDrift hands over.
        //
        // A JUNCTION named `widget.md` stands in for the file symbolic link this shape really is:
        // Windows will not create one of those without SeCreateSymbolicLinkPrivilege. See
        // CheckTests.A_link_standing_where_a_concept_file_belongs_is_named_as_the_link_it_is for why
        // that substitution reaches the same branch, and for the fact that it is an argument from
        // reading BundleDrift.Descend rather than a second measurement.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var outside = Path.Combine(workspace.Path, "notes-outside-the-bundle");
        Directory.CreateDirectory(outside);

        var occupied = ConceptPath(bundle, WidgetConcept);
        Assert.True(File.Exists(occupied), "the fixture assumes `generate` writes a concept FILE at this exact path.");
        File.Delete(occupied);
        ProducerFixture.CreateDirectoryLink(occupied, outside);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--check");

        Assert.Equal(1, result.ExitCode);

        // One drift line about the path, and it says a link is what the bundle holds there.
        var drift = result.Output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("drift: " + WidgetConcept + ".md:", StringComparison.Ordinal))
            .ToList();
        var only = Assert.Single(drift);
        Assert.Contains("symbolic link or junction", only, StringComparison.Ordinal);
        Assert.DoesNotContain("missing from the bundle", only, StringComparison.Ordinal);

        // And no note repeating the same path with the opposite sense. Asserted over every note line
        // rather than over the whole of stderr, so a mention of the path inside some other note would
        // still fail this.
        Assert.DoesNotContain(
            NoteLines(result.Error),
            line => line.Contains(WidgetConcept + ".md", StringComparison.Ordinal));
    }

    [Fact]
    public void Check_refuses_to_be_combined_with_no_code()
    {
        // The combination that used to exit 0 over an arbitrarily stale `code/` family. --check
        // regenerates over a COPY of the bundle; with --no-code that regeneration produces no `code`
        // concept and no manifest, so every `code/` file is copied forward untouched and cannot differ,
        // and the copy's .okfgen-manifest.json is byte-identical because nothing rewrote it. The floor
        // in DriftReport does not catch it either: ConceptGenerator always emits `overview`, so the
        // count is positive for every composition the CLI can build. And a note could not fix it --
        // this producer's README says a note never changes the exit code -- so a CI gate keyed on
        // `--check` stayed green for ever. Rejected, exactly as --check --reset is.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        // Drift the bundle can only see through the code stage: a member added to the source.
        WriteSource(repo, "src/Widget.cs", WidgetSource(AddedMember));

        var result = Run("generate", "--repo", repo, "--out", bundle, "--check", "--no-code");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--no-code", result.Error, StringComparison.Ordinal);

        // Not merely non-zero: the run must not have reported a clean bundle on the way out. Without
        // the rejection this printed "No drift" and exited 0 against exactly this drift.
        Assert.DoesNotContain("No drift", result.Output, StringComparison.Ordinal);

        // And the combination is refused rather than silently downgraded to a plain --check: nothing
        // was compared, so nothing was reported.
        Assert.DoesNotContain("drift:", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Dropping_include_internal_does_not_delete_the_concepts_it_stopped_covering()
    {
        // The end-to-end shape of the manifest-scope rule, through the shipped composition. `Hidden` is
        // declared internal, so it exists under --include-internal and not without it -- and its owning
        // file is read cleanly either way, which is what made its concept look settled and deleted.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle, "--include-internal").ExitCode);
        AssertPresent(bundle, HiddenConcept);

        // Run TWICE, because once is what a broken fix passes. The refusal keeps `Hidden` by carrying
        // its manifest entry forward; if the manifest that run writes records this narrow run's own
        // scope over that widened set, the second identical command compares equal scopes, sees no
        // narrowing, finds `Hidden` settled -- its file is read cleanly with or without the flag,
        // which is the whole asymmetry -- and deletes it. The reprieve lasted exactly one run.
        for (var run = 1; run <= 2; run++)
        {
            var narrowed = Run("generate", "--repo", repo, "--out", bundle, "--update");

            Assert.Equal(0, narrowed.ExitCode);
            AssertPresent(bundle, HiddenConcept);
            Assert.Contains("--include-internal", narrowed.Error, StringComparison.Ordinal);
        }

        var result = Run("generate", "--repo", repo, "--out", bundle, "--update");

        Assert.Equal(0, result.ExitCode);
        AssertPresent(bundle, HiddenConcept);
        Assert.Contains("--include-internal", result.Error, StringComparison.Ordinal);

        // Both halves: a writer that pruned nothing at all would pass the assertion above just as
        // happily. Re-running with the flag back on must leave the same bundle, pruning nothing and
        // saying nothing about scope.
        var widened = Run("generate", "--repo", repo, "--out", bundle, "--update", "--include-internal");

        Assert.Equal(0, widened.ExitCode);
        AssertPresent(bundle, HiddenConcept);
        Assert.DoesNotContain("wider scope", widened.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_refuses_to_be_combined_with_reset()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        var before = ProducerFixture.SnapshotFiles(bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--check", "--reset");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--check", result.Error, StringComparison.Ordinal);

        // Bytes, not a file count: a rejected run that nevertheless rewrote every concept in place
        // would keep the count identical and pass a weaker assertion.
        Assert.All(before, entry =>
        {
            var now = Path.Combine(bundle, entry.Key.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(now), $"'{entry.Key}' was deleted by a rejected run.");
            Assert.True(entry.Value.AsSpan().SequenceEqual(File.ReadAllBytes(now)), $"'{entry.Key}' was rewritten by a rejected run.");
        });
        Assert.Equal(before.Count, ProducerFixture.SnapshotFiles(bundle).Count);
    }

    [Fact]
    public void A_repo_url_that_is_not_an_absolute_http_url_is_rejected_before_anything_is_written()
    {
        // Both forms a forge displays and a user pastes. Each would otherwise produce a
        // successful-looking run indistinguishable from one given no --repo-url at all -- no
        // `resource` on any code concept, a repo-relative path on the `packages/`/`docs/` ones --
        // since the generator silently returns no permalink for anything that is not an absolute
        // http(s) URL.
        foreach (var malformed in new[] { "github.com/acme/demo", "git@github.com:acme/demo.git", "file:///srv/demo" })
        {
            using var workspace = NewWorkspace(out var repo, out var bundle);

            var result = Run("generate", "--repo", repo, "--out", bundle, "--repo-url", malformed);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("--repo-url", result.Error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(bundle), $"'{malformed}' was rejected but the run still created the bundle.");
        }
    }

    [Theory]
    // Accepted: the two schemes a forge blob URL can carry, scheme-insensitively, with or without a
    // path, and with the query string the generator later strips.
    [InlineData("https://github.com/acme/demo", true)]
    [InlineData("http://git.internal.example/acme/demo", true)]
    [InlineData("HTTPS://GitHub.com/acme/demo", true)]
    [InlineData("https://example.com", true)]
    [InlineData("https://example.com/acme/demo?ref=x", true)]
    // Rejected, and each for a reason that reaches a user: the form a forge displays, the form a
    // clone dialog offers, a scheme the validator would not classify as a URL, and nothing at all.
    [InlineData("github.com/acme/demo", false)]
    [InlineData("git@github.com:acme/demo.git", false)]
    [InlineData("ssh://git@github.com/acme/demo.git", false)]
    [InlineData("file:///srv/demo", false)]
    [InlineData("ftp://example.com/demo", false)]
    [InlineData("/srv/demo", false)]
    [InlineData("", false)]
    [InlineData(null, false)]

    // Two shapes the table omitted, both verified correct and neither proved by it. `javascript:` is
    // the scheme a permalink must never carry into a bundle a viewer will render. And a
    // scheme-relative `//host/path` is rejected for a reason worth having a row for rather than
    // relying on: .NET parses it as `Scheme="file"`, so it fails the http/https check as a quirk of
    // the parser rather than by an explicit rule, and a future parser change would flip it silently.
    [InlineData("javascript:alert(1)", false)]
    [InlineData("//github.com/acme/demo", false)]
    public void The_permalink_base_rule_is_one_definition_shared_by_the_generator_and_the_cli(string? repoUrl, bool expected)
    {
        // Pinned as a table because this rule now has two consumers who must not diverge: the
        // generator, which emits no `resource` at all when it fails, and the CLI, which refuses the
        // value at its boundary. They were briefly two copies that happened to agree; they are one
        // method now, and this is the definition that method is held to.
        Assert.Equal(expected, GenerateOptions.TryPermalinkBase(repoUrl, out var parsed));
        Assert.Equal(expected, parsed is not null);
    }

    [Fact]
    public void A_rev_without_a_repo_url_says_it_had_no_effect()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--rev", "main");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("note: --rev was supplied without --repo-url", result.Error, StringComparison.Ordinal);

        // And the note is not unconditional noise: supplying both says nothing about --rev.
        var both = Path.Combine(workspace.Path, "both");
        var quiet = Run("generate", "--repo", repo, "--out", both, "--repo-url", "https://example.com/acme/demo", "--rev", "main");

        Assert.Equal(0, quiet.ExitCode);
        Assert.DoesNotContain("--rev was supplied without", quiet.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_forwards_the_writer_notes_that_say_a_clean_result_was_weakened()
    {
        // The case where "No drift" is the whole of what an operator would otherwise see. A concept
        // sitting under the owned prefix that no manifest claims is copied forward untouched and
        // regenerating never produces it, so it cannot differ -- the comparison is clean and stays
        // clean for ever, while the bundle carries a file this producer will never prune. The
        // writer's note is the only signal that exists, and --check taking nothing but the concept
        // count off the run dropped it.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var handWritten = Path.Combine(bundle, "code", "csharp", "demo", "extra.md");
        File.WriteAllText(handWritten, string.Join('\n',
            "---",
            "type: Note",
            "title: Extra",
            "description: A concept a human wrote by hand under the owned prefix.",
            "---",
            "",
            "# Extra",
            "",
            "A concept a human wrote by hand under the owned prefix.",
            ""));

        // Settles the index files the new concept appears in, so the bundle is in the state an
        // ordinary update leaves and the check below measures the unowned file, not a stale index.
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle, "--update").ExitCode);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--check");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("No drift", result.Output, StringComparison.Ordinal);

        // Anchored to the note's own words, and required to be ONE line: separate Assert.Contains
        // calls over the whole of stderr would pass on any note plus any mention of the id anywhere,
        // and would survive a rewording that dropped the meaning entirely.
        Assert.Contains(
            NoteLines(result.Error),
            line => line.Contains("code/csharp/demo/extra", StringComparison.Ordinal)
                && line.Contains("no manifest claims it", StringComparison.Ordinal)
                && line.Contains("will never be pruned", StringComparison.Ordinal));
    }

    [Fact]
    public void Check_forwards_the_note_that_explains_a_drift_the_drift_line_cannot()
    {
        // The second half, and the honest correction to how this was first described: a source file
        // over --max-file-size does NOT produce a clean check. Its concepts are held back rather than
        // pruned, so no `.md` differs -- but `.okfgen-manifest.json` records which files the run
        // read, so the manifest differs and --check fails.
        //
        // Which is exactly why the note matters here too. Without it the operator sees one opaque
        // line about a machine-written JSON file and nothing at all about the cause: a source file
        // that was never read, and three concepts kept on the strength of that.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var widgetBytes = new FileInfo(Path.Combine(repo, "src", "Widget.cs")).Length;
        var result = Run("generate", "--repo", repo, "--out", bundle, "--check", "--max-file-size", (widgetBytes - 1).ToString());

        Assert.Equal(1, result.ExitCode);

        var drift = result.Output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("drift: ", StringComparison.Ordinal)).ToList();
        var only = Assert.Single(drift);
        Assert.Contains(GenerationManifest.FileName, only, StringComparison.Ordinal);

        Assert.Contains(
            NoteLines(result.Error),
            line => line.Contains("src/Widget.cs", StringComparison.Ordinal)
                && line.Contains("were absent from this run but kept", StringComparison.Ordinal)
                && line.Contains("may be unread rather than deleted", StringComparison.Ordinal));
    }

    /// <summary>Every <c>note: </c> line written to stderr, trimmed -- one string per note, so an assertion can require one note to carry the whole meaning.</summary>
    private static IReadOnlyList<string> NoteLines(string error) =>
    [
        .. error.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("note: ", StringComparison.Ordinal))
    ];

    // ---- the composition root's one piece of pure data logic ---------------------------------

    [Fact]
    public void The_ownership_join_turns_msbuild_compile_items_into_repository_relative_ownership()
    {
        // No MSBuild, no disk: ProjectInputs in, SourceOwnershipMap out. This join had zero
        // executable coverage anywhere in the solution, and a wrong one is quiet -- a missing or
        // misattributed package -> namespace link, not a failure.
        var repo = Path.Combine(Path.GetTempPath(), "okfgen-join-fixture");
        var alpha = Path.Combine(repo, "src", "Alpha", "Alpha.csproj");
        var beta = Path.Combine(repo, "src", "Beta", "Beta.csproj");

        var map = GenerateRun.Attribution(
            repo,
            [
                // Deliberately not in Ordinal order, so the "first .csproj wins" rule below is the
                // map's rule and not the order this list happened to be built in.
                Inputs(beta, [Path.Combine(repo, "src", "Beta", "Beta.cs"), Path.Combine(repo, "shared", "Shared.cs")]),
                Inputs(alpha, [Path.Combine(repo, "src", "Alpha", "Alpha.cs"), Path.Combine(repo, "shared", "Shared.cs")]),
            ],
            _ => { });

        Assert.NotNull(map);
        Assert.Equal("src/Alpha/Alpha.csproj", map.OwnerOf("src/Alpha/Alpha.cs"));
        Assert.Equal("src/Beta/Beta.csproj", map.OwnerOf("src/Beta/Beta.cs"));

        // §5.1: a file two projects compile belongs to the Ordinal-first .csproj, and the other is
        // still reported rather than the concept being duplicated.
        Assert.Equal("src/Alpha/Alpha.csproj", map.OwnerOf("shared/Shared.cs"));
        Assert.Equal(new[] { "src/Alpha/Alpha.csproj", "src/Beta/Beta.csproj" }, map.ClaimantsOf("shared/Shared.cs"));

        Assert.Null(map.OwnerOf("src/Gamma/Gamma.cs"));
    }

    [Fact]
    public void The_ownership_join_supplies_no_map_at_all_when_msbuild_answered_for_nothing()
    {
        // Not an empty map: an empty one attributes nothing AND suppresses the note that says why,
        // leaving the operator with "N containers unattributed" -- the symptom instead of the cause.
        var notes = new List<string>();

        Assert.Null(GenerateRun.Attribution(Path.GetTempPath(), [], notes.Add));
        Assert.Contains(notes, n => n.Contains("source-ownership map", StringComparison.Ordinal));
    }

    /// <summary>One project's MSBuild answer, with only the two fields this join reads filled in meaningfully.</summary>
    private static ProjectInputs Inputs(string projectPath, string[] compileFiles) =>
        new(projectPath, Path.GetFileNameWithoutExtension(projectPath), compileFiles, [], string.Empty, "14", true, false, "Library", "net10.0");

    [Fact]
    public void A_project_reported_compiled_that_owns_none_of_its_files_is_named_rather_than_passed_over()
    {
        // A Library whose every `Compile` item SourceFileGate refused compiles from NO syntax tree,
        // and an empty library compilation has zero diagnostics -- so RoslynResolver reports it
        // Compiled, owns none of its files, and the name-matching baseline carries them exactly as it
        // carries a failed project's. The reporting used to print nothing for it, which is not a
        // silent gap but an affirmatively wrong statement about the run. (An Exe would give CS5001
        // and be reported as CompilationHadErrors; a Library gives nothing.)
        //
        // Pure data, like the ownership-join tests above: no MSBuild, no disk, no gate. What is
        // pinned is the CONCLUSION -- reported compiled, owns none of its own items -- not a second
        // copy of the gate's rules.
        var repo = Path.Combine(Path.GetTempPath(), "okfgen-vacuous-compilation-fixture");
        var refused = Path.Combine(repo, "src", "Big", "Big.csproj");
        var healthy = Path.Combine(repo, "src", "Small", "Small.csproj");
        var notes = new List<string>();

        // The `owns` predicate is exactly what the gate leaves behind: the healthy project's file
        // reached a syntax tree and is owned; the refused project's never did.
        GenerateRun.ReportProjects(
            repo,
            [
                new RoslynProjectReport(refused, RoslynProjectAvailability.Compiled, string.Empty),
                new RoslynProjectReport(healthy, RoslynProjectAvailability.Compiled, string.Empty),
            ],
            [
                Inputs(refused, [Path.Combine(repo, "src", "Big", "Big.cs")]),
                Inputs(healthy, [Path.Combine(repo, "src", "Small", "Small.cs")]),
            ],
            path => string.Equals(path, "src/Small/Small.cs", StringComparison.Ordinal),
            notes.Add);

        Assert.Contains(
            notes,
            n => n.Contains("src/Big/Big.csproj", StringComparison.Ordinal)
                && n.Contains("owns none of its files", StringComparison.Ordinal));

        // The half that keeps this from being satisfied by "note every compiled project": the one
        // whose file IS owned is not named at all.
        Assert.DoesNotContain(notes, n => n.Contains("src/Small/Small.csproj", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_with_no_compile_items_at_all_is_not_reported_as_a_refused_compilation()
    {
        // The other way to own none of your files: declare none. `Any` is false for an EMPTY
        // `Compile` set exactly as it is for one the gate refused entirely, and a packaging or
        // targets-only project -- Microsoft.Build.NoTargets, EnableDefaultCompileItems=false --
        // legitimately has none, compiles clean, and is healthy. Reporting it would state a refusal
        // that did not occur and a `## Calls` degradation for a project with no links to lose.
        var repo = Path.Combine(Path.GetTempPath(), "okfgen-empty-compile-set-fixture");
        var packaging = Path.Combine(repo, "build", "Packaging.csproj");
        var notes = new List<string>();

        GenerateRun.ReportProjects(
            repo,
            [new RoslynProjectReport(packaging, RoslynProjectAvailability.Compiled, string.Empty)],
            [Inputs(packaging, [])],
            _ => false,
            notes.Add);

        Assert.Empty(notes);
    }

    // ---- the completeness report -------------------------------------------------------------

    [Fact]
    public void Every_run_reports_what_it_covered_and_does_it_on_stderr()
    {
        // The property is UNCONDITIONALITY, which is why this asserts on the ordinary run and not on
        // a broken one. Every other account this producer gives of itself is a note gated on its own
        // trigger, so an operator reading a run with no notes cannot tell "nothing to report" from
        // "the mechanism did not fire". Measured at HEAD, on this fixture: a --max-file-size below
        // Widget.cs exited 0 having printed nothing at all beyond `Wrote 2 concept(s)`, and the plain
        // run below printed one generic note about the ownership map and nothing else -- neither said
        // that no project file was found or that every call link is a name match.
        //
        // stderr and not stdout: stdout carries the run's RESULT, which a CI gate reads and which
        // Check_passes_on_a_bundle_that_matches_its_repository asserts on. The second assertion is
        // not decoration -- it is the one that keeps this from becoming an output change.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("run: 1 source file(s) visited, all extracted", result.Error, StringComparison.Ordinal);
        Assert.Contains("the traversal visited every eligible file", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("run: ", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_repository_with_no_project_file_says_so_instead_of_leaving_it_to_be_inferred()
    {
        // The fixture repository deliberately carries no `.csproj`, which is the shape that used to
        // pass through the Roslyn stage's `if (projectPaths.Count > 0)` guard with no `else`: every
        // call edge falls to the name-matching baseline and the run said nothing at all about it.
        // The fragment asserted is the CAUSE, not merely that something was printed -- "no project
        // file was detected" and "by name matching for the other 1" would both have to be produced
        // for the wrong reason to pass this by accident.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("no project file was detected, so no compilation was built", result.Error, StringComparison.Ordinal);
        Assert.Contains("the exact resolver covered 0 of 1 analysed file(s), and the other 1 fell to name matching", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_family_nothing_links_down_to_is_reported_rather_than_left_for_the_validator()
    {
        // The spine fails COMPLETELY here: with no source-ownership map no package links down to a
        // namespace, so 100% of the `code` family is unreachable from `overview` -- and `okf validate`
        // stays silent, because an unreachable concept is not a dangling link. The fixture reaches it
        // with an npm package and no `.csproj`.
        //
        // At HEAD this fixture did print the generic "no source-ownership map" note, so it is not the
        // noteless variant of the shape (that one needs zero package manifests, and prints literally
        // nothing). What NOTHING said, in either variant, is the consequence asserted below: that the
        // whole `code` family the run just wrote cannot be reached from `overview`.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("0 of 3 `code` concept(s) are reachable from `overview`", result.Error, StringComparison.Ordinal);
        Assert.Contains("nothing reaches the others from `overview`", result.Error, StringComparison.Ordinal);
        Assert.Contains("`okf validate` does not report because nothing dangles", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_the_cap_refused_is_named_with_its_cause_and_not_only_counted()
    {
        // §2.3: the output report lists the unanalysed files with their cause, because that is what
        // distinguishes "symbol deleted" from "file not read". A count alone leaves an operator with
        // a repository of two thousand files and no way to find the one that dropped out.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        var widgetBytes = new FileInfo(Path.Combine(repo, "src", "Widget.cs")).Length;

        var result = Run("generate", "--repo", repo, "--out", bundle, "--max-file-size", (widgetBytes - 1).ToString());

        Assert.Equal(0, result.ExitCode);
        // "visited", not "read", and this fixture is exactly why the noun matters: RunStatus.Skipped
        // records every ATTEMPTED file's outcome, so the count includes a file the cap refused to open.
        // The line used to read "1 source file(s) read: 1 skipped, over --max-file-size" -- it claimed
        // to have read the one file it had just said it did not, on the degraded run the report exists
        // for, and in the direction that flatters the run.
        Assert.Contains("1 source file(s) visited: 1 skipped, over --max-file-size", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("source file(s) read", result.Error, StringComparison.Ordinal);
        Assert.Contains("run:   - src/Widget.cs: skipped, over --max-file-size", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_no_code_run_still_reports_and_says_the_stage_did_not_run()
    {
        // A run that analysed nothing is exactly the run whose silence is hardest to read, so it
        // reports too. It also must not claim a traversal or a resolution it never attempted, which
        // is what the second assertion pins.
        //
        // The third and fourth assertions close a clause that was FALSE. This line used to end
        // "Nothing about the rest of this bundle is affected." Measured end to end: generate, then
        // rerun with --update --no-code, and `packages/demo.md` loses the `## Contains` section the
        // first run wrote. With no graph, ConceptGenerator takes its CodeFamily.Empty branch, so
        // AttributePackages -- which owns the only note that would mention the loss -- is never called
        // at all, and every package concept is built with an empty child list. That is the same hazard
        // --no-msbuild's help text spells out, and --check --no-code is refused while --update
        // --no-code is not.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        var result = Run("generate", "--repo", repo, "--out", bundle, "--no-code");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("run: the code stage did not run (--no-code)", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("the traversal", result.Error, StringComparison.Ordinal);
        Assert.Contains("The rest of the bundle is NOT unaffected", result.Error, StringComparison.Ordinal);
        Assert.Contains("under --update that overwrites the links a previous run wrote", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_healthy_run_reports_one_line_of_five_clauses_and_names_no_file()
    {
        // The other edge of the same predicate, and the one a report like this fails on: a note that
        // fires on a healthy run is worse than the silence it replaces. Driven through the pure
        // overload because a genuinely healthy run needs a restored project and an MSBuild
        // invocation, which no test in this file makes.
        //
        // What is pinned below is one line of exactly five clauses. That is NARROWER than "the clean
        // case must not become a paragraph": five clauses can each grow without limit and nothing here
        // notices. What it does catch is a sixth clause, which is the shape a segment gets added in.
        // It replaced a character bound, which this test
        // carried until round 2 and which did not bound anything. `line.Length <= 320` passed only
        // because this synthetic fixture has single-digit counts (298 characters); the healthy line
        // producers/README.md publishes, measured over OkfProducer.Core, is 326 without the `run: `
        // prefix, so the guard and the documented reality already disagreed. It also pinned the wrong
        // quantity: characters move with count MAGNITUDE, not with clause count, so a four-digit file
        // count plus a four-digit concept count adds ~10 characters to the identical five clauses and
        // would fail on a large repository for a reason that has nothing to do with noise. A sixth
        // clause is the thing worth catching, and that is what this counts.
        var status = new RunStatus(true, [("src/A.cs", FileStatus.Extracted), ("src/B.cs", FileStatus.Extracted), ("src/C.cs", FileStatus.Extracted)]);

        var lines = GenerateRun.Summarize(
            noMsBuild: false,
            status,
            projectsDetected: 2,
            [Compiled("a.csproj"), Compiled("b.csproj")],
            _ => true,
            LinkedConcepts());

        var line = Assert.Single(lines);
        Assert.Contains("3 source file(s) visited, all extracted", line, StringComparison.Ordinal);
        Assert.Contains("the traversal visited every eligible file", line, StringComparison.Ordinal);
        Assert.Contains("2 project file(s) detected and 2 of 2 in the compiled closure built cleanly", line, StringComparison.Ordinal);
        Assert.Contains("the exact resolver covered 3 of 3 analysed file(s), and the other 0 fell to name matching", line, StringComparison.Ordinal);
        Assert.Contains("all 2 `code` concept(s) are reachable from `overview`", line, StringComparison.Ordinal);
        Assert.Equal(5, line.Split("; ", StringSplitOptions.None).Length);
    }

    [Fact]
    public void A_truncated_traversal_is_reported_even_though_no_file_failed()
    {
        // The finding this closes: `RunStatus.TraversalComplete` had exactly one production consumer,
        // inside `BundleWriter`'s refusal to prune, which `Reconcile` returns short of whenever there
        // is no previous manifest or no candidate. A first run, a `--reset` run, or any run whose id
        // set did not shrink therefore COMPUTED the false and threw it away.
        //
        // Reachable, measured on this host: a directory junction pointing at one of its own ancestors
        // makes the code stage's walk throw before it has listed a single file, so the run writes
        // `overview` alone and exits 0 -- with or without a root `*.sln`. (RepositoryScanner's own
        // recursive walk no longer aborts on the same cycle -- it skips a link instead of following it
        // -- so the sln's presence no longer changes which stage hits the cycle first. That is a
        // property of the code stage's walk, not of this report, which is why this test drives the
        // values.)
        var truncated = GenerateRun.Summarize(
            noMsBuild: false,
            new RunStatus(false, []),
            projectsDetected: 0,
            [],
            owns: null,
            []);

        var truncatedLine = Assert.Single(truncated);
        Assert.Contains("THE TRAVERSAL DID NOT COMPLETE", truncatedLine, StringComparison.Ordinal);

        // The other four clauses of this exact line, which nothing asserted until round 2: grepped
        // across producers/tests, producers/README.md and docs/, all three of the fragments below had
        // ZERO occurrences, so any of them could have been reworded to something false with the suite
        // staying green. This is the showcase degraded output -- the shape the whole report exists for
        // -- and only its shout was witnessed.
        Assert.Contains("no source file was visited", truncatedLine, StringComparison.Ordinal);
        Assert.Contains("no project file was detected, so no compilation was built", truncatedLine, StringComparison.Ordinal);
        Assert.Contains("no file was analysed, so no call was resolved either way", truncatedLine, StringComparison.Ordinal);
        Assert.Contains("no `code` concept was generated", truncatedLine, StringComparison.Ordinal);

        // The other half, without which the assertion above would also hold for a build that shouts
        // it on every run.
        var complete = Assert.Single(GenerateRun.Summarize(
            noMsBuild: false,
            new RunStatus(true, []),
            projectsDetected: 0,
            [],
            owns: null,
            []));

        Assert.Contains("the traversal visited every eligible file", complete, StringComparison.Ordinal);
        Assert.DoesNotContain("DID NOT COMPLETE", complete, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_that_skipped_msbuild_says_its_projects_were_never_queried()
    {
        // `--no-msbuild` already has its own note, and this does not replace it: the note says what
        // the flag costs and how to get it back, the report says how many projects were left out.
        // Without this branch the same run would read "1 project file(s) detected and 0 of 0 in the
        // compiled closure built cleanly", which is true of the numbers and misleading about the run.
        var lines = GenerateRun.Summarize(
            noMsBuild: true,
            new RunStatus(true, [("src/A.cs", FileStatus.Extracted)]),
            projectsDetected: 1,
            [],
            owns: null,
            []);

        var line = Assert.Single(lines);
        Assert.Contains("1 project file(s) detected but none was queried (--no-msbuild)", line, StringComparison.Ordinal);
        Assert.DoesNotContain("built cleanly", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_reported_compiled_that_owns_none_of_its_files_counts_as_name_matched()
    {
        // The resolution fraction is asked of the resolver file by file rather than derived from the
        // project verdicts, and this is the case that separates the two: a compilation built from no
        // syntax tree at all -- every `Compile` item over the cap, behind a link, or absent -- has no
        // errors, is reported `Compiled`, and resolves nothing. Deriving the fraction from the
        // verdict would report those two files as exact.
        var lines = GenerateRun.Summarize(
            noMsBuild: false,
            new RunStatus(true, [("src/A.cs", FileStatus.Extracted), ("src/B.cs", FileStatus.PartiallyExtracted)]),
            projectsDetected: 1,
            [Compiled("a.csproj")],
            _ => false,
            []);

        var line = Assert.Single(lines);
        Assert.Contains("1 project file(s) detected and 1 of 1 in the compiled closure built cleanly", line, StringComparison.Ordinal);
        Assert.Contains("the exact resolver covered 0 of 2 analysed file(s), and the other 2 fell to name matching", line, StringComparison.Ordinal);
    }

    [Fact]
    public void The_unanalysed_listing_stops_at_ten_and_says_how_many_it_did_not_name()
    {
        // Unbounded is not an option: one generated tree can put thousands of files over the cap at
        // once, and a report nobody can read is the noise this whole line exists to avoid. The
        // remainder count is what keeps the truncation from being a second silence.
        var skipped = Enumerable.Range(0, 12)
            .Select(i => ($"src/File{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}.cs", FileStatus.SkippedTooLarge))
            .ToList();

        var lines = GenerateRun.Summarize(
            noMsBuild: false,
            new RunStatus(true, skipped),
            projectsDetected: 0,
            [],
            owns: null,
            []);

        Assert.Equal(12, lines.Count);
        Assert.Contains("12 source file(s) visited: 12 skipped, over --max-file-size", lines[0], StringComparison.Ordinal);
        Assert.Equal("  - src/File0.cs: skipped, over --max-file-size", lines[1]);
        Assert.Equal("  - src/File9.cs: skipped, over --max-file-size", lines[10]);
        Assert.Equal("  - ... and 2 more", lines[11]);
    }

    [Fact]
    public void An_inaccessible_directory_is_named_in_the_unanalysed_list_without_inflating_the_visited_count()
    {
        // E5: RunStatus.InaccessibleDirectories is a separate list from Skipped on purpose -- a
        // directory is not a file this run attempted, so folding it into Skipped would inflate the
        // "N source file(s) visited" count below, which this test's real point is to disprove. §2.3
        // still asks for the cause to be named, so it rides the same unanalysed listing and the same
        // UnanalysedFilesListed cap as a per-file skip, just after the per-file entries.
        var status = new RunStatus(false, [("src/ok.cs", FileStatus.Extracted)]) { InaccessibleDirectories = ["locked"] };

        var lines = GenerateRun.Summarize(
            noMsBuild: false,
            status,
            projectsDetected: 0,
            [],
            owns: null,
            []);

        Assert.Contains("1 source file(s) visited, all extracted", lines[0], StringComparison.Ordinal);
        Assert.Contains("THE TRAVERSAL DID NOT COMPLETE", lines[0], StringComparison.Ordinal);
        Assert.Contains("  - locked/: skipped, directory not readable", lines);
    }

    [Fact]
    public void A_directory_link_is_named_in_the_unanalysed_list_and_leaves_the_traversal_complete()
    {
        // #118: RunStatus.LinkedDirectories rides the same listing as an inaccessible directory, and for
        // the same reason is not a visited file. Unlike one, it does NOT flip TraversalComplete -- the
        // pruning gate keys off that -- so the traversal line must still say it completed.
        var status = new RunStatus(true, [("src/ok.cs", FileStatus.Extracted)]) { LinkedDirectories = ["src/alias"] };

        var lines = GenerateRun.Summarize(
            noMsBuild: false,
            status,
            projectsDetected: 0,
            [],
            owns: null,
            []);

        Assert.False(status.IsComplete);
        Assert.Contains("1 source file(s) visited, all extracted", lines[0], StringComparison.Ordinal);
        Assert.Contains("the traversal visited every eligible file", lines[0], StringComparison.Ordinal);
        Assert.Contains("  - src/alias/: skipped, directory is a link, not entered", lines);
    }

    [Fact]
    public void Reachability_uses_the_validators_own_resolver_and_not_a_hand_rolled_prefix_strip()
    {
        // The doc comment claims the walk "gives the validator's own answer". Half that answer is
        // `ConceptLink.Resolve` decodes segments and strips queries and fragments. The
        // walk follows the same root-relative document keys that the bundle resolves (§6).
        var lines = GenerateRun.Summarize(
            noMsBuild: false,
            new RunStatus(true, [("src/A.cs", FileStatus.Extracted)]),
            projectsDetected: 0,
            [],
            owns: null,
            [
                ReportConcept("overview", "# r\n\n## Contains\n\n- [p](/packages/p.md)\n"),
                ReportConcept("packages/p", "# p\n\n## Contains\n\n- [n](/code/csharp/%6E.md#types)\n"),
                ReportConcept("code/csharp/n", "# n\n\n## Contains\n\n- [t](/code/csharp/n/t.md?view=1)\n"),
                ReportConcept("code/csharp/n/t", "# t\n"),
            ]);

        Assert.Contains("all 2 `code` concept(s) are reachable from `overview`", Assert.Single(lines), StringComparison.Ordinal);
    }

    /// <summary>A project that built cleanly, which is all these report tests need of one.</summary>
    private static RoslynProjectReport Compiled(string projectPath) =>
        new(projectPath, RoslynProjectAvailability.Compiled, string.Empty);

    /// <summary>
    /// The spine as a healthy run produces it: <c>overview</c> down to a package, the package down to
    /// a namespace, the namespace down to a type. Three hops, because reachability is walked and not
    /// re-derived, and a one-hop fixture would pass for a walk that never recursed.
    /// </summary>
    private static IReadOnlyList<GeneratedConcept> LinkedConcepts() =>
    [
        ReportConcept("overview", "# r\n\n## Contains\n\n- [p](/packages/p.md)\n"),
        ReportConcept("packages/p", "# p\n\n## Contains\n\n- [n](/code/csharp/n.md)\n"),
        ReportConcept("code/csharp/n", "# n\n\n## Contains\n\n- [t](/code/csharp/n/t.md)\n"),
        ReportConcept("code/csharp/n/t", "# t\n"),
    ];

    private static GeneratedConcept ReportConcept(string id, string body) =>
        new(ConceptId.Parse(id), OkfDocumentBuilder.ForType("Concept").Title(id).Description("d").Body(body).Build());

    [Fact]
    public void Check_help_carries_the_whole_exclusion_list()
    {
        // BundleDrift owns that sentence because §6.2 requires the exclusion list to be closed and
        // visible to the operator rather than a property of whatever the implementation happens to do.
        // Compared with whitespace collapsed, since the help renderer wraps to the console width.
        var result = Run("generate", "--help");

        // `--help` is a successful invocation, not a refused one, and this file's every other test
        // says so about its own run. Both `--help` tests here asserted only the text, so a regression
        // that printed the whole help and then exited non-zero -- a shell script's `okfgen --help ||
        // exit 1` breaking for nobody's benefit -- had nothing to fail.
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(Collapse(BundleDrift.CheckDescription), Collapse(result.Output), StringComparison.Ordinal);
    }

    [Fact]
    public void The_help_keeps_the_clauses_that_make_its_two_hazard_sentences_true()
    {
        // Nothing in this repository pinned user-facing help text, and this branch shipped three
        // false sentences that lived exactly there -- "no process is spawned", and
        // --max-file-size's unqualified "a larger file is skipped and counted". A correction to one
        // of those moved rather than propagated four separate times, because the only thing holding
        // the text was prose review.
        //
        // What is asserted is the CLAUSE that makes each sentence true, not the sentence: a
        // substring long enough to be specific to the qualification and short enough to survive the
        // rest being reworded. Dropping the qualification -- back to "A larger file is skipped and
        // counted, which makes the run partial", or back to "no process is spawned" -- turns this
        // red. README prose is deliberately NOT pinned here: it changes for good reasons, and a
        // substring test over it would be noise.
        var result = Run("generate", "--help");
        var help = Collapse(result.Output);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("but drops an over-cap item silently", help, StringComparison.Ordinal);
        Assert.Contains(
            "It does not make the run process-free: `git` still runs in the scanned tree",
            help,
            StringComparison.Ordinal);

        // The clause that used to ride beside the first one, unpinned and false: the sentence ended
        // "nothing reports it, and the project simply fails to compile", which holds at neither
        // branch. A dropped file nothing else uses leaves a clean compilation reported `Compiled`,
        // and a project whose every item was dropped IS reported -- by ReportProjects' second note,
        // added in the same commit as the sentence denying it. The replacement makes no claim about
        // the compilation at all, and this pins the refusal to make one.
        Assert.Contains(
            "any consequence this run can see is reported by its per-project notes",
            help,
            StringComparison.Ordinal);
    }

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    // ---- the fixture repository -------------------------------------------------------------

    /// <summary>
    /// A repository with one npm package, one public type carrying one public method, one
    /// <c>internal</c> type, and one type under <c>tests/</c> -- one occurrence of each thing a §9 flag
    /// switches on, and deliberately <b>no</b> <c>.csproj</c>, so no test here spawns
    /// <c>dotnet msbuild</c>.
    /// </summary>
    private static ProducerFixture.TempDir NewWorkspace(out string repoPath, out string bundlePath)
    {
        var workspace = new ProducerFixture.TempDir();
        repoPath = Path.Combine(workspace.Path, "demo-repo");
        bundlePath = Path.Combine(workspace.Path, "bundle");

        Directory.CreateDirectory(repoPath);
        File.WriteAllText(
            Path.Combine(repoPath, "package.json"),
            """{ "name": "demo-lib", "description": "The one package of the CLI fixture repository." }""");

        WriteSource(repoPath, "src/Widget.cs", WidgetSource());
        WriteSource(repoPath, "tests/Probe.cs", ProbeSource);

        return workspace;
    }

    private const string WidgetHead = """
        namespace Demo;

        internal class Hidden
        {
        }

        /// <summary>The one type this fixture repository declares.</summary>
        public class Widget
        {
            /// <summary>Runs the widget.</summary>
            public void Run()
            {
            }
        """;

    private const string ProbeSource = """
        namespace Probes;

        /// <summary>A type under tests/, so it is out of scope unless --include-tests is passed.</summary>
        public class Probe
        {
            /// <summary>Pokes the widget.</summary>
            public void Poke()
            {
            }
        }
        """;

    /// <summary>A second public method for <c>Widget</c>, which is the drift <c>--check</c> must find.</summary>
    private const string AddedMember =
        "\n    /// <summary>Added by a test, so the source moves on.</summary>\n"
        + "    public void Added()\n    {\n    }\n";

    private static string WidgetSource(string extraMembers = "") => WidgetHead + extraMembers + "\n}\n";

    /// <summary>
    /// Writes one source file with <c>\n</c> endings whatever git checked this test file out with, so
    /// nothing here depends on the working tree's line-ending configuration.
    /// </summary>
    private static void WriteSource(string repoPath, string relativePath, string source)
    {
        var path = Path.Combine(repoPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, source.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    private static void Commit(string repoPath)
    {
        ProducerFixture.RequireGit();
        ProducerFixture.Git(repoPath, "init", "-q");
        ProducerFixture.Git(repoPath, "config", "user.email", "cli-tests@example.invalid");
        ProducerFixture.Git(repoPath, "config", "user.name", "CLI Tests");
        ProducerFixture.Git(repoPath, "config", "commit.gpgsign", "false");
        ProducerFixture.Git(repoPath, "add", "-A");
        ProducerFixture.Git(repoPath, "commit", "-q", "-m", "fixture");

        Assert.True(ProducerFixture.IsInsideGitRepository(repoPath), "the fixture repository was initialised but has no resolvable HEAD.");
    }

    private static void CommitAndDetach(string repoPath)
    {
        Commit(repoPath);
        ProducerFixture.Git(repoPath, "checkout", "--detach", "-q");

        Assert.Null(GitRevision.CurrentBranch(repoPath));
    }


    [Fact]
    public void TypeScript_repository_generates_a_valid_bundle_with_only_unambiguous_name_links()
    {
        using var workspace = new ProducerFixture.TempDir();
        var repo = Directory.CreateDirectory(Path.Combine(workspace.Path, "repo")).FullName;
        var bundle = Path.Combine(workspace.Path, "bundle");
        File.WriteAllText(Path.Combine(repo, "main.ts"), """
            export type Result = number;
            export class Runner {
                run(): Result {
                    ambiguous();
                    csharpOnly();
                    external();
                    return helper() + this.finish();
                }
                finish(): Result { return 1; }
                private hidden(): Result { return 0; }
            }
            export function helper(): Result { return 1; }
            export function ambiguous(): void { }
            """);
        File.WriteAllText(Path.Combine(repo, "other.ts"), "export function ambiguous(): void {}");
        File.WriteAllText(Path.Combine(repo, "Runner.cs"), "public class Runner { public void helper() { } public void csharpOnly() { } }");

        var result = Run("generate", "--repo", repo, "--out", bundle, "--no-msbuild");

        Assert.True(result.ExitCode == 0, result.Error);
        AssertPresent(bundle, "code/typescript/main/result");
        AssertPresent(bundle, "code/typescript/main/runner");
        AssertPresent(bundle, "code/typescript/main/helper");
        Assert.False(File.Exists(ConceptPath(bundle, "code/typescript/main/runner/hidden")));
        var body = File.ReadAllText(ConceptPath(bundle, "code/typescript/main/runner/run"));
        Assert.Contains("](/code/typescript/main/helper.md)", body, StringComparison.Ordinal);
        Assert.Contains("](/code/typescript/main/runner/finish.md)", body, StringComparison.Ordinal);
        Assert.Contains("## Calls (unresolved)", body, StringComparison.Ordinal);
        Assert.Contains("`ambiguous`", body, StringComparison.Ordinal);
        Assert.Contains("`csharpOnly`", body, StringComparison.Ordinal);
        Assert.Contains("`external`", body, StringComparison.Ordinal);
        Assert.DoesNotContain("](/code/csharp/", body, StringComparison.Ordinal);
        Assert.DoesNotContain("](/code/typescript/other/ambiguous.md)", body, StringComparison.Ordinal);

        var validation = Run("validate", "--okf", bundle);
        Assert.Equal(0, validation.ExitCode);
        Assert.Contains("0 error(s)", validation.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void TypeScript_function_and_same_named_module_have_separate_concepts()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        var src = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
        var utils = Directory.CreateDirectory(Path.Combine(src, "utils")).FullName;
        File.WriteAllText(Path.Combine(src, "utils.ts"), "export function format() {}");
        File.WriteAllText(Path.Combine(utils, "format.ts"), "export function render() {}");

        var result = Run("generate", "--repo", repo, "--out", bundle, "--no-msbuild");

        Assert.True(result.ExitCode == 0, result.Error);
        AssertPresent(bundle, "code/typescript/src/utils/format");
        AssertPresent(bundle, "code/typescript/src/utils/format-2");
        AssertPresent(bundle, "code/typescript/src/utils/format-2/render");
        Assert.DoesNotContain("## Contains", File.ReadAllText(ConceptPath(bundle, "code/typescript/src/utils/format")), StringComparison.Ordinal);
    }

    [Fact]
    public void TypeScript_class_and_same_named_folder_keep_their_own_children()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);
        var src = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
        var utils = Directory.CreateDirectory(Path.Combine(src, "utils", "Format")).FullName;
        File.WriteAllText(Path.Combine(src, "utils.ts"), "export class Format { method() {} }");
        File.WriteAllText(Path.Combine(utils, "render.ts"), "export function render() {}");

        var result = Run("generate", "--repo", repo, "--out", bundle, "--no-msbuild");

        Assert.True(result.ExitCode == 0, result.Error);
        AssertPresent(bundle, "code/typescript/src/utils/format/method");
        AssertPresent(bundle, "code/typescript/src/utils/format-2/render/render");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Npm_manifest_makes_all_TypeScript_concepts_reachable_from_overview(bool noMsBuild)
    {
        using var workspace = new ProducerFixture.TempDir();
        var repo = Directory.CreateDirectory(Path.Combine(workspace.Path, "repo")).FullName;
        var bundle = Path.Combine(workspace.Path, "bundle");
        var src = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
        File.WriteAllText(Path.Combine(repo, "package.json"), """{"name":"web-app"}""");
        File.WriteAllText(Path.Combine(src, "main.ts"), "export function render() {}");

        var result = noMsBuild
            ? Run("generate", "--repo", repo, "--out", bundle, "--no-msbuild")
            : Run("generate", "--repo", repo, "--out", bundle);

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Contains("all 2 `code` concept(s) are reachable from `overview`", result.Error, StringComparison.Ordinal);
        Assert.Contains("](/code/typescript/src/main.md)", File.ReadAllText(ConceptPath(bundle, "packages/web-app")), StringComparison.Ordinal);
        Assert.DoesNotContain("source-ownership map", result.Error, StringComparison.Ordinal);
        var validation = Run("validate", "--okf", bundle);
        Assert.Equal(0, validation.ExitCode);
        Assert.Contains("0 error(s)", validation.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/widget.test.ts")]
    [InlineData("src/widget.spec.ts")]
    [InlineData("src/widget.test.tsx")]
    [InlineData("src/widget.spec.tsx")]
    [InlineData("src/__tests__/widget.ts")]
    [InlineData("src/__mocks__/widget.ts")]
    public void TypeScript_test_sources_require_include_tests(string path)
    {
        using var workspace = new ProducerFixture.TempDir();
        var snapshot = new RepositorySnapshot(workspace.Path, "repo", [], []);

        Assert.False(FileEligibility.IsEligible(path, snapshot, ScopeOptions.Default));
        Assert.True(FileEligibility.IsEligible(path, snapshot, ScopeOptions.Default with { IncludeTests = true }));
    }

    [Fact]
    public void TypeScript_declaration_files_stay_out_of_scope_even_with_include_tests()
    {
        using var workspace = new ProducerFixture.TempDir();
        var snapshot = new RepositorySnapshot(workspace.Path, "repo", [], []);

        Assert.False(FileEligibility.IsEligible("src/widget.d.ts", snapshot, ScopeOptions.Default with { IncludeTests = true }));
    }

    [Fact]
    public void The_validate_verb_reports_a_conformant_bundle_and_exits_zero()
    {
        // Nothing in the solution called Run("validate", ...) at all, so everything the composition
        // root wires for this verb -- the option name, the diagnostic lines, the count line, the
        // IsConformant ternary and the BundleLoadException branch -- was held by no test, while this
        // class's own doc claimed it exercises "the shipped composition, in process".
        // BundleValidationRunnerTests covers the runner; these four cover the CLI around it.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var result = Run("validate", "--okf", bundle);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("0 error(s)", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_validate_verb_exits_one_on_a_bundle_that_is_not_conformant()
    {
        // The other side of the ternary, so inverting it fails one of the two rather than neither.
        // A frontmatter block that is not a mapping breaks §11.1, so this is an error and not a warning
        // (a missing `type` is only a warning, §3.2) -- warnings would not separate the branches.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);
        File.WriteAllText(Path.Combine(bundle, "broken.md"), "---\n- not a mapping\n---\n\nbody\n");

        var result = Run("validate", "--okf", bundle);

        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public void The_validate_verb_reports_an_unloadable_bundle_on_stderr_and_exits_one()
    {
        // The catch (BundleLoadException) branch. Dropping it turns a missing bundle from a reported
        // error into an unhandled exception, and no test noticed.
        using var workspace = NewWorkspace(out _, out var bundle);

        var result = Run("validate", "--okf", Path.Combine(bundle, "does-not-exist"));

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith("error: ", result.Error, StringComparison.Ordinal);
    }

    [DenyAceFact]
    public void The_generate_verb_reports_an_unreadable_repository_root_on_stderr_and_exits_one()
    {
        // I1 (E3 fix round 1): the one deliberate exception to the scanner's permissiveness -- an
        // unreadable repository ROOT still aborts the whole run -- reaches the operator as an ordinary
        // `error: ...` line and exit code 1, through OkfgenCli.Generate's existing
        // `InvalidOperationException or OkfException or IOException or UnauthorizedAccessException`
        // catch, not as an unhandled exception.
        using var workspace = NewWorkspace(out var repo, out var bundle);

        using (DenyAce.Deny(repo, isDirectory: true))
        {
            var result = Run("generate", "--repo", repo, "--out", bundle);

            Assert.Equal(1, result.ExitCode);
            Assert.StartsWith("error: ", result.Error, StringComparison.Ordinal);
            Assert.Contains(repo, result.Error, StringComparison.Ordinal);
        }
    }

    [UnixPermissionFact]
    public void The_generate_verb_reports_an_unreadable_repository_root_on_stderr_and_exits_one_posix()
    {
        using var workspace = NewWorkspace(out var repo, out var bundle);

        using (UnixPermission.DenyAll(repo))
        {
            var result = Run("generate", "--repo", repo, "--out", bundle);

            Assert.Equal(1, result.ExitCode);
            Assert.StartsWith("error: ", result.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_validate_verb_names_its_bundle_option_okf()
    {
        // Pins the option NAME. The bundle is generated first, and that is the whole fixture: without
        // it, `--bundle` on a path that does not exist exits non-zero whether the option is recognised
        // or not, so the assertion holds under the rename it claims to catch -- measured, after the
        // first version of this test did exactly that.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        Assert.NotEqual(0, Run("validate").ExitCode);
        Assert.NotEqual(0, Run("validate", "--bundle", bundle).ExitCode);
    }

    [Fact]
    public void A_repository_with_no_commit_yet_reports_no_branch_name()
    {
        // MEASURED, and the reason this is not the detached-HEAD case one property over: on a
        // zero-commit repository `git symbolic-ref` SUCCEEDS and returns the unborn branch, while
        // `git rev-parse HEAD` fails. Reading only the first left `--repo-url` without `--rev` emitting
        // a `resource` permalink on every code concept, each pointing into a branch that contains none
        // of the files -- and the CLI's "no branch name could be read" note never fired to say so. A
        // wrong link reads exactly as confidently as a right one, which §2.3 calls the worse outcome.
        ProducerFixture.RequireGit();
        using var workspace = NewWorkspace(out var repo, out _);

        ProducerFixture.Git(repo, "init", "-q");

        Assert.Null(GitRevision.CurrentBranch(repo));

        // The other direction, so the assertion above cannot pass because the fixture simply has no
        // working git: the SAME repository, one commit later, does report a branch.
        ProducerFixture.Git(repo, "config", "user.email", "cli-tests@example.invalid");
        ProducerFixture.Git(repo, "config", "user.name", "CLI Tests");
        ProducerFixture.Git(repo, "config", "commit.gpgsign", "false");
        ProducerFixture.Git(repo, "add", "-A");
        ProducerFixture.Git(repo, "commit", "-q", "-m", "fixture");

        Assert.NotNull(GitRevision.CurrentBranch(repo));
    }

    [Fact]
    public void Force_is_an_alias_for_reset_and_not_a_flag_that_does_nothing()
    {
        // `--force` is documented as an alias for `--reset` and was exercised by no test at all:
        // dropping the `|| forceOption` clause at the composition root broke the alias silently, and
        // an operator using it would have got a run that refused a non-empty --out instead of
        // recreating it.
        //
        // The fixture is what makes this discriminate. A bundle that already holds a file the
        // regeneration does not produce is the only shape where reset and no-reset differ observably:
        // without the alias the run refuses the non-empty directory, and with it the stray file is gone.
        using var workspace = NewWorkspace(out var repo, out var bundle);
        Assert.Equal(0, Run("generate", "--repo", repo, "--out", bundle).ExitCode);

        var stray = Path.Combine(bundle, "hand-written.md");
        File.WriteAllText(stray, "---\ntype: Note\ntitle: t\ndescription: d\n---\n\nbody\n");

        var result = Run("generate", "--repo", repo, "--out", bundle, "--force");

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(stray), "--force did not recreate the bundle, so it is not behaving as --reset.");
    }
    // ---- assertions -------------------------------------------------------------------------

    private sealed record CliResult(int ExitCode, string Output, string Error);

    private static CliResult Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = OkfgenCli.Run(args, output, error);

        return new CliResult(exitCode, output.ToString(), error.ToString());
    }

    private static string ConceptPath(string bundlePath, string conceptId) =>
        Path.Combine(bundlePath, conceptId.Replace('/', Path.DirectorySeparatorChar) + ".md");

    private static Frontmatter Frontmatter(string bundlePath, string conceptId)
    {
        AssertPresent(bundlePath, conceptId);
        return OkfDocument.Parse(File.ReadAllText(ConceptPath(bundlePath, conceptId))).Frontmatter;
    }

    private static void AssertPresent(string bundlePath, string conceptId) =>
        Assert.True(File.Exists(ConceptPath(bundlePath, conceptId)), $"expected concept '{conceptId}'. The bundle holds:\n  {string.Join("\n  ", RelativeFiles(bundlePath))}");

    private static void AssertAbsent(string bundlePath, string conceptId) =>
        Assert.False(File.Exists(ConceptPath(bundlePath, conceptId)), $"did not expect concept '{conceptId}'.");

    private static IReadOnlyList<string> RelativeFiles(string root) =>
        Directory.Exists(root)
            ? [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal)]
            : [];

    private static void AssertSameBytes(string expectedRoot, string actualRoot)
    {
        var expected = ProducerFixture.SnapshotFiles(expectedRoot);
        var actual = ProducerFixture.SnapshotFiles(actualRoot);

        Assert.Equal(expected.Keys.OrderBy(k => k, StringComparer.Ordinal), actual.Keys.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var (path, bytes) in expected)
        {
            Assert.True(bytes.AsSpan().SequenceEqual(actual[path]), $"'{path}' differs between the two runs.");
        }
    }

    /// <summary>
    /// Rewrites one concept's <c>description</c>, its <c>description_source</c> label and the body
    /// paragraph carrying the same text -- the state an ordinary hand edit leaves behind.
    /// </summary>
    private static void SetDescription(string bundlePath, string conceptId, string description, string source)
    {
        var path = ConceptPath(bundlePath, conceptId);
        var document = OkfDocument.Parse(File.ReadAllText(path));

        document.Frontmatter.Set("description", new OKF4net.Yaml.YamlString(description));
        document.Frontmatter.Set(DescriptionResolver.NamespacedDescriptionSourceKey, new OKF4net.Yaml.YamlString(source));

        var body = document.Body;
        var afterHeading = body.IndexOf("\n\n", StringComparison.Ordinal);
        Assert.True(afterHeading >= 0, $"'{conceptId}' has no heading paragraph break; the body shape assumed here has changed.");

        var nextSection = body.IndexOf("\n\n##", afterHeading + 2, StringComparison.Ordinal);
        Assert.True(nextSection >= 0, $"'{conceptId}' has no section after its description; the body shape assumed here has changed.");

        File.WriteAllText(path, new OkfDocument(document.Frontmatter, body[..(afterHeading + 2)] + description + body[nextSection..]).Serialize());
        IndexGenerator.RegenerateIndexes(bundlePath);
    }
}
