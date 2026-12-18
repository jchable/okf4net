// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net;
using OKF4net.Providers;
using OKF4net.Yaml;
using OkfProducer.Core.CodeGraph;

namespace OkfProducer.Core.Generation;

/// <inheritdoc cref="IBundleWriter"/>
public sealed class BundleWriter : IBundleWriter
{
    /// <summary>
    /// Name prefix of the staging directory, created beside the bundle (never inside it) and deleted
    /// again in a <c>finally</c>. Beside, because a directory inside <c>outPath</c> would be part of
    /// the bundle for the moment it existed -- it would make a <see cref="WritePolicy.RequireEmpty"/>
    /// target non-empty, and a crash would leave a half-written bundle carrying a directory full of
    /// concepts <c>Bundle.Load</c> would happily pick up.
    /// </summary>
    private const string StagingPrefix = ".okfgen-staging-";

    /// <summary>The file name <c>IndexGenerator</c> owns in every directory; never a pruning candidate and never reported as unowned.</summary>
    private const string IndexFile = "index.md";

    /// <summary>
    /// Aliased rather than re-declared: the comparison, and the three resolution helpers beside it,
    /// moved to <see cref="BundlePaths"/> when <see cref="GenerationManifest.WriteTo"/> needed the
    /// same containment answer from another file. One implementation, two callers.
    /// </summary>
    private static readonly StringComparison PathComparison = BundlePaths.PathComparison;

