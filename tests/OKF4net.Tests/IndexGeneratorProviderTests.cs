// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// <see cref="IndexGenerator"/> on a provider (spec §8, §9, §11; decisions B5, B13, B14): the
/// provider overloads return a <see cref="BundleWriteReport"/>, every <c>index.md</c> is written
/// conditioned on what was read and retried on a conflict, a directory with no file is no longer
/// referenced (D2), and the <c>string</c> overloads keep their return values and their
/// <c>relativeDir</c>, and let a name the storage cannot hold end the run (a directory named
/// <c>index.md</c>, or on a volume that folds case a case variant of it).
/// </summary>
public class IndexGeneratorProviderTests
{
    private static BundleKey K(string s) => BundleKey.Parse(s);

    private static string Doc(string type, string title, string description) =>
        $"---\ntype: {type}\ntitle: {title}\ndescription: {description}\n---\n\n# {title}\n";

    private static string Text(IBundleProvider p, string key)
    {
        using var obj = p.Read(K(key));
        return new StreamReader(obj.Content, Encoding.UTF8).ReadToEnd();
    }

    [Fact]
    public void Regenerate_replaces_an_oversized_non_root_index_with_subdirectories()
    {
        var storage = new InMemoryBundleProvider(canWrite: true)
            .Add("parent/index.md", new string('x', 1_000))
            .Add("parent/child/topic.md", Doc("Note", "Topic", "Small topic."));
        var options = new BundleLoadOptions { Limits = new BundleLimits { MaxObjectBytes = 256 } };

        var report = IndexGenerator.RegenerateIndexes(storage, options);

        Assert.True(report.Succeeded);
        Assert.Equal([K("parent/child/index.md"), K("parent/index.md"), K("index.md")], report.Written);
        Assert.Equal("# Subdirectories\n\n* [child](child/index.md) - Small topic.\n", Text(storage, "parent/index.md"));
    }

    /// <summary>
    /// A concept whose read FAILS (I/O, access, provider) is not "no entry": the run ends before
    /// any index is written, rather than reporting a success whose index silently omits it
    /// (the same class as #331). The failure names no path when the host asks for path-free text.
    /// </summary>
    [Theory]
    [InlineData("io")]
    [InlineData("access")]
    [InlineData("provider")]
    public void A_concept_that_fails_to_read_ends_the_regeneration_and_writes_nothing(string failure)
    {
        Exception cause = failure switch
        {
            "io" => new IOException("locked"),
            "access" => new UnauthorizedAccessException("denied"),
            _ => new BundleAccessRefusedException(K("dau.md"), "refused"),
        };
        var storage = Storage(("dau.md", Doc("Note", "DAU", "Daily users.")), ("other.md", Doc("Note", "Other", "Other.")))
            .FailReadOf("dau.md", cause);

        var thrown = Assert.ThrowsAny<Exception>(() => IndexGenerator.RegenerateIndexes(storage));
        Assert.Same(cause, thrown);
        Assert.False(storage.Exists(K("index.md")));
    }

    /// <summary>A concept deleted between the listing and its read is simply absent: the index is right without it.</summary>
    [Fact]
    public void A_concept_that_vanishes_between_listing_and_read_is_left_out()
    {
        var storage = Storage(("gone.md", Doc("Note", "Gone", "Gone.")), ("ok.md", Doc("Note", "Ok", "Fine.")))
            .FailReadOf("gone.md", new BundleObjectNotFoundException(K("gone.md")));

        Assert.True(IndexGenerator.RegenerateIndexes(storage).Succeeded);
        var index = Text(storage, "index.md");
        Assert.Contains("(ok.md)", index, StringComparison.Ordinal);
        Assert.DoesNotContain("gone.md", index, StringComparison.Ordinal);
    }

