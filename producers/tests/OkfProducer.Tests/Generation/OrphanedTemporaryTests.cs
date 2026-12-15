// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using OKF4net;
using OKF4net.Providers;
using OkfProducer.Core.CodeGraph;
using OkfProducer.Core.Generation;
using OkfProducer.Tests.TestSupport;

namespace OkfProducer.Tests.Generation;

/// <summary>
/// #219: <c>FileSystemBundleProvider</c> can leave a <c>.okf-write-&lt;32 hex&gt;.tmp</c> behind (a
/// crash, a Windows <c>ReplaceFile</c> that failed half-way, an unknown write outcome). The producer
/// ignores such an orphan where it used to take it for bundle content -- and never deletes one that
/// sits in the bundle, because it may be the only copy of the content that write carried.
/// </summary>
public class OrphanedTemporaryTests
{
    private const string SharedSource = "src/T.cs";
    private const string A = "code/csharp/n/t/a";
    private const string B = "code/csharp/n/u/b";

    private static readonly string Orphan = ".okf-write-" + new string('a', 32) + ".tmp";

    [Fact]
    public void A_target_holding_only_orphans_counts_as_empty_and_keeps_them()
    {
        using var tmp = new Layout();
        var atRoot = tmp.Plant(Orphan);
        var nested = tmp.Plant("code/csharp/" + Orphan);

        var result = tmp.Write([A], WritePolicy.RequireEmpty);

        Assert.Equal(1, result.Written);
        Assert.True(File.Exists(atRoot));
        Assert.True(File.Exists(nested));
        Assert.Contains(result.Notes, n => n.Contains(Orphan, StringComparison.Ordinal)
            && n.Contains("code/csharp/" + Orphan, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("notes.md")]
    [InlineData(".okf-write-short.tmp")]
    [InlineData("code/draft.tmp")]
    public void A_target_holding_anything_else_beside_an_orphan_is_still_not_empty(string other)
    {
        using var tmp = new Layout();
        tmp.Plant(Orphan);
        tmp.Plant(other);

        Assert.Throws<InvalidOperationException>(() => tmp.Write([A], WritePolicy.RequireEmpty));
    }

    [Fact]
    public void A_target_holding_an_empty_directory_is_still_not_empty()
    {
        // The refusal is lifted for orphans only. An empty directory was "not empty" before this rule
        // and stays so.
        using var tmp = new Layout();
        Directory.CreateDirectory(Path.Combine(tmp.Bundle, "somebody"));

        Assert.Throws<InvalidOperationException>(() => tmp.Write([A], WritePolicy.RequireEmpty));
    }

    [Fact]
    public void A_pruned_directory_holding_an_orphan_replaces_its_stale_index_and_keeps_the_orphan()
    {
        using var tmp = new Layout();
        tmp.Write([A, B]);
        var index = Path.Combine(tmp.Bundle, "code", "csharp", "n", "u", "index.md");
        Assert.True(File.Exists(index));
        var orphan = tmp.Plant("code/csharp/n/u/" + Orphan);

        var result = tmp.Write([A]);

        Assert.Equal([B], result.Pruned.Select(id => id.ToString()));
        Assert.True(File.Exists(orphan));

        // The index listed a concept that no longer exists. The directory stays only for the orphan,
        // with an index that lists nothing.
        Assert.Equal("# Subdirectories\n", File.ReadAllText(index));
        Assert.Contains(result.Notes, n => n.Contains("code/csharp/n/u/" + Orphan, StringComparison.Ordinal));
        Assert.Empty(Bundle.Load(tmp.Bundle).BrokenLinks());
    }

    [Fact]
    public void An_orphan_deep_below_does_not_leave_a_stale_index_on_the_directories_above_it()
    {
        using var tmp = new Layout();
        tmp.Write([A, B]);
        var orphan = tmp.Plant("code/csharp/n/u/" + Orphan);

        tmp.Write([]);

        Assert.True(File.Exists(orphan));
        Assert.False(Directory.Exists(Path.Combine(tmp.Bundle, "code", "csharp", "n", "t")));
        AssertNoIndexListsAMissingFile(tmp.Bundle);
    }

    [Fact]
    public void A_directory_kept_for_an_orphan_is_never_a_dead_link_in_its_parents_index()
    {
        // The parent is re-indexed here, because a sibling concept survives. IndexGenerator skips the
        // temporary (a dot name) and lists a subdirectory only for what it holds besides -- so the
        // kept directory is listed through an index of its own, written before the regeneration.
        using var tmp = new Layout();
        tmp.Write([A, B]);
        tmp.Plant("code/csharp/n/u/" + Orphan);

        tmp.Write([A]);

        var parent = File.ReadAllText(Path.Combine(tmp.Bundle, "code", "csharp", "n", "index.md"));
        Assert.Contains("(u/index.md)", parent, StringComparison.Ordinal);
        AssertNoIndexListsAMissingFile(tmp.Bundle);
        Assert.DoesNotContain(
            "b.md",
            File.ReadAllText(Path.Combine(tmp.Bundle, "code", "csharp", "n", "u", "index.md")),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The indexes the producer leaves around a directory kept for an orphan are the ones `okf index`
    /// writes over the same tree: a later regeneration changes none of them. Before, the kept
    /// directory's index was written after the regeneration, which had skipped the directory (it held
    /// only a dot name), so the next `okf index` added it to its parent's index.
    /// </summary>
    [Fact]
    public void The_indexes_around_a_directory_kept_for_an_orphan_are_what_okf_index_writes()
    {
        using var tmp = new Layout();
        tmp.Write([A, B]);
        tmp.Plant("code/csharp/n/u/" + Orphan);
        tmp.Write([A]);
        var before = Indexes(tmp.Bundle);

        IndexGenerator.RegenerateIndexes(tmp.Bundle);

        Assert.Equal(before, Indexes(tmp.Bundle));

        static SortedDictionary<string, string> Indexes(string bundle) =>
            new(Directory.EnumerateFiles(bundle, "index.md", SearchOption.AllDirectories)
                .ToDictionary(p => Path.GetRelativePath(bundle, p), File.ReadAllText), StringComparer.Ordinal);
    }

    [Fact]
    public void A_nested_orphan_in_a_target_accepted_as_empty_is_not_a_dead_link_either()
    {
        using var tmp = new Layout();
        tmp.Plant("code/csharp/stray/deeper/" + Orphan);

        tmp.Write([A], WritePolicy.RequireEmpty);

        AssertNoIndexListsAMissingFile(tmp.Bundle);
    }

    [DenyAceFact]
    public void A_directory_that_cannot_be_listed_does_not_abort_the_run_after_the_prune_windows() =>
        AssertAnUnlistableDirectoryDoesNotLoseTheManifest(path => DenyAce.Deny(path, isDirectory: true));

    [UnixPermissionFact]
    public void A_directory_that_cannot_be_listed_does_not_abort_the_run_after_the_prune_posix() =>
        AssertAnUnlistableDirectoryDoesNotLoseTheManifest(UnixPermission.DenyAll);

    [DenyAceFact]
    public void An_unlistable_directory_in_the_target_is_reported_as_not_empty_windows() =>
        AssertAnUnlistableDirectoryMeansNotEmpty(path => DenyAce.Deny(path, isDirectory: true));

    [UnixPermissionFact]
    public void An_unlistable_directory_in_the_target_is_reported_as_not_empty_posix() =>
        AssertAnUnlistableDirectoryMeansNotEmpty(UnixPermission.DenyAll);

    private static void AssertAnUnlistableDirectoryDoesNotLoseTheManifest(Func<string, IDisposable> deny)
    {
        using var tmp = new Layout();
        tmp.Write([A, B]);
        var locked = Path.Combine(tmp.Bundle, "code", "csharp", "n", "u", "locked");
        Directory.CreateDirectory(locked);
        using var denied = deny(locked);

        // IndexGenerator refuses a directory it cannot list, as it did before this rule; what matters
        // is that the run reaches it with the prune recorded rather than dying in the cleanup first.
        var thrown = Record.Exception(() => tmp.Write([A]));

        Assert.False(File.Exists(Path.Combine(tmp.Bundle, "code", "csharp", "n", "u", "b.md")));
        Assert.Equal([A], GenerationManifest.TryRead(tmp.Bundle)!.ConceptIds);
        Assert.DoesNotContain(
            nameof(BundleWriter) + ".RemoveEmptyDirectories", thrown?.StackTrace ?? string.Empty, StringComparison.Ordinal);
    }

    private static void AssertAnUnlistableDirectoryMeansNotEmpty(Func<string, IDisposable> deny)
    {
        using var tmp = new Layout();
        var locked = Path.Combine(tmp.Bundle, "locked");
        Directory.CreateDirectory(locked);
        using var denied = deny(locked);

        var refusal = Assert.Throws<InvalidOperationException>(() => tmp.Write([A], WritePolicy.RequireEmpty));

        Assert.Contains("is not empty", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>Every <c>(target.md)</c> in every <c>index.md</c> of the bundle names a file that is there.</summary>
    private static void AssertNoIndexListsAMissingFile(string bundle)
    {
        foreach (var index in Directory.EnumerateFiles(bundle, "index.md", SearchOption.AllDirectories))
        {
            foreach (Match link in Regex.Matches(File.ReadAllText(index), @"\]\(([^)]+\.md)\)"))
            {
                var target = Path.Combine(Path.GetDirectoryName(index)!, link.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(target), $"{Path.GetRelativePath(bundle, index)} lists '{link.Groups[1].Value}', which is not there.");
            }
        }
    }

    [Fact]
    public void An_orphan_left_in_staging_never_reaches_the_bundle()
    {
        using var tmp = new Layout();
        var concepts = new PlantingList([Concept(A)], () =>
        {
            var staging = Assert.Single(Directory.GetDirectories(tmp.Root, ".okfgen-staging-*"));
            File.WriteAllText(Path.Combine(staging, Orphan), "half a concept");
        });

        var result = new BundleWriter().Write(tmp.Bundle, concepts, WritePolicy.Update, tmp.Repo);

        Assert.Empty(Directory.EnumerateFiles(tmp.Bundle, "*.tmp", SearchOption.AllDirectories));
        Assert.True(File.Exists(Path.Combine(tmp.Bundle, "code", "csharp", "n", "t", "a.md")));
        Assert.Contains(result.Notes, n => n.Contains(Orphan, StringComparison.Ordinal));
    }

    [Fact]
    public void The_producer_recognises_exactly_the_names_the_provider_gives_its_temporaries()
    {
        // The pattern is internal to OKF4net, so the producer holds its own copy. This is what makes
        // that copy a checked one: it asks the library's own predicate, through reflection, about
        // every shape below and about a name built from the library's own prefix and suffix.
        const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
        var provider = typeof(FileSystemBundleProvider);
        var prefix = (string)provider.GetField("TemporaryPrefix", Hidden)!.GetRawConstantValue()!;
        var suffix = (string)provider.GetField("TemporarySuffix", Hidden)!.GetRawConstantValue()!;
        var isTemporary = provider.GetMethod("IsTemporaryName", Hidden)!;

        var hex = "0123456789abcdef0123456789abcdef";
        string[] names =
        [
            prefix + hex + suffix,
            prefix + hex[1..] + suffix,
            prefix + hex + "0" + suffix,
            prefix + hex.ToUpperInvariant() + suffix,
            prefix + new string('g', 32) + suffix,
            prefix.ToUpperInvariant() + hex + suffix,
            prefix + hex + ".TMP",
            "x" + prefix + hex + suffix,
            prefix + hex + suffix + ".md",
            "index.md",
            string.Empty,
        ];

        Assert.True((bool)isTemporary.Invoke(null, [names[0]])!);
        foreach (var name in names)
        {
            Assert.True(
                (bool)isTemporary.Invoke(null, [name])! == BundlePaths.IsWriterTemporary(name),
                $"the producer and OKF4net disagree about '{name}'.");
        }
    }

    private static GeneratedConcept Concept(string id) =>
        new(ConceptId.Parse(id),
            OkfDocumentBuilder.ForType("C# Member").Title(id).Description("d").Body($"# {id}\n\ngenerated\n").Build())
        {
            SourceFiles = [SharedSource],
        };

    /// <summary>A bundle directory beside a repository, both under one root a test owns.</summary>
    private sealed class Layout : IDisposable
    {
        public Layout()
        {
            Root = Path.Combine(Path.GetTempPath(), "okfproducer-orphan-" + Guid.NewGuid());
            Bundle = Path.Combine(Root, "bundle");
            Repo = Path.Combine(Root, "repo");
            Directory.CreateDirectory(Bundle);
            Directory.CreateDirectory(Path.Combine(Repo, "src"));
            File.WriteAllText(Path.Combine(Repo, "src", "T.cs"), string.Empty);
        }

        public string Root { get; }

        public string Bundle { get; }

        public string Repo { get; }

        public string Plant(string relative)
        {
            var path = Path.Combine(Bundle, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "planted");
            return path;
        }

        public WriteResult Write(IReadOnlyList<string> ids, WritePolicy policy = WritePolicy.Update)
        {
            var concepts = ids.Select(Concept).ToList();
            var status = new RunStatus(true, [(SharedSource, FileStatus.Extracted)]);
            var manifest = GenerationManifest.ForRun("code", concepts, status, ScopeOptions.Default);

            return new BundleWriter().Write(Bundle, concepts, policy, Repo, manifest, status);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    /// <summary>Runs <paramref name="afterLast"/> once the writer has staged every item, before it commits.</summary>
    private sealed class PlantingList(IReadOnlyList<GeneratedConcept> items, Action afterLast) : IReadOnlyList<GeneratedConcept>
    {
        public int Count => items.Count;

        public GeneratedConcept this[int index] => items[index];

        public IEnumerator<GeneratedConcept> GetEnumerator()
        {
            foreach (var item in items)
            {
                yield return item;
            }

            afterLast();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
