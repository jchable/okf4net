// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// Direct tests for the promoted core write primitive
/// <see cref="BundleConceptWriter"/>. The exhaustive tool-surface parity is
/// still carried by the existing OkfWriteToolsTests / OkfBundleToolsTests /
/// OkfContextProviderMemoryTests suites (which now run over the same primitive
/// via OkfBundleTools); these assert the primitive directly.
/// </summary>
public class BundleConceptWriterTests
{
    private const string ValidFrontmatter =
        "type: BigQuery Table\n"
        + "title: Refunds\n"
        + "description: One row per refund.\n"
        + "timestamp: 2026-07-22T00:00:00Z\n";

    [Fact]
    public void WriteConcept_creates_a_validated_file()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);

        var result = writer.WriteConcept("tables/refunds", ValidFrontmatter, "# Refunds\n\nBody.\n");

        Assert.Contains("Written", result);
        var path = Path.Combine(tmp.Path, "tables", "refunds.md");
        Assert.True(File.Exists(path));
        OkfDocument.Parse(File.ReadAllText(path)).Validate();
    }

    [Fact]
    public void WriteConcept_missing_required_frontmatter_writes_nothing()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);

        var result = writer.WriteConcept("tables/refunds", "type: X\n", "# body\n");

        Assert.StartsWith("Error:", result);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "refunds.md")));
    }

    /// <summary>
    /// A first write into a bundle whose root does not exist yet creates the root, as the
    /// writer's <c>Directory.CreateDirectory</c> of the target's parent did before the provider
    /// seam (nested and top-level concept alike), and the bytes are those of a write over a
    /// root that was created beforehand.
    /// </summary>
    [Theory]
    [InlineData("tables/refunds")]
    [InlineData("refunds")]
    public void WriteConcept_over_an_absent_bundle_root_creates_the_root_and_writes_the_same_bytes(string id)
    {
        using var tmp = new TempDir();
        var absentRoot = Path.Combine(tmp.Path, "new", "bundle");
        var existingRoot = Path.Combine(tmp.Path, "old");
        Directory.CreateDirectory(existingRoot);
        Assert.False(Directory.Exists(absentRoot));

        var result = new BundleConceptWriter(absentRoot).WriteConcept(id, ValidFrontmatter, "# Refunds\n\nBody.\n");
        var reference = new BundleConceptWriter(existingRoot).WriteConcept(id, ValidFrontmatter, "# Refunds\n\nBody.\n");

        Assert.StartsWith("Written", result);
        Assert.Equal(reference, result);
        Assert.True(Directory.Exists(absentRoot));
        var relative = id.Replace('/', Path.DirectorySeparatorChar) + ".md";
        Assert.Equal(File.ReadAllBytes(Path.Combine(existingRoot, relative)), File.ReadAllBytes(Path.Combine(absentRoot, relative)));
        Assert.Equal(Directory.GetFiles(existingRoot, "*", SearchOption.AllDirectories).Length, Directory.GetFiles(absentRoot, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void AppendToConceptAtomic_creates_then_appends()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);

        var r1 = writer.AppendToConceptAtomic("memory/2026-07-24", ValidFrontmatter, cur => cur is null ? "first\n" : cur + "second\n");
        var r2 = writer.AppendToConceptAtomic("memory/2026-07-24", ValidFrontmatter, cur => cur is null ? "first\n" : cur.TrimEnd('\n') + "\n\nsecond\n");

        Assert.StartsWith("Written", r1);
        Assert.StartsWith("Written", r2);
        var body = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "memory", "2026-07-24.md"))).Body;
        Assert.Contains("first", body, StringComparison.Ordinal);
        Assert.Contains("second", body, StringComparison.Ordinal);
    }

    [Fact]
    public void OnWriteCommitted_fires_after_a_successful_write()
    {
        using var tmp = new TempDir();
        var fired = 0;
        var writer = new BundleConceptWriter(tmp.Path, onWriteCommitted: () => fired++);

        writer.WriteConcept("a/b", ValidFrontmatter, "# body\n");

        Assert.Equal(1, fired);
    }

    [Fact]
    public void Two_writers_over_the_same_root_share_one_lock_and_never_lose_an_append()
    {
        using var tmp = new TempDir();
        var writerA = new BundleConceptWriter(tmp.Path);
        var writerB = new BundleConceptWriter(tmp.Path + Path.DirectorySeparatorChar); // different spelling, same canonical root
        const int iterations = 16;
        var results = new string[iterations];

        Parallel.For(0, iterations, i =>
        {
            var w = i % 2 == 0 ? writerA : writerB;
            results[i] = w.AppendToConceptAtomic(
                "memory/day",
                ValidFrontmatter,
                cur => (cur is null ? string.Empty : cur.TrimEnd('\n') + "\n") + $"line {i}\n");
        });

        // Surface the actual per-call failure -- rather than the bare "line N
        // missing" the body check below would give -- if the shared lock
        // ever let a concurrent call observe a transient I/O error:
        // RunTool (BundleConceptWriter's single "never throw" boundary)
        // converts any such exception into this string instead of throwing.
        for (var i = 0; i < iterations; i++)
        {
            Assert.False(results[i].StartsWith("Error:", StringComparison.Ordinal), $"iteration {i} failed: {results[i]}");
        }

        var body = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "memory", "day.md"))).Body;
        for (var i = 0; i < iterations; i++)
        {
            Assert.Contains($"line {i}", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void WriteConcept_Frontmatter_overload_creates_a_validated_file()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        var frontmatter = new Frontmatter();
        frontmatter.Set("type", new YamlString("BigQuery Table"));
        frontmatter.Set("title", new YamlString("Refunds"));
        frontmatter.Set("description", new YamlString("One row per refund."));

        var result = writer.WriteConcept("tables/refunds", frontmatter, "# Refunds\n\nBody.\n");

        Assert.Contains("Written", result);
        var path = Path.Combine(tmp.Path, "tables", "refunds.md");
        Assert.True(File.Exists(path));
        OkfDocument.Parse(File.ReadAllText(path)).Validate();
    }

    [Fact]
    public void WriteConcept_Frontmatter_overload_missing_required_frontmatter_writes_nothing()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        var frontmatter = new Frontmatter();
        frontmatter.Set("type", new YamlString("X"));

        var result = writer.WriteConcept("tables/refunds", frontmatter, "# body\n");

        Assert.StartsWith("Error:", result);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "tables", "refunds.md")));
    }

    [Fact]
    public void WriteConcept_Frontmatter_overload_rejects_reserved_concept_id()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        var frontmatter = new Frontmatter();
        frontmatter.Set("type", new YamlString("X"));

        var result = writer.WriteConcept("index", frontmatter, "# body\n");

        Assert.StartsWith("Error:", result);
    }

    [Fact]
    public void WriteConcept_Frontmatter_overload_updates_an_existing_concept()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        var frontmatter = new Frontmatter();
        frontmatter.Set("type", new YamlString("BigQuery Table"));
        frontmatter.Set("title", new YamlString("Refunds"));
        frontmatter.Set("description", new YamlString("One row per refund."));

        writer.WriteConcept("tables/refunds", frontmatter, "# v1\n");
        var second = writer.WriteConcept("tables/refunds", frontmatter, "# v2\n");

        Assert.Contains("updated", second);
        var body = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "tables", "refunds.md"))).Body;
        Assert.Contains("v2", body, StringComparison.Ordinal);
    }

    // v0.3 §11.2 rule 1: empty generated values are absent; even an empty mapping is present.
    [Theory]
    [InlineData(null, true)]
    [InlineData("\"\"", true)]
    [InlineData("~", true)]
    [InlineData("[]", true)]
    [InlineData("{}", false)]
    [InlineData("{by: 'human:ada', at: '2026-01-01'}", false)]
    public void Auto_stamp_generated_uses_the_shared_absence_rule(string? value, bool absent)
    {
        foreach (var useFrontmatter in new[] { false, true })
        {
            foreach (var autoStamp in new[] { false, true })
            {
                using var tmp = new TempDir();
                var writer = new BundleConceptWriter(tmp.Path)
                {
                    AutoStampGenerated = autoStamp,
                    UtcNow = () => new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc),
                };
                var yaml = ValidFrontmatter + (value is null ? "" : $"generated: {value}\n");
                var fm = Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(yaml));
                var original = fm.AsMapping().ToYamlString();
                var result = useFrontmatter
                    ? writer.WriteConcept("note", fm, "Body.\n")
                    : writer.WriteConcept("note", yaml, "Body.\n");
                Assert.StartsWith("Written", result);
                var written = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "note.md"))).Frontmatter;
                Assert.Equal(original, fm.AsMapping().ToYamlString());
                if (!absent || autoStamp)
                {
                    Assert.Equal(absent ? BundleConceptWriter.DefaultProducerActor : fm.Generated?.By?.Raw, written.Generated?.By?.Raw);
                    Assert.Equal("2026-12-11T00:00:00Z", written.GeneratedAt);
                }
                else
                {
                    Assert.Equal(fm.Get("generated"), written.Get("generated"));
                }
            }
        }
    }

    [Fact]
    public void WriteConcept_Frontmatter_overload_auto_stamps_without_mutating_the_callers_frontmatter()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path)
        {
            AutoStampGenerated = true,
            UtcNow = () => new DateTime(2026, 7, 31, 0, 0, 0, DateTimeKind.Utc),
        };
        var frontmatter = new Frontmatter();
        frontmatter.Set("type", new YamlString("BigQuery Table"));
        frontmatter.Set("title", new YamlString("Refunds"));
        frontmatter.Set("description", new YamlString("One row per refund."));

        var result = writer.WriteConcept("tables/refunds", frontmatter, "# Refunds\n");

        Assert.StartsWith("Written", result);
        Assert.False(
            frontmatter.AsMapping().ContainsKey("generated"),
            "the caller's own Frontmatter object must not be mutated by auto-stamping");
        var written = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "tables", "refunds.md")));
        Assert.NotNull(written.Frontmatter.Generated);
    }

    /// <summary>
    /// Design §6.2: a copy of a value keeps its tag. This overload writes a copy of the
    /// caller's root mapping, whose tag must reach the file.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteConcept_Frontmatter_overload_keeps_the_root_tag(bool autoStamp)
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path)
        {
            AutoStampGenerated = autoStamp,
            UtcNow = () => new DateTime(2026, 7, 31, 0, 0, 0, DateTimeKind.Utc),
        };
        var frontmatter = Frontmatter.FromMapping(
            YamlValue.Parse("--- !root\ntype: BigQuery Table\ntitle: Refunds\ndescription: One row per refund.\n").AsMapping()!);

        var result = writer.WriteConcept("tables/refunds", frontmatter, "# Refunds\n");

        Assert.StartsWith("Written", result);
        var written = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "tables", "refunds.md")));
        Assert.Equal("!root", written.Frontmatter.AsMapping().Tag);
        Assert.Equal(autoStamp, written.Frontmatter.AsMapping().ContainsKey("generated"));
    }

    /// <summary>
    /// §7: a tool's actor is <c>&lt;producer&gt;/&lt;version&gt;</c>, the
    /// producer's own version — not the version of the spec it implements
    /// (#257: the default used to be <c>okf4net/0.2</c>). The expected value
    /// is read from Directory.Build.props, the single source of the version,
    /// so a stamp falling back to the spec version, or keeping the
    /// <c>+&lt;commit&gt;</c> build metadata of the informational version,
    /// fails here.
    /// </summary>
    [Fact]
    public void DefaultProducerActor_is_okf4net_slash_the_library_version()
    {
        var props = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "Directory.Build.props"));
        var declared = System.Text.RegularExpressions.Regex.Match(props, @"<Version>\s*([^<\s]+)\s*</Version>");
        Assert.True(declared.Success, "no <Version> element in Directory.Build.props");

        Assert.Equal("okf4net/" + declared.Groups[1].Value, BundleConceptWriter.DefaultProducerActor);
        Assert.DoesNotContain("+", BundleConceptWriter.DefaultProducerActor, StringComparison.Ordinal);
        Assert.True(Actor.Parse(BundleConceptWriter.DefaultProducerActor).IsWellFormed);
    }

    [Fact]
    public void WriteConcept_auto_stamp_records_the_library_version_as_the_actor()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path)
        {
            AutoStampGenerated = true,
            UtcNow = () => new DateTime(2026, 7, 31, 0, 0, 0, DateTimeKind.Utc),
        };

        writer.WriteConcept("tables/refunds", "type: BigQuery Table\ntitle: Refunds\ndescription: One row per refund.", "# Refunds\n");

        var written = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "tables", "refunds.md")));
        Assert.Equal(BundleConceptWriter.DefaultProducerActor, written.Frontmatter.Generated?.By?.Raw);
        Assert.NotEqual("okf4net/" + OkfSpec.Version, written.Frontmatter.Generated?.By?.Raw);
    }

    [Fact]
    public void WriteConcept_accepts_a_document_built_by_OkfDocumentBuilder()
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        var doc = OkfDocumentBuilder
            .ForType("BigQuery Table")
            .Title("Refunds")
            .Description("One row per refund.")
            .AddSource(resource: "README.md", title: "README")
            .AddSource(resource: "schema.json")
            .Body("# Refunds\n\nBody.\n")
            .Build();

        var result = writer.WriteConcept("tables/refunds", doc.Frontmatter, doc.Body);

        Assert.Contains("Written", result);
        var written = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "tables", "refunds.md")));
        written.Validate();
        Assert.Equal(2, written.Frontmatter.Sources.Count);
        Assert.Equal("README.md", written.Frontmatter.Sources[0].Resource);
        Assert.Equal("schema.json", written.Frontmatter.Sources[1].Resource);
    }

    [SkippableFact]
    public void WriteConcept_refuses_a_path_crossing_a_junction_whose_link_status_cannot_be_inspected()
    {
        // Task H1: "x/y" is a junction to `external` whose attributes the
        // current user cannot read (deny ReadAttributes on it, deny listing on
        // "x"), yet a write still traverses it. The lenient IsReparsePoint
        // answered "not a link" for it, so the early guard let
        // "x/y/z/refunds" be written into external/z/refunds.md.
        using var tmp = new TempDir();
        using var external = new TempDir();
        using var junction = tmp.TryCreateUninspectableJunction(Path.Combine("x", "y"), external.Path);
        Skip.If(junction is null, "needs Windows (a junction plus deny ACEs)");
        var writer = new BundleConceptWriter(tmp.Path);

        var result = writer.WriteConcept("x/y/z/refunds", ValidFrontmatter, "# Refunds\n");

        Assert.Equal("Error: 'x/y/z/refunds' resolves through a reparse point (symlink/junction), or an entry that could not be inspected, inside the bundle, which is not allowed.", result);
        Assert.Empty(Directory.EnumerateFileSystemEntries(external.Path));
    }

    [SkippableFact]
    public void WriteConcept_late_guard_refuses_a_directory_swapped_for_an_uninspectable_junction()
    {
        // Task H1, the late re-check's side: "x/y" does not exist when the
        // early guard runs, so it passes; the writer creates it, and the
        // BeforeLateReparseCheckForTest seam swaps it for a junction whose
        // link status cannot be inspected. The late guard must refuse too --
        // on the lenient predicate it wrote external/refunds.md. Skipped
        // before anything runs off Windows; if the deny setup fails, the hook
        // puts a plain directory back so the write completes before the skip.
        Skip.IfNot(OperatingSystem.IsWindows(), "needs Windows (a junction plus deny ACEs)");
        using var tmp = new TempDir();
        using var external = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        UninspectableJunction? junction = null;
        writer.BeforeLateReparseCheckForTest = () =>
        {
            var dir = Path.Combine(tmp.Path, "x", "y");
            Directory.Delete(dir);
            junction = tmp.TryCreateUninspectableJunction(Path.Combine("x", "y"), external.Path);
            if (junction is null)
            {
                Directory.CreateDirectory(dir);
            }
        };

        try
        {
            var result = writer.WriteConcept("x/y/refunds", ValidFrontmatter, "# Refunds\n");

            Skip.If(junction is null, "the junction's deny ACEs could not be set up on this machine");
            Assert.Equal("Error: 'x/y/refunds' resolves through a reparse point (symlink/junction), or an entry that could not be inspected, inside the bundle, which is not allowed.", result);
            Assert.Empty(Directory.EnumerateFileSystemEntries(external.Path));
        }
        finally
        {
            junction?.Dispose();
        }
    }

    [Fact]
    public void WriteConcept_still_creates_a_concept_in_new_nested_subdirectories()
    {
        // Task H1 regression: the fail-closed guards treat an entry they
        // cannot inspect as a link, but an entry that does not exist yet --
        // the target file and every directory above it here -- must still be
        // allowed.
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);

        var result = writer.WriteConcept("brand/new/deep/refunds", ValidFrontmatter, "# Refunds\n");

        Assert.StartsWith("Written brand/new/deep/refunds (new,", result, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "brand", "new", "deep", "refunds.md")));
    }

    [SkippableFact]
    public void WriteConcept_refuses_a_target_file_that_is_an_uninspectable_junction()
    {
        // H1 fix round (M1): "x/refunds.md" is a junction named like the
        // concept file, whose attributes cannot be read ("x" denies listing).
        // Only the early check on the target FILE node can refuse it -- "x"
        // itself is readable. (Not an escape: with it removed, the late strict
        // guard, or the OS writing into a directory, still refuses.) Since the
        // write moved behind the provider (lot B), that early check is the
        // provider's STRICT check of the whole path before anything is listed;
        // the provider reports every refused path, the object's own entry
        // included, as one BundleAccessRefusedException, which the writer
        // translates into its one reparse-point message (decision B15) -- the
        // former "is a reparse point ... refusing to overwrite it" wording,
        // which only the writer's own target-node check produced, is gone.
        using var tmp = new TempDir();
        using var external = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Path, "x"));
        using var junction = tmp.TryCreateUninspectableJunction(Path.Combine("x", "refunds.md"), external.Path);
        Skip.If(junction is null, "needs Windows (a junction plus deny ACEs)");
        var writer = new BundleConceptWriter(tmp.Path);

        var result = writer.WriteConcept("x/refunds", ValidFrontmatter, "# Refunds\n");

        Assert.Equal("Error: 'x/refunds' resolves through a reparse point (symlink/junction), or an entry that could not be inspected, inside the bundle, which is not allowed.", result);
        Assert.Empty(Directory.EnumerateFileSystemEntries(external.Path));
    }

    [SkippableFact]
    public void WriteConcept_late_guard_refuses_a_target_file_swapped_for_an_uninspectable_junction()
    {
        // H1 fix round (M1): nothing exists at "x/refunds.md" when the early
        // checks run; the seam then plants a junction named like the file,
        // whose attributes cannot be read. Only the late check on the target
        // FILE node can refuse it. Skipped before anything runs off Windows.
        Skip.IfNot(OperatingSystem.IsWindows(), "needs Windows (a junction plus deny ACEs)");
        using var tmp = new TempDir();
        using var external = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path);
        UninspectableJunction? junction = null;
        writer.BeforeLateReparseCheckForTest = () =>
            junction = tmp.TryCreateUninspectableJunction(Path.Combine("x", "refunds.md"), external.Path);

        try
        {
            var result = writer.WriteConcept("x/refunds", ValidFrontmatter, "# Refunds\n");

            Skip.If(junction is null, "the junction's deny ACEs could not be set up on this machine");
            Assert.Equal("Error: 'x/refunds' resolves through a reparse point (symlink/junction), or an entry that could not be inspected, inside the bundle, which is not allowed.", result);
            Assert.Empty(Directory.EnumerateFileSystemEntries(external.Path));
        }
        finally
        {
            junction?.Dispose();
        }
    }

    // ---- an append edits the concept it appends to (design §6.5) ----

    /// <summary>A frontmatter that a re-serialization would change in many ways, LF form.</summary>
    private const string HandWrittenFrontmatter =
        "---\n"
        + "# a comment of its own\n"
        + "type: 'M'   # trailing\n"
        + "title: 't'\n"
        + "description: >\n"
        + "  folded text\n"
        + "  over two lines\n"
        + "flow: { by: x, at: y }\n"
        + "code: \"007\"\n"
        + "ratio: 0.30\n"
        + "nan: .nan\n"
        + "base: &b [ 1 ]\n"
        + "copy: *b\n"
        + "---\n";

    private static string WithEol(string text, string eol) => text.Replace("\n", eol, StringComparison.Ordinal);

    private static string AppendTo(TempDir tmp, string before, Func<string?, string> buildBody)
    {
        tmp.Write("m.md", before);

        var result = new BundleConceptWriter(tmp.Path).AppendToConceptAtomic("m", ValidFrontmatter, buildBody);

        Assert.StartsWith("Written m (updated,", result, StringComparison.Ordinal);
        return File.ReadAllText(Path.Combine(tmp.Path, "m.md"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void An_append_keeps_the_frontmatter_and_the_existing_body_byte_for_byte(string eol)
    {
        using var tmp = new TempDir();
        var before = WithEol(HandWrittenFrontmatter + "\nBody line one.\nBody line two.\n", eol);

        var after = AppendTo(tmp, before, body => body + "\n- new line");

        Assert.Equal(before + "- new line" + eol, after);
    }

    [Theory]
    [InlineData("\n", "\r\n")]
    [InlineData("\r\n", "\r\n")]
    [InlineData("\r\n", "\n")]
    public void The_appended_text_takes_the_files_line_ending(string fileEol, string textEol)
    {
        using var tmp = new TempDir();
        var before = WithEol(HandWrittenFrontmatter + "\nBody.\n", fileEol);

        var after = AppendTo(tmp, before, body => body + textEol + "one" + textEol + "two" + textEol);

        Assert.Equal(before + "one" + fileEol + "two" + fileEol, after);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void An_append_to_a_body_ending_with_a_blank_line_extends_it(string eol)
    {
        var before = WithEol(HandWrittenFrontmatter + "\nBody.\n\n", eol);

        // Appended to the body as read, which ends with the line break of its blank line.
        using var direct = new TempDir();
        Assert.Equal(before + "- new line" + eol, AppendTo(direct, before, body => body + "\n- new line"));

        // The memory capture's own transform (FileMemoryStore, OkfContextProvider).
        using var memory = new TempDir();
        Assert.Equal(before + "## s" + eol, AppendTo(memory, before, body => body!.TrimEnd('\n') + "\n\n## s\n"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void An_append_to_a_concept_with_an_empty_body_writes_it_after_a_blank_line(string eol)
    {
        using var tmp = new TempDir();
        var before = WithEol(HandWrittenFrontmatter, eol);
        var seen = new List<string?>();

        var after = AppendTo(tmp, before, body =>
        {
            seen.Add(body);
            return body + "- new line\n";
        });

        Assert.Equal([string.Empty], seen);
        Assert.Equal(before + eol + "- new line" + eol, after);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void An_append_to_a_concept_without_a_final_newline_ends_the_last_line_first(string eol)
    {
        using var tmp = new TempDir();
        var before = WithEol(HandWrittenFrontmatter + "\nBody.", eol);

        var after = AppendTo(tmp, before, body => body + "\n- new line");

        Assert.Equal(before + eol + "- new line" + eol, after);
    }

    [Theory]
    [InlineData("---\ntype: T\ntitle: T\ndescription: D\n---\n\na\nb\n", "a\nb")]
    [InlineData("---\r\ntype: T\r\ntitle: T\r\ndescription: D\r\n---\r\n\r\na\r\nb\r\n\r\n", "a\nb\n")]
    [InlineData("---\rtype: T\rtitle: T\rdescription: D\r---\r\ra\rb\r", "a\nb")]
    [InlineData("---\ntype: T\ntitle: T\ndescription: D\n---\n\na\rb\n", "a\rb")]
    public void The_callback_still_receives_the_normalised_body(string before, string expected)
    {
        using var tmp = new TempDir();
        var seen = new List<string?>();

        var after = AppendTo(tmp, before, body =>
        {
            seen.Add(body);
            return body!;
        });

        Assert.Equal([expected], seen);
        Assert.Equal(before, after); // a body handed back as read changes no byte
    }

    [Fact]
    public void An_append_to_an_unreadable_concept_is_still_refused()
    {
        using var tmp = new TempDir();
        const string before = "---\ntype: T\ntype: U\ntitle: T\ndescription: D\n---\n\nbody\n";
        tmp.Write("m.md", before);
        Assert.False(OkfDocument.TryParse(before, out _, out var parseError));
        var calls = 0;

        var result = new BundleConceptWriter(tmp.Path).AppendToConceptAtomic("m", ValidFrontmatter, _ => $"{++calls}");

        Assert.Equal("Error: " + parseError, result);
        Assert.Equal(0, calls);
        Assert.Equal(before, File.ReadAllText(Path.Combine(tmp.Path, "m.md")));
    }

    /// <summary>
    /// A file with no frontmatter block gives the edit no base: it is refused by the producer
    /// validation, as before, never written again from scratch.
    /// </summary>
    [Theory]
    [InlineData("# just a body\n")]
    [InlineData("")]
    [InlineData("  ---\ntype: T\ntitle: T\ndescription: D\n---\n")]
    [InlineData("--- \ntype: T\ntitle: T\ndescription: D\n--- \n")]
    public void An_append_to_a_concept_without_frontmatter_is_refused_and_nothing_is_written(string before)
    {
        using var tmp = new TempDir();
        tmp.Write("m.md", before);

        var result = new BundleConceptWriter(tmp.Path).AppendToConceptAtomic("m", ValidFrontmatter, body => body + "\nmore\n");

        Assert.Equal("Error: Missing required frontmatter keys: type, title, description", result);
        Assert.Equal(before, File.ReadAllText(Path.Combine(tmp.Path, "m.md")));
    }

    [Fact]
    public void An_append_to_a_concept_with_an_empty_block_is_refused_and_nothing_is_written()
    {
        // OKF v0.3 §4: the empty block fails parsing before producer validation.
        using var tmp = new TempDir();
        const string before = "---\n---\nbody\n";
        var path = tmp.Write("m.md", before);

        var result = new BundleConceptWriter(tmp.Path).AppendToConceptAtomic("m", ValidFrontmatter, body => body + "\nmore\n");

        Assert.Equal("Error: Frontmatter must be a YAML mapping", result);
        Assert.Equal(before, File.ReadAllText(path));
    }

    /// <summary>
    /// A tag only a <c>%TAG</c> directive can write is one the emitter refuses. An append emits
    /// nothing of the existing frontmatter, so it succeeds and the tag stays as written.
    /// </summary>
    [Fact]
    public void An_append_keeps_a_tag_only_a_directive_can_write()
    {
        using var tmp = new TempDir();
        const string before = "---\n%TAG !e! foo\n--- # start\ntype: M\ntitle: T\ndescription: D\nx: !e!bar v\n---\n\nbody\n";

        var after = AppendTo(tmp, before, body => body + "\nmore");

        Assert.Equal(before + "more\n", after);
        Assert.Equal("foobar", OkfDocument.Parse(after).Frontmatter.Get("x")!.Tag);
    }

    [Fact]
    public void An_append_creating_a_concept_with_a_tag_that_cannot_be_written_is_refused_naming_it()
    {
        using var tmp = new TempDir();

        var result = new BundleConceptWriter(tmp.Path).AppendToConceptAtomic(
            "m", "%TAG !e! foo\n---\ntype: M\ntitle: T\ndescription: D\nx: !e!bar v\n", _ => "body\n");

        Assert.StartsWith(
            "Error: concept \"m\": the append could not be written (YAML emit error: tag foobar cannot be written",
            result,
            StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(tmp.Path, "m.md")));
    }

    /// <summary>
    /// In a file whose line break is a lone CR, a lone CR in the appended text is a line break
    /// like the file's own: the append is written and reads back. A tag only a <c>%TAG</c>
    /// directive can write stays where it is.
    /// </summary>
    [Theory]
    [InlineData("---\rtype: M\rtitle: T\rdescription: D\r---\r\rbody\r")]
    [InlineData("---\r%TAG !e! foo\r--- # start\rtype: M\rtitle: T\rdescription: D\rx: !e!bar v\r---\r\rbody\r")]
    public void A_lone_cr_in_text_appended_to_a_lone_cr_file_is_a_line_break(string before)
    {
        using var tmp = new TempDir();

        var after = AppendTo(tmp, before, body => body + "\na\rb");

        Assert.Equal(before + "a\rb\r", after);
        Assert.Equal("body\na\nb", OkfDocument.Parse(after).Body);
    }

    // ---- WriteConcept edits an existing concept (design §6.5) ----

    /// <summary>Document A of the targeted-edit corpus (<c>FrontmatterEditTests</c>), with the <c>description</c> a write needs.</summary>
    private const string DocumentA =
        "---\n"
        + "# header\n"
        + "type: Metric   # kind\n"
        + "title: 'DAU'\n"
        + "description: Daily active users.  # what\n"
        + "tags: [a, b]\n"
        + "verified:\n"
        + "  - { by: process:nightly, at: 2026-07-02T00:00:00Z }\n"
        + "  - { by: human:ada, at: 2026-07-01T00:00:00Z }\n"
        + "---\n"
        + "\n"
        + "Body.\n";

    private static YamlMapping FrontmatterOf(string text) => OkfDocument.Parse(text).Frontmatter.AsMapping();

    private static YamlMapping Reversed(YamlMapping map)
    {
        var reversed = new YamlMapping();
        foreach (var (k, v) in map.Entries.Reverse())
        {
            reversed.PushRaw(k, v);
        }

        return reversed;
    }

    private static string Rewrite(TempDir tmp, string before, Func<BundleConceptWriter, string> write, BundleConceptWriter? writer = null)
    {
        tmp.Write("metrics/dau.md", before);

        var result = write(writer ?? new BundleConceptWriter(tmp.Path));

        Assert.StartsWith("Written metrics/dau (updated,", result, StringComparison.Ordinal);
        return File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md"));
    }

    /// <summary>
    /// A rewrite that changes one value rewrites that scalar only, whichever overload and whatever
    /// order the caller gives the keys in: the header comment, the end-of-line comments, the
    /// quotes, the flow collections and the body keep their bytes (case 2 of the corpus).
    /// </summary>
    [Theory]
    [InlineData("yaml")]
    [InlineData("yaml-reversed")]
    [InlineData("frontmatter")]
    [InlineData("frontmatter-reversed")]
    public void A_rewrite_with_one_changed_value_touches_one_scalar(string overload)
    {
        using var tmp = new TempDir();
        var wanted = FrontmatterOf(DocumentA);
        wanted.Insert("title", "MAU");
        var wantedText = wanted.ToYamlString();

        var after = Rewrite(tmp, DocumentA, w => overload switch
        {
            "yaml" => w.WriteConcept("metrics/dau", wanted.ToYamlString(), "Body.\n"),
            "yaml-reversed" => w.WriteConcept("metrics/dau", Reversed(wanted).ToYamlString(), "Body.\n"),
            "frontmatter" => w.WriteConcept("metrics/dau", Frontmatter.FromMapping(wanted), "Body.\n"),
            _ => w.WriteConcept("metrics/dau", Frontmatter.FromMapping(Reversed(wanted)), "Body.\n"),
        });

        Assert.Equal(DocumentA.Replace("title: 'DAU'", "title: MAU", StringComparison.Ordinal), after);
        Assert.Equal(wantedText, wanted.ToYamlString()); // the caller's frontmatter is not mutated
    }

    /// <summary>The same in a CRLF file: the rewritten scalar's line keeps its CRLF.</summary>
    [Fact]
    public void A_rewrite_of_a_crlf_concept_keeps_its_line_endings()
    {
        using var tmp = new TempDir();
        var before = WithEol(DocumentA, "\r\n");
        var wanted = FrontmatterOf(DocumentA);
        wanted.Insert("title", "MAU");

        var after = Rewrite(tmp, before, w => w.WriteConcept("metrics/dau", wanted.ToYamlString(), "Body.\n"));

        Assert.Equal(before.Replace("title: 'DAU'", "title: MAU", StringComparison.Ordinal), after);
    }

    /// <summary>
    /// <see cref="BundleConceptWriter.AutoStampGenerated"/> on, the caller's frontmatter without
    /// <c>generated</c>: when the body changes, the stamp is one inserted key at the end of the root
    /// mapping, with every other frontmatter byte preserved.
    /// </summary>
    [Theory]
    [InlineData("yaml")]
    [InlineData("frontmatter")]
    public void A_missing_generated_stamp_is_inserted_as_one_key(string overload)
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path)
        {
            AutoStampGenerated = true,
            UtcNow = () => new DateTime(2026, 7, 31, 0, 0, 0, DateTimeKind.Utc),
        };
        var wanted = FrontmatterOf(DocumentA);

        var after = Rewrite(
            tmp,
            DocumentA,
            w => overload == "yaml"
                ? w.WriteConcept("metrics/dau", wanted.ToYamlString(), "New body.\n")
                : w.WriteConcept("metrics/dau", Frontmatter.FromMapping(wanted), "New body.\n"),
            writer);

        var expected = DocumentA.Replace("Body.\n", "New body.\n", StringComparison.Ordinal);
        var split = expected.IndexOf("---\n\nNew body.", StringComparison.Ordinal);
        Assert.StartsWith(expected[..split], after, StringComparison.Ordinal);
        Assert.EndsWith(expected[split..], after, StringComparison.Ordinal);
        var inserted = after[split..^(expected.Length - split)];
        Assert.Equal($"generated:\n  by: {BundleConceptWriter.DefaultProducerActor}\n  at: 2026-07-31T00:00:00Z\n", inserted);
    }

    /// <summary>
    /// The caller's body is the logical body (design §6.5, point 6): a body that differs from the
    /// file's only by its final line break, or by CRLF where the file has LF, leaves every byte
    /// after the frontmatter as it is.
    /// </summary>
    [Theory]
    [InlineData("Body.")]
    [InlineData("Body.\n")]
    [InlineData("Body.\r\n")]
    public void A_rewrite_whose_body_differs_only_by_its_line_breaks_keeps_the_file(string body)
    {
        using var tmp = new TempDir();

        var after = Rewrite(tmp, DocumentA, w => w.WriteConcept("metrics/dau", FrontmatterOf(DocumentA).ToYamlString(), body));

        Assert.Equal(DocumentA, after);
    }

    [Theory]
    [InlineData("one\ntwo", "one\r\ntwo")]
    [InlineData("one\ntwo", "one\r\ntwo\r\n")]
    [InlineData("one\r\ntwo", "one\ntwo")]
    public void A_body_equal_to_the_files_but_for_crlf_keeps_the_file(string fileBody, string body)
    {
        using var tmp = new TempDir();
        var before = DocumentA.Replace("Body.\n", fileBody + "\n", StringComparison.Ordinal);

        var after = Rewrite(tmp, before, w => w.WriteConcept("metrics/dau", FrontmatterOf(DocumentA).ToYamlString(), body));

        Assert.Equal(before, after);
    }

    /// <summary>
    /// R29: the file's body is compared as it was read, never normalised again. A content CR
    /// before a line break (<c>line0\r\r\n</c> reads as <c>line0\r</c> then a line break) that the
    /// caller's body no longer has is a different body, which is written; passed back as read,
    /// it changes no byte.
    /// </summary>
    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void A_content_cr_the_caller_removed_from_the_body_is_removed(string eol)
    {
        using var tmp = new TempDir();
        var before = $"---{eol}type: Metric{eol}title: T{eol}description: d{eol}---{eol}{eol}line0\r\r\nline1{eol}";
        Assert.Equal("line0\r\nline1", OkfDocument.Parse(before).Body);

        var after = Rewrite(tmp, before, w => w.WriteConcept("metrics/dau", "type: Metric\ntitle: U\ndescription: d\n", "line0\nline1\n"));

        Assert.Equal(
            before
                .Replace("title: T", "title: U", StringComparison.Ordinal)
                .Replace("line0\r\r\nline1" + eol, "line0" + eol + "line1" + eol, StringComparison.Ordinal),
            after);
        Assert.Equal("line0\nline1", OkfDocument.Parse(after).Body);

        var again = Rewrite(tmp, before, w => w.WriteConcept("metrics/dau", "type: Metric\ntitle: T\ndescription: d\n", "line0\r\nline1"));
        Assert.Equal(before, again);
    }

    /// <summary>
    /// A CRLF body that differs from the body of an LF file replaces it: what follows the closing
    /// fence is a blank line and the body as <see cref="OkfDocument.Parse"/> reads it back, in the
    /// closing fence's line break (design §6.5, point 6, third case).
    /// </summary>
    [Fact]
    public void A_crlf_body_written_over_an_lf_body_is_written_with_lf()
    {
        using var tmp = new TempDir();

        var after = Rewrite(tmp, DocumentA, w => w.WriteConcept("metrics/dau", FrontmatterOf(DocumentA).ToYamlString(), "one\r\ntwo\r\n"));

        Assert.Equal(DocumentA.Replace("Body.\n", "one\ntwo\n", StringComparison.Ordinal), after);
    }

    /// <summary>
    /// A write whose values and body are the file's changes no byte, yet it is still a write: the
    /// provider is asked to write (the same bytes, so the same version), the result says
    /// "updated" with the size, and the write notification runs once, as before the targeted edit.
    /// </summary>
    [Fact]
    public void A_write_equal_to_the_file_changes_no_byte_and_is_still_a_write()
    {
        using var tmp = new TempDir();
        var notifications = 0;
        var writer = new BundleConceptWriter(tmp.Path, onWriteCommitted: () => notifications++);
        tmp.Write("metrics/dau.md", DocumentA);

        var result = writer.WriteConcept("metrics/dau", FrontmatterOf(DocumentA).ToYamlString(), "Body.\n");

        Assert.Equal($"Written metrics/dau (updated, {System.Text.Encoding.UTF8.GetByteCount(DocumentA)} bytes). Remember to run okf_regenerate_indexes.", result);
        Assert.Equal(DocumentA, File.ReadAllText(Path.Combine(tmp.Path, "metrics", "dau.md")));
        Assert.Equal(1, notifications);
    }

    /// <summary>A key the caller leaves out is removed with its line; one the caller adds goes last.</summary>
    [Fact]
    public void A_rewrite_removes_the_keys_left_out_and_appends_the_new_ones()
    {
        using var tmp = new TempDir();
        var wanted = FrontmatterOf(DocumentA);
        wanted.Remove("tags");
        wanted.Insert("owner", "data-team");

        var after = Rewrite(tmp, DocumentA, w => w.WriteConcept("metrics/dau", Frontmatter.FromMapping(wanted), "Body.\n"));

        Assert.Equal(
            DocumentA
                .Replace("tags: [a, b]\n", string.Empty, StringComparison.Ordinal)
                .Replace("---\n\nBody.", "owner: data-team\n---\n\nBody.", StringComparison.Ordinal),
            after);
    }

    /// <summary>Design §6.2: the root tag the caller gives reaches an existing file too.</summary>
    [Fact]
    public void A_tagged_root_survives_a_rewrite_through_the_frontmatter_overload()
    {
        using var tmp = new TempDir();
        var wanted = (YamlMapping)YamlValue.Parse("--- !root\n" + FrontmatterOf(DocumentA).ToYamlString());

        var after = Rewrite(tmp, DocumentA, w => w.WriteConcept("metrics/dau", Frontmatter.FromMapping(wanted), "Body.\n"));

        Assert.Equal("!root", FrontmatterOf(after).Tag);
        Assert.True(YamlValue.EqualsTreatingNaNAsEqual(wanted, FrontmatterOf(after)));
    }
}
