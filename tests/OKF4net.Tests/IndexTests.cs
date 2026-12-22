// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Tests;

/// <summary>
/// Index generation tests.
/// </summary>
public class IndexTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void A_multiline_description_is_folded_to_one_line(string lineEnd)
    {
        using var tmp = new TempDir();
        tmp.Write("notes/a.md", "---\ntype: Note\n" +
            "title: \"  First\\n##  title\\t  \"\n" +
            "description: \"  Line one\\n# line\\t  two\\u00A0  \"\n---\n");
        WriteDoc(tmp, "other/b.md", "Note", "B", "Other note.");
        var index = IndexGenerator.BuildIndexText(
        [
            new IndexEntry("Note", $"  First{lineEnd}##  title\t  ", "a.md", $"  Line one{lineEnd}# line\t  two\u00A0  "),
            new IndexEntry("Note", "Blank", "b.md", $" \t{lineEnd} "),
        ]);

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal("# Note\n\n* [First ## title](a.md) - Line one # line two\n* [Blank](b.md)\n", index);
        Assert.Equal("# Note\n\n* [First ## title](a.md) - Line one # line two\n", File.ReadAllText(Path.Combine(tmp.Path, "notes", "index.md")));
        Assert.Contains("* [notes](notes/index.md) - Line one # line two\n", File.ReadAllText(Path.Combine(tmp.Path, "index.md")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Brackets_in_a_title_are_escaped_and_the_link_still_resolves(bool explicitTitle)
    {
        using var tmp = new TempDir();
        var name = explicitTitle ? "my concept (1)" : "my [concept] (1)`&";
        var title = explicitTitle ? "title: 'Revenue ] \\[net]\\'\n" : string.Empty;
        tmp.Write($"{name}.md", $"---\ntype: Note\n{title}description: A note.\n---\n");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var body = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        var expectedEntry = explicitTitle
            ? "* [Revenue \\] \\\\\\[net\\]\\\\](my%20concept%20%281%29.md) - A note.\n"
            : "* [my \\[concept\\] (1)\\`&](my%20%5Bconcept%5D%20%281%29%60%26.md) - A note.\n";
        Assert.Equal("# Note\n\n" + expectedEntry, body);
        var link = Assert.Single(LinkScanner.ExtractIndexEntries(body)).Link;
        Assert.Equal(Assert.Single(Bundle.Load(tmp.Path).Concepts).Id, link.Resolve(ConceptId.Parse("index")));
    }

    /// <summary>Writes a concept document into the temp bundle.</summary>
    private static void WriteDoc(TempDir tmp, string rel, string type_, string title, string description)
    {
        var contents =
            "---\n" +
            $"type: {type_}\n" +
            $"title: {title}\n" +
            $"description: {description}\n" +
            "timestamp: 2026-05-27T00:00:00+00:00\n" +
            "---\n\n" +
            $"# {title}\n\n" +
            $"{description}\n";
        tmp.Write(rel, contents);
    }

    [Fact]
    public void Regenerate_groups_by_type_and_links_relative()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "datasets/ga4.md", "BigQuery Dataset", "GA4 Dataset", "GA4 obfuscated ecommerce sample.");
        WriteDoc(tmp, "tables/events_.md", "BigQuery Table", "events_*", "Daily-sharded GA4 event tables.");
        WriteDoc(tmp, "tables/users.md", "BigQuery Table", "users", "Per-user dimension.");

        // Deterministic synthesizer so we can assert on the root index text.
        IndexGenerator.Synthesize synth = (_, children) => $"stub: {children.Count} items";
        var written = IndexGenerator.RegenerateIndexesWith(tmp.Path, synth);
        Assert.NotEmpty(written);

        var tablesIndex = File.ReadAllText(Path.Combine(tmp.Path, "tables", "index.md"));
        Assert.StartsWith("# BigQuery Table", tablesIndex);
        Assert.Contains("[events_*](events_.md)", tablesIndex);
        Assert.Contains("[users](users.md)", tablesIndex);
        Assert.Contains("Daily-sharded GA4 event tables.", tablesIndex);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Contains("# Subdirectories", rootIndex);
        Assert.Contains("(datasets/index.md) - GA4 obfuscated ecommerce sample.", rootIndex);
        Assert.Contains("(tables/index.md) - stub: 2 items", rootIndex);
    }

    [Fact]
    public void Regenerate_preserves_root_index_okf_version_marker()
    {
        // Regression: okf-mcp's bundle auto-discovery (OkfBundleDiscovery)
        // relies on the root index.md frontmatter declaring `okf_version`
        // (§12, Bundle.OkfVersion) surviving index regeneration. Before this
        // fix, RegenerateIndexesWith overwrote index.md with ONLY the freshly
        // built body, silently dropping any existing frontmatter -- so a
        // scaffolded, marked bundle lost its marker the first time a concept
        // write triggered okf_regenerate_indexes, and the next okf-mcp start
        // could no longer find the bundle.
        using var tmp = new TempDir();
        tmp.Write(
            "index.md",
            "---\n" +
            "okf_version: \"0.2\"\n" +
            "---\n\n" +
            "# Knowledge\n\n" +
            "<!-- Concept listings are generated by okf_regenerate_indexes. -->\n");
        WriteDoc(tmp, "projects/project-x.md", "Project", "Project X", "Uses PostgreSQL.");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);
        Assert.Contains(Path.Combine(tmp.Path, "index.md"), written);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.StartsWith("---\n", rootIndex);
        var doc = OkfDocument.Parse(rootIndex);
        Assert.Equal("0.2", doc.Frontmatter.Get("okf_version")?.AsDisplayString());
        Assert.Contains("[projects](projects/index.md)", rootIndex);
    }

    [Fact]
    public void Regenerate_preserves_root_index_okf_version_marker_with_forward_slash_root()
    {
        if (Path.DirectorySeparatorChar == Path.AltDirectorySeparatorChar)
        {
            return; // The spelling differs only on platforms such as Windows.
        }

        using var tmp = new TempDir();
        tmp.Write(
            "index.md",
            "---\n" +
            "okf_version: \"0.2\"\n" +
            "---\n\n" +
            "# Knowledge\n");
        WriteDoc(tmp, "projects/project-x.md", "Project", "Project X", "Uses PostgreSQL.");

        var forwardSlashRoot = tmp.Path.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        IndexGenerator.RegenerateIndexes(forwardSlashRoot);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        var doc = OkfDocument.Parse(rootIndex);
        Assert.Equal("0.2", doc.Frontmatter.Get("okf_version")?.AsDisplayString());
    }

    [Fact]
    public void Regenerate_root_index_marker_survives_repeated_regenerations()
    {
        // The preserved frontmatter is written by the targeted edit
        // (FrontmatterEdit) and re-read via OkfDocument.Parse on the NEXT
        // regeneration. If that round-trip weren't stable, a second
        // regeneration pass could fail to re-parse its own previous output
        // and silently freeze the root index.md (frontmatter and body both
        // stop updating) -- so this asserts stability across two passes,
        // not just one.
        using var tmp = new TempDir();
        tmp.Write(
            "index.md",
            "---\n" +
            "okf_version: \"0.2\"\n" +
            "---\n\n" +
            "# Knowledge\n");
        WriteDoc(tmp, "projects/project-x.md", "Project", "Project X", "Uses PostgreSQL.");

        IndexGenerator.RegenerateIndexes(tmp.Path);
        WriteDoc(tmp, "projects/project-y.md", "Project", "Project Y", "Uses Redis.");
        var written = IndexGenerator.RegenerateIndexes(tmp.Path);
        Assert.Contains(Path.Combine(tmp.Path, "index.md"), written);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        var doc = OkfDocument.Parse(rootIndex);
        Assert.Equal("0.2", doc.Frontmatter.Get("okf_version")?.AsDisplayString());
        Assert.Contains("[projects](projects/index.md)", rootIndex);
    }

    /// <summary>
    /// OKF v0.3 §4: a producer that modifies a file does not re-serialize a value it did not
    /// change. <c>okf index</c> rebuilds the root's body, and the
    /// <c>okf_version</c> entry keeps its number spelling, its quotes and its comment.
    /// </summary>
    [Theory]
    [InlineData("okf_version: 0.30")]
    [InlineData("okf_version: '0.2'")]
    [InlineData("okf_version: \"0.3\"  # pinned")]
    public void Regeneration_keeps_the_okf_version_entry_byte_for_byte(string entry)
    {
        using var tmp = new TempDir();
        var rootPath = tmp.Write("index.md", $"---\n{entry}\ntitle: extra\n---\n\n# stale\n");
        WriteDoc(tmp, "a.md", "Note", "A", "a.");

        var r = TestPaths.Run(["index", tmp.Path]);

        Assert.Equal(0, r.Code);
        Assert.Equal($"---\n{entry}\ntitle: extra\n---\n\n# Note\n\n* [A](a.md) - a.\n", File.ReadAllText(rootPath));
    }

    [Fact]
    public void Regenerate_leaves_malformed_root_index_untouched_and_skips_it()
    {
        // The skip-not-abort branch for a root index.md that exists but
        // fails to read/parse (IndexGenerator.cs's "existing is null ->
        // continue"): must leave the file byte-for-byte untouched and omit
        // it from the returned list, rather than crash or silently
        // overwrite it frontmatter-free (which would just reproduce the
        // original bug under a different trigger).
        using var tmp = new TempDir();
        var malformed = "---\nokf_version: \"0.2\"\n# unterminated frontmatter block, no closing ---\n";
        tmp.Write("index.md", malformed);
        WriteDoc(tmp, "projects/project-x.md", "Project", "Project X", "Uses PostgreSQL.");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.DoesNotContain(Path.Combine(tmp.Path, "index.md"), written);
        Assert.Equal(malformed, File.ReadAllText(Path.Combine(tmp.Path, "index.md")));
    }

    [Fact]
    public void Regenerate_still_strips_stray_frontmatter_from_non_root_index()
    {
        // Frontmatter is only spec-sanctioned on the bundle-root index.md
        // (§12); everywhere else it's a §8 violation that BundleValidator
        // flags as an error. The root-preservation fix above must not make
        // a stray frontmatter block on a NON-root index.md sticky -- it
        // should keep self-healing on every regeneration, exactly as before
        // that fix.
        using var tmp = new TempDir();
        WriteDoc(tmp, "tables/a.md", "BigQuery Table", "A", "desc");
        tmp.Write(
            Path.Combine("tables", "index.md"),
            "---\n" +
            "stray: yes\n" +
            "---\n\n" +
            "# Old content\n");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var tablesIndex = File.ReadAllText(Path.Combine(tmp.Path, "tables", "index.md"));
        Assert.DoesNotContain("stray", tablesIndex);
        Assert.False(tablesIndex.StartsWith("---\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Regenerate_with_trailing_separator_writes_the_root_index_and_matches_the_separatorless_run()
    {
        // §8: bundleRoot with a trailing directory separator used to make
        // DirectoriesToIndex's `rootParent` (Path.GetDirectoryName(bundleRoot))
        // equal to bundleRoot itself (Path.GetFullPath alone does not trim a
        // trailing separator -- see ReparsePoints.CanonicalizeRoot's remarks),
        // so the ancestor walk from any md file's directory broke BEFORE ever
        // adding the bundle root to the set of directories to index, and the
        // root index.md was silently never written. Compare the two runs'
        // entire written trees byte for byte, not just "the root got written",
        // so any other divergence a bare GetFullPath swap could introduce
        // would also fail this test.
        using var plain = new TempDir();
        WriteDoc(plain, "datasets/ga4.md", "BigQuery Dataset", "GA4 Dataset", "GA4 obfuscated ecommerce sample.");
        WriteDoc(plain, "tables/users.md", "BigQuery Table", "users", "Per-user dimension.");
        var plainWritten = IndexGenerator.RegenerateIndexes(plain.Path);

        using var trailing = new TempDir();
        WriteDoc(trailing, "datasets/ga4.md", "BigQuery Dataset", "GA4 Dataset", "GA4 obfuscated ecommerce sample.");
        WriteDoc(trailing, "tables/users.md", "BigQuery Table", "users", "Per-user dimension.");
        var trailingRoot = trailing.Path + Path.DirectorySeparatorChar;
        var trailingWritten = IndexGenerator.RegenerateIndexes(trailingRoot);

        // The root index.md must actually be among the files written.
        Assert.Contains(Path.Combine(plain.Path, "index.md"), plainWritten);
        Assert.Contains(Path.Combine(trailing.Path, "index.md"), trailingWritten);

        // Same count and same relative set of written paths.
        Assert.Equal(plainWritten.Count, trailingWritten.Count);
        var plainRel = plainWritten.Select(p => Path.GetRelativePath(plain.Path, p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var trailingRel = trailingWritten.Select(p => Path.GetRelativePath(trailing.Path, p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.Equal(plainRel, trailingRel);

        // Byte-for-byte identical content for every written file.
        foreach (var rel in plainRel)
        {
            var plainContent = File.ReadAllText(Path.Combine(plain.Path, rel));
            var trailingContent = File.ReadAllText(Path.Combine(trailing.Path, rel));
            Assert.Equal(plainContent, trailingContent);
        }
    }

    [Fact]
    public void Regenerate_with_trailing_alt_separator_writes_the_root_index()
    {
        // The alternate separator ('/' on Windows) must be trimmed the same
        // way as the platform's primary separator -- Path.TrimEndingDirectorySeparator
        // (via ReparsePoints.CanonicalizeRoot) trims both.
        if (Path.DirectorySeparatorChar == Path.AltDirectorySeparatorChar)
        {
            return; // The spelling differs only on platforms such as Windows.
        }

        using var tmp = new TempDir();
        WriteDoc(tmp, "datasets/ga4.md", "BigQuery Dataset", "GA4 Dataset", "GA4 obfuscated ecommerce sample.");

        var trailingAltRoot = tmp.Path + Path.AltDirectorySeparatorChar;
        var written = IndexGenerator.RegenerateIndexes(trailingAltRoot);

        Assert.Contains(Path.Combine(tmp.Path, "index.md"), written);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "index.md")));
    }

    [Fact]
    public void Regenerate_skips_empty_directories()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "empty_dir"));
        var written = IndexGenerator.RegenerateIndexes(tmp.Path);
        Assert.Empty(written);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "empty_dir", "index.md")));
    }

    [Fact]
    public void Regenerate_single_child_reuses_description()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "datasets/only.md", "BigQuery Dataset", "Only Dataset", "The only dataset in this bundle.");

        var calls = 0;
        IndexGenerator.Synthesize counting = (_, children) =>
        {
            calls++;
            return $"stub: {children.Count} items";
        };
        IndexGenerator.RegenerateIndexesWith(tmp.Path, counting);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Contains("(datasets/index.md) - The only dataset in this bundle.", rootIndex);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void BuildIndexText_sorts_unicode_titles_with_full_unicode_case_folding()
    {
        // Reviewer's scenario: .NET's ToLowerInvariant leaves U+0130 (İ)
        // unchanged, so under the old StringComparer.Ordinal sort "İtem"
        // (starting with U+0130) sorted AFTER "j-item" (U+0130 > 'j' in
        // UTF-16 ordinal order). Full Unicode lowercasing maps U+0130 to "i̇"
        // (lowercase i + combining dot above), which sorts BEFORE "j-item".
        var entries = new List<IndexEntry>
        {
            new("Thing", "j-item", "j-item.md", string.Empty),
            new("Thing", "İtem", "item.md", string.Empty),
        };

        var text = IndexGenerator.BuildIndexText(entries);

        var iTemIndex = text.IndexOf("[İtem]", StringComparison.Ordinal);
        var jItemIndex = text.IndexOf("[j-item]", StringComparison.Ordinal);
        Assert.True(iTemIndex >= 0 && jItemIndex >= 0);
        Assert.True(iTemIndex < jItemIndex, "İtem must sort before j-item under full Unicode lowercasing.");
    }

    [Fact]
    public void BuildIndexText_preserves_ascii_sort_order()
    {
        // Golden safety net: for pure-ASCII titles, the Unicode-faithful
        // sort must agree with the old plain-ASCII-lowercase sort, so the
        // ASCII golden fixtures are unaffected by this change.
        var entries = new List<IndexEntry>
        {
            new("Thing", "Zebra", "zebra.md", string.Empty),
            new("Thing", "apple", "apple.md", string.Empty),
            new("Thing", "Banana", "banana.md", string.Empty),
        };

        var text = IndexGenerator.BuildIndexText(entries);

        var appleIndex = text.IndexOf("[apple]", StringComparison.Ordinal);
        var bananaIndex = text.IndexOf("[Banana]", StringComparison.Ordinal);
        var zebraIndex = text.IndexOf("[Zebra]", StringComparison.Ordinal);
        Assert.True(appleIndex < bananaIndex && bananaIndex < zebraIndex);
    }

    [Fact]
    public void Regenerate_does_not_list_a_dotfile_named_dot_md()
    {
        // Regression: same underlying bug as Bundle.CollectMarkdown -- a
        // file named EXACTLY ".md" is treated as having no extension (a
        // leading-dot name, not a ".md" concept file), so it must not be
        // listed as a markdown entry or recursed into as a concept.
        using var tmp = new TempDir();
        WriteDoc(tmp, "datasets/only.md", "BigQuery Dataset", "Only Dataset", "The only dataset in this bundle.");
        File.WriteAllText(Path.Combine(tmp.Path, "datasets", ".md"), "not a real concept file");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);
        Assert.NotEmpty(written);

        var datasetsIndex = File.ReadAllText(Path.Combine(tmp.Path, "datasets", "index.md"));
        Assert.Contains("[Only Dataset](only.md)", datasetsIndex);
        Assert.DoesNotContain("(.md)", datasetsIndex);
    }

    // ----------------------------------------------------------------
    // A2: symlink walk fidelity, mirroring BundleTests' equivalent pair.
    // The internal CollectMarkdown (used only to compute which directories
    // need an index.md at all) recurses using lstat-based directory
    // detection, so a symlinked directory is never descended into and never
    // contributes to DirectoriesToIndex. This test requires symlink-creation
    // privilege and skips itself (Skip.IfNot on TempDir.TryCreateDirectorySymlink's
    // bool return) when unavailable.
    // ----------------------------------------------------------------

    [SkippableFact]
    public void Symlinked_subdirectory_does_not_get_its_own_generated_index()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "real/a.md", "BigQuery Dataset", "A", "desc");
        Skip.IfNot(tmp.TryCreateDirectorySymlink("linked", "real"), "no symlink privilege on this machine");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        // "real" (which contains a markdown file) gets its own index.
        Assert.True(File.Exists(Path.Combine(tmp.Path, "real", "index.md")));

        // The symlinked "linked" is neither descended into nor listed as a
        // subdirectory in the parent index -- matching the lstat-based
        // CollectMarkdown, which skips it entirely. We assert on the parent
        // index's CONTENT rather than File.Exists("linked/index.md"), which
        // would be meaningless: "linked" resolves to "real", so that path IS
        // "real/index.md" and always exists on any symlink-resolving filesystem.
        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Contains("real/index.md", rootIndex);
        Assert.DoesNotContain("linked", rootIndex);
    }

    // ----------------------------------------------------------------
    // A3: late reparse re-check (TOCTOU consistency fix). DirectoriesToIndex's
    // early skip (in CollectMarkdown) only proves a directory was real AT
    // COLLECTION TIME -- it does not protect against the directory being
    // replaced by a symlink/junction any time between collection and the
    // moment RegenerateIndexesWith actually writes that directory's
    // index.md. This test uses the internal BeforeLateReparseCheckForTest
    // hook to deterministically substitute "real" (which legitimately
    // passed the early skip, since it was a genuine directory containing
    // a.md when DirectoriesToIndex ran) with a junction to an external
    // directory, landing exactly in the narrow window between collection
    // and write -- a substitution the early skip could never have caught.
    // It then asserts the write did NOT follow the junction out of the
    // bundle: no index.md appears in the external target directory.
    // Requires junction/symlink-creation privilege; probes for it up front
    // (without mutating anything the real assertion depends on) and skips
    // cleanly if unavailable, per the other reparse-point tests' pattern.
    // ----------------------------------------------------------------

    [SkippableFact]
    public void Index_write_is_not_written_through_a_directory_substituted_after_collection()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "real/a.md", "BigQuery Dataset", "A", "desc");
        using var external = new TempDir();

        Skip.IfNot(tmp.TryCreateJunctionToExternalDir("privilege-probe", external.Path), "no junction/symlink privilege on this machine");

        Directory.Delete(Path.Combine(tmp.Path, "privilege-probe"));

        var realDir = Path.Combine(tmp.Path, "real");
        IndexGenerator.BeforeLateReparseCheckForTest = directory =>
        {
            if (!string.Equals(directory, realDir, StringComparison.Ordinal))
            {
                return; // not the directory this test cares about -- leave it alone.
            }

            // "real" legitimately passed DirectoriesToIndex's early skip: it
            // was a genuine directory containing a.md when collection ran.
            // Swap it out for a junction to an external directory right
            // before the late re-check runs, simulating a concurrent local
            // substitution landing in that narrow window.
            Directory.Delete(realDir, recursive: true);
            Assert.True(tmp.TryCreateJunctionToExternalDir("real", external.Path));
        };

        try
        {
            var written = IndexGenerator.RegenerateIndexes(tmp.Path);

            Assert.DoesNotContain(written, p => string.Equals(p, Path.Combine(realDir, "index.md"), StringComparison.Ordinal));
        }
        finally
        {
            IndexGenerator.BeforeLateReparseCheckForTest = null;
        }

        // The write must not have followed the junction: no index.md should
        // have landed in the external directory the junction points at.
        Assert.False(File.Exists(Path.Combine(external.Path, "index.md")));
    }

    [SkippableFact]
    public void Index_write_is_skipped_for_a_directory_swapped_for_a_junction_whose_link_status_cannot_be_inspected()
    {
        // Task H1: same substitution window as the test above, but the junction
        // that replaces "x/y" cannot be inspected by the current user (deny
        // ReadAttributes on it, deny listing on "x"), while the write still
        // traverses it. The lenient IsReparsePoint answered "not a link" and
        // x/y's index.md landed in `external`. The late guard must fail closed.
        //
        // The deny-listing ACE on "x" is lifted again in the hook for "x/zz",
        // which sorts after "x/y" at the same depth: "x" itself is indexed
        // last, and a directory it cannot list would abort the run for a
        // reason that has nothing to do with the guard under test.
        //
        // The skip decision comes FIRST, before anything the hook does: off
        // Windows (or when the deny setup does not take), the hook would
        // otherwise delete "x/y" and leave RegenerateIndexes writing into a
        // directory that no longer exists -- a crash, not a skip.
        Skip.IfNot(OperatingSystem.IsWindows(), "needs Windows (a junction plus deny ACEs)");
        using var tmp = new TempDir();
        WriteDoc(tmp, "x/y/a.md", "BigQuery Dataset", "A", "desc");
        WriteDoc(tmp, "x/zz/b.md", "BigQuery Dataset", "B", "desc");
        using var external = new TempDir();

        var swapped = Path.Combine(tmp.Path, "x", "y");
        var later = Path.Combine(tmp.Path, "x", "zz");
        UninspectableJunction? junction = null;
        IndexGenerator.BeforeLateReparseCheckForTest = directory =>
        {
            if (string.Equals(directory, swapped, StringComparison.Ordinal))
            {
                Directory.Delete(swapped, recursive: true);
                junction = tmp.TryCreateUninspectableJunction(Path.Combine("x", "y"), external.Path);
                if (junction is null)
                {
                    // Setup failed: put a plain directory back so the run
                    // completes, and let the skip below report it.
                    Directory.CreateDirectory(swapped);
                }
            }
            else if (string.Equals(directory, later, StringComparison.Ordinal))
            {
                junction?.Lift();
            }
        };

        try
        {
            var written = IndexGenerator.RegenerateIndexes(tmp.Path);

            Skip.If(junction is null, "the junction's deny ACEs could not be set up on this machine");
            Assert.DoesNotContain(Path.Combine(swapped, "index.md"), written);
            Assert.Contains(Path.Combine(later, "index.md"), written);
            Assert.False(File.Exists(Path.Combine(external.Path, "index.md")));
        }
        finally
        {
            IndexGenerator.BeforeLateReparseCheckForTest = null;
            junction?.Dispose();
        }
    }

    [SkippableFact]
    public void Index_write_is_skipped_for_an_index_file_swapped_for_a_junction_whose_link_status_cannot_be_inspected()
    {
        // H1 fix round (M1): right before "d"'s late checks, the seam plants a
        // junction named "d/index.md" whose attributes cannot be read ("d"
        // denies listing; "d" itself stays readable, so the ancestor check
        // passes). Only the check on the index.md FILE node can skip it. (Not
        // an escape: without that check the OS refuses to write a file over a
        // directory, and the run throws.) Skipped before anything runs off
        // Windows.
        Skip.IfNot(OperatingSystem.IsWindows(), "needs Windows (a junction plus deny ACEs)");
        using var tmp = new TempDir();
        WriteDoc(tmp, "d/a.md", "BigQuery Dataset", "A", "desc");
        using var external = new TempDir();

        var dir = Path.Combine(tmp.Path, "d");
        UninspectableJunction? junction = null;
        IndexGenerator.BeforeLateReparseCheckForTest = directory =>
        {
            if (string.Equals(directory, dir, StringComparison.Ordinal))
            {
                junction = tmp.TryCreateUninspectableJunction(Path.Combine("d", "index.md"), external.Path);
            }
        };

        try
        {
            var written = IndexGenerator.RegenerateIndexes(tmp.Path);

            Skip.If(junction is null, "the junction's deny ACEs could not be set up on this machine");
            Assert.DoesNotContain(Path.Combine(dir, "index.md"), written);
            Assert.Contains(Path.Combine(tmp.Path, "index.md"), written);
            Assert.Empty(Directory.EnumerateFileSystemEntries(external.Path));
        }
        finally
        {
            IndexGenerator.BeforeLateReparseCheckForTest = null;
            junction?.Dispose();
        }
    }

    // ----------------------------------------------------------------
    // F2 [Security]: the late guard re-checked HasReparsePointAncestor
    // (ancestors of the directory about to be indexed) but never the
    // index.md file node itself -- asymmetric with WriteConcept/AppendLog,
    // which both check ReparsePoints.IsReparsePoint on the target FILE node
    // in addition to its ancestor chain. A pre-planted "bundle/tables/index.md"
    // symlink pointing at an external file would otherwise sail through the
    // ancestor check (index.md's only ancestor, "tables", is a genuine
    // directory) and get silently overwritten via File.WriteAllText
    // following the link. This test pre-plants such a symlink BEFORE calling
    // RegenerateIndexes (not via the BeforeLateReparseCheckForTest race hook
    // used by A3 -- this is a plain pre-existing-file scenario, not a race)
    // and asserts the write through it is skipped (consistent with the
    // existing skip-not-abort behavior) while the bundle root's own
    // unrelated index.md is still written normally. Requires symlink-
    // creation privilege; skips cleanly if unavailable.
    // ----------------------------------------------------------------

    [SkippableFact]
    public void Index_write_is_skipped_when_the_target_index_md_is_itself_a_planted_symlink()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "tables/a.md", "BigQuery Table", "A", "desc");
        using var external = new TempDir();
        var externalFile = external.Write("external.md", "external content, must not be overwritten\n");

        Skip.IfNot(tmp.TryCreateFileSymlinkToExternalFile(Path.Combine("tables", "index.md"), externalFile), "no symlink-creation privilege on this machine");

        var before = File.ReadAllText(externalFile);

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        var tablesIndexPath = Path.Combine(tmp.Path, "tables", "index.md");
        Assert.DoesNotContain(written, p => string.Equals(p, tablesIndexPath, StringComparison.Ordinal));

        // The external file must be untouched -- proof the write was
        // skipped, not merely that "tables/index.md" is absent from the
        // returned list while the write still silently landed elsewhere.
        Assert.Equal(before, File.ReadAllText(externalFile));

        // The bundle root's own, unrelated index.md must still be written
        // normally -- the symlinked child must not suppress regeneration for
        // the rest of the bundle.
        Assert.True(File.Exists(Path.Combine(tmp.Path, "index.md")));
    }

    // ----------------------------------------------------------------
    // A4: symlinked-root regression guard. HasReparsePointOrUninspectableAncestor's late
    // re-check must NEVER inspect bundleRoot itself -- only directories
    // strictly between the write target and bundleRoot. A bundle root that
    // is itself a symlink/junction/mount is a legitimate, common setup
    // (symlinked project directories, container/WSL bind mounts, macOS's
    // /var), and DirectoriesToIndex's early traversal already indexes such
    // a root unconditionally -- it never checks its own starting root for
    // being a reparse point. An earlier revision of the late check
    // inspected bundleRoot too, which meant EVERY directory in such a
    // bundle has bundleRoot on its ancestor chain, so EVERY index write was
    // silently skipped -- `okf index <symlinked-bundle>` wrote nothing at
    // all. This test points RegenerateIndexes directly AT a junction (the
    // bundle root itself is the reparse point, not a subdirectory of it)
    // and asserts the index is still written normally.
    // Requires junction/symlink-creation privilege; probes for it up front
    // and skips cleanly if unavailable, per the other reparse-point tests'
    // pattern.
    // ----------------------------------------------------------------

    [SkippableFact]
    public void Symlinked_bundle_root_still_gets_its_index_written()
    {
        using var content = new TempDir();
        WriteDoc(content, "a.md", "BigQuery Dataset", "A", "desc");

        using var parent = new TempDir();
        Skip.IfNot(parent.TryCreateJunctionToExternalDir("bundle-root-link", content.Path), "no junction/symlink privilege on this machine");

        var bundleRoot = Path.Combine(parent.Path, "bundle-root-link");

        var written = IndexGenerator.RegenerateIndexes(bundleRoot);

        Assert.NotEmpty(written);
        Assert.True(File.Exists(Path.Combine(bundleRoot, "index.md")));
        // Same physical file, reached through the real (non-linked) path --
        // proof the write actually landed, not just that the junction makes
        // File.Exists resolve optimistically.
        Assert.True(File.Exists(Path.Combine(content.Path, "index.md")));
    }

    /// <summary>
    /// §8: an index file has no frontmatter. The existing tests cover a root
    /// index whose PRE-EXISTING frontmatter is dropped or preserved; this is
    /// the case where no index existed at all, so nothing could be preserved
    /// and the generated root must start straight at its first section.
    /// </summary>
    [Fact]
    public void Regenerate_writes_no_frontmatter_when_no_root_index_pre_existed()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "notes/a.md", "Note", "A", "First.");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.StartsWith("# ", rootIndex, StringComparison.Ordinal);
        Assert.DoesNotContain("---", rootIndex, StringComparison.Ordinal);
    }

    /// <summary>
    /// OKF v0.3 §3.1: log.md is reserved, whatever frontmatter it contains.
    /// </summary>
    [Fact]
    public void Regenerate_does_not_list_a_reserved_log()
    {
        using var tmp = new TempDir();
        tmp.Write("log.md", "# Log\n\n## 2026-05-27\n* **Added**: something.\n");
        WriteDoc(tmp, "a.md", "Note", "A", "First.");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Equal("# Note\n\n* [A](a.md) - First.\n", rootIndex);
    }

    /// <summary>OKF v0.3 §3.1–§3.2: only non-reserved documents with a non-empty type are listed.</summary>
    [Theory]
    [InlineData("title: No type")]
    [InlineData("type: null")]
    [InlineData("type: ''")]
    [InlineData("type: []")]
    [InlineData("type: {}")]
    public void An_index_lists_neither_non_concepts_nor_log(string frontmatter)
    {
        using var tmp = new TempDir();
        foreach (var prefix in new[] { "", "notes/" })
        {
            WriteDoc(tmp, prefix + "a.md", "Note", "A", "First.");
            tmp.Write(prefix + "README.md", "# Instructions\n");
            tmp.Write(prefix + "AGENTS.md", $"---\n{frontmatter}\n---\n\nInstructions.\n");
            WriteDoc(tmp, prefix + "log.md", "Note", "Reserved", "Not a concept.");
        }

        for (var pass = 0; pass < 2; pass++)
        {
            var written = IndexGenerator.RegenerateIndexes(tmp.Path);

            Assert.Equal(2, written.Count);
            Assert.Equal("# Note\n\n* [A](a.md) - First.\n",
                File.ReadAllText(Path.Combine(tmp.Path, "notes", "index.md")));
            Assert.Equal("# Note\n\n* [A](a.md) - First.\n\n# Subdirectories\n\n* [notes](notes/index.md) - First.\n",
                File.ReadAllText(Path.Combine(tmp.Path, "index.md")));
        }
    }

    /// <summary>Design §4.5: a directory whose .md files are all non-concepts is not a dead link.</summary>
    [Theory]
    [InlineData("README.md", "# Instructions\n")]
    [InlineData("log.md", "# Log\n")]
    public void A_directory_without_a_concept_is_not_listed(string name, string content)
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "a.md", "Note", "A", "First.");
        tmp.Write("unused/" + name, content);
        tmp.Write("unused/deeper/" + name, content);

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal(Path.Combine(tmp.Path, "index.md"), Assert.Single(written));
        Assert.Equal("# Note\n\n* [A](a.md) - First.\n", File.ReadAllText(written[0]));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "unused", "index.md")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "unused", "deeper", "index.md")));
    }

    /// <summary>
    /// Design §4.5: a directory holding no .md file at all stays listed (decision D2 of the
    /// provider seam design), without a description and without an index of its own.
    /// </summary>
    [Fact]
    public void A_directory_holding_no_markdown_at_all_is_still_listed()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "a.md", "Note", "A", "First.");
        tmp.Write("assets/image.svg", "<svg />");
        tmp.Write("assets/deeper/image.svg", "<svg />");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal(Path.Combine(tmp.Path, "index.md"), Assert.Single(written));
        Assert.Equal("# Note\n\n* [A](a.md) - First.\n\n# Subdirectories\n\n* [assets](assets/index.md)\n",
            File.ReadAllText(written[0]));
    }

    /// <summary>Design §4.5: a non-concept anywhere below, with no concept, drops the directory.</summary>
    [Fact]
    public void Assets_beside_a_non_concept_do_not_keep_a_directory_listed()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "a.md", "Note", "A", "First.");
        tmp.Write("assets/image.svg", "<svg />");
        tmp.Write("assets/deeper/README.md", "# Instructions\n");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal("# Note\n\n* [A](a.md) - First.\n", File.ReadAllText(Assert.Single(written)));
    }

    /// <summary>Design §4.5: an existing child index is a valid directory link without concepts.</summary>
    [Fact]
    public void A_directory_with_its_own_index_is_still_listed()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "a.md", "Note", "A", "First.");
        tmp.Write("manual/index.md", "# Manual listing\n");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal(Path.Combine(tmp.Path, "index.md"), Assert.Single(written));
        Assert.Equal("# Note\n\n* [A](a.md) - First.\n\n# Subdirectories\n\n* [manual](manual/index.md)\n",
            File.ReadAllText(written[0]));
    }

    /// <summary>Design §4.5: every ancestor of a concept gets an index and is listed.</summary>
    [Fact]
    public void A_directory_whose_only_concept_is_deeper_is_listed()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "notes/deeper/a.md", "Note", "A", "First.");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal(new[]
        {
            Path.Combine(tmp.Path, "notes", "deeper", "index.md"),
            Path.Combine(tmp.Path, "notes", "index.md"),
            Path.Combine(tmp.Path, "index.md"),
        }, written);
        Assert.Equal("# Note\n\n* [A](a.md) - First.\n", File.ReadAllText(written[0]));
        Assert.Equal("# Subdirectories\n\n* [deeper](deeper/index.md) - First.\n", File.ReadAllText(written[1]));
        Assert.Equal("# Subdirectories\n\n* [notes](notes/index.md) - First.\n", File.ReadAllText(written[2]));
    }

    /// <summary>Design §4.5: an index without any descendant concept keeps its exact bytes.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("manual/")]
    public void An_existing_index_in_a_directory_without_a_concept_is_left_untouched(string prefix)
    {
        using var tmp = new TempDir();
        if (prefix.Length > 0)
        {
            WriteDoc(tmp, "a.md", "Note", "A", "First.");
        }

        var index = tmp.Write(prefix + "index.md", "# Hand-written\r\n\r\n<!-- keep -->\r\n");
        tmp.Write(prefix + "README.md", "# Instructions\n");
        tmp.Write(prefix + "assets/image.svg", "<svg />");
        var childIndex = tmp.Write(prefix + "child/index.md", "# Another manual listing\r\n");
        var before = File.ReadAllBytes(index);
        var childBefore = File.ReadAllBytes(childIndex);

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.DoesNotContain(index, written);
        Assert.DoesNotContain(childIndex, written);
        Assert.Equal(before, File.ReadAllBytes(index));
        Assert.Equal(childBefore, File.ReadAllBytes(childIndex));
    }

    /// <summary>An entry without a description ends at the link -- no dangling ` - `.</summary>
    [Fact]
    public void Regenerate_omits_the_description_suffix_when_there_is_none()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\ntitle: Bare\n---\n\nbody\n");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Contains("* [Bare](a.md)\n", rootIndex, StringComparison.Ordinal);
        Assert.DoesNotContain("* [Bare](a.md) - ", rootIndex, StringComparison.Ordinal);
    }

    /// <summary>
    /// The generated index.md must not list itself on the NEXT regeneration.
    /// A single pass on a bundle without indexes never exercises this branch
    /// (there is no index.md to skip yet), which is why the snapshot never did.
    /// </summary>
    [Fact]
    public void Regenerate_does_not_list_index_md_as_an_entry_on_a_second_pass()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "tables/a.md", "Table", "A", "First.");

        IndexGenerator.RegenerateIndexes(tmp.Path);
        IndexGenerator.RegenerateIndexes(tmp.Path);

        var tablesIndex = File.ReadAllText(Path.Combine(tmp.Path, "tables", "index.md"));
        Assert.DoesNotContain("(index.md)", tablesIndex, StringComparison.Ordinal);
        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.DoesNotContain("[index](index.md)", rootIndex, StringComparison.Ordinal);
        Assert.Contains("(tables/index.md)", rootIndex, StringComparison.Ordinal); // the subdirectory link is not the self-listing
    }

    /// <summary>
    /// The default synthesizer's text for a subdirectory: `Contains N: titles`.
    /// Executed by every RegenerateIndexes call in this file, but its exact
    /// wording was pinned only by the index snapshot until now.
    /// </summary>
    [Fact]
    public void Default_synthesizer_lists_child_titles_in_order()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "tables/customers.md", "Table", "Customers", "c");
        WriteDoc(tmp, "tables/orders.md", "Table", "Orders", "o");
        WriteDoc(tmp, "tables/users.md", "Table", "Users", "u");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var rootIndex = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Contains("* [tables](tables/index.md) - Contains 3: Customers, Orders, Users.\n", rootIndex, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("./references/index.md#browse")]
    [InlineData("/references/")]
    [InlineData("ref%65rences?view=list")]
    public void Regenerate_keeps_the_parent_description_and_is_byte_idempotent(string target)
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "a.md", "Note", "A", "From frontmatter.");
        WriteDoc(tmp, "references/first.md", "Note", "First", "First reference.");
        WriteDoc(tmp, "references/second.md", "Note", "Second", "Second reference.");
        var index = tmp.Write("index.md", "# Browse\n\n" +
            "* [A](a.md) - Old concept description.\n" +
            $"* [Reference material]({target}) - **Hand-written**   [guide](a.md)\n" +
            "  with `examples`.\n");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal("# Note\n\n* [A](a.md) - From frontmatter.\n\n" +
            "# Subdirectories\n\n* [references](references/index.md) - **Hand-written** [guide](a.md) with `examples`.\n",
            File.ReadAllText(index));
        var firstPass = File.ReadAllBytes(index);

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal(firstPass, File.ReadAllBytes(index));
    }

    [Fact]
    public void Regenerate_refreshes_an_inherited_single_child_description()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "s/x.md", "Note", "X", "old child description");
        var index = Path.Combine(tmp.Path, "index.md");
        IndexGenerator.RegenerateIndexes(tmp.Path);
        Assert.Contains("(s/index.md) - old child description\n", File.ReadAllText(index), StringComparison.Ordinal);

        WriteDoc(tmp, "s/x.md", "Note", "X", "NEW child description");
        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Contains("(s/index.md) - NEW child description\n", File.ReadAllText(index), StringComparison.Ordinal);
    }

    [Fact]
    public void Regenerate_refreshes_custom_synthesis_after_adding_a_concept()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "notes/a.md", "Note", "A", "First.");
        WriteDoc(tmp, "notes/b.md", "Note", "B", "Second.");
        var index = Path.Combine(tmp.Path, "index.md");
        static string Synthesize(string _, IReadOnlyList<(string Title, string Description)> children) =>
            $"Holds {children.Count} notes";
        IndexGenerator.RegenerateIndexesWith(tmp.Path, Synthesize);
        Assert.Contains("(notes/index.md) - Holds 2 notes\n", File.ReadAllText(index), StringComparison.Ordinal);

        WriteDoc(tmp, "notes/c.md", "Note", "C", "Third.");
        IndexGenerator.RegenerateIndexesWith(tmp.Path, Synthesize);

        Assert.Contains("(notes/index.md) - Holds 3 notes\n", File.ReadAllText(index), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("- Contains carefully curated teaching material.", "Contains carefully curated teaching material.")]
    [InlineData("-- double dash", "double dash")]
    [InlineData("--literal flag", "literal flag")]
    [InlineData("- First \\\n  Second", "First Second")]
    [InlineData("- First  \n  Second\\", "First Second\\")]
    public void Regenerate_keeps_and_folds_hand_written_subdirectory_descriptions(string stored, string expected)
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "d/a.md", "Note", "A", "First.");
        WriteDoc(tmp, "d/b.md", "Note", "B", "Second.");
        var index = tmp.Write("index.md", $"* [d](d/index.md) {stored}\n");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Contains($"(d/index.md) - {expected}\n", File.ReadAllText(index), StringComparison.Ordinal);
    }

    [Fact]
    public void Regenerate_synthesizes_ancestor_descriptions_from_the_carried_over_entry()
    {
        using var tmp = new TempDir();
        const string handWritten = "Hand-written guide to field notes.";
        WriteDoc(tmp, "collections/topics/notes/a.md", "Note", "A", "First.");
        WriteDoc(tmp, "collections/topics/notes/b.md", "Note", "B", "Second.");
        WriteDoc(tmp, "collections/topics/overview.md", "Note", "Overview", "Topic overview.");
        var topicsIndex = tmp.Write("collections/topics/index.md", "# Subdirectories\n\n* [Notes](./notes/) - Hand-written  guide to\n  field notes.\n");
        var collectionsIndex = Path.Combine(tmp.Path, "collections", "index.md");
        var rootIndex = Path.Combine(tmp.Path, "index.md");
        var synthesisInputs = new List<string>();
        string Synthesize(string directory, IReadOnlyList<(string Title, string Description)> children)
        {
            if (directory != Path.Combine("collections", "topics"))
            {
                return IndexGenerator.DefaultSynthesize(directory, children);
            }

            var notes = Assert.Single(children, child => child.Title == "notes");
            synthesisInputs.Add(notes.Description);
            return $"Topic collection. {notes.Description}";
        }

        var written = IndexGenerator.RegenerateIndexesWith(tmp.Path, Synthesize);

        Assert.Contains($"(notes/index.md) - {handWritten}\n", File.ReadAllText(topicsIndex), StringComparison.Ordinal);
        Assert.Equal(handWritten, Assert.Single(synthesisInputs));
        Assert.Contains($"(topics/index.md) - Topic collection. {handWritten}\n", File.ReadAllText(collectionsIndex), StringComparison.Ordinal);
        Assert.Contains($"(collections/index.md) - Topic collection. {handWritten}\n", File.ReadAllText(rootIndex), StringComparison.Ordinal);
        var firstPass = written.ToDictionary(path => path, File.ReadAllBytes);

        var rewritten = IndexGenerator.RegenerateIndexesWith(tmp.Path, Synthesize);

        Assert.Equal(new[] { handWritten, handWritten }, synthesisInputs);
        Assert.Equal(written, rewritten);
        Assert.All(firstPass, index => Assert.Equal(index.Value, File.ReadAllBytes(index.Key)));
    }

    [Fact]
    public void Regenerate_keeps_the_ancestors_own_description_over_a_lifted_description()
    {
        using var tmp = new TempDir();
        const string rootDescription = "Root's own hand-written words about A.";
        const string childDescription = "A's hand-written words about B.";
        var rootIndex = tmp.Write("index.md", $"* [A](a/index.md) - {rootDescription}\n");
        var parentIndex = tmp.Write("a/index.md", $"* [B](b/index.md) - {childDescription}\n");
        WriteDoc(tmp, "a/b/x.md", "Note", "X", "First.");
        WriteDoc(tmp, "a/b/y.md", "Note", "Y", "Second.");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal($"# Subdirectories\n\n* [a](a/index.md) - {rootDescription}\n", File.ReadAllText(rootIndex));
        Assert.Equal($"# Subdirectories\n\n* [b](b/index.md) - {childDescription}\n", File.ReadAllText(parentIndex));
        var firstPass = written.ToDictionary(path => path, File.ReadAllBytes);

        Assert.Equal(written, IndexGenerator.RegenerateIndexes(tmp.Path));
        Assert.All(firstPass, index => Assert.Equal(index.Value, File.ReadAllBytes(index.Key)));
    }

    [Fact]
    public void Regenerate_lifts_a_carried_over_description_when_the_ancestor_has_none()
    {
        using var tmp = new TempDir();
        const string childDescription = "A's hand-written words about B.";
        var rootIndex = Path.Combine(tmp.Path, "index.md");
        tmp.Write("a/index.md", $"* [B](b/index.md) - {childDescription}\n");
        WriteDoc(tmp, "a/b/x.md", "Note", "X", "First.");
        WriteDoc(tmp, "a/b/y.md", "Note", "Y", "Second.");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal($"# Subdirectories\n\n* [a](a/index.md) - {childDescription}\n", File.ReadAllText(rootIndex));
        var firstPass = written.ToDictionary(path => path, File.ReadAllBytes);

        Assert.Equal(written, IndexGenerator.RegenerateIndexes(tmp.Path));
        Assert.All(firstPass, index => Assert.Equal(index.Value, File.ReadAllBytes(index.Key)));
    }

    [Fact]
    public void Regenerate_refreshes_the_contains_description_after_adding_a_concept()
    {
        using var tmp = new TempDir();
        WriteDoc(tmp, "notes/a.md", "Note", "A", "First.");
        WriteDoc(tmp, "notes/b.md", "Note", "B", "Second.");
        var index = Path.Combine(tmp.Path, "index.md");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Contains("(notes/index.md) - Contains 2: A, B.\n", File.ReadAllText(index), StringComparison.Ordinal);
        WriteDoc(tmp, "notes/c.md", "Note", "C", "Third.");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Contains("(notes/index.md) - Contains 3: A, B, C.\n", File.ReadAllText(index), StringComparison.Ordinal);
    }

    [Fact]
    public void Regenerate_keeps_ga4_subdirectory_descriptions_at_both_levels()
    {
        using var tmp = new TempDir();
        var source = Path.Combine(TestPaths.RepoRoot(), "bundles", "ga4");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(tmp.Path, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        IndexGenerator.RegenerateIndexes(tmp.Path);

        foreach (var relative in new[] { "index.md", "references/index.md" })
        {
            var expected = File.ReadLines(Path.Combine(source, relative))
                .Where(line => line.StartsWith("* [", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(expected);
            var actual = File.ReadAllLines(Path.Combine(tmp.Path, relative));
            Assert.All(expected, entry => Assert.Contains(entry, actual));
        }
    }
}
