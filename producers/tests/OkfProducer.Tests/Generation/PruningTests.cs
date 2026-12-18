// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Collections;
using OKF4net;
using OkfProducer.Core.CodeGraph;
using OkfProducer.Core.Generation;
using OkfProducer.Core.Scanning;
using OkfProducer.Core.Validation;
using OkfProducer.Tests.TestSupport;

// `CodeGraph` alone would bind to the sibling namespace OkfProducer.Tests.CodeGraph, not to the type
// (CS0118) -- see the same alias, and the same reason, at the top of ConceptGenerator.cs.
using CodeGraphModel = OkfProducer.Core.CodeGraph.CodeGraph;

namespace OkfProducer.Tests.Generation;

/// <summary>
/// §6.3: transactional writes, the generation manifest, and the pruning that keeps a bundle honest.
///
/// <para><b>What every test here is really guarding.</b> Every other stage of this producer can be
/// wrong and produce a bad bundle; this one can be wrong and delete work. So each assertion below is
/// written to fail in <i>both</i> directions where that is possible: a test that a concept was deleted
/// also asserts that its sibling was not, because a writer that deletes everything would otherwise
/// pass it just as happily as a correct one.</para>
/// </summary>
public class PruningTests
{
    /// <summary>The prefix this producer claims, as the CLI will pass it.</summary>
    private const string Prefix = "code";

    /// <summary>The one file every fixture concept is declared in, unless a test says otherwise.</summary>
    private const string SharedSource = "src/T.cs";

    private const string A = "code/csharp/n/t/a";
    private const string B = "code/csharp/n/t/b";