    /// <summary>An oversized concept is a content verdict (a load records it as a problem), not a failed read.</summary>
    [Fact]
    public void An_oversized_concept_is_left_out_of_its_index()
    {
        var storage = Storage(("big.md", Doc("Note", "Big", new string('x', 2_000))), ("ok.md", Doc("Note", "Ok", "Fine.")));
        var options = new BundleLoadOptions { Limits = new BundleLimits { MaxObjectBytes = 512 } };

        Assert.True(IndexGenerator.RegenerateIndexes(storage, options).Succeeded);
        var index = Text(storage, "index.md");
        Assert.Contains("(ok.md)", index, StringComparison.Ordinal);
        Assert.DoesNotContain("big.md", index, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_concept_read_failure_names_the_concept_and_the_exception_type_only_when_asked_for_path_free_text()
    {
        var storage = Storage(("dau.md", Doc("Note", "DAU", "Daily users.")))
            .FailReadOf("dau.md", new IOException(@"C:\secret\host\dau.md is locked"));

        var failure = await Assert.ThrowsAsync<StorageFailureException>(async () => await IndexGenerator.RegenerateAsync(
            storage, IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: false, synchronous: false,
            CancellationToken.None, pathFreeStorageErrors: true));

        Assert.Equal("'dau.md' could not be read (IOException)", failure.Message);
        Assert.False(storage.Exists(K("index.md")));
    }

    /// <summary>What is wrong with the CONTENT keeps its old outcome: left out of the index (spec §3.2).</summary>
    [Fact]
    public void A_concept_whose_content_is_unusable_is_still_left_out_of_its_index()
    {
        var storage = Storage(("ok.md", Doc("Note", "Ok", "Fine.")), ("broken.md", "---\ntype: Note\n# unterminated\n"))
            .Add("binary.md", [0xFF, 0xFE, 0x00, 0x80]);

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.True(report.Succeeded);
        Assert.Contains("(ok.md)", Text(storage, "index.md"), StringComparison.Ordinal);
        Assert.DoesNotContain("broken.md", Text(storage, "index.md"), StringComparison.Ordinal);
        Assert.DoesNotContain("binary.md", Text(storage, "index.md"), StringComparison.Ordinal);
    }

    /// <summary>The stored bytes as UTF-8 text, a leading byte-order mark kept (which <see cref="Text"/> drops).</summary>
    private static string RawText(IBundleProvider p, string key)
    {
        using var obj = p.Read(K(key));
        using var bytes = new MemoryStream();
        obj.Content.CopyTo(bytes);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static InMemoryBundleProvider Storage(params (string Key, string Text)[] objects)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        foreach (var (key, text) in objects)
        {
            storage.Add(key, text);
        }

        return storage;
    }

    private static readonly (string Key, string Text)[] Sample =
    [
        ("datasets/ga4.md", Doc("BigQuery Dataset", "GA4 Dataset", "GA4 sample.")),
        ("tables/events.md", Doc("BigQuery Table", "events", "Daily event tables.")),
        ("tables/users.md", Doc("BigQuery Table", "users", "Per-user dimension.")),
        ("log.md", "# Log\n\n## 2026-10-19\n* **Update**: x.\n"),
    ];

    [Fact]
    public void The_provider_overload_writes_what_the_string_overload_writes_and_reports_the_keys_in_order()
    {
        using var tmp = new TempDir();
        foreach (var (key, text) in Sample)
        {
            tmp.Write(key, text);
        }

        var paths = IndexGenerator.RegenerateIndexes(tmp.Path);
        var storage = Storage(Sample);

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.True(report.Succeeded);
        Assert.Empty(report.Deleted);
        Assert.Equal([K("datasets/index.md"), K("tables/index.md"), K("index.md")], report.Written);
        Assert.Equal([.. report.Written.Select(k => BundleDisplayPath.Compose(tmp.Path, k))], paths);
        foreach (var key in report.Written)
        {
            Assert.Equal(File.ReadAllText(BundleDisplayPath.Compose(tmp.Path, key)), Text(storage, key.ToString()));
        }
    }

    [Fact]
    public void Each_index_is_written_conditioned_on_the_version_read()
    {
        var storage = Storage(("a/x.md", Doc("Note", "X", "x.")), ("a/index.md", "# stale\n"));

        IndexGenerator.RegenerateIndexes(storage);

        var writes = storage.Calls.Where(c => c.StartsWith("write ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["write a/index.md IfMatch", "write index.md MustNotExist"], writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("# Old listing\n")]
    public void Regenerate_never_invents_a_version(string? root)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc("Note", "A", "a."));
        if (root is not null)
        {
            tmp.Write("index.md", root);
        }

        var result = TestPaths.Run(["index", tmp.Path]);

        Assert.Equal(0, result.Code);
        Assert.Equal("# Note\n\n* [A](a.md) - a.\n", File.ReadAllText(Path.Combine(tmp.Path, "index.md")));
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData("# Old listing\n", false, true)]
    [InlineData("# Old listing\n", true, false)]
    [InlineData(null, true, true)]
    public async Task The_opt_in_writes_the_version_only_when_the_root_has_no_frontmatter(string? root, bool useAsync, bool synthesize)
    {
        var storage = Storage(("notes/a.md", Doc("Note", "A", "a.")));
        if (root is not null)
        {
            storage.Add("index.md", root);
        }

        var indexOptions = new IndexOptions { OkfVersionWhenAbsent = "0.3" };
        var report = (useAsync, synthesize) switch
        {
            (false, false) => IndexGenerator.RegenerateIndexes(storage, null, indexOptions),
            (false, true) => IndexGenerator.RegenerateIndexesWith(storage, IndexGenerator.DefaultSynthesize, null, indexOptions),
            (true, false) => await IndexGenerator.RegenerateIndexesAsync(storage, null, default, indexOptions),
            (true, true) => await IndexGenerator.RegenerateIndexesWithAsync(storage, IndexGenerator.DefaultSynthesize, null, default, indexOptions),
        };

        Assert.True(report.Succeeded);
        Assert.Equal([K("notes/index.md"), K("index.md")], report.Written);
        Assert.Equal("---\nokf_version: \"0.3\"\n---\n\n# Subdirectories\n\n* [notes](notes/index.md) - a.\n", RawText(storage, "index.md"));
        Assert.Equal("# Note\n\n* [A](a.md) - a.\n", RawText(storage, "notes/index.md"));
    }

    [Theory]
    [InlineData("---\nokf_version: \"0.2\" # keep\n---\n\n")]
    [InlineData("---\r\n# keep\r\nx-extra: &extra [a, b]\r\ntitle: *extra\r\n---\r\n\r\n")]
    [InlineData("---\n{}\n---\n\n")]
    public void The_opt_in_keeps_an_existing_root_untouched(string frontmatter)
    {
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", frontmatter + "# stale\n"));

        var report = IndexGenerator.RegenerateIndexes(storage, null, new IndexOptions { OkfVersionWhenAbsent = "0.3" });

        Assert.True(report.Succeeded);
        Assert.Equal([K("index.md")], report.Written);
        var newline = frontmatter.Contains('\r') ? "\r\n" : "\n";
        Assert.Equal(frontmatter + "# Note\n\n* [A](a.md) - a.\n".Replace("\n", newline, StringComparison.Ordinal), RawText(storage, "index.md"));
    }

    [Theory]
    [InlineData("\uFEFF---\nokf_version: \"0.2\"\n---\n\n# stale\n")]
    [InlineData("--- \ntitle: hidden\n---\n\n# stale\n")]
    [InlineData("---\ntitle: [unterminated\n---\n\n# stale\n")]
    public void The_opt_in_leaves_demoted_or_malformed_frontmatter_untouched(string root)
    {
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", root));

        var report = IndexGenerator.RegenerateIndexes(storage, null, new IndexOptions { OkfVersionWhenAbsent = "0.3" });

        Assert.Equal(K("index.md"), Assert.Single(report.Failed).Key);
        Assert.Empty(report.Written);
        Assert.Equal(root, RawText(storage, "index.md"));
    }

    [Fact]
    public void The_opt_in_emits_the_option_value_as_a_single_yaml_string()
    {
        const string Version = "0.3\"\nx-extra: injected\n---";
        var storage = Storage(("a.md", Doc("Note", "A", "a.")));

        var report = IndexGenerator.RegenerateIndexes(storage, null, new IndexOptions { OkfVersionWhenAbsent = Version });

        Assert.True(report.Succeeded);
        var document = OkfDocument.Parse(RawText(storage, "index.md"));
        Assert.Single(document.Frontmatter.AsMapping().Entries);
        Assert.Equal(Version, Assert.IsType<YamlString>(document.Frontmatter.Get("okf_version")).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_root_index_written_meanwhile_is_read_again_and_its_marker_carried_forward(bool optIn)
    {
        var storage = Storage(("a.md", Doc("Note", "A", "a.")));
        storage.BeforeNextWrite(p => p.Add("index.md", "---\nokf_version: \"0.2\"\n---\n\n# Knowledge\n"));

        var indexOptions = optIn ? new IndexOptions { OkfVersionWhenAbsent = "0.3" } : null;
        var report = IndexGenerator.RegenerateIndexes(storage, null, indexOptions);

        Assert.Equal([K("index.md")], report.Written);
        Assert.Equal(
            ["read index.md", "write index.md MustNotExist", "read index.md", "write index.md IfMatch"],
            storage.Calls.Where(c => c.EndsWith("index.md", StringComparison.Ordinal) || c.Contains("index.md ", StringComparison.Ordinal)));
        var doc = OkfDocument.Parse(Text(storage, "index.md"));
        Assert.Equal("0.2", doc.Frontmatter.Get("okf_version")?.AsDisplayString());
        Assert.Contains("* [A](a.md) - a.\n", Text(storage, "index.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void Ancestor_synthesis_uses_the_entries_from_the_successful_index_write_attempt()
    {
        const string committed = "The concurrently edited description of B.";
        var parent = K("a/index.md");
        var storage = Storage(
            ("a/index.md", "* [B](b/index.md) - The original description of B.\n"),
            ("a/overview.md", Doc("Note", "Overview", "About A.")),
            ("a/b/x.md", Doc("Note", "X", "First.")),
            ("a/b/y.md", Doc("Note", "Y", "Second.")));
        var provider = new ConcurrentIndexEdit(storage, parent, $"* [B](b/index.md) - {committed}\n");
        var synthesisInputs = new List<string>();
        string Synthesize(string directory, IReadOnlyList<(string Title, string Description)> children)
        {
            if (directory != "a")
            {
                return IndexGenerator.DefaultSynthesize(directory, children);
            }

            var child = Assert.Single(children, child => child.Title == "b");
            synthesisInputs.Add(child.Description);
            return $"Summary of A. {child.Description}";
        }

        var report = IndexGenerator.RegenerateIndexesWith(provider, Synthesize);

        Assert.True(report.Succeeded);
        Assert.Equal([K("a/b/index.md"), parent, K("index.md")], report.Written);
        Assert.Equal(
            ["read a/index.md", "write a/index.md IfMatch", "read a/index.md", "write a/index.md IfMatch"],
            storage.Calls.Where(c => c.EndsWith(" a/index.md", StringComparison.Ordinal) || c.StartsWith("write a/index.md ", StringComparison.Ordinal)));
        Assert.Contains($"(b/index.md) - {committed}\n", Text(storage, "a/index.md"), StringComparison.Ordinal);
        Assert.Equal(committed, Assert.Single(synthesisInputs));
        Assert.Equal($"# Subdirectories\n\n* [a](a/index.md) - Summary of A. {committed}\n", Text(storage, "index.md"));
    }

    private sealed class ConcurrentIndexEdit(InMemoryBundleProvider inner, BundleKey index, string replacement) : IBundleProvider
    {
        private bool _edited;

        public string Id => inner.Id;
        public string Location => inner.Location;
        public BundleProviderCapabilities Capabilities => inner.Capabilities;
        public BundleKeyConstraints NativeConstraints => inner.NativeConstraints;

        public ValueTask<BundleVersion> GetVersionAsync(BundleLimits limits, CancellationToken ct) => inner.GetVersionAsync(limits, ct);

        public IAsyncEnumerable<BundleListing> EnumerateAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) =>
            inner.EnumerateAsync(prefix, limits, ct);

        public ValueTask<BundleObject> ReadAsync(BundleKey key, BundleObjectVersion? expected, CancellationToken ct) =>
            inner.ReadAsync(key, expected, ct);

        public ValueTask<bool> ExistsAsync(BundleKey key, CancellationToken ct) => inner.ExistsAsync(key, ct);

        public ValueTask<BundleObjectVersion> WriteAsync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition, CancellationToken ct)
        {
            if (!_edited && Equals(key, index))
            {
                _edited = true;
                inner.BeforeNextWrite(p => p.Add(index.ToString(), replacement));
            }

            return inner.WriteAsync(key, content, condition, ct);
        }

        public ValueTask DeleteAsync(BundleKey key, BundleWriteCondition condition, CancellationToken ct) => inner.DeleteAsync(key, condition, ct);
    }

    [Fact]
    public void A_root_index_changed_meanwhile_is_read_again_and_the_new_text_is_edited()
    {
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", "---\nokf_version: \"0.2\"\n---\n\n# stale\n"));
        storage.BeforeNextWrite(p => p.Add("index.md", "---\n# since\nokf_version: 0.30\n---\n\n# stale\n"));

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.Equal([K("index.md")], report.Written);
        Assert.Equal("---\n# since\nokf_version: 0.30\n---\n\n# Note\n\n* [A](a.md) - a.\n", RawText(storage, "index.md"));
    }

    /// <summary>The root's frontmatter is the file's own, edited: a tag on its mapping stays.</summary>
    [Fact]
    public void A_tag_on_the_root_index_mapping_is_kept()
    {
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", "---\n!acme\nokf_version: \"0.2\"\ntitle: x\n---\n\n# stale\n"));

        Assert.True(IndexGenerator.RegenerateIndexes(storage).Succeeded);

        Assert.Equal("---\n!acme\nokf_version: \"0.2\"\ntitle: x\n---\n\n# Note\n\n* [A](a.md) - a.\n", RawText(storage, "index.md"));
    }

    /// <summary>
    /// The <c>okf_version</c> value is not emitted again, whatever it is. Emitted in block style,
    /// 150 000 items 500 sequences deep would make an index of 150 MB.
    /// </summary>
    [Fact]
    public void A_huge_okf_version_value_keeps_its_bytes_and_is_not_emitted_again()
    {
        var entry = "okf_version: " + new string('[', 500) + string.Join(',', Enumerable.Repeat("a", 150_000)) + new string(']', 500) + "\n";
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", $"---\n{entry}title: x\n---\n\n# stale\n"));

        Assert.True(IndexGenerator.RegenerateIndexes(storage).Succeeded);

        var text = RawText(storage, "index.md");
        Assert.True(text.Length < entry.Length + 100, $"{text.Length} characters written");
        Assert.True(string.Equals($"---\n{entry}title: x\n---\n\n# Note\n\n* [A](a.md) - a.\n", text, StringComparison.Ordinal), "the entry's bytes changed");
    }

    /// <summary>A tag only a <c>%TAG</c> directive can write is one the emitter refuses: the entry is kept, so nothing refuses.</summary>
    [Fact]
    public void An_okf_version_the_emitter_could_not_write_is_kept()
    {
        const string Block = "%TAG !e! foo\n--- # tags\nokf_version: !e!bar \"0.2\"\n";
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", $"---\n{Block}title: x\n---\n\n# stale\n"));

        Assert.True(IndexGenerator.RegenerateIndexes(storage).Succeeded);

        Assert.Equal($"---\n{Block}title: x\n---\n\n# Note\n\n* [A](a.md) - a.\n", RawText(storage, "index.md"));
    }

    /// <summary>Root metadata keeps its source representation (v0.3 §4 and §8.1).</summary>
    [Theory]
    [InlineData("{okf_version: 0.30, title: x}\n")]
    [InlineData("okf_version: '0.2'\n? title\n: x\n")]
    [InlineData("a: &v '0.2'\nokf_version: *v\n")]
    [InlineData("%TAG !e! foo\n--- !e!bar\n{okf_version: '0.2', extra: 1}\n")]
    public void A_root_frontmatter_keeps_its_flow_keys_aliases_and_tags(string yaml)
    {
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", $"---\n{yaml}---\n\n# stale\n"));

        Assert.True(IndexGenerator.RegenerateIndexes(storage).Succeeded);

        Assert.Equal($"---\n{yaml}---\n\n# Note\n\n* [A](a.md) - a.\n", RawText(storage, "index.md"));
    }

    /// <summary>The regenerated body takes the root's line breaks, and a regeneration of its own output changes nothing.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void A_root_index_keeps_its_line_breaks_and_a_second_regeneration_changes_nothing(string eol)
    {
        string Lines(params string[] lines) => string.Concat(lines.Select(l => l + eol));
        const string Entry = "okf_version: \"0.2\"  # pinned";
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", Lines("---", Entry, "title: x", "---", "", "# stale")));
        var expected = Lines("---", Entry, "title: x", "---", "", "# Note", "", "* [A](a.md) - a.");

        IndexGenerator.RegenerateIndexes(storage);
        Assert.Equal(expected, RawText(storage, "index.md"));
        IndexGenerator.RegenerateIndexes(storage);
        Assert.Equal(expected, RawText(storage, "index.md"));

        // A listing that only grows is appended to, with the same line breaks.
        storage.Add("b.md", Doc("Note", "B", "b."));
        IndexGenerator.RegenerateIndexes(storage);
        Assert.Equal(expected + Lines("* [B](b.md) - b."), RawText(storage, "index.md"));
    }

    /// <summary>A listing that has not changed keeps every byte after the fence: no blank line is added, none removed.</summary>
    [Fact]
    public void A_root_index_whose_listing_is_current_is_written_back_unchanged()
    {
        const string Root = "---\nokf_version: \"0.2\"\n---\n# Note\n\n* [A](a.md) - a.\n\n\n";
        var storage = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", Root));

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.Equal([K("index.md")], report.Written);
        Assert.Equal(Root, RawText(storage, "index.md"));
    }

    [Fact]
    public void An_index_that_keeps_conflicting_is_a_failure_and_the_other_directories_are_written()
    {
        var storage = Storage(("a/x.md", Doc("Note", "X", "x.")));
        for (var n = 1; n <= 3; n++)
        {
            storage.FailWrite(n, new BundleWriteConflictException(K("a/index.md")));
        }

        var report = IndexGenerator.RegenerateIndexes(storage);

        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("a/index.md"), failure.Key);
        Assert.Equal("index.md kept changing while it was being written; the write was refused after 3 attempts", failure.Reason);
        Assert.Equal([K("index.md")], report.Written);
        Assert.False(storage.Exists(K("a/index.md")));
        // The parent lists the directory, without the description of an index that was not written.
        Assert.Equal("# Subdirectories\n\n* [a](a/index.md)\n", Text(storage, "index.md"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void An_index_retries_a_commit_lock_timeout_within_its_attempt_budget(int timeouts)
    {
        var storage = Storage(("a.md", Doc("Note", "A", "A note.")), ("index.md", "# Old listing\n"));
        var key = K("index.md");
        var failure = new BundleWriteNotCommittedException(key, new TimeoutException());
        for (var n = 1; n <= timeouts; n++)
        {
            storage.FailWrite(n, failure);
        }

        var report = IndexGenerator.RegenerateIndexes(storage);

        var exhausted = timeouts == 3;
        var attempts = exhausted ? 3 : 2;
        Assert.Equal(attempts, storage.Calls.Count(c => c == "read index.md"));
        Assert.Equal(attempts, storage.Calls.Count(c => c == "write index.md IfMatch"));
        if (exhausted)
        {
            Assert.Empty(report.Written);
            Assert.Equal(failure.Message, Assert.Single(report.Failed).Reason);
            Assert.Equal("# Old listing\n", Text(storage, "index.md"));
        }
        else
        {
            Assert.True(report.Succeeded);
            Assert.Equal([key], report.Written);
            Assert.Contains("[A](a.md)", Text(storage, "index.md"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_provider_refusal_is_a_failure_in_the_report_and_a_silent_skip_for_the_string_overloads()
    {
        var refused = new BundleAccessRefusedException(K("a/index.md"), "secret-token=123 refused by the storage");
        var storage = Storage(("a/x.md", Doc("Note", "X", "x.")));
        storage.FailWrite(1, refused);

        var report = IndexGenerator.RegenerateIndexes(storage);

        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("a/index.md"), failure.Key);
        Assert.Equal("access to 'a/index.md' was refused by the provider", failure.Reason);
        Assert.Equal([K("index.md")], report.Written);

        var legacy = Storage(("a/x.md", Doc("Note", "X", "x.")));
        legacy.FailWrite(1, refused);
        var skipped = IndexGenerator.Regenerate(legacy, IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true);
        Assert.Empty(skipped.Failed);
        Assert.Equal([K("index.md")], skipped.Written);
    }

    [Fact]
    public void Any_other_failure_is_a_failure_in_the_report_and_ends_a_string_overload_run_as_before()
    {
        var storage = Storage(("a/x.md", Doc("Note", "X", "x.")));
        storage.FailWrite(1, new IOException("disk full at C:/secret/path"));
        var report = IndexGenerator.RegenerateIndexes(storage);
        Assert.Equal("I/O error while regenerating the index (IOException)", Assert.Single(report.Failed).Reason);
        Assert.Equal([K("index.md")], report.Written);

        var io = Storage(("a/x.md", Doc("Note", "X", "x.")));
        io.FailWrite(1, new IOException("disk full"));
        Assert.Equal("disk full", Assert.Throws<IOException>(() => IndexGenerator.Regenerate(io, IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true)).Message);
        Assert.False(io.Exists(K("index.md")));

        var conflicting = Storage(("a/x.md", Doc("Note", "X", "x.")));
        for (var n = 1; n <= 3; n++)
        {
            conflicting.FailWrite(n, new BundleWriteConflictException(K("a/index.md")));
        }

        var conflict = Assert.Throws<BundleWriteConflictException>(() => IndexGenerator.Regenerate(conflicting, IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true));
        Assert.Equal(BundleWriteConflictReason.ConditionFailed, conflict.Reason);
        Assert.False(conflicting.Exists(K("index.md")));
    }

    [Fact]
    public void An_unreadable_root_index_is_left_as_it_is_and_reported()
    {
        const string Malformed = "---\nokf_version: \"0.2\"\n# unterminated frontmatter block, no closing ---\n";
        var storage = Storage(("index.md", Malformed), ("a/x.md", Doc("Note", "X", "x.")));

        var report = IndexGenerator.RegenerateIndexes(storage);

        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("index.md"), failure.Key);
        Assert.Equal("the existing index.md could not be read or parsed, so it was left as it is", failure.Reason);
        Assert.Equal([K("a/index.md")], report.Written);
        Assert.Equal(Malformed, Text(storage, "index.md"));

        var locked = Storage(("a.md", Doc("Note", "A", "a.")), ("index.md", "# Knowledge\n")).FailReadOf("index.md", new IOException("locked"));
        Assert.Equal("the existing index.md could not be read or parsed, so it was left as it is", Assert.Single(IndexGenerator.RegenerateIndexes(locked).Failed).Reason);
        var legacy = IndexGenerator.Regenerate(Storage(("index.md", Malformed), ("a.md", Doc("Note", "A", "a."))), IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true);
        Assert.Empty(legacy.Written);
        Assert.Empty(legacy.Failed);
    }

    /// <summary>
    /// A root <c>index.md</c> whose first line only looks like a fence (<c>---</c> followed by
    /// blanks, indented, or after a byte-order mark) parses as a document without frontmatter
    /// (OKF v0.3 §4), so its <c>okf_version</c> is not read; rewriting it would drop the block
    /// the author meant, marker included. It is left as it is and reported like an unreadable
    /// root, the message naming line 1 and why, never the file's content; the string overloads
    /// skip it silently, as they skip an unreadable root.
    /// </summary>
    [Theory]
    [InlineData("--- \n", "has spaces or tabs after `---`")]
    [InlineData("---\t\t\r\n", "has spaces or tabs after `---`")]
    [InlineData("  ---\n", "is not at column 0")]
    [InlineData("\uFEFF---\n", "starts with a byte-order mark")]
    [InlineData("\uFEFF ---\n", "starts with a byte-order mark and is not at column 0")]
    public void A_root_index_whose_first_line_only_looks_like_a_fence_is_left_as_it_is_and_reported(string firstLine, string cause)
    {
        var root = firstLine + "okf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var storage = Storage(("index.md", root), ("a/x.md", Doc("Note", "X", "x.")));

        var report = IndexGenerator.RegenerateIndexes(storage);

        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("index.md"), failure.Key);
        Assert.Equal($"the existing index.md was left as it is: line 1 {cause}, so it opens no frontmatter; fix line 1 first", failure.Reason);
        Assert.DoesNotContain("okf_version", failure.Reason, StringComparison.Ordinal);
        Assert.Equal([K("a/index.md")], report.Written);
        Assert.Equal(root, RawText(storage, "index.md"));

        var legacyStorage = Storage(("index.md", root), ("a.md", Doc("Note", "A", "a.")));
        var legacy = IndexGenerator.Regenerate(legacyStorage, IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true);
        Assert.Empty(legacy.Written);
        Assert.Empty(legacy.Failed);
        Assert.Equal(root, RawText(legacyStorage, "index.md"));
    }

    /// <summary>
    /// Ruling R33: the lookalike is the first line that is not blank, not only line 1. Blank lines
    /// (a line of a lone byte-order mark among them) before a <c>---</c>, a non-breaking space
    /// around it, or a YAML comment after it, also demote the block to body text; the root is
    /// left as it is, the message naming the line and why, never the content.
    /// </summary>
    [Theory]
    [InlineData("\n---\n", "line 2 is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    [InlineData(" \t\r\n\r\n---\r\n", "line 3 is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    [InlineData("\uFEFF\n---\n", "line 2 is `---` after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    [InlineData("\n  --- \n", "line 2 is not at column 0 and comes after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`")]
    [InlineData("---\u00A0\n", "line 1 has blank characters other than spaces or tabs after `---`, so it opens no frontmatter; fix line 1 first")]
    [InlineData("--- \u00A0\n", "line 1 has blank characters other than spaces or tabs after `---`, so it opens no frontmatter; fix line 1 first")]
    [InlineData("\u00A0---\n", "line 1 is not at column 0, so it opens no frontmatter; fix line 1 first")]
    [InlineData("--- # c\n", "line 1 has a comment after `---`, so it opens no frontmatter; fix line 1 first")]
    [InlineData("---\t#c\r\n", "line 1 has a comment after `---`, so it opens no frontmatter; fix line 1 first")]
    public void A_root_index_whose_first_non_blank_line_only_looks_like_a_fence_is_left_as_it_is_and_reported(string opening, string problem)
    {
        var root = opening + "okf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var storage = Storage(("index.md", root), ("a/x.md", Doc("Note", "X", "x.")));

        var report = IndexGenerator.RegenerateIndexes(storage);

        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("index.md"), failure.Key);
        Assert.Equal("the existing index.md was left as it is: " + problem, failure.Reason);
        Assert.Equal([K("a/index.md")], report.Written);
        Assert.Equal(root, RawText(storage, "index.md"));

        var legacyStorage = Storage(("index.md", root), ("a.md", Doc("Note", "A", "a.")));
        var legacy = IndexGenerator.Regenerate(legacyStorage, IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true);
        Assert.Empty(legacy.Written);
        Assert.Empty(legacy.Failed);
        Assert.Equal(root, RawText(legacyStorage, "index.md"));
    }

    /// <summary>
    /// Root regeneration preserves a fence-like first non-blank line even without a YAML mapping (v0.3 §8.1).
    /// </summary>
    [Theory]
    [InlineData("\n---\n# meta\n'okf_version' : 1\n# Knowledge\n")]
    [InlineData("\n\n---\n\"okf_version\": 1\n")]
    [InlineData("\n---\nokf_version:\n  0.2\n")]
    [InlineData("\n---\n\nSome text\n")]
    [InlineData("\n---\n# Knowledge\n---\nokf_version: 1\n")]
    [InlineData("---#c\n# Knowledge\n")]
    [InlineData("----\n# Knowledge\n")]
    public void A_root_index_with_a_fence_prefix_and_no_parsed_frontmatter_is_left_as_it_is(string root)
    {
        var storage = Storage(("index.md", root), ("a/x.md", Doc("Note", "X", "x.")));

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.StartsWith("the existing index.md was left as it is: line ", Assert.Single(report.Failed).Reason, StringComparison.Ordinal);
        Assert.Equal(root, RawText(storage, "index.md"));
    }

    [Theory]
    [InlineData("\n", "\n \t\uFEFF---", "---")]
    [InlineData("\r\n", "\uFEFF\r\n\u00A0\uFEFF\t---\u00A0", "--- \t")]
    [InlineData("\r", " \t\r\u00A0\r\uFEFF \uFEFF---\t", null)]
    [InlineData("\n", "\n\n \uFEFF---  ", "---")]
    [InlineData("\r", "\uFEFF\r---", "---\t")]
    public void A_displaced_root_version_is_left_untouched_and_reported_even_with_version_insertion_enabled(
        string eol, string opening, string? closing)
    {
        var root = opening + eol + "okf_version: '0.2' # keep" + eol + (closing is null ? "" : closing + eol) + eol + "# Knowledge" + eol;
        Assert.False(OkfDocument.Parse(root).HasFrontmatterBlock);

        foreach (var version in new string?[] { null, "0.3" })
        {
            var storage = Storage(("index.md", root), ("a/x.md", Doc("Note", "X", "x.")));
            var report = IndexGenerator.RegenerateIndexes(storage, null, new IndexOptions { OkfVersionWhenAbsent = version });
            var failure = Assert.Single(report.Failed);
            Assert.Equal(K("index.md"), failure.Key);
            Assert.StartsWith("the existing index.md was left as it is: line ", failure.Reason, StringComparison.Ordinal);
            Assert.Equal([K("a/index.md")], report.Written);
            Assert.Equal(root, RawText(storage, "index.md"));
        }
    }

    /// <summary>
    /// A root without frontmatter can be regenerated when its first non-blank line has no fence prefix.
    /// </summary>
    [Theory]
    [InlineData("\n# Knowledge\n---\n")]
    [InlineData("\uFEFF# Knowledge\n")]
    [InlineData("-- text\n# Knowledge\n")]
    public void A_root_index_whose_first_non_blank_line_is_no_fence_lookalike_is_regenerated_as_before(string root)
    {
        var storage = Storage(("index.md", root), ("a.md", Doc("Note", "A", "a.")));

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.True(report.Succeeded);
        Assert.Equal([K("index.md")], report.Written);
        Assert.Equal("# Note\n\n* [A](a.md) - a.\n", Text(storage, "index.md"));
    }

    /// <summary>A root <c>index.md</c> without frontmatter whose first line is no fence of any kind is regenerated as before.</summary>
    [Fact]
    public void A_root_index_without_frontmatter_or_fence_is_regenerated_as_before()
    {
        var storage = Storage(("index.md", "# Knowledge\n---\n"), ("a.md", Doc("Note", "A", "a.")));

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.True(report.Succeeded);
        Assert.Equal([K("index.md")], report.Written);
        Assert.Equal("# Note\n\n* [A](a.md) - a.\n", Text(storage, "index.md"));
    }

    /// <summary>
    /// The final review's reproduction through the binary: <c>okf index</c> used to report
    /// success and rewrite the root without its block, <c>okf_version</c> included. It now
    /// writes the other indexes and leaves the root byte for byte, as for an unreadable root.
    /// </summary>
    [Fact]
    public void Okf_index_leaves_a_root_index_whose_first_line_only_looks_like_a_fence_as_it_is()
    {
        using var tmp = new TempDir();
        const string Root = "--- \nokf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var rootPath = tmp.Write("index.md", Root);
        tmp.Write("a/x.md", Doc("Note", "X", "x."));

        var r = TestPaths.Run(["index", tmp.Path]);

        Assert.Equal(0, r.Code);
        Assert.DoesNotContain("wrote " + rootPath, r.Out, StringComparison.Ordinal);
        Assert.Contains("wrote " + Path.Combine(tmp.Path, "a", "index.md"), r.Out, StringComparison.Ordinal);
        Assert.Equal(Root, File.ReadAllText(rootPath));
    }

    /// <summary>
    /// A new <c>index.md</c> is a creation like any other: the tree check of spec §2 runs before
    /// it, so an <c>index.md</c> that would also be the prefix of other keys is not written. The
    /// string overloads throw what the filesystem provider throws for a directory there.
    /// </summary>
    [Fact]
    public void A_new_index_that_would_make_the_tree_invalid_is_refused_before_it_is_written()
    {
        static InMemoryBundleProvider Conflicting() =>
            new InMemoryBundleProvider(BundleKeyConstraints.FileDirectoryConflict, canWrite: true)
                .Add("a/y.md", "---\ntype: Note\ntitle: Y\ndescription: y.\n---\n")
                .Add("a/index.md/x.md", "---\ntype: Note\ntitle: X\ndescription: x.\n---\n");
        var storage = Conflicting();

        var report = IndexGenerator.RegenerateIndexes(storage);

        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("a/index.md"), failure.Key);
        Assert.StartsWith("\"a/index.md\" cannot be created: objects exist under it", failure.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("write a/index.md MustNotExist", storage.Calls);
        Assert.Equal([K("a/index.md/index.md"), K("index.md")], report.Written);

        var thrown = Assert.Throws<BundleWriteConflictException>(() => IndexGenerator.Regenerate(Conflicting(), IndexGenerator.DefaultSynthesize, BundleLoadOptions.Default, legacy: true));
        Assert.Equal(BundleWriteConflictReason.NameUnavailable, thrown.Reason);
    }

    /// <summary>
    /// The first of the two cases where the string overloads throw <c>BundleWriteConflictException</c>
    /// (<c>NameUnavailable</c>) for a name the storage cannot hold: a directory named <c>index.md</c>
    /// with files under it, where the index of its parent must go. The write over a directory threw
    /// <c>UnauthorizedAccessException</c>; the creation is now refused before any write, as the name
    /// cannot hold an object. The indexes written before it stay written. The other case, a file whose
    /// name differs from <c>index.md</c> only in case, is pinned by
    /// <see cref="On_a_volume_that_folds_case_a_case_variant_of_index_md_ends_the_run_and_is_never_written_through"/>.
    /// </summary>
    [Fact]
    public void On_the_filesystem_a_directory_named_index_md_ends_the_run_with_a_conflict()
    {
        using var tmp = new TempDir();
        tmp.Write("x/a.md", Doc("Note", "A", "a."));
        tmp.Write("x/index.md/b.md", Doc("Note", "B", "b."));

        var thrown = Assert.Throws<BundleWriteConflictException>(() => IndexGenerator.RegenerateIndexes(tmp.Path));

        Assert.Equal(BundleWriteConflictReason.NameUnavailable, thrown.Reason);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "x", "index.md", "index.md")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "index.md")));
    }

    /// <summary>
    /// Whether the volume of the temporary directory folds case: an <c>Index.md</c> created there
    /// is also found under the name <c>index.md</c> (NTFS and the default macOS volume do, ext4 does
    /// not). Decided at run time, never from the operating system's name.
    /// </summary>
    private static bool VolumeFoldsCase()
    {
        using var probe = new TempDir();
        probe.Write("Index.md", "x");
        return File.Exists(Path.Combine(probe.Path, "index.md"));
    }

    /// <summary>The names, as spelled on disk, of the entries of <paramref name="dir"/>.</summary>
    private static string[] OnDiskNames(string dir) =>
        [.. Directory.GetFileSystemEntries(dir).Select(e => Path.GetFileName(e)).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The second case where the string overloads throw <c>BundleWriteConflictException</c>
    /// (<c>NameUnavailable</c>), and a deliberate one (fail closed): on a volume that folds case, a
    /// file whose name differs from <c>index.md</c> only in case (a root <c>Index.md</c>, or
    /// <c>sub/Index.md</c>) is the entry the index to create would be confused with, so the run ends
    /// there. The file is never written through (it used to be overwritten, after being listed as a
    /// document in its own index), keeps its bytes and its spelling, and the indexes of the
    /// directories processed before it stay written.
    /// </summary>
    [SkippableTheory]
    [InlineData("Index.md", "notes/a.md")]
    [InlineData("sub/Index.md", "sub/x.md")]
    public void On_a_volume_that_folds_case_a_case_variant_of_index_md_ends_the_run_and_is_never_written_through(string variant, string concept)
    {
        Skip.IfNot(VolumeFoldsCase(), "this volume does not fold case, so a case variant of index.md is a different entry");
        using var tmp = new TempDir();
        var variantPath = tmp.Write(variant, "# Mine\n");
        tmp.Write(concept, Doc("Note", "A", "a."));
        var before = File.ReadAllBytes(variantPath);
        var dir = Path.GetDirectoryName(variantPath)!;
        var namesBefore = OnDiskNames(dir);

        var thrown = Assert.Throws<BundleWriteConflictException>(() => IndexGenerator.RegenerateIndexes(tmp.Path));

        Assert.Equal(BundleWriteConflictReason.NameUnavailable, thrown.Reason);
        Assert.Equal(before, File.ReadAllBytes(variantPath));
        Assert.Equal(namesBefore, OnDiskNames(dir));
        Assert.Contains("Index.md", OnDiskNames(dir));
        Assert.DoesNotContain("index.md", OnDiskNames(dir));
        if (variant == "Index.md")
        {
            // notes is deeper than the root, so it was processed (and written) before the failure.
            Assert.True(File.Exists(Path.Combine(tmp.Path, "notes", "index.md")));
        }
        else
        {
            // sub is the deepest directory, so the run ended before anything was written.
            Assert.False(File.Exists(Path.Combine(tmp.Path, "index.md")));
        }
    }

    /// <summary>
    /// The exit-code surface of the same case: <c>okf index</c> ends with exit 1 and the single
    /// line <c>error: '…index.md' cannot be stored under that name: …</c> on stderr, and the case
    /// variant keeps its bytes.
    /// </summary>
    [SkippableTheory]
    [InlineData("Index.md", "notes/a.md", "'index.md'")]
    [InlineData("sub/Index.md", "sub/x.md", "'sub/index.md'")]
    public void On_a_volume_that_folds_case_okf_index_fails_with_exit_1_on_a_case_variant_of_index_md(string variant, string concept, string quotedKey)
    {
        Skip.IfNot(VolumeFoldsCase(), "this volume does not fold case, so a case variant of index.md is a different entry");
        using var tmp = new TempDir();
        var variantPath = tmp.Write(variant, "# Mine\n");
        tmp.Write(concept, Doc("Note", "A", "a."));
        var before = File.ReadAllBytes(variantPath);

        var r = TestPaths.Run(["index", tmp.Path]);

        Assert.Equal(1, r.Code);
        Assert.StartsWith($"error: {quotedKey} cannot be stored under that name: ", r.Err, StringComparison.Ordinal);
        Assert.Single(r.Err.TrimEnd('\n').Split('\n'));
        Assert.Equal(before, File.ReadAllBytes(variantPath));
    }

    /// <summary>
    /// A <c>sub/Index.md</c> on a volume that does not fold case. Before lot 6 the two names were
    /// distinct objects and the generated <c>index.md</c> was written next to the variant. Since lot 6
    /// (OKF v0.3 §6) writers reject a new case-only sibling under every key policy, on every volume:
    /// the run ends with <c>NameUnavailable</c>, as on a volume that folds case, and the variant
    /// keeps its bytes and nothing is written.
    /// </summary>
    [SkippableFact]
    public void On_a_volume_that_does_not_fold_case_a_case_variant_of_index_md_still_ends_the_run()
    {
        Skip.If(VolumeFoldsCase(), "this volume folds case: see the case-variant test above");
        using var tmp = new TempDir();
        var variantPath = tmp.Write("sub/Index.md", "# Mine\n");
        tmp.Write("sub/x.md", Doc("Note", "X", "x."));
        var before = File.ReadAllBytes(variantPath);

        var thrown = Assert.Throws<BundleWriteConflictException>(() => IndexGenerator.RegenerateIndexes(tmp.Path));

        Assert.Equal(BundleWriteConflictReason.NameUnavailable, thrown.Reason);
        Assert.Equal(before, File.ReadAllBytes(variantPath));
        Assert.Equal(["Index.md", "x.md"], OnDiskNames(Path.Combine(tmp.Path, "sub")));
        Assert.False(File.Exists(Path.Combine(tmp.Path, "index.md")));
    }

    /// <summary>
    /// Spec §11, "Dossiers vides" (D2): a directory with no file under it, at any depth, no longer
    /// appears in its parent's index; one that holds only non-<c>.md</c> files still does.
    /// </summary>
    [Fact]
    public void An_empty_directory_is_no_longer_referenced_but_one_holding_only_non_markdown_files_still_is()
    {
        using var tmp = new TempDir();
        tmp.Write("notes/a.md", Doc("Note", "A", "a."));
        tmp.Write("assets/logo.png", "png");
        Directory.CreateDirectory(Path.Combine(tmp.Path, "empty"));
        Directory.CreateDirectory(Path.Combine(tmp.Path, "nested", "deeper"));

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal([Path.Combine(tmp.Path, "notes", "index.md"), Path.Combine(tmp.Path, "index.md")], written);
        Assert.Equal(
            "# Subdirectories\n\n* [assets](assets/index.md)\n* [notes](notes/index.md) - a.\n",
            File.ReadAllText(Path.Combine(tmp.Path, "index.md")));
    }

    /// <summary>
    /// No listing follows a link (the provider's walk skips it), so a directory whose only entries
    /// are symlinks or junctions holds no object and is not referenced either. Before the provider
    /// it was, being a real directory.
    /// </summary>
    [SkippableFact]
    public void A_directory_holding_only_links_is_not_referenced()
    {
        using var external = new TempDir();
        external.Write("a.md", Doc("Note", "A", "a."));
        using var tmp = new TempDir();
        tmp.Write("notes/n.md", Doc("Note", "N", "n."));
        Skip.IfNot(tmp.TryCreateJunctionToExternalDir(Path.Combine("onlylinks", "j"), external.Path), "neither a junction nor a directory symlink can be created here");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal("# Subdirectories\n\n* [notes](notes/index.md) - n.\n", File.ReadAllText(Path.Combine(tmp.Path, "index.md")));
    }

    /// <summary>
    /// Spec §11, "<c>Synthesize</c>": the string overload passes the directory relative to the
    /// root with the OS separator, as <c>Path.GetRelativePath</c> did (<c>a\b</c> on Windows); the
    /// provider overload passes the key prefix, <c>a/b</c>, on every OS.
    /// </summary>
    [Fact]
    public void Synthesize_gets_the_os_separator_from_the_string_overload_and_a_slash_from_the_provider_overload()
    {
        var files = new[] { ("a/b/x.md", Doc("Note", "X", "x.")), ("a/b/y.md", Doc("Note", "Y", "y.")) };
        using var tmp = new TempDir();
        foreach (var (key, text) in files)
        {
            tmp.Write(key, text);
        }

        var fromString = new List<string>();
        IndexGenerator.RegenerateIndexesWith(tmp.Path, (dir, children) =>
        {
            fromString.Add(dir);
            return "s";
        });
        var fromProvider = new List<string>();
        IndexGenerator.RegenerateIndexesWith(Storage(files), (dir, children) =>
        {
            fromProvider.Add(dir);
            return "s";
        });

        Assert.Equal([Path.Combine("a", "b")], fromString);
        Assert.Equal(OperatingSystem.IsWindows() ? "a" + (char)92 + "b" : "a/b", fromString[0]); // 92: a backslash
        Assert.Equal(["a/b"], fromProvider);
    }

    /// <summary>
    /// The run's key policy covers the index keys it produces (external review, F1): a host
    /// validator refusing <c>a/index.md</c> makes that index a failure in the report of both
    /// provider overloads, and a silent skip under the <c>string</c> overloads' contract. It is
    /// never read nor written, whether it would be created or replaced; the others are written.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_index_the_key_policy_refuses_is_neither_read_nor_written(bool exists)
    {
        const string Old = "# Note\n\n* [old](x.md)\n";
        const string Reason = "index.md cannot be written under the bundle's key policy: index excluded by host";
        var options = new BundleLoadOptions { ExtraKeyValidators = [k => k.ToString() == "a/index.md" ? "index excluded by host" : null] };
        InMemoryBundleProvider Make() => exists
            ? Storage(("a/x.md", Doc("Note", "X", "x.")), ("a/index.md", Old))
            : Storage(("a/x.md", Doc("Note", "X", "x.")));
        static bool Touches(string call) => call.Contains("a/index.md", StringComparison.Ordinal);

        var storage = Make();
        var report = IndexGenerator.RegenerateIndexes(storage, options);
        var failure = Assert.Single(report.Failed);
        Assert.Equal(K("a/index.md"), failure.Key);
        Assert.Equal(Reason, failure.Reason);
        Assert.Equal([K("index.md")], report.Written);
        Assert.DoesNotContain(storage.Calls, Touches);

        var synthesized = Make();
        var withSynthesize = IndexGenerator.RegenerateIndexesWith(synthesized, IndexGenerator.DefaultSynthesize, options);
        Assert.Equal(Reason, Assert.Single(withSynthesize.Failed).Reason);
        Assert.DoesNotContain(synthesized.Calls, Touches);

        var legacy = Make();
        var skipped = IndexGenerator.Regenerate(legacy, IndexGenerator.DefaultSynthesize, options, legacy: true);
        Assert.Empty(skipped.Failed);
        Assert.Equal([K("index.md")], skipped.Written);
        Assert.DoesNotContain(legacy.Calls, Touches);
        if (exists)
        {
            Assert.Equal(Old, Text(legacy, "a/index.md"));
        }
        else
        {
            Assert.False(legacy.Exists(K("a/index.md")));
        }
    }
}