    /// <inheritdoc/>
    public WriteResult Write(
        string outPath,
        IReadOnlyList<GeneratedConcept> concepts,
        WritePolicy policy,
        string repoPath,
        GenerationManifest? manifest = null,
        RunStatus? status = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(outPath);
        ArgumentNullException.ThrowIfNull(concepts);
        ArgumentException.ThrowIfNullOrEmpty(repoPath);

        // Normalised ONCE, here, at this method's own entry -- before a trailing directory separator
        // (`--out dir/`, as shell completion writes one) can reach any downstream path comparison or
        // composition. This is the fix for the finding the three per-site trims elsewhere in this file
        // did not close: `IndexGenerator.RegenerateIndexes` below receives this same `outPath` local,
        // and with an untrimmed trailing-slash value its own `Path.GetDirectoryName(Path.GetFullPath(...))`
        // walk (src/OKF4net/IndexGenerator.cs, not touched here -- see its own tracked item) stops one
        // level short of the bundle root, so the root `index.md` was silently never (re)written. Every
        // other use of `outPath`/`repoPath` below -- messages included -- now also reads this
        // normalised form, which changes what a message displays (an absolute, separator-free path)
        // but not what it means. `Path.TrimEndingDirectorySeparator` leaves a bare drive or filesystem
        // root (`C:\`, `/`) alone by design, so this is safe unconditionally.
        outPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outPath));
        repoPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoPath));

        // The refusal is checked here, before a byte of work is done, so an operator who pointed --out
        // at the repository is told immediately. The DELETE it guards is not here -- see the Reset
        // block inside the staging try below, and IBundleWriter's transactional guarantee.
        if (policy == WritePolicy.Reset && Directory.Exists(outPath))
        {
            var fullOut = Path.GetFullPath(outPath);
            var fullRepo = Path.GetFullPath(repoPath);
            if (IsSameOrAncestor(fullOut, fullRepo))
            {
                throw new InvalidOperationException(
                    $"Refusing to reset '{outPath}': it is the same as, or an ancestor of, the repository being scanned ('{repoPath}'). Choose a different --out.");
            }
        }

        // "Empty" ignores the temporaries an interrupted write leaves behind (#219): a directory
        // holding nothing else is one this run may write into. They are left where they are.
        IReadOnlyList<string> orphansInTarget = [];
        if (policy == WritePolicy.RequireEmpty && Directory.Exists(outPath))
        {
            var found = new List<string>();
            if (!HoldsOnlyOrphans(outPath, outPath, found))
            {
                throw new InvalidOperationException(
                    $"Output directory '{outPath}' is not empty. Use --update or --reset.");
            }

            orphansInTarget = found;
        }

        Directory.CreateDirectory(outPath);

        // Read before anything is written, so the "previous" run really is the previous one. Only
        // Update can have one: Reset empties the directory it lived in as part of the commit below,
        // and RequireEmpty refuses to run at all unless the directory is empty.
        var previous = policy == WritePolicy.Update ? GenerationManifest.TryRead(outPath) : null;

        // Read at the same moment, and for the one thing a null `previous` cannot tell apart: "no
        // manifest was ever written here" from "a manifest is here and this build cannot read it".
        // Identical for every deletion decision below -- both own nothing -- and not identical at all
        // for what this run may TELL an operator about a file it overwrote. See ReportClaimedFiles.
        var previousUnreadable = policy == WritePolicy.Update && previous is null && GenerationManifest.IsPresent(outPath);

        var failures = new List<(ConceptId Id, string Error)>();
        var notes = new List<string>();
        var written = 0;
        AddOrphanNote(orphansInTarget, $"'{outPath}' was treated as empty although it holds", notes);

        // §6.3 rule 1. Everything is produced into a directory the bundle cannot see; the bundle is
        // only touched by the commit block below, after the whole set exists. A throw anywhere in the
        // loop -- including one raised by the caller's own `concepts` sequence -- therefore leaves the
        // bundle byte-for-byte as it was, and the finally still cleans up.
        var staging = CreateStagingDirectory(outPath);
        try
        {
            var writer = new BundleConceptWriter(staging);
            foreach (var concept in concepts)
            {
                var result = writer.WriteConcept(concept.Id.ToString(), concept.Document.Frontmatter, concept.Document.Body, change: ContentChange.Trivial);
                if (result.StartsWith("Error:", StringComparison.Ordinal))
                {
                    failures.Add((concept.Id, result));
                }
                else
                {
                    written++;
                }
            }

            // The Reset deletion happens HERE and not at the top of the method. Deleting first means a
            // run that then throws while generating -- a hostile source file, a full disk, a bug in the
            // extractor -- has already destroyed the bundle, which is precisely what IBundleWriter's
            // transactional guarantee says cannot happen. Deleted at the commit boundary instead,
            // everything before this line is undoable by doing nothing.
            //
            // The window between "the old bundle exists" and "the new one is in place" is therefore
            // ResetBundle's delete PLUS the commit loop -- not "the commit loop alone", which is what
            // this comment used to claim and what left the delete's own failure modes unaccounted for.
            // One of them emptied the bundle and then threw; ResetBundle now refuses before deleting
            // anything in that shape, and says there which part of the window it does not close.
            if (policy == WritePolicy.Reset)
            {
                ResetBundle(outPath);
            }

            // Before the commit, because it is the pre-overwrite state on disk that answers the
            // question. After the Reset above, because a reset bundle has nothing left to claim.
            if (manifest is not null)
            {
                ReportClaimedFiles(staging, outPath, manifest, previous, previousUnreadable, notes);
            }

            // Recorded as write failures, before Reconcile, because that is exactly what they are: the
            // concept never reached the bundle. Doing it here rather than as a note gets both of the
            // consequences for free -- the id is excluded from the manifest this run writes (so it is
            // never claimed as owned, and never becomes a licence to delete whatever appears at that
            // path), and a non-zero failure count disqualifies the run from pruning.
            foreach (var (relative, reason) in CommitStaging(staging, outPath, policy, notes))
            {
                written--;
                var destination = Path.Combine(outPath, relative.Replace('/', Path.DirectorySeparatorChar));

                // The reason travels WITH the path now, because there are two of them and they are not
                // interchangeable: one is a gate this producer chose to close, the other is the
                // filesystem refusing a move this producer was willing to make. Building the sentence
                // here from a single hard-coded cause is what made the second one unsayable, and an
                // unsayable failure is the reason it used to come out as an unhandled exception.
                var error = $"Error: refused to write '{relative}': {reason}";

                // Either a failure or a note, never both. Adding it to both put the same sentence on
                // stderr twice under clashing prefixes -- OkfgenCli renders one as
                // "note: Error: refused to write ..." and the other as
                // "error: code/x/report: Error: refused to write ..." -- which reads as two problems
                // and makes the "note:" copy look like something that did not stop the run. The note
                // is the fallback for the one case with no failure to carry the text: a staged path
                // whose concept id will not parse, which no id this producer generates can produce,
                // but which is the branch that would otherwise report the refusal nowhere at all.
                if (TryConceptIdOf(outPath, destination, out var id) && ConceptId.TryParse(id, out var parsed))
                {
                    failures.Add((parsed, error));
                }
                else
                {
                    notes.Add(error);
                }
            }
        }
        finally
        {
            TryDeleteDirectory(staging);
        }

        // Every writer temporary this run leaves in the bundle, for the indexes below.
        var orphansKept = new SortedSet<string>(orphansInTarget, StringComparer.Ordinal);
        var outcome = Reconcile(outPath, repoPath, manifest, status, previous, failures.Count, notes, orphansKept);

        if (manifest is not null)
        {
            // WRITTEN LAST, after the final staged file has been moved and after the prune -- the
            // ordering is load-bearing, not incidental. This file is the licence the NEXT run deletes
            // by, so a manifest describing a state the bundle never reached is worse than no manifest
            // at all. Written first, a failure during the commit (a directory sitting where a concept
            // file must land, a reparse point at that path, a permission change, a full disk) would
            // leave exactly that: an id claimed as owned that was never written.
            //
            // What the ordering buys is the SUBTRACTION below, and that is now the whole of it. This
            // comment used to add "written last, the same failure leaves the PREVIOUS manifest",
            // which was true only because such a failure escaped CommitStaging as an exception and
            // ended the run before this line. It no longer does -- one unwritable destination is a
            // write failure, not the end of the run -- so the run reaches here and writes a manifest
            // that simply does not claim the id it could not write. The remaining causes that still
            // leave the previous manifest are the ones CommitStaging does not catch.
            // Pinned by PruningTests.The_manifest_is_written_after_the_concepts_it_describes.
            //
            // The new manifest is this run's ids PLUS every previous id that survived: a degraded run
            // that could not confirm an id gone must not drop it from the record, or the next complete
            // run would have no mandate to delete it and the concept would be orphaned for ever.
            //
            // Minus the ids that failed to write, which is not bookkeeping tidiness. A manifest claims
            // ownership, and ownership is what authorizes deletion: an id recorded here but never
            // written is a standing licence to delete whatever later appears at that path -- including
            // a file a human writes by hand, which is exactly what §6.3 rule 2 exists to protect.
            var failed = new HashSet<string>(failures.Select(f => f.Id.ToString()), StringComparer.Ordinal);
            var merged = manifest with
            {
                Concepts = [.. manifest.Concepts.Where(c => !failed.Contains(c.Id)), .. outcome.Carried],

                // And the SCOPE is widened with the concept set, which is not bookkeeping either. The
                // set above is this run's ids PLUS ids a wider run produced; recording this run's own
                // narrow scope over it describes a state no run ever reached, and it turns the
                // narrowing refusal into a one-run reprieve: the next identical command finds
                // `previous.Scope == manifest.Scope`, sees no narrowing, finds the carried concept
                // settled (its file was read cleanly), and deletes exactly what the refusal existed to
                // protect -- taking any hand-written description with it. See MergedScope.
                Scope = MergedScope(manifest, previous, outcome.Carried),

                // For the same reason: a carried concept was claimed under the previous manifest's
                // rule, and recording this run's over it would let the next run prune it.
                ScopeRule = outcome.Carried.Count == 0 ? manifest.ScopeRule : previous?.ScopeRule,
            };

            // A NOTE rather than a throw or a failure, and the direction matters. By the time this
            // runs the concepts are committed and the prune has happened, so throwing would abort a
            // call whose work is already on disk; and a write failure is a claim about a CONCEPT,
            // which this is not. What a refused manifest costs is narrower than it looks: the
            // previous manifest stays, so the next run prunes by that instead -- it may re-attempt a
            // deletion this run already made (a candidate whose file is gone is dropped silently) and
            // it will not claim this run's new ids, which is the conservative direction. The bundle
            // is correct; only the record of who owns it is stale.
            if (!merged.WriteTo(outPath))
            {
                // The cause is named as the likely one rather than as the established one. WriteTo
                // refuses on three findings and reports them all as false: the path leaves the root,
                // it lands somewhere else inside the bundle, or the root itself is a link this process
                // cannot follow. A note that picked one and asserted it would be wrong for two.
                //
                // AND THE CONSEQUENCE IS SPLIT BY THE KIND OF LINK, NOT BY THE DIRECTION IT POINTS.
                // Two earlier versions of this sentence got that wrong in the same way. The first
                // ended "writing this JSON over whatever it points at -- a file outside the bundle, or
                // another file inside it", asserting an overwrite in both directions. The second
                // narrowed the INWARD half to what had been measured and left the OUTWARD half exactly
                // as it was -- "a link out of the bundle would have had this JSON written over
                // whatever it points at" -- which is an unconditional claim that is true of one link
                // kind and false of the other, in either direction. Direction decides who the victim
                // is; kind decides whether there is one:
                //
                //   * a FILE symbolic link is followed by File.WriteAllBytes (it opens the far end
                //     with FileMode.Create), so the JSON lands on whatever that link names, inside the
                //     bundle or outside it. STATED FROM THE MECHANISM, NOT EXECUTED ANYWHERE IN THIS
                //     REPOSITORY: File.CreateSymbolicLink needs SeCreateSymbolicLinkPrivilege, which
                //     this host does not have, so both tests below take their junction fallback and
                //     neither reaches this shape. See GenerationManifest.WriteTo.
                //   * a DIRECTORY symbolic link or junction is not written through at all:
                //     File.WriteAllBytes throws UnauthorizedAccessException against it, after this
                //     run's concepts are already committed. EXECUTED in BOTH directions on this host
                //     (Windows 11 build 26200, net10.0): with BOTH gates in GenerationManifest.WriteTo
                //     made inert, each of the two tests below dies inside WriteRun at
                //     File.WriteAllBytes with that exception, and nothing is deposited through the
                //     junction either way. BOTH gates, and the "both" is the measurement, not a
                //     flourish: inerting only the landing==path equality leaves the OUTWARD test GREEN,
                //     because a junction pointing out of the bundle is refused one gate earlier by the
                //     ResolveInsideRoot containment check and never reaches the write at all.
                //
                // The substring "symbolic link or junction" is load-bearing: two tests match the note
                // on it.
                notes.Add(
                    $"The generation manifest could not be written to '{outPath}': resolving"
                    + $" '{GenerationManifest.FileName}' under that root did not land on that file. The usual cause is a"
                    + " symbolic link or junction at that name, and what it would have cost depends on the kind of link"
                    + " rather than on where it points. A file symbolic link is followed by File.WriteAllBytes, so this"
                    + " JSON would have been written over whatever that link names -- a file outside the bundle, or"
                    + " another file inside it. A directory symbolic link or junction is not written through at all:"
                    + " File.WriteAllBytes fails against it in either direction, and it fails after this run's concepts"
                    + " are already on disk. A bundle root that is itself a link this process cannot follow"
                    + " ends here too. The concepts this run produced"
                    + " were written; what was not written is the record of which ids it owns, so the next run prunes by the"
                    + " previous manifest instead."
                    + " Remove the link, or generate into a bundle that does not contain one.");
            }

            // `merged`, not `manifest`: the difference is exactly the ids that FAILED to write, and
            // handing over the pre-merge set made this method treat each of them as owned. A file
            // sitting at a failed id's path -- which is where a hand-written concept is most likely to
            // be, since the failure is often the filesystem refusing to overwrite it -- was therefore
            // the one file §6.3 rule 2 exists to report and the one this report stayed silent about.
            //
            // Same set the manifest records, for the same reason it records it: ownership is what
            // authorizes deletion, so anything not owned is what an operator needs named.
            ReportUnownedFiles(outPath, merged.OwnedPrefix, merged, previous, notes);
        }

        // Not gated HERE, and it does not need to be: IndexGenerator gates itself. A previous round of
        // this review recorded the opposite as established fact -- that this call "follows a junction
        // inside the bundle and writes outside it" -- and that claim was false in every clause. Read
        // src/OKF4net/IndexGenerator.cs before restoring any version of it. It lists, reads and writes
        // through a FileSystemBundleProvider over this same outPath:
        //
        //   * the listing is the provider's walk (FileSystemBundleProvider.Walk), which tests
        //     ReparsePoints.IsReparsePoint on every entry and never descends into or lists a link, and
        //     refuses to enter a directory it cannot inspect, so nothing under a linked directory is
        //     ever indexed, and a linked subdirectory contributes no index entry either;
        //   * every index.md is read and written by the provider, whose STRICT guards
        //     (IsReparsePointOrUninspectable) check the whole path AND the index.md entry itself
        //     before the temporary is created, and again under the commit lock right before the
        //     commit; an index.md those guards refuse (a link at it or above it) is skipped, never
        //     written through. Any other refusal -- a name the storage cannot hold or would confuse
        //     with another entry, a bound, an I/O error, an uninspectable directory met while
        //     listing -- is not a skip: RegenerateIndexes either throws or skips as the "Failures"
        //     remarks of IndexGenerator.RegenerateIndexesWith say, and nothing is ever written
        //     through the refused entry in either case;
        //   * ReparsePoints.IsReparsePoint answers for Windows junctions and Unix symlinks alike.
        //
        // So this is the most heavily gated of the writes reachable from here, not the ungated one.
        // The gates live in OKF4net rather than in this producer, which is the only sense in which
        // this call differs from the ones above.
        //
        // The directories kept for writer temporaries get their index first: IndexGenerator skips
        // every name starting with a dot, so a directory holding nothing else is listed only
        // through that index (see IndexDirectoriesKeptForOrphans).
        IndexDirectoriesKeptForOrphans(outPath, orphansKept, notes);
        IndexGenerator.RegenerateIndexes(new FileSystemBundleProvider(outPath), options: null,
            indexOptions: new IndexOptions { OkfVersionWhenAbsent = "0.3" });

        return new WriteResult(written, failures)
        {
            Pruned = outcome.Pruned,
            Notes = notes,
        };
    }

    /// <summary>
    /// The scope to record for a manifest whose concept set is this run's output <b>plus</b> entries
    /// carried over from the previous manifest: the widest scope that covers that whole set, so the
    /// next run has to be at least that wide before it may delete any of it.
    ///
    /// <para><b>Why a union and not this run's scope.</b> <see cref="GenerationManifest.Scope"/> is
    /// read back as a gate, and what it gates is the id list it sits beside. Widen the list to keep a
    /// wider run's concepts -- which is exactly what a narrowing refusal does -- while leaving the
    /// scope at this run's narrow value, and the file claims a narrow run produced a wide run's
    /// concepts. One run later the refusal is gone: the next identical command compares equal scopes,
    /// finds no narrowing, and prunes the concepts the refusal was protecting.</para>
    ///
    /// <para><b>It cannot over-refuse.</b> The union differs from this run's own scope only where the
    /// previous manifest sets a flag this run dropped -- which is precisely the condition
    /// <see cref="Narrowing"/> tests, and a narrowing run prunes nothing anyway. Where nothing was
    /// carried, the set is this run's output alone and this run's scope is the honest record of it.
    /// The alternative shape -- a per-entry scope so a carried concept keeps the scope that produced
    /// it -- says the same thing about the set as a whole and costs another schema version, so the
    /// union is preferred; it is more conservative only in the cases the gate already refuses.</para>
    ///
    /// <para><see langword="null"/> when either side is unknown and anything was carried: the carried
    /// entries then came from a run whose coverage this build cannot establish, and "unknown" is the
    /// value that refuses. It is not a dead end -- a later run that produces every id the manifest
    /// claims carries nothing, and records its own scope.</para>
    /// </summary>
    private static ScopeOptions? MergedScope(
        GenerationManifest manifest,
        GenerationManifest? previous,
        IReadOnlyList<ManifestConcept> carried)
    {
        if (carried.Count == 0)
        {
            return manifest.Scope;
        }

        if (manifest.Scope is not { } scope || previous?.Scope is not { } previousScope)
        {
            return null;
        }

        return new ScopeOptions(
            IncludeTests: scope.IncludeTests || previousScope.IncludeTests,
            IncludeInternal: scope.IncludeInternal || previousScope.IncludeInternal);
    }

    /// <summary>What reconciling this run against the previous manifest decided: what was deleted, and what is still owned but was not written this time.</summary>
    private sealed record ReconcileOutcome(IReadOnlyList<ConceptId> Pruned, IReadOnlyList<ManifestConcept> Carried);

    private static readonly ReconcileOutcome NothingToReconcile = new([], []);

    /// <summary>
    /// §6.3 rules 2 and 3: deletes the concepts the previous run produced that this run did not, and
    /// only those it can prove are gone rather than merely unread.
    ///
    /// <para>Every candidate has to clear three independent checks. It must be named by the
    /// <b>previous manifest</b> -- so a file the generator never produced is never this producer's to
    /// delete, whatever its path. It must lie under the <b>owned prefix</b> -- a redundant check
    /// against the manifest itself, kept because the manifest is a file in a directory the user
    /// controls. And every source file it was derived from must be <b>settled</b> by this run: read
    /// and parsed in full, or absent from the repository altogether.</para>
    /// </summary>
    private static ReconcileOutcome Reconcile(
        string outPath,
        string repoPath,
        GenerationManifest? manifest,
        RunStatus? status,
        GenerationManifest? previous,
        int failureCount,
        List<string> notes,
        SortedSet<string> orphansKept)
    {
        if (previous is null)
        {
            return NothingToReconcile;
        }

        var thisRunIds = new HashSet<string>(manifest?.ConceptIds ?? [], StringComparer.Ordinal);

        // previous.Concepts is Ordinal-sorted by id (GenerationManifest normalizes on read), and Where
        // preserves that order, so everything downstream -- deletions, notes, the merged manifest -- is
        // ordered by the id itself and never by a hash table (§6.2).
        var candidates = previous.Concepts.Where(c => !thisRunIds.Contains(c.Id)).ToList();
        if (candidates.Count == 0)
        {
            return NothingToReconcile;
        }

        if (RefusalToPrune(manifest, status, previous, repoPath, failureCount) is { } refusal)
        {
            // Named by their prefix rather than counted bare. The count is correct -- a review filed it
            // as a miscount and it is not -- but on `--update --no-code` it is EVERY code concept the
            // previous run claimed, so a bare "678 concept(s) this run did not generate" reads as a
            // loss report on a run that wrote thirty concepts perfectly well. Saying which family they
            // are is what turns an alarming true number into a useful one.
            notes.Add(
                $"{candidates.Count} concept(s) under '{previous.OwnedPrefix}' that this run did not generate were kept: {refusal}");
            return new ReconcileOutcome([], candidates);
        }

        // Not null: RefusalToPrune returns non-null for either being null, and we did not return.
        if (previous.ScopeRule != manifest!.ScopeRule)
        {
            return KeepForScopeRule(outPath, candidates, previous, manifest.ScopeRule, notes, orphansKept);
        }

        var run = status!;

        var clean = new HashSet<string>(StringComparer.Ordinal);
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        var statusByFile = new Dictionary<string, FileStatus>(StringComparer.Ordinal);
        foreach (var (path, fileStatus) in run.Skipped)
        {
            var normalized = SourceOwnershipMap.Normalize(path);
            attempted.Add(normalized);
            statusByFile[normalized] = fileStatus;
            if (fileStatus == FileStatus.Extracted)
            {
                clean.Add(normalized);
            }
        }

        var pruned = new List<ConceptId>();
        var carried = new List<ManifestConcept>();
        var heldBackByFile = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            if (!IsUnderPrefix(candidate.Id, previous.OwnedPrefix))
            {
                carried.Add(candidate);
                notes.Add($"'{candidate.Id}' is recorded in the previous manifest but lies outside the owned prefix '{previous.OwnedPrefix}'; it was kept.");
                continue;
            }

            if (candidate.SourceFiles.Count == 0)
            {
                // No owner means no way to tell a deleted symbol from an unread file, and the safe
                // reading of "I cannot tell" is always "keep".
                //
                // SAID, where it used to be done silently. The sibling branch immediately above notes
                // its carry and this one did not, so the two identical outcomes were distinguishable
                // only by which of them the operator heard about. And this is not a shape only a
                // hand-edited manifest can reach: `ReadStrings` answers `[]` for a truncated or
                // malformed sources list rather than rejecting the manifest, so a run interrupted while
                // writing one leaves every candidate looking source-less on the next run -- a bundle
                // that quietly stops pruning, with nothing said.
                carried.Add(candidate);
                notes.Add(
                    $"'{candidate.Id}' records no source file in the previous manifest, so this run cannot"
                    + " tell a deleted symbol from an unread file; it was kept.");
                continue;
            }

            var blocking = candidate.SourceFiles
                .Where(file => !IsSettled(file, repoPath, clean, attempted))
                .ToList();

            if (blocking.Count > 0)
            {
                carried.Add(candidate);
                foreach (var file in blocking)
                {
                    // Normalized on the way in, so this map and `statusByFile` are keyed the same way
                    // and the diagnostic below cannot miss on a separator.
                    var key = SourceOwnershipMap.Normalize(file);
                    heldBackByFile[key] = heldBackByFile.GetValueOrDefault(key) + 1;
                }

                continue;
            }

            if (TryResolveConceptFile(outPath, candidate.Id, out var conceptPath, out var detail) is not { } conceptId)
            {
                carried.Add(candidate);
                notes.Add($"'{candidate.Id}' does not resolve to a file inside the bundle, so it was kept rather than deleted.{detail}");
                continue;
            }

            try
            {
                if (File.Exists(conceptPath))
                {
                    File.Delete(conceptPath);
                    pruned.Add(conceptId);
                }

                // A candidate whose file is already gone is dropped from the manifest without being
                // reported as pruned: this run confirmed the symbol no longer exists, and the bundle
                // no longer carries the concept, so there is nothing left to own.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                carried.Add(candidate);
                notes.Add($"'{candidate.Id}' could not be deleted ({ex.Message}); it was kept.");
            }
        }

        // Sorted Ordinal by path, so this diagnostic reads the same on every run over the same input.
        foreach (var file in heldBackByFile.Keys.OrderBy(f => f, StringComparer.Ordinal))
        {
            var reason = statusByFile.TryGetValue(file, out var recorded)
                ? $"this run recorded it as {recorded}"
                : "this run did not visit it and it still exists in the repository";

            notes.Add(
                $"{heldBackByFile[file]} concept(s) owned by '{file}' were absent from this run but kept: {reason},"
                + " so the symbols may be unread rather than deleted.");
        }

        if (pruned.Count > 0)
        {
            // NOT "whose symbols are gone from the repository", which this producer cannot know and
            // used to claim anyway. What it actually established is narrower and is what the sentence
            // now says: the previous manifest claimed the id, this run did not produce it, and every
            // file it was derived from was either read in full or is no longer in the repository. A
            // symbol that merely left the run's scope satisfies all three -- which is why the scope is
            // recorded in the manifest and a narrowing refuses the prune outright (see RefusalToPrune),
            // rather than being explained away in a note after the file is gone.
            notes.Add(
                $"Pruned {pruned.Count} concept(s) the previous manifest claimed and this run did not produce;"
                + " every source file they were derived from was read in full or is gone from the repository.");
        }

        RemoveEmptyDirectories(outPath, previous.OwnedPrefix, pruned, notes, orphansKept);

        return new ReconcileOutcome(pruned, carried);
    }

    /// <summary>How many kept concepts <see cref="KeepForScopeRule"/> names one by one before it counts the rest.</summary>
    private const int MaxNamedKeptConcepts = 20;

    /// <summary>
    /// #168: the previous manifest was written under another <see cref="FileEligibility.ScopeRule"/>,
    /// or records none, so a concept missing from this run may only have left the scope. Nothing is
    /// deleted. A candidate whose file is <b>already gone</b> leaves the manifest -- there is nothing
    /// to protect, and claiming a missing file would license deleting whatever appears there later --
    /// which is what lets an operator end the refusal without <c>--reset</c> and its loss of
    /// hand-written content: remove the stale files, run again. It is applied to this refusal only.
    /// </summary>
    private static ReconcileOutcome KeepForScopeRule(
        string outPath,
        List<ManifestConcept> candidates,
        GenerationManifest previous,
        int? currentRule,
        List<string> notes,
        SortedSet<string> orphansKept)
    {
        var kept = new List<ManifestConcept>();
        var released = new List<ConceptId>();
        foreach (var candidate in candidates)
        {
            if (TryResolveConceptFile(outPath, candidate.Id, out var path, out _) is { } id && !File.Exists(path))
            {
                released.Add(id);
            }
            else
            {
                kept.Add(candidate);
            }
        }

        // The released ids leave the manifest on this run, so no later one would visit their
        // directories: an index still listing them is cleaned up now. No concept file is deleted.
        RemoveEmptyDirectories(outPath, previous.OwnedPrefix, released, notes, orphansKept);

        if (kept.Count == 0)
        {
            return NothingToReconcile;
        }

        var recorded = previous.ScopeRule?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";
        notes.Add(
            $"{kept.Count} concept(s) under '{previous.OwnedPrefix}' that this run did not generate were kept: the previous"
            + $" manifest was written under another scope rule (it records {recorded}, this build applies {currentRule}), so"
            + " a concept missing from this run may only have left the scope. This does not clear itself: check the concepts"
            + " named below, delete the files you agree are gone and run again. `--reset` ends it too, but also discards"
            + " everything hand-written in the bundle.");

        foreach (var concept in kept.Take(MaxNamedKeptConcepts))
        {
            notes.Add($"Kept '{concept.Id}'.");
        }

        if (kept.Count > MaxNamedKeptConcepts)
        {
            notes.Add(
                $"{kept.Count - MaxNamedKeptConcepts} more concept(s) were kept; '{GenerationManifest.FileName}' lists every id the bundle claims.");
        }

        return new ReconcileOutcome([], kept);
    }

    /// <summary>
    /// Why this run may not delete anything, or <see langword="null"/> when it may. Ordered from the
    /// caller's own opt-out down to the two run-quality facts, so the note names the first reason that
    /// applied rather than a generic one.
    /// </summary>
    private static string? RefusalToPrune(
        GenerationManifest? manifest,
        RunStatus? status,
        GenerationManifest previous,
        string repoPath,
        int failureCount)
    {
        // The write policy is not among the checks because it cannot fail here: a previous manifest is
        // only ever READ under WritePolicy.Update. Reset does not read one at all (and empties the
        // directory it would have lived in), and RequireEmpty refuses to run against a directory that
        // has one. A branch for it would be a note no input could produce.
        if (manifest is null || status is null)
        {
            return "this run supplied no generation manifest or no extraction status, so it claims ownership of nothing.";
        }

        if (!string.Equals(manifest.OwnedPrefix, previous.OwnedPrefix, StringComparison.Ordinal))
        {
            return $"this run owns the prefix '{manifest.OwnedPrefix}' but the previous manifest claims '{previous.OwnedPrefix}'.";
        }

        // Before the run-quality checks, because a narrowed scope is not a degraded run: this run may
        // have read every file perfectly and still be unable to account for the concepts the previous
        // one produced. See GenerationManifest.Scope for the asymmetry that makes --include-internal
        // dangerous where --include-tests is not.
        if (previous.Scope is not { } previousScope)
        {
            // Names the way out, because this refusal is STICKY and nothing else tells an operator
            // that. MergedScope writes a null scope forward for as long as anything is carried, so a
            // manifest that lost its scope -- a hand edit, or a bundle written before the field
            // existed -- refuses on this branch every run until one accounts for every id it claims.
            // "Records no extraction scope" on its own reads like a fact about this run and leaves
            // the operator with no move.
            return "the previous manifest records no extraction scope, so this run cannot tell whether that run covered a wider"
                + " one than this. This does not clear itself: it holds until a run produces every id the manifest claims, or"
                + " until `--reset` rebuilds the bundle and its manifest together.";
        }

        if (manifest.Scope is not { } scope)
        {
            return "this run recorded no extraction scope of its own, so it cannot show that it covers everything the previous run did.";
        }

        if (Narrowing(previousScope, scope) is { } narrowed)
        {
            return narrowed;
        }

        // TraversalComplete, and deliberately NOT IsComplete. IsComplete additionally requires every
        // file to have parsed cleanly, and the vendored tree-sitter grammar mis-parses an empty
        // collection expression `[]` -- ordinary modern C#, and this repository's own idiom -- so
        // gating here would make pruning dead code. The per-file quality is not ignored, it is applied
        // one candidate at a time by IsSettled; what a truncated traversal breaks is different in kind:
        // a symbol may have MOVED to a file this run never reached, and deleting its old concept would
        // lose it with no replacement.
        if (!status.TraversalComplete)
        {
            return "this run did not visit every eligible file, so a symbol may have moved to a file it never reached.";
        }

        // A run that attempted nothing at all is indistinguishable from one where code extraction never
        // ran (a --no-code run, a profile list matching no file, a scope that excluded everything).
        // Its empty id set would otherwise be a mandate to delete every code concept in the bundle.
        if (status.Skipped.Count == 0)
        {
            return "this run analysed no source file at all, so its empty result is not evidence that anything was deleted.";
        }

        if (failureCount > 0)
        {
            return $"{failureCount} concept(s) could not be written, so this run did not fully succeed.";
        }

        // The last line of defence behind "not visited => gone": that inference is only sound if the
        // repository is actually there to be looked at.
        if (!Directory.Exists(repoPath))
        {
            return $"the repository path '{repoPath}' does not exist, so nothing can be confirmed deleted.";
        }

        return null;
    }

    /// <summary>
    /// Which scope flags <paramref name="current"/> drops relative to <paramref name="previous"/>, as
    /// a sentence, or <see langword="null"/> when it drops none. Only NARROWING matters: a run that
    /// covers strictly more than the one that claimed the ids can still show a symbol is gone, while a
    /// run that covers less cannot distinguish "deleted" from "no longer in scope" -- and the second
    /// reading is the one that keeps a human's work.
    /// </summary>
    private static string? Narrowing(ScopeOptions previous, ScopeOptions current)
    {
        var dropped = new List<string>();
        if (previous.IncludeInternal && !current.IncludeInternal)
        {
            dropped.Add("--include-internal");
        }

        if (previous.IncludeTests && !current.IncludeTests)
        {
            dropped.Add("--include-tests");
        }

        return dropped.Count == 0
            ? null
            : $"the previous run covered a wider scope than this one ({string.Join(" and ", dropped)} was dropped),"
                + " so a concept missing from this run may simply be out of scope rather than gone from the repository.";
    }

    /// <summary>
    /// Whether this run can vouch for what <paramref name="file"/> declares. Two ways, and only two:
    /// it was read and parsed in full (<see cref="FileStatus.Extracted"/>), or the traversal -- which
    /// the caller has already established was complete -- never saw it AND it is not in the repository
    /// any more, which is what a deleted file looks like.
    ///
    /// <para>A file that was attempted and came back anything other than
    /// <see cref="FileStatus.Extracted"/> is not settled, even though most such runs are perfectly
    /// ordinary: a partially-parsed file may simply have lost the declaration in an error region.
    /// Neither is a file the run never visited that is still on disk -- it became ineligible (a scope
    /// change, a profile change, a rename out of the extension set), which says nothing about whether
    /// the symbol exists.</para>
    /// </summary>
    private static bool IsSettled(string file, string repoPath, HashSet<string> clean, HashSet<string> attempted)
    {
        var normalized = SourceOwnershipMap.Normalize(file);
        if (clean.Contains(normalized))
        {
            return true;
        }

        if (attempted.Contains(normalized))
        {
            return false;
        }

        return !RepositoryFileExists(repoPath, normalized);
    }

    /// <summary>
    /// Whether <paramref name="relativePath"/> still exists under <paramref name="repoPath"/>. A path
    /// that escapes the repository root is reported as existing -- the conservative answer, since
    /// "exists" is the value that keeps a concept alive.
    /// </summary>
    private static bool RepositoryFileExists(string repoPath, string relativePath)
    {
        try
        {
            // Trimmed for the same reason `BundlePaths.ResolveRoot` is: `Path.GetFullPath` preserves a
            // trailing separator on `--repo dir/`, so `root + DirectorySeparatorChar` below would compare
            // against a doubled separator no real candidate path can start with -- every file would read
            // as escaping the repository, the conservative "still exists" branch would fire unconditionally,
            // and a deleted file's concept would never be eligible for pruning.
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoPath));
            var candidate = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            return !candidate.StartsWith(root + Path.DirectorySeparatorChar, PathComparison) || File.Exists(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The sentence appended to the refusal note when it was a reparse point, and not the id itself, that left the bundle.</summary>
    private const string LinkDetail =
        " The path leaves the bundle root through a symbolic link or junction, which no comparison of"
        + " path strings can see -- Path.GetFullPath does not resolve reparse points.";

    /// <summary>
    /// Resolves a manifest id to the file it names inside the bundle, refusing anything that is not a
    /// well-formed concept id whose canonical form is the id as recorded, and anything that resolves
    /// outside <paramref name="bundleRoot"/> -- <b>through the filesystem</b>, not through a string
    /// comparison.
    ///
    /// <para>The manifest is a file in a directory the user (or anything else on the machine) can
    /// edit, and this is the one place its contents turn into a <see cref="File.Delete(string)"/>.
    /// <see cref="ConceptId.ValidateSegment"/> already rejects a <c>..</c> segment -- <c>.</c> is not
    /// a valid first character -- and the round-trip check rejects an id that parses to something other
    /// than what it says.</para>
    ///
    /// <para><b>Those two are not enough, and the string check that used to stand behind them was not
    /// either.</b> <see cref="Path.GetFullPath(string)"/> resolves <c>.</c> and <c>..</c> and nothing
    /// else: it does not follow a symbolic link or a junction, so <c>StartsWith(root)</c> answered
    /// "inside" for <c>&lt;bundle&gt;/code/x/report.md</c> even when <c>code/x</c> was a link to
    /// somewhere else entirely -- and <see cref="File.Delete(string)"/> follows the link. Reachable in
    /// the workflow the README documents, since a bundle committed beside a repository is content a
    /// clone brings with it. So the containment question is asked of the filesystem instead, by
    /// <see cref="BundlePaths.ResolveInsideRoot"/>, which walks the path component by component and follows every
    /// reparse point it meets.</para>
    ///
    /// <para>The lexical check is kept in front of it as a cheap first pass. It cannot fire on any id
    /// this producer can parse -- a segment is <c>[A-Za-z0-9_][A-Za-z0-9_.-]*</c>, which admits neither
    /// <c>..</c> nor a drive letter nor a separator, so no id can join to a path outside the root --
    /// and it is left in place as the backstop against a future relaxation of that charset, not as
    /// today's defence. What defends today is the resolution below it.</para>
    /// </summary>
    /// <param name="bundleRoot">Root of the bundle. Its own reparse points are resolved too, so a bundle that lives behind a junction is not refused wholesale.</param>
    /// <param name="id">The id, as the previous manifest recorded it.</param>
    /// <param name="path">The <b>resolved</b> path to delete, or empty when the id was refused.</param>
    /// <param name="detail">A sentence to append to the caller's refusal note, or empty when the plain note says everything.</param>
    private static ConceptId? TryResolveConceptFile(string bundleRoot, string id, out string path, out string detail)
    {
        path = string.Empty;
        detail = string.Empty;

        if (!ConceptId.TryParse(id, out var parsed) || !string.Equals(parsed.ToString(), id, StringComparison.Ordinal)
            || !parsed.Segments.All(OKF4net.Internal.CatalogIdentifier.IsValidSegment))
        {
            return null;
        }

        try
        {
            if (BundlePaths.ResolveRoot(bundleRoot) is not { } root)
            {
                detail = LinkDetail;
                return null;
            }

            var candidate = Path.GetFullPath(parsed.ToPath(root));
            if (!BundlePaths.IsInside(root, candidate))
            {
                return null;
            }

            if (BundlePaths.ResolveInsideRoot(root, candidate) is not { } resolved)
            {
                detail = LinkDetail;
                return null;
            }

            // AN OPEN QUESTION, RECORDED HERE RATHER THAN ANSWERED, because a maintainer changing this
            // resolution is the person who needs to meet it and there is no other place they must pass.
            //
            // `resolved` is returned even when it is not `candidate` -- that is, when the walk crossed
            // a link that pointed back INSIDE the bundle -- and the caller then File.Deletes it. So an
            // inward link is FOLLOWED here, and the file at the far end is deleted. Deliberate, and
            // pinned: The_directory_cleanup_after_a_prune_removes_no_link_the_bundle_merely_holds
            // asserts that such an id IS pruned while the link itself survives.
            //
            // The write side now does the opposite on the identical shape. CommitStaging compares its
            // landing against the literal destination and REFUSES when they differ, and
            // GenerationManifest.WriteTo does the same for the manifest, both on the stated ground that
            // following the link "would write a concept at a path that no longer matches its id and
            // destroy whatever the far end holds".
            //
            // The question: if writing through an inward link is damage because the far end was never
            // this run's to touch, is deleting through one damage for the same reason -- or is a
            // manifest id a standing claim on wherever that id resolves, which is what this method's
            // whole design already assumes? Refusing makes a bundle that deliberately links a concept
            // directory un-prunable and leaves stale concepts in it; following keeps today's behaviour
            // and today's exposure. NEITHER IS ARGUED FOR HERE and neither was chosen; the asymmetry is
            // stated so that the next change to either side is made knowing it exists. Settle it before
            // touching this line, and settle both sides together. See producers/README.md, "An open
            // question the writes and the prune answer differently".
            path = resolved;
            return parsed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether everything under <paramref name="directory"/> is a writer temporary (see
    /// <see cref="BundlePaths.IsWriterTemporary"/>), or a directory that itself holds some and nothing
    /// else. True for an empty <paramref name="directory"/>; false as soon as it holds any other file,
    /// a symbolic link or junction, or an empty subdirectory. Each temporary met is added to
    /// <paramref name="orphans"/>, relative to <paramref name="root"/> and <c>/</c>-separated.
    /// </summary>
    private static bool HoldsOnlyOrphans(string root, string directory, List<string> orphans)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                // Asked before Directory.Exists, which answers true for a junction.
                if (BundlePaths.IsReparsePoint(entry))
                {
                    return false;
                }

                if (Directory.Exists(entry))
                {
                    var before = orphans.Count;
                    if (!HoldsOnlyOrphans(root, entry, orphans) || orphans.Count == before)
                    {
                        return false;
                    }
                }
                else if (BundlePaths.IsWriterTemporary(Path.GetFileName(entry)))
                {
                    orphans.Add(Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, '/'));
                }
                else
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What cannot be listed cannot be shown to hold nothing else.
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="directory"/> holds nothing but this producer's <c>index.md</c>, writer
    /// temporaries, and subdirectories holding only temporaries. Adds the temporaries to
    /// <paramref name="orphans"/> as <see cref="HoldsOnlyOrphans"/> does. False, too, for a directory
    /// that cannot be listed.
    /// </summary>
    private static bool IsSpent(string root, string directory, List<string> orphans)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                if (BundlePaths.IsWriterTemporary(name))
                {
                    orphans.Add(Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'));
                }
                else if (!string.Equals(name, IndexFile, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var before = orphans.Count;
                if (BundlePaths.IsReparsePoint(child)
                    || !HoldsOnlyOrphans(root, child, orphans)
                    || orphans.Count == before)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The body of the index a directory kept for writer temporaries gets: a heading, and nothing listed.</summary>
    private const string EmptyIndex = "# Subdirectories\n";

    /// <summary>
    /// Gives an <c>index.md</c> to each directory that holds a kept writer temporary, at any depth, and
    /// has none. <c>IndexGenerator</c> skips every name starting with a dot (OKF v0.3 §3.2: such names
    /// belong to a tool, and a temporary's does), so a directory holding only temporaries is no
    /// subdirectory to it: its parent's index would not list the directory kept for them, and the
    /// first <c>okf index</c> run after this producer, finding the index written here, would list it.
    /// Run BEFORE the generator, so the generator sees that index, lists the directory in its parent
    /// and leaves the index as it is (a directory with nothing to list gets no new one). An existing
    /// entry at that name is never written over, and a path crossing a link is left alone.
    /// </summary>
    private static void IndexDirectoriesKeptForOrphans(string outPath, IReadOnlyCollection<string> orphans, List<string> notes)
    {
        if (orphans.Count == 0 || BundlePaths.ResolveRoot(outPath) is not { } root)
        {
            return;
        }

        foreach (var orphan in orphans)
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, orphan.Replace('/', Path.DirectorySeparatorChar)));
            while (directory is not null && BundlePaths.IsInside(root, directory))
            {
                try
                {
                    var index = Path.Combine(directory, IndexFile);
                    if (Directory.Exists(directory)
                        && BundlePaths.ResolveInsideRoot(root, directory) is { } resolved
                        && string.Equals(resolved, directory, PathComparison)
                        && !BundlePaths.IsReparsePoint(index)
                        && !File.Exists(index)
                        && !Directory.Exists(index))
                    {
                        File.WriteAllText(index, EmptyIndex);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notes.Add($"No index could be written for a directory kept for '{orphan}' ({ex.Message}).");
                }

                directory = Path.GetDirectoryName(directory);
            }
        }
    }

    /// <summary>One note naming the writer temporaries in <paramref name="orphans"/> that were left in place, or nothing when there is none.</summary>
    private static void AddOrphanNote(IReadOnlyCollection<string> orphans, string subject, List<string> notes)
    {
        if (orphans.Count == 0)
        {
            return;
        }

        var names = string.Join(", ", orphans.Order(StringComparer.Ordinal).Select(o => $"'{o}'"));
        notes.Add(
            $"{subject} {orphans.Count} temporary file(s) left by an interrupted write: {names}. They were not"
            + " deleted, because one may be the only copy of the content that write carried. Check them, then remove them.");
    }

    /// <summary>
    /// After a prune, removes the directories the deleted concepts left behind -- bottom-up, within the
    /// owned prefix only, and only where nothing remains but the <c>index.md</c> this producer's own
    /// regeneration put there. A directory holding any other file or subdirectory is left alone, with
    /// one exception (#219): writer temporaries. A directory spent except for those loses its
    /// <c>index.md</c>, which would otherwise go on listing concepts that no longer exist; the
    /// directory and the temporaries stay, the run says so, and the climb goes on.
    /// <see cref="IndexDirectoriesKeptForOrphans"/> gives it an empty index before the others are
    /// regenerated.
    ///
    /// <para><b>Every directory the walk ascends through is resolved before it is deleted.</b> The
    /// walk climbs paths built by string concatenation from ids: without the resolution, a junction
    /// sitting anywhere between the owned prefix and a pruned concept is a directory the walk reaches
    /// lexically and deletes. A directory that does not resolve to itself is left alone and the climb
    /// stops there -- a link is not this producer's to remove even when the bundle contains it,
    /// because what hangs off the far end was never the bundle's.</para>
    ///
    /// <para>An id-derived path is what makes the resolution load-bearing <i>here</i>. The producer's
    /// other recursive deletes -- <see cref="ResetBundle"/>, <see cref="TryDeleteDirectory"/>, and
    /// <c>BundleDrift</c>'s cleanup of the temporary copy it made -- act on a path the operator named
    /// or one this process just created under a GUID, never on one assembled from a concept id. This
    /// paragraph used to open by calling this "the one place the producer calls
    /// <c>Directory.Delete(recursive: true)</c>"; it is not, and an exhaustive claim in a comment is
    /// the shape of sentence <see cref="BundlePaths"/>'s "deliberately not totalled anywhere" is
    /// about.</para>
    ///
    /// <para><b>What is at stake there, stated at its real size rather than its scariest.</b> The
    /// guard stops the LINK being unlinked, not the tree behind it being erased:
    /// <c>Directory.Delete(recursive: true)</c> does not recurse through a name-surrogate reparse
    /// point on Windows, and on Unix it unlinks the symbolic link rather than walking into it. So an
    /// unguarded delete costs the operator the structure they put in the bundle, and the far end
    /// survives. That is still not this producer's to remove, which is why the guard is here and why
    /// <c>PruningTests.The_directory_cleanup_after_a_prune_removes_no_link_the_bundle_merely_holds</c>
    /// asserts exactly that -- the link still exists and is still a link. An earlier version of this
    /// paragraph implied the tree went with it; it does not.</para>
    ///
    /// <para><b>And this call cannot hit the failure <see cref="ResetBundle"/> guards against</b> --
    /// a recursive delete over a tree containing a junction unlinks it and then throws. It cannot here,
    /// because the recursive delete runs only on a directory that holds no subdirectory at all and no
    /// file but <c>index.md</c>: any subdirectory either stops the climb or holds a writer temporary,
    /// and a temporary rules the recursive delete out. A junction is seen by
    /// <see cref="Directory.EnumerateDirectories(string)"/> -- measured -- and
    /// <see cref="HoldsOnlyOrphans"/> refuses it, so it stops the climb before any delete.</para>
    /// </summary>
    private static void RemoveEmptyDirectories(
        string outPath, string ownedPrefix, IReadOnlyList<ConceptId> pruned, List<string> notes, SortedSet<string> orphansKept)
    {
        if (pruned.Count == 0)
        {
            return;
        }

        string prefixRoot;
        string root;
        try
        {
            if (BundlePaths.ResolveRoot(outPath) is not { } resolvedRoot)
            {
                return;
            }

            root = resolvedRoot;
            prefixRoot = Path.GetFullPath(Path.Combine(root, ownedPrefix.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return;
        }

        if (!BundlePaths.IsInside(root, prefixRoot))
        {
            return;
        }

        // A set: several pruned ids climb through the same directories.
        var keptOrphans = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in pruned)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(id.ToPath(root)));
            while (directory is not null && IsWithinPrefixRoot(directory, prefixRoot))
            {
                // Already gone -- an operator removed the whole directory before this run released
                // its ids, or an earlier id's climb deleted it: what is above it may be spent.
                if (!Directory.Exists(directory))
                {
                    directory = Path.GetDirectoryName(directory);
                    continue;
                }

                // Identity, not mere containment: the directory must be reachable from the root with
                // no reparse point anywhere on the way. Without it the delete unlinks a link the
                // operator put in the bundle -- the structure, not the tree behind it, which a
                // recursive delete does not follow through a reparse point either way.
                if (BundlePaths.ResolveInsideRoot(root, directory) is not { } resolved
                    || !string.Equals(resolved, directory, PathComparison))
                {
                    break;
                }

                var orphans = new List<string>();
                if (!IsSpent(root, directory, orphans))
                {
                    break;
                }

                try
                {
                    if (orphans.Count == 0)
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                    else
                    {
                        var index = Path.Combine(directory, IndexFile);
                        if (File.Exists(index) && !BundlePaths.IsReparsePoint(index))
                        {
                            File.Delete(index);
                        }

                        keptOrphans.UnionWith(orphans);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    break;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }

        AddOrphanNote(keptOrphans, "Pruning kept the directories holding", notes);
        orphansKept.UnionWith(keptOrphans);
    }

    /// <summary>
    /// Whether <paramref name="directory"/> is the owned prefix's own directory or one nested inside
    /// it. Compares path components rather than raw string prefixes.
    ///
    /// <para><b>What it actually stops: the walk climbing ABOVE the owned prefix.</b>
    /// <see cref="RemoveEmptyDirectories"/> starts at a pruned concept's directory and moves upward one
    /// parent at a time, so this is the sole condition standing between a
    /// <c>Directory.Delete(recursive: true)</c> and the bundle root. It is the most destructive
    /// statement on this branch, and until
    /// <c>PruningTests.The_directory_ladder_stops_at_the_owned_prefix_root_and_not_above_it</c> it was
    /// on no test's critical path -- every other fixture left a sibling that broke the loop one rung in.</para>
    ///
    /// <para>This comment used to describe a different scenario: a sibling directory whose name merely
    /// starts with the prefix (<c>code2/</c> beside <c>code/</c>) being walked into and deleted. That
    /// cannot happen and never could -- the walk only ever goes upward, so it never reaches a sibling
    /// at all. The component comparison is still the right implementation; it just was not defending
    /// against the thing the comment named.</para>
    /// </summary>
    private static bool IsWithinPrefixRoot(string directory, string prefixRoot) =>
        string.Equals(directory, prefixRoot, PathComparison)
        || directory.StartsWith(prefixRoot + Path.DirectorySeparatorChar, PathComparison);

    /// <summary>
    /// §6.3 rule 2's other half: a markdown file under the owned prefix that no manifest claims is
    /// hand-written, so it is left exactly where it is and reported as not owned -- the alternative,
    /// deleting anything under the prefix this run did not write, is the very behaviour the manifest
    /// exists to rule out.
    /// </summary>
    private static void ReportUnownedFiles(
        string outPath,
        string ownedPrefix,
        GenerationManifest manifest,
        GenerationManifest? previous,
        List<string> notes)
    {
        var owned = new HashSet<string>(manifest.ConceptIds, StringComparer.Ordinal);
        foreach (var id in previous?.ConceptIds ?? [])
        {
            owned.Add(id);
        }

        var root = BundlePaths.ResolveRoot(outPath);
        if (root is null)
        {
            return;
        }

        var prefixDirectory = Path.Combine(root, ownedPrefix.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(prefixDirectory))
        {
            return;
        }

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(prefixDirectory, "*.md", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var unowned = new List<string>();
        foreach (var file in files)
        {
            if (string.Equals(Path.GetFileName(file), IndexFile, StringComparison.Ordinal))
            {
                continue;
            }

            // Directory.EnumerateFiles(AllDirectories) DESCENDS a junction, and no option stops it.
            // The reason given here used to be "its default EnumerationOptions skips Hidden and
            // System entries, and a reparse point is neither"; measured on Windows, the SearchOption
            // overloads skip no attribute at all -- Hidden and System files come back too. The real
            // reason is simpler and worse: .NET's enumeration has no reparse-point filter to set, so
            // a caller that does not want to descend one has to test each entry itself.
            //
            // The consequence was measured, not assumed -- a bundle carrying `code/x -> ~/notes`
            // reported "'code/x/report' sits under the owned prefix 'code' but no manifest claims it"
            // about a file that is not in the bundle and never was. This one reaches outside by
            // READING, so what it cost was a false statement about somebody else's file rather than
            // the file itself. An earlier version of this comment called it "the only place here that
            // reaches outside"; the manifest write was ungated when that was written.
            if (BundlePaths.ResolveInsideRoot(root, Path.GetFullPath(file)) is null)
            {
                continue;
            }

            if (!TryConceptIdOf(root, file, out var id) || owned.Contains(id))
            {
                continue;
            }

            unowned.Add(id);
        }

        foreach (var id in unowned.OrderBy(i => i, StringComparer.Ordinal))
        {
            notes.Add(
                $"'{id}' sits under the owned prefix '{ownedPrefix}' but no manifest claims it;"
                + " it was left in place and will never be pruned.");
        }
    }

    /// <summary>
    /// §6.3 rule 2's blind spot, made visible: a file under the owned prefix that no previous manifest
    /// claimed and that this run is about to <b>overwrite</b>.
    ///
    /// <para>Rule 2 protects such a file from DELETION -- pruning only ever considers ids the previous
    /// manifest recorded, so a concept a human wrote by hand is never this producer's to delete, and
    /// <see cref="ReportUnownedFiles"/> says so. When the generator produces the same id,
    /// <see cref="CommitStaging"/> replaces the body and producer-owned fields. This report names
    /// the change before the new manifest claims the id.</para>
    ///
    /// <para><b>§4.2 does not cover it either, and cannot.</b> Field preservation keys on
    /// <c>x-okfgen-description-source</c> or its legacy spelling: when neither is present,
    /// <see cref="DescriptionResolver"/> takes its ordinary derive path. That is the correct reading of
    /// an absent key -- it is also what "fresh concept" looks like -- and it is why this note exists
    /// rather than a wider preservation rule guessing between the two.</para>
    ///
    /// <para>Bounded to the owned prefix, deliberately. That is the subtree §6.3 governs and the one
    /// this producer claims; <c>overview</c>, <c>packages/*</c> and <c>docs/*</c> are wholly derived
    /// from the repository and rewritten by every run by design, so reporting them would be a note on
    /// every file of every run against a bundle with no manifest.</para>
    ///
    /// <para><b>And it does not say "no manifest claimed it" when a manifest is sitting there unread.</b>
    /// <see cref="GenerationManifest.TryRead"/> returns null for a missing manifest, a corrupt one, and
    /// one whose schema this build does not know -- and that last case is every bundle written before
    /// the version-2 bump, on its very first <c>--update</c>. Reporting per file there would print one
    /// alarming line per code concept, each of them claiming as a fact about that file something the
    /// run cannot know, on an upgrade, about this producer's own output. So an unread manifest gets one
    /// note about the manifest instead, which is where the uncertainty actually lives.</para>
    /// </summary>
    /// <param name="previousUnreadable">
    /// A manifest file is present and this build could not read it, so <paramref name="previous"/>
    /// being null says nothing about which ids were claimed.
    /// </param>
    private static void ReportClaimedFiles(
        string staging,
        string outPath,
        GenerationManifest manifest,
        GenerationManifest? previous,
        bool previousUnreadable,
        List<string> notes)
    {
        var alreadyClaimed = new HashSet<string>(previous?.ConceptIds ?? [], StringComparer.Ordinal);

        // Resolved once, and a root this process cannot follow silences the PER-FILE notes below
        // rather than producing them against unresolved paths. Nothing is lost by that much:
        // CommitStaging refuses the whole commit on the same condition, and each refusal is reported
        // as a write failure.
        //
        // It does not silence the unreadable-manifest note. That note is about the MANIFEST, not
        // about any file the walk below would have found, and it is the only place a run says why it
        // pruned nothing -- so an early return that dropped it lost a sentence the refusals do not
        // replace. The count it carries is what becomes unknown here, and the note says so rather
        // than guessing zero: "overwrote nothing" is the one reading that tells an operator they need
        // not go and check.
        var root = BundlePaths.ResolveRoot(outPath);
        if (root is null)
        {
            AddUnreadableManifestNote(outPath, manifest.OwnedPrefix, overwritten: null, previousUnreadable, notes);
            return;
        }

        List<string> staged;
        try
        {
            staged = Directory.EnumerateFiles(staging, "*.md", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddUnreadableManifestNote(outPath, manifest.OwnedPrefix, overwritten: null, previousUnreadable, notes);
            return;
        }

        var claimed = new List<(string Id, string Note)>();
        var overwritten = 0;
        foreach (var source in staged)
        {
            var destination = Path.GetFullPath(Path.Combine(root, Path.GetRelativePath(staging, source)));

            // BOTH of the gates CommitStaging applies to this same path, one step earlier, because
            // this method reaches the file too: File.Exists follows a link and answers for whatever is
            // at the far end, and Overwrite below then reads that with File.ReadAllText. Without the
            // first, a bundle carrying `code/x -> ~/notes` got a note saying this run "has taken
            // ownership of that id and overwritten the file ... its previous body, description and any
            // keys this producer does not write are gone" about a file outside the bundle --
            // immediately followed by the note refusing to write it. Two notes about one path,
            // contradicting each other, and only the second one true.
            //
            // The second gate is here for exactly the same reason and must move with it: a link
            // resolving back INSIDE the bundle passes containment, and this walk would then report an
            // overwrite of the file at the far end -- a real file, so File.Exists says yes -- for a
            // destination CommitStaging is about to refuse. The two gates are one decision expressed
            // twice; keep them in step.
            if (BundlePaths.ResolveInsideRoot(root, destination) is not { } landing
                || !string.Equals(landing, destination, BundlePaths.PathComparison)
                || !File.Exists(destination)
                || !TryConceptIdOf(root, destination, out var id)
                || !IsUnderPrefix(id, manifest.OwnedPrefix)
                || alreadyClaimed.Contains(id))
            {
                continue;
            }

            overwritten++;
            if (previousUnreadable)
            {
                continue;
            }

            var (provenance, loss) = Overwrite(destination, DescriptionOf(source));
            claimed.Add((id,
                $"'{id}' already existed under the owned prefix '{manifest.OwnedPrefix}' and no previous manifest claimed it,"
                + $" so this run has taken ownership of that id and overwritten the file ({provenance}); {loss}"
                + " Recover what you need from version control and give the concept an id this producer does not generate."));
        }

        if (previousUnreadable)
        {
            AddUnreadableManifestNote(outPath, manifest.OwnedPrefix, overwritten, previousUnreadable, notes);
            return;
        }

        foreach (var (_, note) in claimed.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            notes.Add(note);
        }
    }

    /// <summary>
    /// The one note a run makes when a manifest is sitting in the bundle that this build cannot read:
    /// what that means for pruning, and what -- if anything -- the operator should go and check.
    ///
    /// <para>Lifted out of <see cref="ReportClaimedFiles"/> because that method has three exits and
    /// two of them used to return before this was built, losing the sentence entirely. The refusals
    /// those exits do produce are about concepts; this is about the manifest, and nothing else says
    /// it.</para>
    /// </summary>
    /// <param name="overwritten">
    /// How many existing files under the owned prefix this run overwrote, or <see langword="null"/>
    /// when the run could not establish it -- the bundle root would not resolve, or the staged set
    /// could not be listed. Null is <b>not</b> folded into zero: "overwrote nothing" is precisely the
    /// reading that tells an operator there is nothing to check.
    /// </param>
    private static void AddUnreadableManifestNote(
        string outPath,
        string ownedPrefix,
        int? overwritten,
        bool previousUnreadable,
        List<string> notes)
    {
        if (!previousUnreadable)
        {
            return;
        }

        // Three spellings of the overwrite clause. Two of them exist because this once rendered as
        // "which of the 0 file(s) it overwrote" -- an invitation to go checking version control for
        // files that do not exist, attached to the note whose whole purpose is to say whether one
        // needs to. The third is the unknown, which must not borrow either of the other two's
        // reassurance.
        var overwriteClause = overwritten switch
        {
            null => $" It also could not establish whether it overwrote any existing file under the owned prefix"
                + $" '{ownedPrefix}'; if a concept under that prefix was hand-written, check it against version control now.",
            0 => $" It also overwrote no existing file under the owned prefix '{ownedPrefix}', so there is nothing to check.",
            _ => $" It also cannot say which of the {overwritten} file(s) it overwrote under the owned prefix"
                + $" '{ownedPrefix}' it had written before; if a concept under that prefix was"
                + " hand-written, check it against version control now.",
        };

        // Names the count rather than the files: the run genuinely cannot tell which of them it had
        // written before, so listing them would be listing suspects. It also says why nothing was
        // pruned, which is the same fact seen from the other side and was otherwise reported nowhere
        // at all -- a run against an unread manifest returns from Reconcile before any refusal note is
        // written.
        notes.Add(
            $"A generation manifest is present in '{outPath}' but this build could not read it -- it is corrupt, or it"
            + $" carries a schema version this build does not know (bundles written before schema {GenerationManifest.SchemaVersion}"
            + " do). It therefore claims nothing: this run pruned no concept."
            + overwriteClause
            + " This run leaves a manifest this build does read, so the next one behaves normally.");
    }

    /// <summary>
    /// What the file about to be overwritten says about who wrote it, and -- separately, because the
    /// two answers are not the same -- what the overwrite actually destroys.
    ///
    /// <para><b>Two false versions of the second half, and why this one is answerable.</b> It began as
    /// the constant "its previous body, description and any keys this producer does not write are
    /// gone", printed even for a file whose <c>description_source</c> was <c>manual</c> -- exactly the
    /// value that makes §4.2 keep the description. Replacing the constant with
    /// <see cref="DescriptionResolver.PreservesDescription"/> traded that for a subtler falsehood:
    /// §4.2 is applied by the GENERATOR, and only when the caller supplies
    /// <c>GenerateOptions.ExistingFrontmatter</c>. The shipped CLI wires that under <c>--update</c>,
    /// so the note was true there and false for every other caller of
    /// <see cref="IBundleWriter.Write"/> -- including this repository's own tests, where the file on
    /// disk after the run carried the generated description while the note said the human's had
    /// survived.</para>
    ///
    /// <para><b>So the question is asked of the bytes instead of the rule.</b>
    /// <paramref name="incoming"/> is the description in the staged document that is about to replace
    /// this file. If the file's own description is non-empty and identical to it, the overwrite
    /// changes no description -- whoever arranged that, and whether §4.2 was consulted at all. That is
    /// a statement this writer can make about this run, and it stays true for a caller that never
    /// heard of <see cref="DescriptionResolver"/>.</para>
    /// </summary>
    /// <param name="path">The file about to be overwritten.</param>
    /// <param name="incoming">The description of the staged document replacing it, or <see langword="null"/> when it has none or could not be read.</param>
    private static (string Provenance, string Loss) Overwrite(string path, string? incoming)
    {
        const string FieldsReplaced = "its previous body and description were replaced.";
        const string UnreadableContent = "its previous content was replaced.";

        try
        {
            if (!OkfDocument.TryParse(File.ReadAllText(path), out var document, out _))
            {
                return ("it does not parse as an OKF concept, so nothing can be said about what wrote it", UnreadableContent);
            }

            var existing = document.Frontmatter.Description;
            var loss = existing is { Length: > 0 } && string.Equals(existing, incoming, StringComparison.Ordinal)
                ? "its previous body was replaced and its description was kept."
                : FieldsReplaced;

            var source = DescriptionResolver.ReadDescriptionSource(document.Frontmatter);
            var key = document.Frontmatter.Get(DescriptionResolver.NamespacedDescriptionSourceKey) is null
                ? DescriptionResolver.DescriptionSourceKey
                : DescriptionResolver.NamespacedDescriptionSourceKey;
            return source is { Length: > 0 }
                ? ($"its `{key}` was `{source}`", loss)
                : ("it carried no okfgen description source label", loss);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OkfException)
        {
            return ("it could not be read to say what wrote it", UnreadableContent);
        }
    }

    /// <summary>
    /// The <c>description</c> of the staged document at <paramref name="path"/>, or
    /// <see langword="null"/> when it has none or cannot be read -- both of which
    /// <see cref="Overwrite"/> reads as "not the same text", which is the safe direction: it makes the
    /// note claim a loss rather than a survival it cannot demonstrate.
    /// </summary>
    private static string? DescriptionOf(string path)
    {
        try
        {
            return OkfDocument.TryParse(File.ReadAllText(path), out var document, out _)
                ? document.Frontmatter.Description
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OkfException)
        {
            return null;
        }
    }

    private static bool TryConceptIdOf(string bundleRoot, string file, out string id)
    {
        try
        {
            id = ConceptId.FromPath(Path.GetFullPath(bundleRoot), Path.GetFullPath(file)).ToString();
            return true;
        }
        catch (Exception ex) when (ex is ConceptIdException or ArgumentException or IOException or NotSupportedException)
        {
            id = string.Empty;
            return false;
        }
    }

    /// <summary>Whether <paramref name="id"/> is <paramref name="prefix"/> itself or lives under it.</summary>
    private static bool IsUnderPrefix(string id, string prefix) =>
        string.Equals(id, prefix, StringComparison.Ordinal)
        || id.StartsWith(prefix + "/", StringComparison.Ordinal);

    /// <summary>
    /// Creates the staging directory beside <paramref name="outPath"/>. The name carries a GUID rather
    /// than being derived from the bundle: it is transient and never reaches the output, so it needs
    /// uniqueness (two runs against one bundle must not share it), not determinism.
    ///
    /// <para><c>internal</c> rather than <c>private</c> so <c>BundleWriterTests</c> can assert directly
    /// on where a trailing separator on <paramref name="outPath"/> lands the staging directory --
    /// <c>Write</c>'s own <c>finally</c> always deletes it before returning, so nothing that only calls
    /// <c>Write</c> can observe its transient location.</para>
    /// </summary>
    internal static string CreateStagingDirectory(string outPath)
    {
        // Trimmed before GetDirectoryName, not after: `Path.GetDirectoryName("bundle/")` returns
        // `"bundle"` itself (the trailing separator makes it look like there is an empty final
        // component), not `"bundle"`'s parent -- so with `--out bundle/` the untrimmed call put the
        // staging directory INSIDE the bundle it is meant to sit beside, defeating the "never inside
        // it" guarantee documented on `StagingPrefix` above.
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(outPath)));
        var staging = Path.Combine(
            string.IsNullOrEmpty(parent) ? Path.GetTempPath() : parent,
            StagingPrefix + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(staging);
        return staging;
    }

    /// <summary>
    /// Moves everything staged into the bundle, creating directories as it goes and overwriting what
    /// is already there.
    ///
    /// <para><b>Why the staged content is moved file by file rather than the staging directory being
    /// swapped in whole.</b> The swap reads as the more transactional of the two, and for the bundle
    /// as a whole it is the more dangerous: it requires deleting the existing bundle first, so a crash
    /// in the instant between the delete and the rename destroys everything the bundle held --
    /// including the hand-written concepts outside the owned prefix that this producer goes to some
    /// length never to touch. That is true of <b>every</b> run under a swap, whatever the policy, and
    /// it is why the swap was not taken. The property that actually needs to hold -- a run that fails
    /// while producing content leaves the bundle untouched -- is provided by the staging directory
    /// itself, not by the shape of the commit.</para>
    ///
    /// <para><b>What moving file by file buys, said exactly.</b> The moves alone cannot lose data: the
    /// worst interruption leaves a mix of new and old concepts, which the next run corrects. That is
    /// the whole claim, and it is a claim about the moves. It is <b>not</b> a claim about the commit
    /// under <see cref="WritePolicy.Reset"/>, whose first act is <see cref="ResetBundle"/> deleting
    /// the bundle outright -- the same window the swap has, entered deliberately, for the one policy
    /// whose contract is "throw this away and write it again". Under Reset the difference from a swap
    /// is that the window opens once per <c>--reset</c> instead of once per run of any kind; it is not
    /// that there is no window. <see cref="IBundleWriter.Write"/> states it as part of the
    /// interface.</para>
    ///
    /// <para><b>One thing staging gives up, stated so nobody discovers it later.</b>
    /// <c>BundleConceptWriter</c> serializes writes through a lock keyed on its bundle root, so two
    /// concurrent runs against one bundle used to interleave at concept granularity. They now write to
    /// two different staging roots and meet only here, where no lock applies. Two <c>generate</c> runs
    /// into the same <c>--out</c> were already unsafe -- they share one manifest and one index
    /// regeneration -- so this narrows nothing that was safe; it just means the last writer wins per
    /// file rather than per lock acquisition.</para>
    ///
    /// <para><b>Every destination is resolved through the filesystem before it is written, for the
    /// same reason the delete side is.</b> <c>File.Move(overwrite: true)</c> follows a symbolic link or
    /// junction exactly as <see cref="File.Delete(string)"/> does, and the destination here is built by
    /// joining a staged relative path onto <paramref name="outPath"/> -- string work, which
    /// <see cref="Path.GetFullPath(string)"/> cannot see through. A bundle carrying
    /// <c>code/x -&gt; ~/notes</c>, which a clone brings with it, turned a generated
    /// <c>code/x/report</c> into an overwrite of <c>~/notes/report.md</c>. The gate is
    /// <see cref="BundlePaths.ResolveInsideRoot"/>, the same resolution the prune uses, and a destination that
    /// does not land inside the bundle is not written: the file is left in staging (where the
    /// <c>finally</c> discards it) and its path is returned to the caller, which records it as a
    /// write failure. A failure is the right shape rather than a note, because it already means both
    /// of the things that have to follow -- the id is dropped from the manifest this run writes, so it
    /// is never claimed as owned, and the run is disqualified from pruning.</para>
    ///
    /// <para><b>And the resolved path has to be the path it was asked for, not merely one inside the
    /// bundle.</b> Containment alone let the inward case through: a link pointing back into the bundle
    /// escapes nothing, so it passed, and the concept was written wherever the link pointed. Measured
    /// on this host with a junction at the concept directory <c>code/csharp/n/t</c> pointing at
    /// <c>&lt;bundle&gt;/code/elsewhere</c>: a hand-written <c>a.md</c> at the far end was replaced by
    /// the generated concept, no failure was recorded, and the manifest claimed an id whose file was
    /// not at the path the id names. That is the quiet version of the crash this catch was added for,
    /// which is worse. So a destination whose component walk moves it is refused too, with its own
    /// sentence -- <see cref="RedirectedReason"/> -- rather than the containment gate's, which would
    /// assert an escape that did not happen. Pinned by
    /// <c>PruningTests.A_concept_whose_DIRECTORY_is_a_link_INSIDE_the_bundle_is_refused_rather_than_written_through</c>.</para>
    ///
    /// <para><b>What runs after this, and gates itself.</b>
    /// <c>IndexGenerator.RegenerateIndexes</c> runs after the commit. An earlier round of this review
    /// recorded here that it walks the bundle with <c>Directory.EnumerateDirectories</c> and so writes
    /// an <c>index.md</c> through a junction; that was wrong. It lists through the filesystem
    /// provider's walk, which skips reparse points and never follows one, and writes each
    /// <c>index.md</c> through that provider, whose STRICT guards check the path and the
    /// <c>index.md</c> entry itself before the write and again right before the commit. The details
    /// are in <see cref="Write"/>, beside the call.</para>
    /// </summary>
    /// <returns>
    /// One entry per staged file that never reached the bundle, each carrying the reason, sorted
    /// <see cref="StringComparer.Ordinal"/> by path; empty on an ordinary commit.
    /// </returns>
    private static IReadOnlyList<Uncommitted> CommitStaging(string staging, string outPath, WritePolicy policy, List<string> notes)
    {
        var staged = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        // A temporary the writer left in staging (#219) is not content: moving it would put a stray
        // file in the bundle. It goes with the staging directory, which is safe there and only there
        // -- everything in staging is derived from this run's own concepts, so running again
        // reproduces it.
        var temporaries = staged.Where(p => BundlePaths.IsWriterTemporary(Path.GetFileName(p))).ToList();
        if (temporaries.Count > 0)
        {
            staged.RemoveAll(temporaries.Contains);
            var names = string.Join(
                ", ", temporaries.Select(p => $"'{Path.GetRelativePath(staging, p).Replace(Path.DirectorySeparatorChar, '/')}'"));
            notes.Add(
                $"{temporaries.Count} temporary file(s) left by an interrupted write were found in the staging directory and"
                + $" not copied into the bundle: {names}. Run the command again if a concept is reported as not written.");
        }

        var root = BundlePaths.ResolveRoot(outPath);
        var updateProvider = root is not null && policy == WritePolicy.Update ? new FileSystemBundleProvider(root) : null;
        var updateWriter = updateProvider is null ? null : new BundleConceptWriter(updateProvider);
        var refused = new List<Uncommitted>();

        foreach (var source in staged)
        {
            var relative = Path.GetRelativePath(staging, source);
            var reported = relative.Replace(Path.DirectorySeparatorChar, '/');

            if (root is null)
            {
                refused.Add(new Uncommitted(reported, LeavesRootReason));
                continue;
            }

            // Joined onto `root`, not onto `outPath`, and that is a precondition rather than a
            // tidiness point. ResolveInsideRoot starts with Path.GetRelativePath(resolvedRoot,
            // candidate) and walks the result from resolvedRoot, so it only ever means what it says
            // when the candidate really is under the resolved root. TryResolveConceptFile and
            // RemoveEmptyDirectories both build their candidate from `root` for that reason; this
            // was the one caller that did not, and it is the caller whose `--out` the operator names.
            //
            // MEASURED, because the consequence is smaller than it looks and the honest size is worth
            // recording. With `--out` itself a junction, GetRelativePath returns an ABSOLUTE path
            // (cross-volume always; same-volume it comes back starting `..`), and Path.Combine then
            // discards the accumulated root the moment it meets a rooted segment like `C:` -- so the
            // walk restarts at the drive and climbs the whole absolute path. It still lands inside,
            // because it meets the same link again on the way down and resolves through it, so no run
            // was refused that should have succeeded. What it was doing instead was deciding
            // containment by resolving components with nothing to do with the bundle -- every
            // directory between the drive root and the link. Joining onto `root` confines the walk to
            // the concept-id segments, which is the only thing it was ever meant to inspect.
            var destination = Path.GetFullPath(Path.Combine(root, relative));

            // Resolved BEFORE the directories are created, not after: CreateDirectory follows a
            // reparse point too, so a check that ran afterwards would already have built the caller's
            // directory tree inside somebody else's.
            if (BundlePaths.ResolveInsideRoot(root, destination) is not { } landing)
            {
                refused.Add(new Uncommitted(reported, LeavesRootReason));
                continue;
            }

            // "INSIDE THE BUNDLE" IS NOT THE SAME QUESTION AS "AT THIS PATH", and the gate above only
            // ever asked the first. A reparse point on the way to `destination` that points back
            // inside the root resolves to a real path that is inside -- so the gate passes it,
            // truthfully -- and the move then writes the concept THERE instead. MEASURED on this host
            // (Windows 11 build 26200, .NET 10.0.8) with a junction at the concept DIRECTORY
            // `code/csharp/n/t` pointing at `<bundle>/code/elsewhere`, which already held a
            // hand-written `a.md`: `Directory.CreateDirectory` succeeded on the junction, `File.Move`
            // wrote through it, the hand-written file was replaced by the generated concept, zero
            // failures were recorded, and the manifest claimed `code/csharp/n/t/a` -- an id whose
            // file, read back through the bundle model, is at `code/elsewhere/a`. The run's own
            // ReportUnownedFiles then said "'code/elsewhere/a' sits under the owned prefix 'code' but
            // no manifest claims it", which is the bundle reporting the damage without recognising it.
            //
            // So the destination has to land where it says it lands. `landing` is where the walk
            // really arrives; `destination` is the literal path built from the concept id. They differ
            // exactly when the walk followed a link, because following one replaces the accumulated
            // path with the target -- and no link can have itself as target, so equality here means no
            // link was crossed.
            //
            // REFUSED rather than followed or merely noted, and the choice is not close. Following it
            // deliberately would write a concept at a path that no longer matches its id and destroy
            // whatever the far end holds -- the exact damage measured above, differing only in being
            // intended. A note would leave the id claimed in the manifest (a standing licence to
            // delete whatever later appears at the path it names) and would leave the run free to
            // prune. A write failure is the shape that already carries both consequences, and it is
            // what the outward case gets for the same underlying reason: this producer does not write
            // through a link it did not make.
            if (!string.Equals(landing, destination, BundlePaths.PathComparison))
            {
                refused.Add(new Uncommitted(reported, RedirectedReason(root, landing)));
                continue;
            }

            // THE GATES ABOVE ARE NOT THE ONLY WAY THIS CAN FAIL, and until this catch existed the
            // other ways ended the run. MEASURED, Windows 11 build 26200 on .NET 10.0.8, with a
            // junction at `code/csharp/n/t/a.md` pointing at `<bundle>/code`: UnauthorizedAccessException,
            // straight out of BundleWriter.Write and out of the caller's run, taking every concept
            // already committed in this loop with it. (That particular shape is now refused by the
            // redirect gate above before anything is attempted; the catch remains because the causes
            // below have nothing to do with links.)
            //
            // Caught per file and recorded, because that is what every other unwritable destination in
            // this class already does: a write failure is a claim about ONE concept, the id is then
            // excluded from the manifest, and a non-zero failure count disqualifies the run from
            // pruning. An exception gets none of those and loses the rest of the commit as well.
            // Pinned by PruningTests.A_failure_on_an_earlier_concept_does_not_stop_a_later_one.
            //
            // TWO try blocks, not one, because one message cannot honestly cover both calls. Wrapping
            // them together forced a single sentence -- "moving it into place failed and the concept
            // was not written" -- onto a failure that could equally be CreateDirectory refusing to
            // build a parent, which is reachable with no link anywhere: an ordinary FILE at
            // `code/csharp/n/t` while the run writes `code/csharp/n/t/a.md` passes both gates above
            // (nothing there is a reparse point) and throws IOException out of CreateDirectory.
            // MEASURED on this host: "Cannot create '...t' because a file or directory with the same
            // name already exists." The operator was told a move failed that was never attempted, and
            // was pointed at `a.md` when the offending path is `t`.
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    refused.Add(new Uncommitted(reported, DirectoryFailedReason(root, directory, ex)));
                    continue;
                }
            }

            try
            {
                if (updateProvider is not null)
                {
                    if (CommitUpdate(updateProvider, updateWriter!, source, reported) is { } error)
                    {
                        refused.Add(new Uncommitted(reported, error));
                    }
                }
                else
                {
                    File.Move(source, destination, overwrite: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                refused.Add(new Uncommitted(reported, MoveFailedReason(ex)));
            }
        }

        return refused;
    }

    private static string? CommitUpdate(FileSystemBundleProvider provider, BundleConceptWriter writer, string source, string relative)
    {
        var wanted = OkfDocument.Parse(File.ReadAllText(source));
        var frontmatter = wanted.Frontmatter;
        var key = BundleKey.Parse(relative);
        var condition = BundleWriteCondition.MustNotExist;
        try
        {
            using var current = provider.ReadAsync(key, expected: null, CancellationToken.None).GetAwaiter().GetResult();
            condition = BundleWriteCondition.IfMatch(current.Version);
            using var reader = new StreamReader(current.Content, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
            if (OkfDocument.TryParse(reader.ReadToEnd(), out var existing, out _))
            {
                frontmatter = MergeFrontmatter(existing.Frontmatter, frontmatter, relative == "overview.md");
            }
        }
        catch (BundleObjectNotFoundException)
        {
            // A concurrent creation must still satisfy MustNotExist at the write.
        }
        catch (Exception ex) when (ex is BundleProviderException or DecoderFallbackException)
        {
            return $"could not read the existing concept ({ex.GetType().Name})";
        }

        // The source stamp is already set. FrontmatterEdit applies the merged values to the
        // exact version read above (OKF v0.3 §4, §4.1 and §5.2).
        var result = writer.WriteConcept(relative[..^".md".Length], frontmatter, wanted.Body, condition, ContentChange.Trivial);
        return result.StartsWith("Error: ", StringComparison.Ordinal) ? result["Error: ".Length..] : null;
    }

    private static Frontmatter MergeFrontmatter(Frontmatter existing, Frontmatter wanted, bool overview)
    {
        var merged = existing.AsMapping();
        merged.Remove(DescriptionResolver.DescriptionSourceKey);
        if (wanted.Get(DescriptionResolver.NamespacedDescriptionSourceKey) is null)
        {
            merged.Remove(DescriptionResolver.NamespacedDescriptionSourceKey);
        }
        if (overview)
        {
            merged.Remove(ConceptGenerator.LegacyRevisionKey);
            if (wanted.Get(ConceptGenerator.RevisionKey) is null)
            {
                merged.Remove(ConceptGenerator.RevisionKey);
            }
        }

        foreach (var key in wanted.AsMapping().Keys)
        {
            var value = wanted.Get(key)!;
            if (key == "generated" && value.AsMapping() is { } stamp && merged.Get(key)?.AsMapping() is { } oldStamp)
            {
                if (!stamp.ContainsKey("at"))
                {
                    oldStamp.Remove("at");
                }
                if (overview)
                {
                    oldStamp.Remove(ConceptGenerator.LegacyEnginesKey);
                    if (!stamp.ContainsKey(ConceptGenerator.EnginesKey))
                    {
                        oldStamp.Remove(ConceptGenerator.EnginesKey);
                    }
                }
                foreach (var field in stamp.Keys)
                {
                    oldStamp.Insert(field, stamp.Get(field)!);
                }
                continue;
            }
            merged.Insert(key, value);
        }
        return existing;
    }

    /// <summary>One staged file that never reached the bundle, and the sentence saying why.</summary>
    /// <param name="Relative">The bundle-relative, <c>/</c>-separated path it would have been written to.</param>
    /// <param name="Reason">
    /// The clause the caller appends to <c>"refused to write '&lt;path&gt;': "</c>. Carried rather than
    /// rebuilt by the caller, because the two causes are not interchangeable and a caller holding only
    /// a path can state only one of them.
    /// </param>
    private sealed record Uncommitted(string Relative, string Reason);

    /// <summary>The reason a destination resolving outside the bundle root is refused before it is attempted.</summary>
    private const string LeavesRootReason =
        "the path leaves the bundle root through a symbolic link or junction, and File.Move would have"
        + " followed it and overwritten a file outside the bundle."
        + " Remove the link, or generate into a bundle that does not contain one.";

    /// <summary>
    /// The reason a destination inside the bundle is refused because the path to it crosses a
    /// symbolic link or a junction and therefore arrives somewhere else inside the bundle.
    /// </summary>
    /// <param name="root">The resolved bundle root, so the landing path can be reported relative to it.</param>
    /// <param name="landing">Where the component walk really arrives, absolute.</param>
    private static string RedirectedReason(string root, string landing)
    {
        var relative = BundlePaths.IsInside(root, landing)
            ? "'" + Path.GetRelativePath(root, landing).Replace(Path.DirectorySeparatorChar, '/') + "'"
            : "a different path";

        return "the path to it crosses a symbolic link or junction pointing back inside the bundle, so File.Move"
            + $" would have written the concept to {relative} instead -- over whatever is already there --"
            + " while the manifest recorded it at the path above."
            + " Remove the link, or generate into a bundle that does not contain one.";
    }

    /// <summary>
    /// The reason the parent directory of a destination could not be created, which is a failure about
    /// the <b>directory</b> and says so: the offending path is a component of the concept's path, not
    /// the concept file, and the move it would have preceded was never attempted.
    /// </summary>
    /// <param name="root">The resolved bundle root, so the directory can be reported relative to it.</param>
    /// <param name="directory">The parent directory that could not be created, absolute.</param>
    /// <param name="ex">What the platform said.</param>
    private static string DirectoryFailedReason(string root, string directory, Exception ex)
    {
        var relative = BundlePaths.IsInside(root, directory)
            ? "'" + Path.GetRelativePath(root, directory).Replace(Path.DirectorySeparatorChar, '/') + "'"
            : "its parent directory";

        return $"the directory it belongs in could not be created, so the move was never attempted: creating {relative}"
            + $" failed -- {ex.Message.TrimEnd()}"
            + " Check what is at that path; an ordinary file standing where a directory of concepts belongs is enough.";
    }

    /// <summary>
    /// The reason a destination that passed every gate could still not be moved into place.
    ///
    /// <para>States what the platform said and stops there. It no longer leads with a reparse point,
    /// because a link that was already there when the gates ran -- pointing out of the bundle, or back
    /// inside it -- is refused before the move is attempted, so that is the least likely cause and a
    /// poor first thing to send an operator after. The likely ones are an ordinary directory standing
    /// where the concept file belongs, a file held open, a permission the operator does not have, a
    /// full disk; the exception says which, and this does not guess.</para>
    ///
    /// <para><b>What it deliberately does not say is that a link has been ruled out</b>, and the earlier
    /// wording here did say exactly that. The gates resolve the path and then, a moment later,
    /// <see cref="Directory.CreateDirectory(string)"/> and <see cref="File.Move(string, string, bool)"/>
    /// act on it; nothing holds a handle across that window. A reparse point created inside it reaches
    /// the move having passed both gates, so "the run has already excluded that cause" is a claim this
    /// message is not entitled to make -- and a message that positively excludes the true cause steers
    /// the operator further from it than one that stays silent. Narrow, and it needs someone mutating
    /// the bundle while the run is in progress, which is outside what these gates address at all (see
    /// the README's statement about generating into an untrusted bundle); narrow is not the same as
    /// impossible, and only the second would license the sentence that stood here.</para>
    /// </summary>
    private static string MoveFailedReason(Exception ex) =>
        $"moving it into place failed and the concept was not written -- {ex.Message.TrimEnd()}"
        + " Check what is at that path; a directory standing where the concept file belongs is enough,"
        + " and so is anything holding the file open.";

    /// <summary>
    /// <see cref="WritePolicy.Reset"/>'s deletion, performed at the commit boundary rather than on the
    /// way in: everything before it is work in a staging directory the bundle cannot see, so a run that
    /// fails before this point leaves the bundle exactly as it was. The directory is recreated
    /// immediately, because a run with nothing to write must still leave an empty bundle behind rather
    /// than no bundle.
    ///
    /// <para><b>Refused, before the first file is deleted, when the bundle holds a symbolic link or a
    /// junction anywhere inside it.</b> MEASURED, Windows 11 build 26200 on .NET 10.0.8, with a
    /// junction at <c>bundle/code/sub</c> and again at <c>bundle/sub</c>:
    /// <c>Directory.Delete(outPath, recursive: true)</c> deletes the real files, unlinks the junction,
    /// leaves what hangs off the far end alone -- and <i>then</i> throws
    /// <see cref="UnauthorizedAccessException"/> (<c>Access to the path 'sub' is denied</c>).
    /// Deterministic: six runs out of six, three of each shape. So the unguarded call did the one
    /// thing the transactional guarantee promises cannot happen -- it emptied the bundle and threw out
    /// of <see cref="Write"/> before <see cref="CommitStaging"/> could put anything back, leaving the
    /// operator with neither the old bundle nor the new one.</para>
    ///
    /// <para><b>Why refuse rather than unlink the link ourselves and let the reset finish.</b> A link
    /// is not this producer's to remove even when the bundle contains it -- the same rule
    /// <see cref="RemoveEmptyDirectories"/> follows, for the same reason: what hangs off the far end
    /// was never the bundle's. Refusing before the delete also satisfies the half of the guarantee the
    /// operator actually needs, since the bundle is still there afterwards. Nothing that worked before
    /// stops working: a bundle in this shape could not be regenerated through the link either way
    /// (<see cref="CommitStaging"/> refuses every destination that leaves the root), and
    /// <c>--update</c> is unaffected.</para>
    ///
    /// <para><b>What this does NOT cover, said rather than left to be discovered.</b> A delete that
    /// fails part-way for a reason no scan can anticipate -- a concept file locked by another process,
    /// a volume that goes away mid-delete -- still leaves the bundle partly emptied. That is the
    /// residual window <see cref="IBundleWriter.Write"/> already describes for
    /// <see cref="WritePolicy.Reset"/>. This guard removes the one shape a bundle can carry
    /// deliberately, not the class.</para>
    ///
    /// <para><b>Not a claim about <paramref name="outPath"/> itself.</b> The scan starts inside it, so
    /// an <c>--out</c> that <i>is</i> a link is untouched by this: measured on the same host,
    /// <c>Directory.Delete</c> on the link itself returns normally, unlinks it, and leaves the far end
    /// intact -- no throw, nothing lost outside. That path is the operator's own spelling of
    /// <c>--out</c>, not one this producer built.</para>
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="outPath"/> holds a symbolic link or junction. Nothing is deleted.</exception>
    private static void ResetBundle(string outPath)
    {
        if (Directory.Exists(outPath))
        {
            if (FirstLinkUnder(outPath) is { } link)
            {
                throw new InvalidOperationException(
                    $"Refusing to reset '{outPath}': it holds a symbolic link or junction at '{link}'."
                    + " Deleting a tree containing one removes the real files, unlinks the link and then fails, which would leave"
                    + " you with neither the old bundle nor the new one. Remove the link, or use --update.");
            }

            Directory.Delete(outPath, recursive: true);
        }

        Directory.CreateDirectory(outPath);
    }

    /// <summary>
    /// The bundle-relative, <c>/</c>-separated path of the first symbolic link or junction anywhere
    /// under <paramref name="outPath"/>, or <see langword="null"/> when there is none.
    ///
    /// <para>Iterative and short-circuiting: the question is "is there one at all", so there is nothing
    /// to gain by finishing the walk, and nothing to gain by putting a directory depth the operator
    /// controls onto the call stack.</para>
    ///
    /// <para>Deliberately not <c>BundleDrift.Walk</c>. That one answers a different question -- every
    /// directory, every file and every link, all three lists built in full -- behind a private type in
    /// another class. What the two do share is the only part that must not diverge:
    /// <see cref="BundlePaths.IsReparsePoint"/> is the single definition of what counts as a link, and
    /// in both walks it is asked BEFORE <see cref="Directory.Exists"/>, which answers true for a
    /// junction and would send the walk through it.</para>
    ///
    /// <para>An enumeration failure is left to propagate rather than caught. It reaches the caller
    /// before anything has been deleted, so the bundle is intact either way -- which is the property
    /// this scan exists to protect, and a refusal spelt as an <see cref="IOException"/> protects it
    /// exactly as well as one spelt as a message.</para>
    /// </summary>
    private static string? FirstLinkUnder(string outPath)
    {
        var pending = new Stack<string>();
        pending.Push(outPath);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.GetFileSystemEntries(current))
            {
                if (BundlePaths.IsReparsePoint(entry))
                {
                    return Path.GetRelativePath(outPath, entry).Replace(Path.DirectorySeparatorChar, '/');
                }

                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
            }
        }

        return null;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover staging directory beside the bundle is untidy, never harmful: it is outside
            // the bundle, so nothing loads it, and failing the run over it would turn a successful
            // generation into an error.
        }
    }

    /// <summary>
    /// True if <paramref name="ancestorCandidate"/> (already <see cref="Path.GetFullPath(string)"/>-resolved)
    /// equals <paramref name="path"/> (likewise resolved), or is one of its ancestor directories.
    /// Compares path components, not raw string prefixes (so <c>/repo</c> is not mistaken for an
    /// ancestor of <c>/repository</c>).
    /// </summary>
    private static bool IsSameOrAncestor(string ancestorCandidate, string path)
    {
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        var ancestor = ancestorCandidate.TrimEnd(separators);
        var target = path.TrimEnd(separators);

        return string.Equals(ancestor, target, PathComparison)
            || target.StartsWith(ancestor + Path.DirectorySeparatorChar, PathComparison);
    }
}