    // ---------------------------------------------------------------------------------------------
    // The five rules of §6.3, in the order the brief states them.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_deleted_method_loses_its_concept_on_the_next_run()
    {
        // The defect §6.3 exists to fix: WritePolicy.Update never deletes, so a
        // removed method keeps a concept pointing at code that no longer exists,
        // and an agent gets a confidently wrong answer.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        var result = WriteRun(tmp, [A], complete: true);

        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));

        // Both halves, or the test passes for a writer that deletes the whole bundle.
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.Equal(new[] { B }, result.Pruned.Select(id => id.ToString()));
    }

    [Fact]
    public void An_incomplete_run_deletes_nothing()
    {
        // "Absent from this run" has two causes -- the symbol is gone, or the
        // file could not be read. They are indistinguishable, so a degraded run
        // must not prune.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        var result = WriteRun(tmp, [A], complete: false);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);

        // §6.3 rule 1: a degraded run "deletes nothing AND SAYS SO".
        Assert.Contains(result.Notes, n => n.Contains("did not visit every eligible file", StringComparison.Ordinal));

        // And says WHICH concepts it kept, by prefix rather than as a bare count. Nothing asserted any
        // part of this sentence until now, so its wording was free to drift: on `--update --no-code`
        // the number is every code concept the previous run claimed, and a bare "678 concept(s) this
        // run did not generate" reads as a loss report on a run that wrote its other families fine.
        Assert.Contains(
            result.Notes,
            n => n.Contains("1 concept(s) under 'code' that this run did not generate were kept", StringComparison.Ordinal));
    }

    [Fact]
    public void A_hand_written_concept_under_the_owned_prefix_is_never_deleted()
    {
        // Pruning is keyed on the PREVIOUS manifest, not on the prefix, so a
        // file the generator never produced is not its to delete.
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);
        File.WriteAllText(Path.Combine(tmp.Path, "code/csharp/n/t/human.md"), "---\ntype: Note\n---\nMine.\n");

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/human.md")));
        Assert.Contains(result.Notes, n => n.Contains("code/csharp/n/t/human", StringComparison.Ordinal)
            && n.Contains("no manifest claims it", StringComparison.Ordinal));
    }

    [Fact]
    public void Anything_outside_the_owned_prefix_is_preserved()
    {
        // Weak on its own -- Update has always preserved what it did not write, so this passes
        // against a writer with no pruning at all. Its non-vacuous companion is
        // A_previous_manifest_naming_something_outside_the_owned_prefix_cannot_delete_it, where the
        // manifest DOES claim the outside file and the prefix check is the only thing stopping it.
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "notes.md"), "---\ntype: Note\n---\nKeep me.\n");

        WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "notes.md")));
    }

    [Fact]
    public void A_failure_mid_write_leaves_the_bundle_untouched()
    {
        // Staging: the bundle is only touched once the whole run succeeded.
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);
        var before = File.ReadAllBytes(Path.Combine(tmp.Path, "code/csharp/n/t/a.md"));

        Assert.Throws<InvalidOperationException>(() => WriteRunThatThrows(tmp));

        Assert.Equal(before, File.ReadAllBytes(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
    }

    [Fact]
    public void A_failure_mid_write_leaves_no_staging_directory_behind()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);

        Assert.Throws<InvalidOperationException>(() => WriteRunThatThrows(tmp));

        Assert.Empty(Directory.EnumerateDirectories(tmp.Root, ".okfgen-staging-*"));
    }

    [Fact]
    public void A_reset_that_fails_while_generating_leaves_the_bundle_it_was_going_to_replace()
    {
        // Reset used to delete the bundle at the TOP of Write, before the staging directory existed --
        // so anything throwing afterwards left an empty directory where the bundle had been, while
        // IBundleWriter promised without qualification that "a run that fails while generating leaves
        // the bundle exactly as it was". The delete belongs at the commit boundary, where the rest of
        // the write already is.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        var before = ProducerFixture.SnapshotFiles(tmp.Path);
        Assert.NotEmpty(before);

        Assert.Throws<InvalidOperationException>(() => WriteRunThatThrows(tmp, WritePolicy.Reset));

        // Byte for byte over the whole bundle, not "the file is still there": the failure mode is an
        // EMPTY directory, which a per-file assertion on one concept would also catch, but a partial
        // wipe would not.
        var after = ProducerFixture.SnapshotFiles(tmp.Path);
        Assert.Equal(before.Keys.OrderBy(k => k, StringComparer.Ordinal), after.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(before, entry => Assert.True(entry.Value.AsSpan().SequenceEqual(after[entry.Key]), $"'{entry.Key}' changed."));
    }

    // ---------------------------------------------------------------------------------------------
    // Rule 3: scope restricted to owners that succeeded.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_concept_whose_source_file_could_not_be_read_survives_a_complete_traversal()
    {
        // The traversal visited everything (TraversalComplete is true, which is what gates pruning at
        // all), but the one file these concepts are declared in came back unreadable. Their absence
        // from this run says nothing about whether the symbols still exist.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var result = WriteRun(tmp, [], complete: true, attempted: [(SharedSource, FileStatus.SkippedUnreadable)]);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);
        Assert.Contains(result.Notes, n => n.Contains(SharedSource, StringComparison.Ordinal)
            && n.Contains("SkippedUnreadable", StringComparison.Ordinal));
    }

    [Fact]
    public void A_partially_extracted_file_holds_its_concepts_back_too()
    {
        // PartiallyExtracted is the STEADY STATE of a modern C# repository (the vendored grammar
        // mis-parses `[]`), not an exotic failure -- and a declaration lost inside a parse-error region
        // looks exactly like a deleted one.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var result = WriteRun(tmp, [A], complete: true, attempted: [(SharedSource, FileStatus.PartiallyExtracted)]);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);
    }

    [Fact]
    public void A_degraded_run_does_not_forget_what_it_could_not_confirm()
    {
        // The manifest a degraded run leaves behind must still claim the ids it held back, or the next
        // complete run would have no mandate to delete them and the stale concept would outlive the
        // very mechanism built to remove it.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        WriteRun(tmp, [], complete: true, attempted: [(SharedSource, FileStatus.SkippedUnreadable)]);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Equal(new[] { B }, result.Pruned.Select(id => id.ToString()));
    }

    [Fact]
    public void A_deleted_source_file_loses_its_concepts()
    {
        // The same defect one level up: deleting a whole file must not leave its concepts behind. The
        // traversal was complete and the file is not in the repository any more, so its absence from
        // this run's attempted set is a fact, not an omission.
        using var tmp = new TempDir();
        tmp.WriteSource("src/X.cs");
        WriteRun(tmp, [A, "code/csharp/n/x/y"], complete: true,
            sources: Owners(("code/csharp/n/x/y", ["src/X.cs"])),
            attempted: [(SharedSource, FileStatus.Extracted), ("src/X.cs", FileStatus.Extracted)]);

        File.Delete(Path.Combine(tmp.RepoPath, "src", "X.cs"));
        var result = WriteRun(tmp, [A], complete: true);

        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/x/y.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.Equal(new[] { "code/csharp/n/x/y" }, result.Pruned.Select(id => id.ToString()));
    }

    [Fact]
    public void A_deleted_source_file_loses_its_concepts_even_with_a_trailing_slash_on_repo()
    {
        // Same defect, same shape as A_deleted_source_file_loses_its_concepts, but with a trailing
        // separator on --repo (as shell completion, or a path ending in `/`/`\` typed by hand, would
        // pass it). RepositoryFileExists used to build `root + DirectorySeparatorChar` from an
        // untrimmed `Path.GetFullPath(repoPath)`, which for a trailing-slash repoPath is already
        // separator-terminated -- so the comparison doubled up and no real candidate path could ever
        // start with it. Every file then read as "outside the repository", which the conservative
        // fallback treats as "still exists", so a deleted file's concept was never pruned.
        using var tmp = new TempDir();
        tmp.WriteSource("src/X.cs");
        WriteRun(tmp, [A, "code/csharp/n/x/y"], complete: true,
            sources: Owners(("code/csharp/n/x/y", ["src/X.cs"])),
            attempted: [(SharedSource, FileStatus.Extracted), ("src/X.cs", FileStatus.Extracted)]);

        File.Delete(Path.Combine(tmp.RepoPath, "src", "X.cs"));
        var result = WriteRun(tmp, [A], complete: true, repoPath: tmp.RepoPath + Path.DirectorySeparatorChar);

        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/x/y.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.Equal(new[] { "code/csharp/n/x/y" }, result.Pruned.Select(id => id.ToString()));
    }

    [Fact]
    public void A_source_file_that_still_exists_but_was_not_visited_keeps_its_concepts()
    {
        // Identical to the test above except that the file is still on disk. It fell out of scope --
        // a changed extension set, a scope flag, an ignore rule -- and none of those say the symbol is
        // gone. This pair is what makes both halves of the "settled" rule load-bearing: drop the
        // filesystem check and this test goes red, drop the attempted-set check and the previous one
        // does.
        using var tmp = new TempDir();
        tmp.WriteSource("src/X.cs");
        WriteRun(tmp, [A, "code/csharp/n/x/y"], complete: true,
            sources: Owners(("code/csharp/n/x/y", ["src/X.cs"])),
            attempted: [(SharedSource, FileStatus.Extracted), ("src/X.cs", FileStatus.Extracted)]);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/x/y.md")));
        Assert.Empty(result.Pruned);
        Assert.Contains(result.Notes, n => n.Contains("src/X.cs", StringComparison.Ordinal)
            && n.Contains("still exists in the repository", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_this_run_could_not_read_is_not_treated_as_deleted_just_because_the_writer_cannot_find_it()
    {
        // The run's own record outranks the filesystem check that stands behind it. Without this
        // ordering, a --repo that no longer points where the sources are -- a moved checkout, a stale
        // path, a subdirectory passed by mistake -- would turn every file the run failed to read into a
        // deleted one and take its concepts with it. The owner here was attempted and came back
        // unreadable, and is not where the writer would look for it: exactly that combination.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true, sources: Owners((B, ["src/Gone.cs"])));

        var result = WriteRun(tmp, [A], complete: true,
            attempted: [(SharedSource, FileStatus.Extracted), ("src/Gone.cs", FileStatus.SkippedUnreadable)]);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);
    }

    // ---------------------------------------------------------------------------------------------
    // The gates: every one of them, and each one refusing on its own.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_run_that_analysed_no_file_at_all_deletes_nothing()
    {
        // The --no-code shape: a run with no code stage produces no code ids and a traversal that
        // trivially completed. Without this gate its empty result would read as "every symbol in the
        // repository was deleted".
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var result = WriteRun(tmp, [], complete: true, attempted: []);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Contains(result.Notes, n => n.Contains("analysed no source file at all", StringComparison.Ordinal));
    }

    [Fact]
    public void A_run_with_a_write_failure_deletes_nothing()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        // `index` is reserved by BundleConceptWriter, so this concept fails to write while the rest
        // succeed -- a run that did not fully succeed, which rule 1 bars from pruning.
        var result = WriteRun(tmp, [A, "code/csharp/n/t/index"], complete: true);

        Assert.Single(result.Failures);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Contains(result.Notes, n => n.Contains("could not be written", StringComparison.Ordinal));
    }

    [Fact]
    public void An_id_that_failed_to_write_is_not_recorded_as_owned()
    {
        // A manifest entry is a licence to delete whatever later appears at that path. An id this run
        // never actually wrote must not get one, or a human filling that gap by hand would have their
        // file deleted by the next run -- the very thing rule 2 exists to prevent.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, "code/csharp/n/t/index"], complete: true);

        var manifest = GenerationManifest.TryRead(tmp.Path);

        Assert.NotNull(manifest);
        Assert.DoesNotContain("code/csharp/n/t/index", manifest.ConceptIds);
        Assert.Contains(A, manifest.ConceptIds);
    }

    [Fact]
    public void A_run_whose_repository_path_is_gone_deletes_nothing()
    {
        // "Not visited, and not on disk => deleted" is only sound while there is a disk to look at.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var result = WriteRun(tmp, [A], complete: true, repoPath: Path.Combine(tmp.Root, "no-such-repo"));

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Contains(result.Notes, n => n.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void A_run_claiming_a_different_prefix_deletes_nothing()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var result = WriteRun(tmp, [A], complete: true, ownedPrefix: "generated");

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Contains(result.Notes, n => n.Contains("previous manifest claims", StringComparison.Ordinal));
    }

    [Fact]
    public void A_caller_that_supplies_no_manifest_deletes_nothing()
    {
        // The default of the API is the safe one: an Update that says nothing about what it covered
        // behaves exactly as it did before pruning existed.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        new BundleWriter().Write(tmp.Path, [Concept(A, [SharedSource])], WritePolicy.Update, tmp.RepoPath);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
    }

    // ---------------------------------------------------------------------------------------------
    // The manifest is a file in a directory the user controls, so it is treated as input.
    // ---------------------------------------------------------------------------------------------

    [Theory]
    // DISCRIMINATING. Both of these PARSE -- ConceptId.Parse drops empty segments, so each is a
    // different spelling of `code/csharp/n/t/a`, an id this bundle really holds. What refuses them is
    // the round-trip check, `parsed.ToString() != id`, and that check is the only part of
    // TryResolveConceptFile's validation a future edit can actually drop: the method returns a
    // ConceptId?, so TryParse cannot be removed without changing its type. Drop the round trip and
    // both rows resolve to `<bundle>/code/csharp/n/t/a.md`, which EXISTS, and delete a live concept --
    // the assertion on `a.md` below is what goes red.
    [InlineData("code//csharp/n/t/a")]
    [InlineData("code/csharp/n/t/a/")]
    // NOT DISCRIMINATING, and kept anyway with that said out loud. `..` is not a legal segment
    // (a segment is [A-Za-z0-9_][A-Za-z0-9_.-]*, and `.` is not a valid first character), so this row
    // is refused by ConceptId.Parse inside src/OKF4net and never reaches anything this producer owns.
    // The previous round's mutation table claimed a naive join made rows like this fire; it does not,
    // and neither does `code/csharp/n/t/..`, which was dropped from this table for that reason. Two
    // separate things stand behind Parse here and each is unfalsifiable on its own: the charset admits
    // no separator, no drive letter and no dotted segment, so no id this producer can parse joins to a
    // path outside the root, and any that did would be refused by the lexical IsInside check before
    // the filesystem is consulted. This row is a boundary case pinned against a future relaxation of
    // the charset -- a smoke check, not proof. What defends the bundle today against a path that
    // really does leave it is the reparse-point resolution, and the test below is the one that
    // reaches it.
    [InlineData("code/../../victim")]
    public void A_manifest_id_that_is_not_this_producers_own_spelling_of_it_resolves_to_nothing(string hostile)
    {
        // No `victim.md` outside the bundle any more, and no assertion that it survived. It was
        // inert for every row: the two discriminating rows resolve to `a.md` INSIDE the bundle and
        // can never reach it, and the `..` row is refused by ConceptId.Parse inside src/OKF4net
        // before this producer sees it. No production edit could turn that assertion red, so it read
        // as coverage the table did not have. The assertion below is the whole of this test's power.
        using var tmp = new TempDir();

        WriteRun(tmp, [A], complete: true);
        PlantManifestIds(tmp, Prefix, [A, hostile]);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(
            File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")),
            "a manifest id spelled differently from the concept it names deleted that concept.");
        Assert.Empty(result.Pruned);
        Assert.Contains(result.Notes, n => n.Contains("does not resolve to a file inside the bundle", StringComparison.Ordinal));
    }

    [Fact]
    public void A_manifest_cannot_claim_a_filename_outside_the_producer_identifier_rule()
    {
        using var tmp = new TempDir();
        const string handWritten = "code/csharp/n/t/my notes";
        WriteRun(tmp, [A], complete: true);
        File.WriteAllText(Path.Combine(tmp.Path, handWritten + ".md"), "---\ntype: Note\n---\nHand-written.\n");
        PlantManifestIds(tmp, Prefix, [A, handWritten]);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, handWritten + ".md")));
        Assert.Empty(result.Pruned);
    }

    [Fact]
    public void A_concept_the_bundle_reaches_only_through_a_link_is_never_deleted()
    {
        // THE ONE THAT WAS REACHABLE. Path.GetFullPath resolves `.` and `..` and nothing else -- it does
        // not follow a symbolic link or a junction -- so `candidate.StartsWith(root + sep)` answered
        // "inside the bundle" for a path whose directory was a link to somewhere else, and File.Delete
        // followed the link. Reachable in the workflow the README documents: clone an untrusted
        // repository whose committed bundle holds `code/x -> ~/notes` plus a manifest claiming
        // `code/x/report`, and every gate passes -- named by the previous manifest, under the owned
        // prefix, owned by a file this run read cleanly, lexically inside the root.
        using var tmp = new TempDir();

        var outside = Path.Combine(tmp.Root, "notes");
        Directory.CreateDirectory(outside);
        var victim = Path.Combine(outside, "report.md");
        File.WriteAllText(victim, "someone's notes, outside the bundle entirely");

        WriteRun(tmp, [A], complete: true);

        var link = Path.Combine(tmp.Path, "code", "x");
        ProducerFixture.CreateDirectoryLink(link, outside);

        // The link is real, and the bundle really can see through it -- without this the test would
        // pass on a platform where the link silently did not happen.
        Assert.True(File.Exists(Path.Combine(link, "report.md")), "the bundle cannot see through the link, so this fixture proves nothing.");

        PlantManifestIds(tmp, Prefix, [A, "code/x/report"]);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(victim), "File.Delete followed a link out of the bundle and destroyed a file outside it.");
        Assert.Empty(result.Pruned);
        Assert.Contains(result.Notes, n => n.Contains("code/x/report", StringComparison.Ordinal)
            && n.Contains("symbolic link or junction", StringComparison.Ordinal));
    }

    [Fact]
    public void A_concept_whose_destination_is_a_link_INSIDE_the_bundle_fails_rather_than_ending_the_run()
    {
        // THE OTHER HALF OF THE GATE BELOW, and the half it did not cover. Containment refuses a
        // destination only when ResolveInsideRoot says it LEAVES the bundle root. A reparse point that
        // resolves back INSIDE the root passes that gate -- correctly, nothing is escaping.
        //
        // MEASURED before this test existed, Windows 11 build 26200 on .NET 10.0.8: File.Move then ran
        // against a path that is a directory reparse point where a file belongs, threw
        // UnauthorizedAccessException, and it came out of BundleWriter.Write, out of the whole run. Not
        // a refusal, not a failure, not a note -- the call died, and every concept the run had already
        // staged went with it. That crash is gone twice over now: the catch in CommitStaging would
        // record it, and the redirect gate refuses this destination before the move is attempted.
        //
        // Same reachability as every other link test here: a bundle a clone brought. It needs no
        // privilege on Linux or macOS, and on Windows a junction is enough, which is what this uses.
        using var tmp = new TempDir();

        WriteRun(tmp, [A], complete: true);

        // Points at a directory INSIDE the bundle, so ResolveInsideRoot resolves it and says yes.
        var insideTarget = Path.Combine(tmp.Path, "code");
        Assert.True(Directory.Exists(insideTarget), "the fixture assumes the first run created this directory.");

        var destination = Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md");
        Assert.True(File.Exists(destination), "the fixture assumes the first run wrote this concept.");
        File.Delete(destination);
        ProducerFixture.CreateDirectoryLink(destination, insideTarget);

        // The whole point: this call used to throw. Reaching the next line at all is the assertion.
        var result = WriteRun(tmp, [A], complete: true);

        var failure = Assert.Single(result.Failures, f => f.Id.ToString() == A);
        Assert.Contains("code/csharp/n/t/a.md", failure.Error, StringComparison.Ordinal);

        // AND IT MUST NOT BORROW THE OTHER CAUSE'S SENTENCE. The containment gate's message says the
        // path "leaves the bundle root" -- which is exactly what did NOT happen here: this link
        // resolves back inside, containment passed it. Reusing that sentence would state a cause the
        // run never established, which is the failure mode this branch exists to stop.
        Assert.DoesNotContain("leaves the bundle root", failure.Error, StringComparison.Ordinal);

        // What it says instead, and this changed with the redirect gate. It used to report the
        // platform's exception from the failed move; now nothing is attempted, because the walk shows
        // the concept would land at `code` rather than at its own path. The message names that.
        Assert.Contains("crosses a symbolic link or junction", failure.Error, StringComparison.Ordinal);
        Assert.Contains("'code'", failure.Error, StringComparison.Ordinal);

        // A refused id must never be claimed as owned -- a manifest entry is a standing licence to
        // delete whatever later appears at that path -- and a run that could not commit everything
        // must not go on to prune. Both are consequences the outward case already relies on.
        Assert.DoesNotContain(A, GenerationManifest.TryRead(tmp.Path)!.ConceptIds);

        // Reported ONCE, under one prefix, exactly as the outward refusal is.
        Assert.DoesNotContain(result.Notes, n => n.Contains("refused to write", StringComparison.Ordinal));

        // And the link is still a link: the writer must not have clobbered it on the way past.
        Assert.NotNull(new DirectoryInfo(destination).LinkTarget);
    }

    [Fact]
    public void A_concept_whose_DIRECTORY_is_a_link_INSIDE_the_bundle_is_refused_rather_than_written_through()
    {
        // THE QUIET VERSION OF THE CRASH ABOVE, and the reason the containment gate needed a second
        // question beside it. The link there stands at the concept FILE's own path, so File.Move meets
        // a directory where a file belongs and fails loudly. Move it one component up -- a junction at
        // the concept DIRECTORY -- and nothing fails at all.
        //
        // MEASURED on this host (Windows 11 build 26200, .NET 10.0.8) before the redirect gate existed,
        // with this exact fixture: ResolveInsideRoot resolved `code/csharp/n/t` through the junction and
        // said "inside", Directory.CreateDirectory succeeded on the existing junction, File.Move wrote
        // through it, and the hand-written `code/elsewhere/a.md` came back holding the generated
        // concept. Zero failures. The manifest claimed `code/csharp/n/t/a`. And the run's own
        // ReportUnownedFiles printed "'code/elsewhere/a' sits under the owned prefix 'code' but no
        // manifest claims it" -- the bundle describing the damage without recognising it.
        //
        // A silent write to the wrong place, over somebody else's file, in a bundle that then reports
        // itself clean. Every assertion below is one of those four observations inverted.
        using var tmp = new TempDir();

        WriteRun(tmp, [A], complete: true);

        // A real directory inside the bundle, holding a file at the same leaf name the concept uses,
        // so "written through the link" and "left alone" are distinguishable by its bytes.
        var target = Path.Combine(tmp.Path, "code", "elsewhere");
        Directory.CreateDirectory(target);
        var victim = Path.Combine(target, "a.md");
        File.WriteAllText(victim, "hand-written, not generated\n");
        var before = File.ReadAllBytes(victim);

        var directory = Path.Combine(tmp.Path, "code", "csharp", "n", "t");
        Directory.Delete(directory, recursive: true);
        ProducerFixture.CreateDirectoryLink(directory, target);
        Assert.True(File.Exists(Path.Combine(directory, "a.md")), "the bundle cannot see through the link, so this fixture proves nothing.");

        // A concept the previous run claimed and this one does not produce, whose file really exists --
        // so the prune below has something it COULD delete, and "it deleted nothing" is a fact about the
        // failure count rather than about an empty candidate list. The plant here was `[]` and the
        // Assert.Empty(result.Pruned) further down could not fail: with no candidates Reconcile returns
        // NothingToReconcile before RefusalToPrune is ever consulted, so `Pruned` was empty for a reason
        // that had nothing to do with the property being claimed. The sibling outward test plants
        // `[A, "code/x/report"]` for exactly this reason; this one had been left without it.
        //
        // `A` is deliberately still NOT among the planted ids, which is what puts ReportClaimedFiles'
        // walk in play: it probes the destination with File.Exists, that follows the junction and
        // answers for the file at the far end, and without the same redirect gate the run announces it
        // "has taken ownership of that id and overwritten the file" about a path it is about to refuse.
        // The outward case has the identical pair of notes pinned one test below; this is the inward one.
        Directory.CreateDirectory(Path.Combine(tmp.Path, "code", "spare"));
        var prunable = Path.Combine(tmp.Path, "code", "spare", "orphan.md");
        File.WriteAllText(prunable, "---\ntype: Note\n---\n\nprunable, and nothing else here needs it.\n");
        PlantManifestIds(tmp, Prefix, ["code/spare/orphan"]);

        var result = WriteRun(tmp, [A], complete: true);

        // The observation this test exists for: the file at the far end is untouched.
        Assert.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(victim)),
            "File.Move followed a link inside the bundle and overwrote a file the run was never asked to write.");

        // Recorded as a write failure, which is what buys the two consequences below. A note would not:
        // the id would stay in the manifest and the run would stay eligible to prune.
        var failure = Assert.Single(result.Failures, f => f.Id.ToString() == A);
        Assert.Contains("code/csharp/n/t/a.md", failure.Error, StringComparison.Ordinal);

        // The message names where it WOULD have landed, because "refused" without that is a sentence
        // the operator cannot act on: the offending path is not the one in the error's own subject.
        Assert.Contains("code/elsewhere/a.md", failure.Error, StringComparison.Ordinal);

        // And not the containment gate's sentence: nothing escaped the bundle here, and saying so
        // would assert a cause this run did not establish.
        Assert.DoesNotContain("leaves the bundle root", failure.Error, StringComparison.Ordinal);

        Assert.DoesNotContain(A, GenerationManifest.TryRead(tmp.Path)!.ConceptIds);

        // The second consequence a write failure buys, and the reason `code/spare/orphan` was planted
        // above: it is settled, it is under the owned prefix, its file is on disk, and this run did not
        // produce it -- everything a prune needs except a run that fully succeeded. Delete the
        // `if (failureCount > 0)` branch from RefusalToPrune and this line goes red with
        // `Pruned == [code/spare/orphan]`; that mutation was run by hand.
        Assert.Empty(result.Pruned);
        Assert.True(File.Exists(prunable), "the refused run pruned a concept anyway.");

        // Reported ONCE, under one prefix, exactly as both other refusals are.
        Assert.DoesNotContain(result.Notes, n => n.Contains("refused to write", StringComparison.Ordinal));

        // AND NOT THE OPPOSITE NOTE, from ReportClaimedFiles -- see PlantManifestIds above.
        Assert.DoesNotContain(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));

        // And the link is still a link.
        Assert.NotNull(new DirectoryInfo(directory).LinkTarget);
    }

    [Fact]
    public void A_failure_on_an_earlier_concept_does_not_stop_a_later_one()
    {
        // THE PROPERTY THE CATCH IN CommitStaging IS NAMED FOR, which nothing observed until this test.
        // Its commit message says the escaping exception was "taking every concept already committed in
        // this loop with it", and every OTHER test that reaches that catch puts the failing concept
        // LAST in the loop's Ordinal order -- so each of them witnesses only that the concepts before
        // it survived, which is true of a writer that gives up on the first failure too.
        //
        // COUNTED, not assumed: exactly two tests reach the move catch at all, this one and
        // The_manifest_is_written_after_the_concepts_it_describes. It used to be three; the third,
        // A_concept_whose_destination_is_a_link_INSIDE_the_bundle_fails_rather_than_ending_the_run, is
        // now stopped by the redirect gate before the move is ever attempted, so it no longer exercises
        // a catch at all.
        //
        // Checked by hand rather than argued: replace the `refused.Add(...)` in CommitStaging's move
        // catch with `return refused;` and the suite goes 2 RED / 561 green -- this test, and
        // The_manifest_is_written_after_the_concepts_it_describes, whose Assert.Single on the failures
        // also fails because an early return leaves `refused` empty. Both die at
        // `Assert.Single() Failure: The collection did not contain any matching items / Collection: []`.
        // Two, not one: the sentence that stood here once said "the whole suite stays green except this
        // test", and that was never measured.
        //
        // THE GREEN HALF OF THAT COUNT IS A MEASUREMENT AND MOVES WHEN THE SUITE DOES. It said "553"
        // for one round, which was the number from BEFORE that same round added a test -- re-run at a
        // 556-test HEAD a maintainer got 554, not 553, and had no way to tell a stale count from a
        // wrong one. Then it said "554" and the suite grew to 563. 561 is the number measured on the
        // suite this line ships with (563 total); the RED half stayed 2 across all of it, which is the
        // half that carries the meaning. If you add a test and do not re-run this mutation, say the
        // count is stale rather than leaving it.
        //
        // `a.md` sorts before `b.md` under StringComparer.Ordinal, which is the order CommitStaging
        // walks staging in, so the failure here happens with a concept still unwritten behind it.
        using var tmp = new TempDir();

        // A directory exactly where the FIRST concept's file must land. The parent exists, so
        // CreateDirectory is fine and it is File.Move that throws -- the catch this test is about.
        Directory.CreateDirectory(Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md"));

        var result = WriteRun(tmp, [A, B], complete: true);

        Assert.Single(result.Failures, f => f.Id.ToString() == A);

        // The point. Written after the failure, not merely staged.
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")),
            "the commit stopped at the first unwritable destination instead of carrying on.");
        Assert.Contains(B, GenerationManifest.TryRead(tmp.Path)!.ConceptIds);
    }

    [Fact]
    public void A_parent_directory_that_cannot_be_created_is_reported_as_the_directory_it_is()
    {
        // NO LINK ANYWHERE, and that is the whole point: the try in CommitStaging used to wrap
        // Directory.CreateDirectory as well as File.Move behind one message that opened "moving it into
        // place failed and the concept was not written" and closed by telling the operator to check
        // whether THAT path is a symbolic link or junction. Both clauses were wrong here.
        //
        // MEASURED on this host: an ordinary FILE at `code/csharp/n/t` while the run writes
        // `code/csharp/n/t/a.md`. Nothing on the path is a reparse point, so both gates pass;
        // CreateDirectory throws IOException ("Cannot create '...\\t' because a file or directory with
        // the same name already exists."); the move was never attempted; and the offending path is `t`,
        // not `a.md`.
        using var tmp = new TempDir();

        Directory.CreateDirectory(Path.Combine(tmp.Path, "code", "csharp", "n"));
        File.WriteAllText(Path.Combine(tmp.Path, "code", "csharp", "n", "t"), "an ordinary file, not a directory\n");

        var result = WriteRun(tmp, [A], complete: true);

        var failure = Assert.Single(result.Failures, f => f.Id.ToString() == A);

        // It must not claim the move failed, because the move never ran.
        Assert.DoesNotContain("moving it into place failed", failure.Error, StringComparison.Ordinal);
        Assert.Contains("the move was never attempted", failure.Error, StringComparison.Ordinal);

        // And it must name `t`, the path that is actually in the way, not the concept file.
        Assert.Contains("creating 'code/csharp/n/t'", failure.Error, StringComparison.Ordinal);

        // Nor may it send the operator after a link, which is the cause this run positively excluded.
        Assert.DoesNotContain("symbolic link", failure.Error, StringComparison.Ordinal);

        Assert.DoesNotContain(A, GenerationManifest.TryRead(tmp.Path)!.ConceptIds);
    }

    [Fact]
    public void A_concept_whose_destination_leaves_the_bundle_through_a_link_is_never_written_through_it()
    {
        // The WRITE side of the hole whose delete side is the test above, and it was still open after
        // that one was closed: File.Move(overwrite: true) follows a link exactly as File.Delete does,
        // and CommitStaging built its destination by joining a relative path onto the bundle root --
        // string work, which Path.GetFullPath cannot see through. Same fixture as the delete case,
        // same clone-an-untrusted-repository reachability: the bundle carries `code/x -> ~/notes`, the
        // generator produces `code/x/report`, and the commit overwrote a file outside the bundle.
        using var tmp = new TempDir();

        var outside = Path.Combine(tmp.Root, "notes");
        Directory.CreateDirectory(outside);
        var victim = Path.Combine(outside, "report.md");
        File.WriteAllText(victim, "someone's notes, outside the bundle entirely");
        var before = File.ReadAllBytes(victim);

        WriteRun(tmp, [A], complete: true);

        var link = Path.Combine(tmp.Path, "code", "x");
        ProducerFixture.CreateDirectoryLink(link, outside);
        Assert.True(File.Exists(Path.Combine(link, "report.md")), "the bundle cannot see through the link, so this fixture proves nothing.");

        var result = WriteRun(tmp, [A, "code/x/report"], complete: true);

        Assert.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(victim)),
            "File.Move followed a link out of the bundle and overwrote a file outside it.");

        // Recorded as a write FAILURE, not merely skipped, and both consequences are asserted because
        // each is load-bearing on its own. A refused id must never be claimed as owned -- a manifest
        // entry is a standing licence to delete whatever later appears at that path -- and a run that
        // could not commit everything must not go on to prune.
        var failure = Assert.Single(result.Failures, f => f.Id.ToString() == "code/x/report");
        Assert.Contains("symbolic link", failure.Error, StringComparison.Ordinal);
        Assert.Contains("code/x/report.md", failure.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("code/x/report", GenerationManifest.TryRead(tmp.Path)!.ConceptIds);

        // ONCE, not twice. The refusal used to be added to the notes AND recorded as a failure, so
        // OkfgenCli printed the same sentence under two prefixes -- "note: Error: refused to write ..."
        // and "error: code/x/report: Error: refused to write ..." -- which reads as two problems.
        Assert.DoesNotContain(result.Notes, n => n.Contains("refused to write", StringComparison.Ordinal));

        // AND NOT THE OPPOSITE NOTE. ReportClaimedFiles builds this same destination by string join
        // and probes it with File.Exists, which follows the junction and answers for the file at the
        // far end -- so the run announced that it "has taken ownership of that id and overwritten the
        // file ... its previous body, description and any keys this producer does not write are gone",
        // about a file outside the bundle that it then refused to write. The refusal assertion above
        // was green throughout: only this one catches it.
        Assert.DoesNotContain(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));

        // The other direction: the concept that had nothing to do with the link was still written, so
        // this is a refusal of one destination and not a writer that gave up on the run.
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
    }

    [Fact]
    public void A_file_the_bundle_reaches_only_through_a_link_is_not_reported_as_an_unowned_concept()
    {
        // The READ side of the same hole. ReportUnownedFiles lists the owned prefix with
        // Directory.EnumerateFiles(SearchOption.AllDirectories), which descends a junction because
        // .NET's enumeration has no reparse-point filter at all. (The reason recorded here used to be
        // "its default EnumerationOptions skip Hidden and System entries -- and a junction is
        // neither"; measured on Windows, that overload skips no attribute, and Hidden and System files
        // come back too. The conclusion held; the mechanism did not.) It was also called "the last
        // place in this writer that reached outside the bundle", which it was not: the manifest write
        // was ungated at the time -- see
        // The_generation_manifest_is_never_written_through_a_link_that_leaves_the_bundle.
        //
        // Measured before it was fixed: the run announced "'code/x/report' sits under the owned prefix 'code'
        // but no manifest claims it; it was left in place and will never be pruned" about a file that
        // is not in the bundle, has no concept id, and was never this producer's to describe.
        using var tmp = new TempDir();

        var outside = Path.Combine(tmp.Root, "notes");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "report.md"), "---\ntype: Note\ntitle: Mine\n---\n\nsomeone's notes\n");

        WriteRun(tmp, [A], complete: true);

        var link = Path.Combine(tmp.Path, "code", "x");
        ProducerFixture.CreateDirectoryLink(link, outside);
        Assert.True(File.Exists(Path.Combine(link, "report.md")), "the bundle cannot see through the link, so this fixture proves nothing.");

        var result = WriteRun(tmp, [A], complete: true);

        Assert.DoesNotContain(result.Notes, n => n.Contains("code/x/report", StringComparison.Ordinal));

        // The report is silenced for the linked-to file only, not switched off. A genuine unowned file
        // inside the bundle is still named -- without this, "return early and say nothing" passes.
        File.WriteAllText(Path.Combine(tmp.Path, "code", "csharp", "n", "t", "human.md"), "---\ntype: Note\n---\nMine.\n");
        var third = WriteRun(tmp, [A], complete: true);
        Assert.Contains(third.Notes, n => n.Contains("code/csharp/n/t/human", StringComparison.Ordinal)
            && n.Contains("no manifest claims it", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bundle_root_that_is_itself_a_link_is_written_through_normally()
    {
        // NOT a mutation witness for the fix it accompanies, and labelled so rather than left to look
        // like one. CommitStaging used to build its destination from the caller's `--out` while
        // resolving `root` from it, breaking the precondition ResolveInsideRoot depends on: with a
        // linked `--out`, Path.GetRelativePath(root, destination) comes back ABSOLUTE (cross-volume)
        // or `..`-prefixed (same volume), and the component walk restarts from the drive and climbs
        // the whole path. Measured on this host: it still lands inside, because it meets the same link
        // again on the way down, so no run was ever refused for it -- the cost was that containment
        // was being decided by resolving directories that have nothing to do with the bundle.
        //
        // What this test does guard is the direction a careless repair breaks: a gate that refused
        // whenever the candidate is not lexically under the resolved root would reject every file of
        // every run whose bundle is a symlink or junction -- a normal setup (a symlinked project
        // directory, a container or WSL bind mount).
        using var tmp = new TempDir();

        var real = Path.Combine(tmp.Root, "real-bundle");
        Directory.CreateDirectory(real);
        var linked = Path.Combine(tmp.Root, "linked-bundle");
        ProducerFixture.CreateDirectoryLink(linked, real);

        var concepts = new[] { Concept(A, [SharedSource]) };
        var status = new RunStatus(true, [(SharedSource, FileStatus.Extracted)]);
        var manifest = GenerationManifest.ForRun(Prefix, concepts, status, ScopeOptions.Default);

        var result = new BundleWriter().Write(linked, concepts, WritePolicy.Update, tmp.RepoPath, manifest, status);

        Assert.Empty(result.Failures);
        Assert.Equal(1, result.Written);

        // Landed in the REAL directory, not merely "somewhere the link can see": a writer that
        // silently created a second tree beside the link would satisfy a check through `linked`.
        Assert.True(File.Exists(Path.Combine(real, "code", "csharp", "n", "t", "a.md")));

        // AND THE MANIFEST, which is the half this test was missing and the reason it is here at all.
        // GenerationManifest.WriteTo now asks the same equality CommitStaging asks -- does the walk
        // land on the path that was asked for -- and that equality can only refuse where a link was
        // crossed, which is exactly this configuration. A REFUSED MANIFEST IS A NOTE, NOT A FAILURE,
        // so if the equality ever stopped holding on a linked root, every such run would silently lose
        // its ownership record and the three assertions above would stay GREEN -- as would
        // An_ordinary_bundle_still_gets_its_manifest_written, which uses a root that is not a link.
        // README.md promises this configuration "stays fine"; this line is what makes that a claim the
        // suite can lose. Same witness CommitStaging's equality was given when it landed.
        //
        // Checked by hand, not argued -- row M1 of the round-3 table: build the candidate from the
        // CALLER's spelling instead of the resolved root in GenerationManifest.WriteTo,
        //
        //     var path = Path.Combine(bundleRoot, FileName);            // was: Path.Combine(root, ...)
        //
        // and this line is the only one in the suite that goes red. The walk still lands in `real`
        // while `path` names `linked`, so the equality refuses, the manifest is never written, and
        // every other assertion in this file is untouched.
        Assert.True(File.Exists(Path.Combine(real, GenerationManifest.FileName)),
            "the manifest was not written through a bundle root that is itself a link.");
    }

    [Fact]
    public void The_directory_cleanup_after_a_prune_removes_no_link_the_bundle_merely_holds()
    {
        // RemoveEmptyDirectories climbs from a pruned concept's directory to the owned prefix calling
        // Directory.Delete(recursive: true), and it built those paths by string concatenation too. Here
        // the link points back INSIDE the bundle, so the concept file itself resolves inside and is
        // genuinely this producer's to delete -- which is what gets the walk started. The link it walks
        // through is still a piece of structure the operator put there, and no prune may remove it.
        //
        // AND THIS IS WHERE THE ASYMMETRY IS PINNED, so it is worth saying here rather than only in the
        // README. The first assertion below states that a manifest id resolving through an inward
        // junction IS pruned -- the far-side file is deleted. The write side refuses the identical
        // shape: CommitStaging will not move a concept through an inward link and
        // GenerationManifest.WriteTo will not write the manifest through one, both on the ground that
        // the far end was never this run's to touch. RECORDED, NOT SETTLED, and deliberately not argued
        // either way: see producers/README.md, "An open question the writes and the prune answer
        // differently", and the same note at BundleWriter.TryResolveConceptFile. If this assertion is
        // ever inverted, the two write sites have to move with it.
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);

        var real = Path.Combine(tmp.Path, "code", "real");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "b.md"), "---\ntype: Note\n---\n\nreachable two ways.\n");

        var link = Path.Combine(tmp.Path, "code", "csharp", "n", "t2");
        ProducerFixture.CreateDirectoryLink(link, real);

        PlantManifestIds(tmp, Prefix, [A, "code/csharp/n/t2/b"]);

        var result = WriteRun(tmp, [A], complete: true);

        // Both halves. The prune happened (so the walk really ran) ...
        Assert.Equal(new[] { "code/csharp/n/t2/b" }, result.Pruned.Select(id => id.ToString()));

        // ... and the link survived it, still a link rather than a directory the cleanup recreated.
        Assert.True(Directory.Exists(link), "the directory cleanup deleted a link the bundle only pointed through.");
        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
    }

    [Fact]
    public void The_generation_manifest_is_never_written_through_a_link_that_leaves_the_bundle()
    {
        // The write this producer had left ungated while three rounds of review counted the others.
        // `.okfgen-manifest.json` sits at the bundle root, and GenerationManifest.WriteTo reached it
        // with File.WriteAllBytes -- which follows a symbolic link exactly as File.Move and
        // File.Delete do, and opens the far end with FileMode.Create. A bundle whose manifest is a
        // link therefore had an attacker-chosen file replaced by this JSON on every --update. Worse
        // than the class the gated writes belong to: those cost a generated file landing in a
        // pointed-at DIRECTORY; this one names a single file and overwrites it.
        //
        // WHAT THIS TEST CAN AND CANNOT ESTABLISH, per platform, said plainly rather than left to the
        // assertions. The overwrite needs a link whose NAME is a file, and a junction is a directory,
        // so on Windows without SeCreateSymbolicLinkPrivilege the overwrite shape cannot be built at
        // all -- the same limit LinkAt's doc comment records for dangling symbolic links. There the
        // fallback is a junction at the manifest's name, which is still a reparse point the gate must
        // refuse, and which without the gate makes File.WriteAllBytes THROW out of a Write() whose
        // concepts are already committed. Two different damages, one gate, and each platform asserts
        // the one it can actually reach.
        using var tmp = new TempDir();

        var outside = Path.Combine(tmp.Root, "notes");
        Directory.CreateDirectory(outside);
        var victim = Path.Combine(outside, "victim.txt");
        File.WriteAllText(victim, "someone's file, outside the bundle entirely");
        var before = File.ReadAllBytes(victim);

        WriteRun(tmp, [A], complete: true);

        var manifestPath = Path.Combine(tmp.Path, GenerationManifest.FileName);
        File.Delete(manifestPath);

        var overwriteShape = ProducerFixture.TryCreateFileLink(manifestPath, victim);
        if (!overwriteShape)
        {
            ProducerFixture.CreateDirectoryLink(manifestPath, outside);
        }

        var result = WriteRun(tmp, [A], complete: true);

        Assert.Contains(result.Notes, n => n.Contains(GenerationManifest.FileName, StringComparison.Ordinal)
            && n.Contains("symbolic link or junction", StringComparison.Ordinal));

        if (overwriteShape)
        {
            Assert.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(victim)),
                "File.WriteAllBytes followed a link out of the bundle and overwrote a file outside it.");
        }

        // RESTORED, after a round deleted this line as "unfalsifiable both ways". It is inert against
        // GATE mutations, which is all that round tested it against: with both of WriteTo's gates made
        // inert this test dies inside the WriteRun above before ever reaching here, and with them in
        // place the priming WriteRun has already written `a.md`. (Both gates, measured -- inerting only
        // the `landing == path` equality leaves this test GREEN, because a junction pointing OUT of the
        // bundle is refused one gate earlier by ResolveInsideRoot and never reaches the write. The
        // INSIDE twin dies on the equality alone.) But the property the message names is not "the gate
        // is present". It is "a refused manifest does not take the rest of the run down", and THAT can
        // break with no throw anywhere. A writer that unwinds what it committed when
        // `merged.WriteTo` returns false -- deleting the concept files it just wrote, on the reasoning
        // that a run with no ownership record should leave nothing behind -- reaches this line and
        // turns it red. That is a production edit implementing exactly the damage the message names, so
        // the line was falsifiable when it was deleted, and it is the only thing in either
        // manifest-refusal test that watches the committed concepts survive the refusal.
        //
        // RUN BY HAND, not argued. Inside `if (!merged.WriteTo(outPath))` in BundleWriter.Write, ahead
        // of the notes.Add, a loop deleting `outPath/<id>.md` for every id in `merged.ConceptIds`:
        // 2 RED / 561 green -- this test and its INSIDE twin, both at this assertion and with this
        // message, and nothing else in the suite notices. Measured on the suite this line ships with
        // (563 total); if you add a test and do not re-run it, mark the green half stale rather than
        // leaving it.
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md")),
            "the refused manifest write took the rest of the run down with it.");

        // And a refused manifest is a NOTE and never a FAILURE -- by the time WriteTo runs the concepts
        // are on disk and the prune has happened -- so a production edit that reported the refusal as a
        // failure turns this line red. A different mutation from the one above, and the reason both
        // lines are here: the refusal can be mis-handled by over-reporting or by over-reacting, and one
        // assertion sees only one of those.
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void The_generation_manifest_is_never_written_through_a_link_that_stays_INSIDE_the_bundle()
    {
        // THE HALF OF THE MANIFEST WRITE THE GATE ABOVE DOES NOT REACH, and it was left open one round
        // longer than the commit side's equivalent because a comment in GenerationManifest.WriteTo said
        // it was deliberate -- "a manifest linked to another name INSIDE the bundle is contained, and
        // following the link is what the operator asked for". Containment is the wrong question here for
        // the same reason CommitStaging stopped asking it: `.okfgen-manifest.json` is a fixed name at
        // the bundle root, so a link at it does not send the JSON somewhere the operator chose, it
        // redirects the one write this producer makes there onto some other file that IS inside.
        //
        // WHAT THIS TEST EXECUTES AND WHAT IT ONLY STATES, per platform, said plainly rather than left
        // to the assertions -- the same division The_generation_manifest_is_never_written_through_a_
        // link_that_leaves_the_bundle records, and for the same privilege reason.
        //
        // EXECUTED here: a directory JUNCTION at the manifest's name pointing at a directory inside the
        // bundle. It resolves inside, so containment alone passes it, and File.WriteAllBytes then throws
        // UnauthorizedAccessException straight out of BundleWriter.Write -- after the concepts are
        // committed and the prune has run. Measured before the gate, on this host: "Access to the path
        // '...\\.okfgen-manifest.json' is denied", escaping Write() with `a.md` already on disk. A run
        // that succeeded, reported to the operator as one that threw.
        //
        // NOT EXECUTED ON THIS HOST -- PERMANENTLY, NOT PENDING -- BUT THE TEST REACHES FOR IT
        // WHEREVER IT CAN BE BUILT: a FILE symbolic link at the
        // manifest's name pointing at a concept file inside the bundle, where File.WriteAllBytes
        // follows it and replaces that concept with manifest JSON while WriteTo returns true and the
        // run reports success. That is the worse of the two damages. A previous round declined to
        // build it at all, on the ground that a branch which cannot run here would "silently assert
        // nothing" -- which was the wrong call, and the outward sibling sixty lines up had already
        // shown why: TryCreateFileLink first, CreateDirectoryLink as the fallback, and the strong
        // assertion guarded by the flag. That shape asserts the real damage wherever the link CAN be
        // built and nothing extra where it cannot, which is the opposite of asserting nothing.
        // ProducerFixture.TryCreateFileLink's own doc says so: "Returning false and letting a test
        // quietly assert nothing is the outcome this comment exists to prevent."
        //
        // "PERMANENTLY", above, is a property of the HOST and not of the test: Developer Mode cannot
        // be enabled on this machine (confirmed by its owner), and there is no other unprivileged
        // route to File.CreateSymbolicLink on Windows. So this branch will never execute here however
        // many rounds look at it; closing it needs a different platform, where a file symbolic link
        // costs no privilege. The junction half is not in that position -- it is measured on this
        // host, every run, because mklink /J needs no privilege at all.
        //
        // The consequence of the shape that was here: this test hardcoded CreateDirectoryLink, so on
        // LINUX -- where a file symbolic link needs no privilege at all -- it still built a DIRECTORY
        // symlink and still only reached the throw. The overwrite was unreachable on EVERY host, not
        // just this one, while the label said "on this host". Both are fixed below.
        using var tmp = new TempDir();

        WriteRun(tmp, [A], complete: true);

        // The victim of the overwrite shape: a concept this producer wrote a moment ago, inside the
        // bundle, at the path its id names.
        var concept = Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md");

        var target = Path.Combine(tmp.Path, "code", "elsewhere");
        Directory.CreateDirectory(target);

        var manifestPath = Path.Combine(tmp.Path, GenerationManifest.FileName);
        File.Delete(manifestPath);

        var overwriteShape = ProducerFixture.TryCreateFileLink(manifestPath, concept);
        if (!overwriteShape)
        {
            ProducerFixture.CreateDirectoryLink(manifestPath, target);
        }

        // Nothing escapes. In the junction shape, removing the gate is what makes this line throw the
        // UnauthorizedAccessException quoted above -- so on this host the mutation witness is the test
        // dying here, which is stronger than any assertion placed after it.
        var result = WriteRun(tmp, [A], complete: true);

        Assert.Contains(result.Notes, n => n.Contains(GenerationManifest.FileName, StringComparison.Ordinal)
            && n.Contains("symbolic link or junction", StringComparison.Ordinal));

        if (overwriteShape)
        {
            // THE DAMAGE ITSELF, on a host that can build the link. Without the gate the concept file
            // holds the manifest JSON -- which starts `{` and carries `"version"` (Serialize) where a
            // concept starts with a `---` frontmatter fence. Asserted on the shape of the content
            // rather than on a byte-for-byte match against a copy taken before the run, because the
            // run under test rewrites this concept itself a moment earlier and a byte comparison would
            // be asserting write determinism, which is a different property and not this test's.
            var after = File.ReadAllText(concept);
            Assert.StartsWith("---", after, StringComparison.Ordinal);
            Assert.DoesNotContain("\"version\"", after, StringComparison.Ordinal);

            Assert.NotNull(new FileInfo(manifestPath).LinkTarget);
        }
        else
        {
            // BOTH OF THESE ARE THE STRONGEST LINE IN THE TEST, not the weakest, and a round called
            // them weak before measuring them. They pin "the link is still there", which is what
            // separates refusing the write from removing the obstacle -- and removing the obstacle is
            // the fix a maintainer staring at an UnauthorizedAccessException actually reaches for.
            //
            // MEASURED, not argued. Production edit: in GenerationManifest.WriteTo, on the
            // `landing != path` branch, delete the reparse point (Directory.Delete / File.Delete)
            // before returning false -- "clean up the hazard, then refuse", which still emits the note
            // and still writes no JSON through the link. 1 RED / 562 green on the suite this line ships
            // with (563 total), and the one red is THIS assertion, at this line, with
            // `Assert.NotNull() Failure: Value is null`. Every other assertion in both manifest-link
            // tests stays green under it. Nothing else in the suite notices the bundle quietly losing a
            // reparse point it did not create, so if this line goes, that edit ships silently.
            Assert.NotNull(new DirectoryInfo(manifestPath).LinkTarget);
        }

        // THE `Assert.Empty(Directory.EnumerateFileSystemEntries(target))` THAT STOOD HERE IS STILL
        // GONE, AND IT DESERVED TO BE. With a DIRECTORY junction at the manifest's name,
        // File.WriteAllBytes can only throw, and there is no path by which it deposits a file inside
        // `target` -- confirmed by hand on this host, gate removed: the throw happens and the junction's
        // target directory stays empty. The overwriteShape branch above is where the real assertion for
        // the overwrite lives, and it names the concept file, not `target`, because a concept replaced
        // by manifest JSON is the damage this gate exists for.
        //
        // THE `Assert.True(File.Exists(concept), ...)` NEXT TO IT IS BACK, because it was deleted in the
        // same breath and for a reason that only holds against GATE mutations -- see the twin of this
        // comment in The_generation_manifest_is_never_written_through_a_link_that_leaves_the_bundle for
        // the full argument and the measured mutation. In short: the property is "a refused manifest
        // does not take the rest of the run down", a writer that unwinds its committed concepts when
        // `merged.WriteTo` returns false breaks it with no throw at all, and that edit turns this line
        // red (2 RED / 561 green, this test and its OUTSIDE twin). It holds in both branches here: the
        // gate keeps the concept whether the platform built a file link over it or a junction.
        Assert.True(File.Exists(concept), "the refused manifest write took the rest of the run down with it.");

        // And a refused manifest is a NOTE and never a FAILURE: a production edit that reported it as a
        // failure turns this red. A different mutation from the one above -- over-reporting the refusal
        // rather than over-reacting to it -- which is why both lines stand.
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void An_ordinary_bundle_still_gets_its_manifest_written()
    {
        // The other direction of the gate above, because "refuse everything" passes that test. A
        // bundle with no link in it must still get a manifest, and it must be the one this run wrote:
        // a gate that resolved the manifest path wrongly would silence every run's ownership record
        // and disable pruning everywhere, which no other test in this file would notice -- they plant
        // their manifests with PlantManifestIds rather than reading one back.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, GenerationManifest.FileName)));
        Assert.Equal([A, B], GenerationManifest.TryRead(tmp.Path)!.ConceptIds);
    }

    [Fact]
    public void A_previous_manifest_naming_something_outside_the_owned_prefix_cannot_delete_it()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);
        File.WriteAllText(Path.Combine(tmp.Path, "notes.md"), "---\ntype: Note\n---\nKeep me.\n");
        PlantManifestIds(tmp, Prefix, [A, "notes"]);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "notes.md")));
        Assert.Empty(result.Pruned);
        Assert.Contains(result.Notes, n => n.Contains("outside the owned prefix", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unreadable_manifest_is_treated_as_no_manifest_rather_than_an_error()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        File.WriteAllText(Path.Combine(tmp.Path, GenerationManifest.FileName), "{ this is not json");
        Assert.Null(GenerationManifest.TryRead(tmp.Path));

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);
    }

    [Fact]
    public void A_manifest_this_build_cannot_read_is_reported_once_as_a_manifest_and_not_once_per_file()
    {
        // The upgrade path, and the shape the schema bump gave every bundle already on disk. A v1
        // manifest -- or a corrupt one -- is not read at all, so `previous` is null, so every file this
        // run overwrote under the owned prefix looked like a file "no previous manifest claimed",
        // and each got its own alarming note asserting that its body and description were gone. On a
        // real repository that is one line per code concept, on an upgrade, about this producer's own
        // output, and most of it untrue: the manifest is sitting right there.
        //
        // Both halves of the fix are asserted, because either alone passes for the wrong reason: the
        // storm is gone AND the fact that produced it is still reported, once, where it belongs.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        File.WriteAllText(Path.Combine(tmp.Path, GenerationManifest.FileName), "{ this is not json");

        var result = WriteRun(tmp, [A, B], complete: true);

        Assert.DoesNotContain(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));
        Assert.Contains(result.Notes, n => n.Contains("could not read it", StringComparison.Ordinal)
            && n.Contains("pruned no concept", StringComparison.Ordinal));

        // ONE note, not two: this run overwrote two files it could not account for and must not have
        // said so twice.
        Assert.Single(result.Notes, n => n.Contains("could not read it", StringComparison.Ordinal));
        Assert.Contains(result.Notes, n => n.Contains("2 file(s)", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unreadable_manifest_over_a_run_that_overwrote_nothing_does_not_say_it_overwrote_zero_files()
    {
        // The note is emitted whenever a manifest is present and unread, including on a run with
        // nothing to overwrite -- where it rendered "it cannot say which of the 0 file(s) it
        // overwrote under the owned prefix 'code' it had written before; if a concept under that
        // prefix was hand-written, check it against version control now". That is an instruction to
        // go looking for files that do not exist, attached to the one note whose entire purpose is to
        // tell an operator whether they need to look.
        using var tmp = new TempDir();

        // An unread manifest in a bundle holding no concept under the owned prefix, so the run
        // overwrites nothing at all -- the fact still has to be reported, just not with a count.
        File.WriteAllText(Path.Combine(tmp.Path, GenerationManifest.FileName), "{ this is not json");

        var result = WriteRun(tmp, [A], complete: true);

        var note = Assert.Single(result.Notes, n => n.Contains("could not read it", StringComparison.Ordinal));
        Assert.DoesNotContain("0 file(s)", note, StringComparison.Ordinal);

        // Still reported, and still says why nothing was pruned -- "stop emitting the note when the
        // count is zero" would lose the half of it that is always worth saying.
        Assert.Contains("pruned no concept", note, StringComparison.Ordinal);
        Assert.DoesNotContain("check it against version control", note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bundle_with_no_manifest_at_all_still_names_every_file_it_took_over()
    {
        // The other side of the distinction, without which the fix above could be "stop reporting
        // overwrites whenever there is no previous manifest" -- which would silence the one case §6.3
        // rule 2 cannot otherwise reach. Nothing was ever written here by this producer, so "no
        // previous manifest claimed it" is a true statement about each file, and each is named.
        using var tmp = new TempDir();
        foreach (var id in new[] { A, B })
        {
            var path = Path.Combine(tmp.Path, id.Replace('/', Path.DirectorySeparatorChar) + ".md");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "---\ntype: Note\ntitle: Mine\n---\n\nMy notes.\n");
        }

        Assert.False(GenerationManifest.IsPresent(tmp.Path));

        var result = WriteRun(tmp, [A, B], complete: true);

        Assert.Equal(2, result.Notes.Count(n => n.Contains("taken ownership", StringComparison.Ordinal)));
        Assert.DoesNotContain(result.Notes, n => n.Contains("could not read it", StringComparison.Ordinal));
    }

    [Fact]
    public void The_overwrite_note_calls_a_description_lost_when_the_file_really_loses_it()
    {
        // THE COUNTER-EXAMPLE, promoted to a test. The note's preservation branch used to fire on
        // DescriptionResolver.PreservesDescription -- true of exactly this file, whose author marked
        // it `manual` -- and say "§4.2 kept that description, so it is the one thing the overwrite did
        // not destroy". §4.2 is applied by the GENERATOR, and only when the caller supplies
        // GenerateOptions.ExistingFrontmatter; this caller does not, so the description did NOT
        // survive and the note said it had. Every assertion below is about the bytes on disk after the
        // run, which is the thing the previous version of this test never looked at.
        using var tmp = new TempDir();

        var path = Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            $"---\ntype: Note\ntitle: Mine\ndescription: Written by a person.\n{DescriptionResolver.DescriptionSourceKey}: {DescriptionResolver.ManualLabel}\n---\n\nMy notes.\n");

        var result = WriteRun(tmp, [A], complete: true);

        // The outcome first, so the note is measured against it rather than against a rule.
        Assert.True(OkfDocument.TryParse(File.ReadAllText(path), out var rewritten, out _));
        Assert.DoesNotContain("Written by a person.", rewritten.Frontmatter.Description ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("My notes.", rewritten.Body, StringComparison.Ordinal);

        var note = Assert.Single(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));
        Assert.Contains($"`{DescriptionResolver.ManualLabel}`", note, StringComparison.Ordinal);
        Assert.Contains("body, description and any keys", note, StringComparison.Ordinal);
        Assert.DoesNotContain("its description is not", note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overwrite_note_spares_a_description_only_when_the_run_writes_the_same_text_back()
    {
        // The other direction, and the only condition this writer can actually establish: the text
        // already on disk is the text the staged document carries, so the overwrite changes no
        // description -- whoever arranged that, and whether §4.2 was consulted at all. The fixture
        // description is the one Concept() generates, which is what makes the two equal here; in the
        // shipped CLI it is GenerateRun's ExistingFrontmatter wiring that makes them equal.
        using var tmp = new TempDir();

        var path = Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            $"---\ntype: Note\ntitle: Mine\ndescription: d\n{DescriptionResolver.DescriptionSourceKey}: {DescriptionResolver.ManualLabel}\n---\n\nMy notes.\n");

        var result = WriteRun(tmp, [A], complete: true);

        // The description really is still there, and the body really is gone -- the note claims both.
        Assert.True(OkfDocument.TryParse(File.ReadAllText(path), out var rewritten, out _));
        Assert.Equal("d", rewritten.Frontmatter.Description);
        Assert.DoesNotContain("My notes.", rewritten.Body, StringComparison.Ordinal);

        var note = Assert.Single(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));
        Assert.Contains("its description is not", note, StringComparison.Ordinal);
        Assert.DoesNotContain("body, description and any keys", note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overwrite_note_still_says_a_derived_description_is_gone()
    {
        // A `description_source` this producer DOES derive, carrying text the run does not write back.
        // Kept from the previous round because it guards the other blanket failure: a fix that softens
        // the wording for every file carrying the key would say the description survived when it did
        // not.
        //
        // The assertion on the file below is a FIXTURE PREMISE, not the load-bearing one, and this
        // comment used to call it "what makes that non-vacuous". It does not: CommitStaging File.Moves
        // the staged document over the destination, so the description on disk afterwards is whatever
        // the staged concept carried, and no edit to the note's wording can make it "Derived once."
        // again. It is worth asserting -- it says the fixture really did get overwritten -- but what
        // makes the test bite is the three note assertions under it. (The sibling test's
        // `Assert.Equal("d", ...)` IS load-bearing, because there the staged text and the text on disk
        // are meant to be equal and the note's claim rests on exactly that.)
        using var tmp = new TempDir();

        var path = Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            $"---\ntype: Note\ntitle: Mine\ndescription: Derived once.\n{DescriptionResolver.DescriptionSourceKey}: {SignatureSource.SourceLabel}\n---\n\nMy notes.\n");

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(OkfDocument.TryParse(File.ReadAllText(path), out var rewritten, out _));
        Assert.NotEqual("Derived once.", rewritten.Frontmatter.Description);

        var note = Assert.Single(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));
        Assert.Contains($"`{SignatureSource.SourceLabel}`", note, StringComparison.Ordinal);
        Assert.Contains("body, description and any keys", note, StringComparison.Ordinal);
        Assert.DoesNotContain("its description is not", note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_manifest_from_an_unknown_schema_version_authorizes_nothing()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        var path = Path.Combine(tmp.Path, GenerationManifest.FileName);
        var text = File.ReadAllText(path);

        // Read off the constant rather than pinned to a literal: with `"version": 1` hard-coded here
        // this test silently stopped substituting anything the moment the schema was bumped, and then
        // asserted that a manifest of the CURRENT version authorizes nothing -- passing only because
        // the run it was aiming at had been replaced by a different one.
        var current = $"\"version\": {GenerationManifest.SchemaVersion}";
        Assert.Contains(current, text, StringComparison.Ordinal);
        File.WriteAllText(path, text.Replace(current, "\"version\": 99", StringComparison.Ordinal));

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);
    }

    // ---------------------------------------------------------------------------------------------
    // The manifest is written output (§6.2), so it obeys the same rules as the bundle.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_manifest_is_not_discovered_as_a_concept()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, GenerationManifest.FileName)));

        // Both halves, because "not a concept" is not the property that matters -- "invisible to the
        // bundle model" is. Name the manifest `.md` and it stops being a concept only by failing to
        // parse as one, which is a diagnostic in every `okf validate` run from then on.
        var bundle = Bundle.Load(tmp.Path);
        Assert.DoesNotContain(bundle.Concepts, c => c.Path.EndsWith(GenerationManifest.FileName, StringComparison.Ordinal));
        Assert.DoesNotContain(bundle.ParseProblems, p => p.RawName.EndsWith(GenerationManifest.FileName, StringComparison.Ordinal));
    }

    [Fact]
    public void The_manifest_is_written_after_the_concepts_it_describes()
    {
        // Ordering, pinned rather than assumed: the manifest is the record of what the bundle holds,
        // and it is the licence the NEXT run deletes by, so it must never claim an id that did not
        // actually land. Written last, after CommitStaging has reported which destinations it could
        // not take, the failed ids can be subtracted (BundleWriter's `failed` set). Written first,
        // they could not be: the manifest would claim `b` before anything had tried to write it.
        //
        // THE MECHANISM HERE CHANGED, and the old one is worth recording because it was the more
        // obvious one. This test used to assert that the run THREW -- the commit's File.Move raised
        // UnauthorizedAccessException against the directory below, that escaped BundleWriter.Write,
        // and the manifest was never reached at all. That escape was a defect in its own right (it
        // took the whole run down over one unwritable destination) and CommitStaging now catches it
        // and records a write failure instead. So the run completes, and the ordering has to be
        // observed by what the manifest SAYS rather than by the run dying before it is written.
        //
        // The replacement is the stronger observation of the two: subtracting the failed id is only
        // possible after the commit has run, so "the manifest does not claim `b`" cannot be true of a
        // manifest written first.
        //
        // AND THERE IS NO PRIMING RUN, which there was, and the comment below was false because of it.
        // It said the two halves together cover "a manifest that was never written" -- but with a first
        // run in front of them, TryRead came back with the PREVIOUS manifest, whose concept set is
        // exactly [A], so all three assertions passed over a run that wrote no manifest at all.
        //
        // THE MUTATION THAT SHOWS IT, named exactly as it was run, because the sentence that stood here
        // named a different one and got its outcome wrong. It is NOT "delete `merged.WriteTo(outPath)`":
        // that removes the write for EVERY run, the priming one included, so it takes the fallback away
        // along with the thing being tested. Measured on the suite this line ships with (563 total),
        // `if (!merged.WriteTo(outPath))` -> `if (merged is null)` goes 37 RED / 526 green, and NOT
        // "across the file" -- the previous wording said 35 and said "across the file", and both halves
        // were wrong. The 37 span four classes: 32 in PruningTests, 3 in CliTests
        // (Check_forwards_the_note_that_explains_a_drift_the_drift_line_cannot,
        // Dropping_include_internal_does_not_delete_the_concepts_it_stopped_covering,
        // No_code_over_a_code_bundle_deletes_nothing_and_leaves_the_manifest_alone), 1 in CheckTests
        // (Check_compares_the_generation_manifest_too) and 1 BlastRadiusTests theory case
        // (mutation: DeleteMethod).
        //
        // THE "32" IS THE ONE FIGURE HERE THAT IS NOT PINNED BY NAME, and it is a class total, so it
        // moves whenever PruningTests gains or loses a test that touches the manifest write -- which is
        // most of them. The other five are named and a maintainer can check each one; a maintainer who
        // re-measures this and gets 33 has almost certainly added a test, not found a discrepancy.
        // Treat a changed 32 as a re-measurement to record, and only the named five as claims that
        // could be falsified. Same rule as the green half of N1 above: if you add a test here and do
        // not re-run this mutation, mark the count stale rather than leaving it. The mutation
        // that isolates this blind spot has to leave successful runs writing normally and skip only the
        // write on a run that had a failure:
        //
        //     if (failures.Count == 0 && !merged.WriteTo(outPath))     // BundleWriter.Write
        //
        // Measured by hand under that mutation: with the priming run reinstated the test is GREEN --
        // NotNull, "claims A" and "does not claim B" are all satisfied by the first run's manifest. As
        // written below, with the priming run gone, it is RED at the NotNull. That is the whole gap,
        // and the NotNull is the assertion that closes it.
        using var tmp = new TempDir();

        // A directory sitting exactly where a concept file must land, created directly rather than by a
        // first run. The move that commits staging cannot overwrite it, so the failure lands in the one
        // window that distinguishes the two orderings: after staging succeeded, before the manifest is
        // written.
        Directory.CreateDirectory(Path.Combine(tmp.Path, "code", "csharp", "n", "t", "b.md"));

        var result = WriteRun(tmp, [A, B], complete: true);

        Assert.Single(result.Failures, f => f.Id.ToString() == B);

        // Three assertions, each covering the others' blind spot. "Does not claim B" passes over a
        // manifest that was never written -- NotNull is what catches that. "Claims A" passes over one
        // written before the commit -- but a manifest written first would carry the run's full id set,
        // B included, so "does not claim B" is what catches that.
        var manifest = GenerationManifest.TryRead(tmp.Path);
        Assert.NotNull(manifest);
        Assert.DoesNotContain(B, manifest.ConceptIds);
        Assert.Contains(A, manifest.ConceptIds);

        // Deliberately NOT an assertion that the manifest bytes are unchanged, which is what this test
        // checked before. There is now no earlier manifest for them to be unchanged from, and even with
        // one it passed for a reason that had nothing to do with the ordering.
        Assert.Empty(Directory.EnumerateDirectories(tmp.Root, ".okfgen-staging-*"));
    }

    [Fact]
    public void A_bundle_carrying_the_manifest_still_validates()
    {
        // The manifest lives inside the bundle, so "it is not a concept" is only half the claim; the
        // other half is that `okf validate` has nothing to say about it either.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var outcome = new BundleValidationRunner().Validate(tmp.Path);

        Assert.Equal(0, outcome.ErrorCount);
        Assert.True(outcome.IsConformant);
    }

    [Fact]
    public void The_manifest_is_byte_identical_across_two_runs_over_the_same_input()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        var first = File.ReadAllBytes(Path.Combine(tmp.Path, GenerationManifest.FileName));

        WriteRun(tmp, [A, B], complete: true);

        Assert.Equal(first, File.ReadAllBytes(Path.Combine(tmp.Path, GenerationManifest.FileName)));
    }

    [Fact]
    public void The_manifest_sorts_what_it_is_handed_rather_than_recording_the_order_it_arrived_in()
    {
        // Handed in reverse, so the sort chain is what puts it right: delete either OrderBy in
        // GenerationManifest.Normalized and this goes red rather than passing by luck.
        //
        // THE PAIRS ARE THE TEST. This used to hand in `a`/`b` and `src/A.cs`/`src/Z.cs`, which sort
        // the same way under every comparer there is -- so it measured SORTEDNESS and called it
        // Ordinal. Swapping every `StringComparer.Ordinal` in `Normalized` for `CurrentCulture` left
        // it green, though §6.2 pins Ordinal, and the reason it is pinned is that this file is
        // compared byte for byte by `--check`: a linguistic sort makes the bytes depend on the
        // machine's locale, so a bundle generated under one culture reports drift under another with
        // nothing in the source changed.
        //
        // Both pairs below were MEASURED to invert between the two, against `InvariantCulture` as
        // well as `CurrentCulture`, so this discriminates wherever it runs rather than only under the
        // author's locale:
        //
        //   ids:   `_` is 0x5F and `0` is 0x30, so Ordinal puts `m0` first; a linguistic comparer
        //          weighs punctuation below digits and puts `m_1` first.
        //   paths: `Z` is 0x5A and `a` is 0x61, so Ordinal puts `Z.cs` first; a linguistic comparer
        //          treats case as a tertiary difference and puts `a.cs` first.
        //
        // Each is handed in the LINGUISTIC order, which is the order a culture-sensitive sort would
        // leave untouched -- so that mutation cannot pass by leaving the input alone.
        const string firstId = "code/csharp/n/t/m0";
        const string secondId = "code/csharp/n/t/m_1";
        using var tmp = new TempDir();
        new GenerationManifest(
                Prefix,
                [new ManifestConcept(secondId, ["src/a.cs", "src/Z.cs"]), new ManifestConcept(firstId, [])],
                ["src/a.cs", "src/Z.cs"],
                ScopeOptions.Default)
            .WriteTo(tmp.Path);

        var text = File.ReadAllText(Path.Combine(tmp.Path, GenerationManifest.FileName));

        Assert.True(text.IndexOf($"\"{firstId}\"", StringComparison.Ordinal) < text.IndexOf($"\"{secondId}\"", StringComparison.Ordinal));
        Assert.True(text.IndexOf("src/Z.cs", StringComparison.Ordinal) < text.IndexOf("src/a.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void The_manifest_records_the_files_the_run_read_in_full_and_only_those()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true,
            attempted: [(SharedSource, FileStatus.Extracted), ("src/X.cs", FileStatus.SkippedTooLarge)]);

        var manifest = GenerationManifest.TryRead(tmp.Path);

        Assert.NotNull(manifest);
        Assert.Equal(new[] { SharedSource }, manifest.ExtractedFiles);
    }

    [Fact]
    public void The_manifest_uses_line_feeds_whatever_the_host_calls_a_newline()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var text = File.ReadAllText(Path.Combine(tmp.Path, GenerationManifest.FileName));

        Assert.Contains('\n', text);
        Assert.DoesNotContain('\r', text);
    }

    // ---------------------------------------------------------------------------------------------
    // What pruning leaves behind.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Pruning_the_last_concept_in_a_directory_removes_the_directory_too()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, "code/csharp/n/x/y"], complete: true);

        WriteRun(tmp, [A], complete: true);

        Assert.False(Directory.Exists(Path.Combine(tmp.Path, "code/csharp/n/x")));
        Assert.True(Directory.Exists(Path.Combine(tmp.Path, "code/csharp/n/t")));
    }

    [Fact]
    public void A_directory_still_holding_something_of_someone_elses_is_left_alone()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, "code/csharp/n/x/y"], complete: true);
        File.WriteAllText(Path.Combine(tmp.Path, "code/csharp/n/x/human.md"), "---\ntype: Note\n---\nMine.\n");

        WriteRun(tmp, [A], complete: true);

        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/x/y.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/x/human.md")));
    }

    // ---------------------------------------------------------------------------------------------
    // The ownership the manifest records comes from the generator, not from a second copy of the id rules.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_generated_code_concept_records_the_files_it_was_declared_in()
    {
        var concept = Generated("code/csharp/n/t/scan");

        Assert.Equal(new[] { "src/T.cs" }, concept.SourceFiles);
    }

    [Fact]
    public void A_synthesized_container_records_every_file_beneath_it()
    {
        // A container is not declared anywhere, so with no owners it could never be pruned -- and it
        // can carry a hand-written description that pruning would destroy. Its honest owners are the
        // files of everything nested under it.
        var container = Generated("code/csharp/n");

        Assert.Equal(new[] { "src/Other.cs", "src/T.cs" }, container.SourceFiles);
    }

    [Fact]
    public void A_concept_that_is_not_derived_from_source_records_no_owner_and_is_never_pruned()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A, "code/csharp/n/t/orphan"], complete: true,
            sources: Owners(("code/csharp/n/t/orphan", [])));

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/orphan.md")));
        Assert.Empty(result.Pruned);
    }

    // ---------------------------------------------------------------------------------------------
    // Rule 2's other half: an unclaimed file is safe from deletion, and was not safe from overwrite.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_run_that_takes_over_a_file_no_manifest_claimed_says_which_one_it_overwrote()
    {
        // §6.3 rule 2 stops this producer DELETING a file no manifest claims. Nothing stopped it
        // writing over one: the moment the generator produces the same id, CommitStaging moves the
        // staged file with overwrite: true and the hand-written body and description are gone. There
        // was no signal at all -- ReportUnownedFiles computes owned as (this run's manifest) U (the
        // previous one), and this run's manifest now claims the id, so the file reads as owned.
        using var tmp = new TempDir();

        var path = Path.Combine(tmp.Path, "code", "csharp", "n", "t", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "---\ntype: Note\ntitle: Mine\ndescription: Written by a person.\n---\n\nMy notes.\n");

        var result = WriteRun(tmp, [A], complete: true);

        // The overwrite still happens -- that is the behaviour, stated rather than hidden. The note is
        // the whole of the remedy, so it has to name the file and say what it could not tell about it.
        Assert.DoesNotContain("My notes.", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Contains(result.Notes, n => n.Contains(A, StringComparison.Ordinal)
            && n.Contains("taken ownership", StringComparison.Ordinal)
            && n.Contains("no `description_source`", StringComparison.Ordinal));
    }

    [Fact]
    public void A_run_over_its_own_previous_output_takes_over_nothing_and_says_nothing()
    {
        // The other direction, without which the note above passes just as happily on a writer that
        // announces an ownership claim for every file it writes -- which would bury the one case that
        // matters under a note per concept per run.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        var result = WriteRun(tmp, [A, B], complete: true);

        Assert.DoesNotContain(result.Notes, n => n.Contains("taken ownership", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------
    // The scope the previous run covered, which is the difference between "deleted" and "out of scope".
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_run_that_narrows_its_scope_deletes_nothing_and_names_the_flag_that_was_dropped()
    {
        // The asymmetry that made this dangerous: FileEligibility filters TESTS at the file level and
        // VISIBILITY at the symbol level. Drop --include-tests and the owning file is never visited, so
        // it is neither attempted nor gone and its concepts are held back -- correct, by accident of
        // where the filter sits. Drop --include-internal and the owning file IS visited and comes back
        // Extracted, so every internal symbol's concept looks settled and was deleted, with any manual
        // description on it, while the run reported the deletion as a symbol gone from the repository.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true, scope: new ScopeOptions(IncludeTests: false, IncludeInternal: true));

        var result = WriteRun(tmp, [A], complete: true, scope: ScopeOptions.Default);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);
        Assert.Contains(result.Notes, n => n.Contains("--include-internal", StringComparison.Ordinal)
            && n.Contains("out of scope rather than gone", StringComparison.Ordinal));
    }

    [Fact]
    public void The_narrowing_refusal_survives_the_manifest_the_refusing_run_writes()
    {
        // THREE runs, and the third is the one that matters. The refusal above kept B by carrying its
        // manifest entry forward -- but the merged manifest used to record THIS run's narrow scope over
        // a concept set that now included a wide run's ids. The next identical command then compared
        // equal scopes, saw no narrowing, found B settled (its owning file was read cleanly) and
        // deleted it: the refusal was a one-run reprieve, and running the same safe command twice was
        // enough to lose the work it existed to protect.
        //
        // Two runs is exactly what the fix's own regression test used to do, which is why this one goes
        // to four: three narrowed runs after the wide one, so a merge that widens the scope only once
        // is caught as well.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true, scope: new ScopeOptions(IncludeTests: false, IncludeInternal: true));

        for (var run = 1; run <= 3; run++)
        {
            var result = WriteRun(tmp, [A], complete: true, scope: ScopeOptions.Default);

            Assert.True(
                File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")),
                $"narrowed run {run} deleted a concept only the wider run could account for.");
            Assert.Empty(result.Pruned);
            Assert.Contains(result.Notes, n => n.Contains("--include-internal", StringComparison.Ordinal));

            // The record on disk, not just the behaviour: the manifest has to keep claiming B, and to
            // keep saying the set it claims needs --include-internal to account for.
            var manifest = GenerationManifest.TryRead(tmp.Path);
            Assert.NotNull(manifest);
            Assert.Contains(B, manifest.ConceptIds);
            Assert.Equal(new ScopeOptions(IncludeTests: false, IncludeInternal: true), manifest.Scope);
        }

        // The other direction, or a merge that simply pinned the widest scope for ever would pass just
        // as happily: once a run accounts for every id the manifest claims, nothing is carried, the
        // set is that run's own output, and the scope must come back down to what that run covered
        // rather than claiming a coverage nobody asked for.
        var accounted = WriteRun(tmp, [A, B], complete: true, scope: ScopeOptions.Default);

        Assert.Empty(accounted.Pruned);
        Assert.Equal(ScopeOptions.Default, GenerationManifest.TryRead(tmp.Path)?.Scope);
    }

    [Fact]
    public void A_run_that_widens_its_scope_prunes_exactly_as_it_always_did()
    {
        // Only NARROWING is a reason to refuse. Without this, "record the scope" could be implemented
        // as "never prune when the two differ", which would make pruning die the first time anyone
        // passed a flag -- and the test above would not notice.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true, scope: ScopeOptions.Default);

        var result = WriteRun(tmp, [A], complete: true, scope: new ScopeOptions(IncludeTests: true, IncludeInternal: true));

        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.Equal(new[] { B }, result.Pruned.Select(id => id.ToString()));
    }

    [Fact]
    public void A_manifest_that_records_no_scope_authorizes_no_deletion()
    {
        // A hand-assembled or hand-edited manifest inside a schema this build does read. "No scope
        // recorded" is not "the narrowest scope"; it is a question the file does not answer, and the
        // only safe reading of an unanswered question here is to keep the concept.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);

        // `Scope: null` is spelled out rather than omitted: the record has no default for that
        // parameter, so "no scope recorded" is a thing a caller says on purpose and a reader can see.
        new GenerationManifest(
                Prefix,
                [new ManifestConcept(A, [SharedSource]), new ManifestConcept(B, [SharedSource])],
                [SharedSource],
                Scope: null)
            .WriteTo(tmp.Path);

        var result = WriteRun(tmp, [A], complete: true);

        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Empty(result.Pruned);

        var note = Assert.Single(result.Notes, n => n.Contains("records no extraction scope", StringComparison.Ordinal));

        // The refusal is STICKY, and the note has to name the way out. MergedScope writes a null
        // scope forward for as long as anything is carried, so this bundle refuses on this branch on
        // every subsequent run -- asserted below rather than argued -- and an operator reading only
        // "records no extraction scope" is told a fact about the file with no move attached.
        Assert.Contains("--reset", note, StringComparison.Ordinal);

        var second = WriteRun(tmp, [A], complete: true);
        Assert.Contains(second.Notes, n => n.Contains("records no extraction scope", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
    }

    [Fact]
    public void The_manifest_records_the_scope_the_run_covered()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true, scope: new ScopeOptions(IncludeTests: true, IncludeInternal: false));

        Assert.Equal(new ScopeOptions(IncludeTests: true, IncludeInternal: false), GenerationManifest.TryRead(tmp.Path)?.Scope);
    }

    // ---------------------------------------------------------------------------------------------
    // #168: the same flags can mean a different scope in a different build.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_manifest_records_the_scope_rule_the_run_applied()
    {
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);

        Assert.Equal(FileEligibility.ScopeRule, GenerationManifest.TryRead(tmp.Path)?.ScopeRule);
        Assert.Contains(
            $"\"rule\": {FileEligibility.ScopeRule}",
            File.ReadAllText(Path.Combine(tmp.Path, GenerationManifest.FileName)),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(1)]
    public void A_manifest_written_under_another_scope_rule_authorizes_no_deletion_on_any_run(int? otherRule)
    {
        // Same flags, different rule: a concept missing from this run may only have left the scope. And
        // it has to hold on the NEXT run too -- recording this run's rule over a concept it carried
        // would make the refusal a one-run reprieve, the same defect the scope flags once had. A newer
        // rule is as unknown as an older one.
        var rule = otherRule is -1 ? FileEligibility.ScopeRule + 1 : otherRule;
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        RewriteScopeRule(tmp, rule);

        for (var run = 1; run <= 3; run++)
        {
            var result = WriteRun(tmp, [A], complete: true);

            Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")), $"run {run} deleted it.");
            Assert.Empty(result.Pruned);
            var note = Assert.Single(result.Notes, n => n.Contains("scope rule", StringComparison.Ordinal));
            Assert.Contains("--reset", note, StringComparison.Ordinal);
            Assert.Contains(result.Notes, n => n.Contains($"'{B}'", StringComparison.Ordinal));
            Assert.Equal(rule, GenerationManifest.TryRead(tmp.Path)?.ScopeRule);
        }
    }

    [Fact]
    public void A_run_that_accounts_for_every_claimed_id_records_the_current_scope_rule()
    {
        // The ordinary way an old manifest is brought up to date: nothing went missing, so nothing is
        // carried and nothing is in question.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        RewriteScopeRule(tmp, null);

        var result = WriteRun(tmp, [A, B], complete: true);

        Assert.DoesNotContain(result.Notes, n => n.Contains("scope rule", StringComparison.Ordinal));
        Assert.Equal(FileEligibility.ScopeRule, GenerationManifest.TryRead(tmp.Path)?.ScopeRule);
    }

    [Fact]
    public void Deleting_the_kept_concepts_by_hand_ends_the_scope_rule_refusal()
    {
        // The way out that does not cost the hand-written descriptions `--reset` would: the operator
        // reads the kept concepts, removes the stale ones, and the manifest stops claiming a file that
        // is not there. Nothing is deleted by the producer to get there.
        using var tmp = new TempDir();
        WriteRun(tmp, [A, B], complete: true);
        RewriteScopeRule(tmp, null);
        WriteRun(tmp, [A], complete: true);

        File.Delete(Path.Combine(tmp.Path, "code/csharp/n/t/b.md"));
        var result = WriteRun(tmp, [A], complete: true);

        Assert.Empty(result.Pruned);
        var manifest = GenerationManifest.TryRead(tmp.Path)!;
        Assert.Equal([A], manifest.ConceptIds);
        Assert.Equal(FileEligibility.ScopeRule, manifest.ScopeRule);

        // And pruning works again from there.
        WriteRun(tmp, [A, B], complete: true);
        Assert.Equal([B], WriteRun(tmp, [A], complete: true).Pruned.Select(id => id.ToString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Releasing_a_hand_deleted_concept_leaves_no_index_listing_it(bool wholeDirectory)
    {
        // The advice the refusal gives is "delete the stale files and run again". Following it must not
        // leave an index.md, here or above, still listing what was deleted -- and no later run would
        // clean it up, since the id leaves the manifest on this one.
        const string Elsewhere = "code/csharp/n/u/b";
        using var tmp = new TempDir();
        WriteRun(tmp, [A, Elsewhere], complete: true);
        RewriteScopeRule(tmp, null);
        var directory = Path.Combine(tmp.Path, "code", "csharp", "n", "u");
        if (wholeDirectory)
        {
            Directory.Delete(directory, recursive: true);
        }
        else
        {
            File.Delete(Path.Combine(directory, "b.md"));
        }

        var result = WriteRun(tmp, [A], complete: true);

        Assert.Empty(result.Pruned);
        Assert.False(Directory.Exists(directory));
        Assert.DoesNotContain(
            "(u/index.md)",
            File.ReadAllText(Path.Combine(tmp.Path, "code", "csharp", "n", "index.md")),
            StringComparison.Ordinal);
    }

    private static void RewriteScopeRule(TempDir tmp, int? rule)
    {
        var manifest = GenerationManifest.TryRead(tmp.Path)!;
        Assert.True((manifest with { ScopeRule = rule }).WriteTo(tmp.Path));
        Assert.Equal(rule, GenerationManifest.TryRead(tmp.Path)!.ScopeRule);
    }

    [Fact]
    public void The_directory_ladder_stops_at_the_owned_prefix_root_and_not_above_it()
    {
        // `IsWithinPrefixRoot` is the only thing between RemoveEmptyDirectories' walk and the bundle
        // root, and no test put it on the critical path: every other fixture here leaves a sibling
        // directory that breaks the loop after one rung, so the walk never climbs far enough for the
        // guard to be what stops it.
        //
        // The prefix is two segments deep on purpose. With `code`, the rung above the prefix root is
        // the bundle root, which `overview.md` already protects through the files check -- so deleting
        // the guard changes nothing observable and a test written that way proves nothing. With
        // `code/csharp`, the rung above is `code`, which is empty by then and has no file and no
        // sibling to protect it. The guard is the only reason it survives.
        using var tmp = new TempDir();

        WriteRun(tmp, [A], complete: true, ownedPrefix: "code/csharp");
        var codeDirectory = Path.Combine(tmp.Path, "code");
        Assert.True(Directory.Exists(Path.Combine(codeDirectory, "csharp", "n", "t")));

        var result = WriteRun(tmp, [], complete: true, ownedPrefix: "code/csharp");

        // The ladder did climb -- without this the assertion below would pass over a walk that never
        // ran at all, which is the failure mode the finding is about.
        Assert.Contains(A, result.Pruned.Select(id => id.ToString()));
        Assert.False(Directory.Exists(Path.Combine(codeDirectory, "csharp")));

        // And it stopped where it had to.
        Assert.True(Directory.Exists(codeDirectory));
    }

    [Fact]
    public void A_rename_prunes_the_old_id_and_writes_the_new_one_in_the_same_run()
    {
        // The one destructive interaction no test ran. §6.3's "not visited AND not on disk" inference
        // was accepted partly on the claim that a rename is covered; it was not. It is also the shape
        // this producer causes on itself: any change to the id scheme renames every concept it touches,
        // so the run that follows such a change IS this test.
        //
        // Ordering is what makes it safe and what makes it worth pinning: Reconcile runs AFTER
        // CommitStaging, and its candidates exclude this run's own ids -- so the new file is on disk
        // before the old one is considered for deletion, and a scheme where the new id sorted before
        // the old could not delete the new one by mistake.
        using var tmp = new TempDir();

        WriteRun(tmp, [A], complete: true);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));

        var result = WriteRun(tmp, [B], complete: true);

        // Both directions, because a writer that deleted everything would satisfy the first alone and a
        // writer that deleted nothing would satisfy the second alone.
        Assert.False(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/a.md")));
        Assert.True(File.Exists(Path.Combine(tmp.Path, "code/csharp/n/t/b.md")));
        Assert.Equal([A], result.Pruned.Select(id => id.ToString()));

        // And the manifest tracks the rename rather than accumulating: a manifest still claiming the old
        // id would make the NEXT run treat it as a candidate all over again.
        var claimed = GenerationManifest.TryRead(tmp.Path)!.ConceptIds.Select(id => id.ToString()).ToList();
        Assert.Contains(B, claimed);
        Assert.DoesNotContain(A, claimed);
    }

    [Fact]
    public void The_manifest_write_leaves_no_temporary_behind_and_lands_readable()
    {
        // WHAT THIS DOES NOT WITNESS, named first because the test used to be called
        // `..._is_staged_and_moved_...` and could not see either half of that.
        //
        // The reason `GenerationManifest.WriteTo` stages is that `File.WriteAllBytes` truncates first
        // and fills after, so a process dying between the two leaves a manifest that is present, short
        // and not JSON -- the one truncate-then-write in a design whose whole point is that a bundle is
        // never observed half-written. That window opens and closes INSIDE one call, so no in-process
        // test can stand in it: both assertions below hold identically for the plain
        // `File.WriteAllBytes(path, ...)` the staging replaced -- no `.tmp` is ever created, and the
        // manifest is written in full. MEASURED with that mutation in place: this test stays green.
        //
        // Witnessing it would need the same kind of collaborator seam `TreeSitterExtractor` took for
        // its size check (`IFileSystemReader`, added because "the guarantee is about an operation that
        // did not happen, and only a collaborator can witness that"). That seam does not exist on the
        // write side, and inventing one is a production change this test is not the place to make. The
        // argument for staging is at `WriteTo`; this is not its proof.
        //
        // What IS asserted here is real and was worth a test of its own: the staged file does not
        // survive. A leftover would accumulate one per run in the user's bundle, and
        // `ReportUnownedFiles` would have nothing to say about it -- it is not a concept and not under
        // the owned prefix. That is the one mutation this catches: staging without moving.
        using var tmp = new TempDir();
        WriteRun(tmp, [A], complete: true);

        Assert.Empty(Directory.EnumerateFiles(tmp.Path, "*.tmp", SearchOption.AllDirectories));

        // And the manifest that landed is readable, so a staged file was not left in place under
        // another name in place of the real one.
        Assert.NotNull(GenerationManifest.TryRead(tmp.Path));
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers.
    // ---------------------------------------------------------------------------------------------

    private static WriteResult WriteRun(
        TempDir tmp,
        IReadOnlyList<string> ids,
        bool complete,
        IReadOnlyList<(string Path, FileStatus Status)>? attempted = null,
        IReadOnlyDictionary<string, string[]>? sources = null,
        string? ownedPrefix = null,
        string? repoPath = null,
        ScopeOptions? scope = null)
    {
        var concepts = ids
            .Select(id => Concept(id, sources is not null && sources.TryGetValue(id, out var own) ? own : [SharedSource]))
            .ToList();

        var status = new RunStatus(complete, attempted ?? [(SharedSource, FileStatus.Extracted)]);
        var manifest = GenerationManifest.ForRun(ownedPrefix ?? Prefix, concepts, status, scope ?? ScopeOptions.Default);

        return new BundleWriter().Write(tmp.Path, concepts, WritePolicy.Update, repoPath ?? tmp.RepoPath, manifest, status);
    }

    /// <summary>
    /// A run that writes one concept and then throws while the caller is still enumerating -- the
    /// shape of a generation that dies part-way, and the only way to reach the commit boundary from
    /// outside. The concept it does yield carries a DIFFERENT body from the one already in the bundle,
    /// so that a writer without staging would visibly overwrite it and the test would fail.
    /// </summary>
    private static void WriteRunThatThrows(TempDir tmp, WritePolicy policy = WritePolicy.Update)
    {
        var concepts = new ThrowingList([Concept(A, [SharedSource], body: "a body this run must never commit")]);
        var status = RunStatus.Complete;

        new BundleWriter().Write(
            tmp.Path,
            concepts,
            policy,
            tmp.RepoPath,
            GenerationManifest.ForRun(Prefix, [], status, ScopeOptions.Default),
            status);
    }

    private static GeneratedConcept Concept(string id, IReadOnlyList<string> sources, string body = "generated") =>
        new(ConceptId.Parse(id),
            OkfDocumentBuilder.ForType("C# Member").Title(id).Description("d").Body($"# {id}\n\n{body}\n").Build())
        {
            SourceFiles = sources,
        };

    private static Dictionary<string, string[]> Owners(params (string Id, string[] Files)[] entries) =>
        entries.ToDictionary(e => e.Id, e => e.Files, StringComparer.Ordinal);

    /// <summary>
    /// Replaces the manifest in the bundle with one naming exactly <paramref name="ids"/>, each owned
    /// by the cleanly-extracted fixture source -- the way an operator, or anything else on the machine,
    /// could edit the file this producer trusts.
    ///
    /// <para>The scope is always recorded, so that a test planting a manifest exercises the check it is
    /// aiming at rather than tripping the scope gate on the way in -- a scope-less manifest prunes
    /// nothing at all, which is what
    /// <see cref="A_manifest_that_records_no_scope_authorizes_no_deletion"/> pins deliberately.</para>
    /// </summary>
    private static void PlantManifestIds(TempDir tmp, string ownedPrefix, IReadOnlyList<string> ids, ScopeOptions? scope = null) =>
        new GenerationManifest(
                ownedPrefix,
                [.. ids.Select(id => new ManifestConcept(id, [SharedSource]))],
                [SharedSource],
                scope ?? ScopeOptions.Default)
        {
            ScopeRule = FileEligibility.ScopeRule,
        }
            .WriteTo(tmp.Path);

    /// <summary>One concept from a real <see cref="ConceptGenerator"/> run over the fixture graph below.</summary>
    private static GeneratedConcept Generated(string id) =>
        new ConceptGenerator()
            .Generate(new RepositorySnapshot("/repo", "my-repo", [], []), OwnershipGraph(), new GenerateOptions { Profiles = [CSharp] })
            .Single(c => c.Id.ToString() == id);

    private static readonly LanguageProfile CSharp = new(
        Language: "csharp",
        GrammarName: "c_sharp",
        DeclarationQuery: string.Empty,
        CallQuery: string.Empty,
        DocCommentPrefix: "///",
        FileExtensions: [".cs"]);

    /// <summary>
    /// Two types in <c>N</c>, declared in two different files, so the container above them has more
    /// than one owner and a union is distinguishable from "whichever file came first".
    /// </summary>
    private static CodeGraphModel OwnershipGraph() => new(
        [
            new SymbolFact(SymbolKind.Type, "csharp", "N", "T", "public class T", SymbolVisibility.Public, "src/T.cs", 0, 1, 1, 2, null),
            new SymbolFact(SymbolKind.Member, "csharp", "N.T", "Scan", "public void Scan()", SymbolVisibility.Public, "src/T.cs", 2, 3, 3, 4, null),
            new SymbolFact(SymbolKind.Type, "csharp", "N", "Other", "public class Other", SymbolVisibility.Public, "src/Other.cs", 0, 1, 1, 2, null),
        ],
        [],
        RunStatus.Complete);

    /// <summary>
    /// A concept sequence that yields its items and then throws, the way a generator failing part-way
    /// through would. A hostile <see cref="IReadOnlyList{T}"/> rather than a seam on
    /// <see cref="BundleWriter"/> itself: the property under test is that the bundle survives a throw
    /// from anywhere inside the write, and a production type should not grow a hook to prove it.
    /// </summary>
    private sealed class ThrowingList(IReadOnlyList<GeneratedConcept> items) : IReadOnlyList<GeneratedConcept>
    {
        public int Count => items.Count;

        public GeneratedConcept this[int index] => items[index];

        public IEnumerator<GeneratedConcept> GetEnumerator()
        {
            foreach (var item in items)
            {
                yield return item;
            }

            throw new InvalidOperationException("generation failed part-way through");
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "okfproducer-prune-" + Guid.NewGuid());
            Path = System.IO.Path.Combine(Root, "bundle");
            RepoPath = System.IO.Path.Combine(Root, "repo");
            Directory.CreateDirectory(Path);
            Directory.CreateDirectory(RepoPath);
            WriteSource(SharedSource);
        }

        /// <summary>The directory holding both the bundle and the repository, so a staging directory beside the bundle is visible to a test.</summary>
        public string Root { get; }

        /// <summary>The bundle root.</summary>
        public string Path { get; }

        /// <summary>The repository root the bundle claims to describe.</summary>
        public string RepoPath { get; }

        /// <summary>Creates an empty file at a repository-relative path, so the writer can find it still there.</summary>
        public void WriteSource(string relativePath)
        {
            var full = System.IO.Path.Combine(RepoPath, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "// fixture\n");
        }

        public void Dispose()
        {
            TempTree.Delete(Root);
        }
    }
}
