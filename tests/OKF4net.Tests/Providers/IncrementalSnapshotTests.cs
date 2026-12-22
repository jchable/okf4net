// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using System.Text;
using OKF4net.Providers;

namespace OKF4net.Tests.Providers;

public sealed class IncrementalSnapshotTests
{
    private const string Frontmatter = "type: Note\ntitle: Note\ndescription: A note.\n";
    private static readonly FixedClock Clock = new(new DateOnly(2026, 12, 21));

    [Fact]
    public async Task A_default_handle_does_no_verification_io_before_notifying()
    {
        var storage = new CountingProvider(new InMemoryBundleProvider(canWrite: true) { IncludeListingVersions = true }
            .Add("a.md", Doc("old a\n")));
        using var handle = new BundleHandle(storage);
        _ = await handle.GetCurrentAsync();
        storage.ResetCounts();
        var staleInCallback = false;
        var writer = new BundleConceptWriter(handle, () => staleInCallback = handle.IsStale);

        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n"));

        Assert.True(staleInCallback);
        Assert.Equal(0, storage.Listings);
        Assert.Equal(0, storage.TokenReads);
    }

    [Fact]
    public async Task A_same_length_external_edit_with_unversioned_listing_entries_invalidates_before_notifying()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("a.md", Doc("old a\n")).Add("b.md", Doc("old b\n"));
        using var handle = new BundleHandle(storage, publishOwnWrites: true, refreshPolicy: BundleRefreshPolicy.OnAccess);
        _ = await handle.GetCurrentAsync();
        storage.BeforeNextWrite(p => p.Add("b.md", Doc("new b\n")));
        var staleInCallback = false;
        var writer = new BundleConceptWriter(handle, () => staleInCallback = handle.IsStale);

        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n"));

        var current = await handle.GetCurrentAsync();
        Assert.Equal("new b", current.Get(ConceptId.Parse("b"))!.Document.Body);
        Assert.True(staleInCallback);
        var reloaded = await Bundle.LoadAsync(storage);
        Assert.Equal(reloaded.Version, current.Version);
        Assert.Equal(reloaded.EstimatedMemoryBytes, current.EstimatedMemoryBytes);
    }

    [Theory]
    [InlineData(BundleBodyStorageMode.Compact)]
    [InlineData(BundleBodyStorageMode.Evictable)]
    public async Task Nondefault_body_storage_invalidates_and_reloads_after_a_write(BundleBodyStorageMode mode)
    {
        var storage = new CountingProvider(new InMemoryBundleProvider(canWrite: true) { IncludeListingVersions = true }
            .Add("a.md", Doc("old a\n"))
            .Add("b.md", Doc("old b\n")));
        var options = new BundleLoadOptions
        {
            BodyOptions = new BundleBodyOptions { Storage = mode },
            MemoryCeilingBytes = 1_000_000,
        };
        using var handle = new BundleHandle(storage, publishOwnWrites: true, options);
        var original = await handle.GetCurrentAsync();
        storage.ResetCounts();
        var staleInCallback = false;
        var writer = new BundleConceptWriter(handle, () => staleInCallback = handle.IsStale);

        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n"));

        Assert.Equal(0, storage.TokenReads);
        Assert.Equal(0, storage.Listings);
        Assert.True(staleInCallback);
        var reloaded = await handle.GetCurrentAsync();
        Assert.Equal(1, storage.Listings);
        Assert.Equal(mode, reloaded.Options.BodyOptions?.Storage);
        Assert.NotSame(original.Get(ConceptId.Parse("b")), reloaded.Get(ConceptId.Parse("b")));
        Assert.Same(reloaded, await handle.GetCurrentAsync());
        Assert.Equal("new a", await reloaded.Get(ConceptId.Parse("a"))!.Document.GetBodyAsync());
    }

    [Fact]
    public async Task A_versioned_listing_publishes_the_committed_write_before_notifying()
    {
        var storage = new InMemoryBundleProvider(canWrite: true) { IncludeListingVersions = true }
            .Add("a.md", Doc("old a\n"))
            .Add("b.md", Doc("old b\n"));
        using var handle = new BundleHandle(storage, publishOwnWrites: true);
        var original = await handle.GetCurrentAsync();
        Bundle? inCallback = null;
        var writer = new BundleConceptWriter(handle, () => inCallback = handle.Current);

        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n"));

        Assert.False(handle.IsStale);
        var current = await handle.GetCurrentAsync();
        Assert.Same(current, inCallback);
        Assert.Same(original.Get(ConceptId.Parse("b")), current.Get(ConceptId.Parse("b")));
        await AssertEquivalentAsync(await LoadForPublicationAsync(storage), current, []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Seeded_writes_match_a_full_load_after_every_commit(bool counting)
    {
        for (var seed = 0; seed < 100; seed++)
        {
            var random = new Random(seed);
            var caseName = random.Next(2) == 0 ? "Case" : "case";
            var renamed = caseName == "Case" ? "case" : "Case";
            const string Target = "café #";
            const string Twin = "cafe\u0301 #";
            const string TargetLink = "caf%C3%A9%20%23.md";
            const string TwinLink = "cafe%CC%81%20%23.md";
            var memory = new InMemoryBundleProvider(canWrite: true) { IncludeListingVersions = true }
                .Add("stable.md", Doc("[sub](sub) [self](stable.md) [explicit directory](sub/)\n"))
                .Add("notes/from.md", Doc($"[target](../{TargetLink})\n", $"status: deprecated\nsuperseded_by: ../{TargetLink}\n"))
                .Add("notes/compute.md", Computation("first.sql", "check.py"))
                .Add("notes/pinned.md", Computation("/first.sql", "/check.py"))
                .Add("first.sql", "select 1\n")
                .Add("check.py", "pass\n");
            if (seed % 2 == 0)
            {
                memory.Add("index.md", "---\nokf_version: '0.2'\n---\n\n# Bundle\n");
            }

            var counter = counting ? new CountingProvider(memory) : null;
            IBundleProvider storage = counter is null ? memory : counter;
            using var handle = new BundleHandle(storage, publishOwnWrites: true);
            var writer = new BundleConceptWriter(handle);
            var previous = await handle.GetCurrentAsync();
            var stable = ConceptId.Parse("stable");
            var from = ConceptId.Parse("notes/from");
            var target = ConceptId.Parse(Target);
            Assert.Equal(LinkTargetKind.Missing, previous.LinksFrom(stable)[0].TargetKind);
            Assert.Equal(stable, previous.LinksFrom(stable)[1].Target);
            Assert.Equal(LinkTargetKind.Directory, previous.LinksFrom(stable)[2].TargetKind);
            Assert.Equal(BundleKey.Parse("first.sql"),
                previous.ExecutableResources[ConceptId.Parse("notes/compute")].Computation.Key);

            var creations = new[] { Target, Twin, caseName, "sub/new" };
            random.Shuffle(creations);
            foreach (var id in creations)
            {
                await Write(id, $"{random.Next()}\n", id == Target
                    ? "status: deprecated\nsuperseded_by: notes/from.md\n"
                    : "");
            }

            Assert.Equal(LinkTargetKind.Directory, previous.LinksFrom(stable)[0].TargetKind);
            Assert.True(previous.Contains(target));
            Assert.True(previous.Contains(ConceptId.Parse(Twin)));
            Assert.Equal(ReplacementReason.Cycle, previous.ReplacementOf(from).Reason);

            await Verify("stable.md", async () =>
                Assert.StartsWith("Written", await writer.AppendToConceptAtomicAsync("stable", Frontmatter,
                    body => $"{body}\n[twin]({TwinLink}) [target]({TargetLink})\n")));
            await Verify("stable.md", async () =>
            {
                var result = await writer.RecordVerificationsAsync(["stable"], "human:reviewer", "2026-12-21T00:00:00Z");
                Assert.True(result.Recorded, result.Message);
            });
            await Verify("log.md", async () =>
                Assert.StartsWith("Appended", await writer.AppendLogAsync("Update", "A change.", Clock.Today)), creation: true);
            await Write("notes/from", $"[target](../{TargetLink})\n", "sources: [{ resource: /first.sql }]\n");
            Assert.Equal(ReplacementReason.None, previous.ReplacementOf(from).Reason);
            await RawCommit("first.sql", $"select {random.Next()}\n");

            // The producer writer only accepts valid concepts and has no delete or index API.
            // Simulate those storage commits explicitly to exercise derivation for those transitions too.
            await RawCommit(Target + ".md", "Untyped\n");
            Assert.Equal(LinkTargetKind.NonConceptFile, previous.LinksFrom(from)[0].TargetKind);
            await Write(Target, "Concept again.\n", "status: deprecated\nsuperseded_by: notes/from.md\n");
            await RawCommit("notes/from.md", null);
            Assert.Equal(ReplacementReason.Missing, previous.ReplacementOf(target).Reason);
            await RawCommit(Target + ".md", null);
            Assert.Contains((stable, TargetLink), previous.BrokenLinks());
            await RawCommit(caseName + ".md", null);
            await Write(renamed, "Renamed.\n");
            await RawCommit(renamed + ".md", "---\ntype: [\n---\n");
            await RawCommit("notes/index.md", "# Notes\n");
            await RawCommit("index.md", $"---\nokf_version: '0.3'\ntitle: Bundle\ncustom: ['{seed}', true]\n---\n\n# Bundle\n");
            Assert.Equal(ExecutableResourceState.Missing, previous.ExecutableResources[ConceptId.Parse("notes/compute")].Computation.State);
            await RawCommit("index.md", null);
            Assert.Equal(BundleKey.Parse("first.sql"),
                previous.ExecutableResources[ConceptId.Parse("notes/compute")].Computation.Key);

            Task Write(string id, string body, string fields = "") =>
                Verify(id + ".md", async () =>
                    Assert.StartsWith("Written", await writer.WriteConceptAsync(id, Frontmatter + fields, body)),
                    creation: !previous.ObjectVersions.ContainsKey(ConceptId.Parse(id).ToKey()));

            Task RawCommit(string name, string? content) => Verify(name, async () =>
            {
                using (await writer.EnterWriteLockAsync(CancellationToken.None))
                {
                    var before = await handle.PrepareWriteAsync(CancellationToken.None);
                    Assert.NotNull(before);
                    await CommitAsync(handle, before, BundleKey.Parse(name), content);
                }
            }, raw: true);

            async Task Verify(string name, Func<Task> commit, bool raw = false, bool creation = false)
            {
                var key = BundleKey.Parse(name);
                counter?.ResetCounts();
                memory.ClearCalls();
                await commit();
                Assert.False(handle.IsStale, $"seed {seed}, key {name}");
                var derived = await handle.GetCurrentAsync();
                if (counter is not null)
                {
                    // The writer may reread its target, for example to verify a stamp; derivation opens no objects.
                    Assert.All(memory.Calls.Where(call => call.StartsWith("read ", StringComparison.Ordinal)),
                        call => Assert.Equal($"read {key}", call));
                    if (raw)
                    {
                        Assert.Equal(0, counter.Reads);
                    }

                    Assert.Equal(creation ? 2 : 1, counter.Listings); // new keys also go through the writer's tree check
                    Assert.Equal(2, counter.TokenReads);
                }

                foreach (var concept in previous.Concepts.Where(c => !key.Equals(c.Key)))
                {
                    Assert.Same(concept, derived.Get(concept.Id));
                }

                await AssertEquivalentAsync(await LoadForPublicationAsync(storage), derived, [key]);
                previous = derived;
            }
        }
    }

    private static ValueTask<Bundle> LoadForPublicationAsync(IBundleProvider storage, BundleLoadOptions? options = null) =>
        Bundle.LoadAsync(storage, options, CancellationToken.None, retainWriteState: (options ?? BundleLoadOptions.Default) == BundleLoadOptions.Default);

    private static string Doc(string body, string fields = "") => $"---\n{Frontmatter}{fields}---\n{body}";

    private static string Computation(string sql, string attester) =>
        $"---\ntype: Attested Computation\ntitle: Query\ndescription: Test query.\nruntime: bigquery\ncomputation: {sql}\nattester: {{ resource: {attester} }}\n---\n";

    private static async Task CommitAsync(BundleHandle handle, BundleHandle.State? before, BundleKey key, string? content)
    {
        BundleObjectVersion? version = null;
        var bytes = Array.Empty<byte>();
        if (content is null)
        {
            await handle.Provider.DeleteAsync(key, BundleWriteCondition.None, CancellationToken.None);
        }
        else
        {
            bytes = Encoding.UTF8.GetBytes(content);
            version = await handle.Provider.WriteAsync(key, bytes, BundleWriteCondition.None, CancellationToken.None);
        }

        await handle.ApplyCommittedWriteAsync(before, new Bundle.SnapshotWrite(key, version, content, bytes.Length), CancellationToken.None);
    }

    private static async Task AssertEquivalentAsync(Bundle loaded, Bundle derived, IEnumerable<BundleKey> editedKeys)
    {
        Assert.Same(loaded.Provider, derived.Provider);
        Assert.Equal(loaded.Options, derived.Options);
        Assert.Equal(loaded.Location, derived.Location);
        Assert.Equal(loaded.Version, derived.Version);
        Assert.Equal(loaded.EstimatedMemoryBytes, derived.EstimatedMemoryBytes);
        Assert.Equal(loaded.Count, derived.Count);
        Assert.Equal(loaded.IsEmpty, derived.IsEmpty);
        Assert.Equal(loaded.IndexKeys, derived.IndexKeys);
        Assert.Equal(loaded.LogKeys, derived.LogKeys);
        Assert.Equal(loaded.ParseProblems, derived.ParseProblems);
        Assert.True(loaded.RejectedKeys.SetEquals(derived.RejectedKeys));
        Assert.Equal(loaded.RejectedPrefixes, derived.RejectedPrefixes);
        Assert.Equal(loaded.PortabilityIssues, derived.PortabilityIssues);
        Assert.Equal(loaded.NonConceptFiles, derived.NonConceptFiles);
        Assert.Equal(loaded.ObjectVersions.ToArray(), derived.ObjectVersions.ToArray());
        Assert.Equal(loaded.ExecutableResources.ToArray(), derived.ExecutableResources.ToArray());
        Assert.Equal(loaded.OkfVersion, derived.OkfVersion);
        Assert.Equal(loaded.Metadata.OkfVersion, derived.Metadata.OkfVersion);
        Assert.Equal(loaded.Metadata.Title, derived.Metadata.Title);
        Assert.Equal(loaded.UsesEvictableBodies, derived.UsesEvictableBodies);
        Assert.Equal(loaded.LoadedVersionInvalidated, derived.LoadedVersionInvalidated);
        Assert.Equal(loaded.RootIndexVersion, derived.RootIndexVersion);
        Assert.Equal(loaded.Metadata.Description, derived.Metadata.Description);
        Assert.Equal(loaded.Metadata.License, derived.Metadata.License);
        Assert.Equal(loaded.Metadata.Extensions, derived.Metadata.Extensions);
#pragma warning disable CS0618 // Compare the snapshot's legacy projections too.
        Assert.Equal(loaded.Root, derived.Root);
        Assert.Equal(loaded.IndexFiles, derived.IndexFiles);
        Assert.Equal(loaded.LogFiles, derived.LogFiles);
        Assert.Equal(loaded.ParseErrors, derived.ParseErrors);
#pragma warning restore CS0618

        Assert.Equal(loaded.Concepts.Select(c => c.Id), derived.Concepts.Select(c => c.Id));
        foreach (var concept in loaded.Concepts)
        {
            var other = Assert.IsType<Concept>(derived.Get(concept.Id));
            Assert.Equal(concept.Id, other.Id);
            Assert.Equal(concept.Key, other.Key);
            Assert.Equal(concept.Path, other.Path);
            Assert.Equal(concept.Document.Body, other.Document.Body);
            Assert.Equal(concept.Document.Frontmatter, other.Document.Frontmatter);
            Assert.Equal(concept.Document.YamlVersionDirective, other.Document.YamlVersionDirective);
            Assert.Equal(concept.Document.HasFrontmatterBlock, other.Document.HasFrontmatterBlock);
            Assert.Equal(loaded.HasMalformedReplacementPath(concept), derived.HasMalformedReplacementPath(other));
        }

        foreach (var key in editedKeys.Concat(loaded.ObjectVersions.Keys).Concat(loaded.IndexKeys).Concat(loaded.LogKeys).Distinct())
        {
            Assert.Equal(loaded.IsKeyAllowed(key, out var expectedReason), derived.IsKeyAllowed(key, out var reason));
            Assert.Equal(expectedReason, reason);
            Assert.Equal(loaded.IsDeclaredComputationResource(key), derived.IsDeclaredComputationResource(key));
            if (!key.IsMarkdown)
            {
                continue;
            }

            var id = ConceptId.FromKey(key);
            Assert.Equal(loaded.Contains(id), derived.Contains(id));
            Assert.Equal(loaded.LinksFrom(id), derived.LinksFrom(id));
            Assert.Equal(loaded.Backlinks(id), derived.Backlinks(id));
            Assert.Equal(loaded.ReplacementOf(id), derived.ReplacementOf(id));
        }

        foreach (var problem in loaded.ParseProblems)
        {
            Assert.Equal(loaded.DisplayPath(problem), derived.DisplayPath(problem));
        }

        Assert.Equal(loaded.BrokenLinks(), derived.BrokenLinks());
        foreach (var query in new[] { "note", "target", "query" })
        {
            Assert.Equal(ConceptSearch.Search(loaded.Concepts, query), ConceptSearch.Search(derived.Concepts, query));
        }

        var expectedAudit = ConceptAudit.Run(loaded, clock: Clock);
        var audit = ConceptAudit.Run(derived, clock: Clock);
        Assert.Equal(expectedAudit.EvaluatedAt, audit.EvaluatedAt);
        Assert.Equal(expectedAudit.AsOf, audit.AsOf);
        Assert.Equal(expectedAudit.ConceptCount, audit.ConceptCount);
        Assert.Equal(expectedAudit.NonConceptFileCount, audit.NonConceptFileCount);
        Assert.Equal(expectedAudit.StaleCount, audit.StaleCount);
        Assert.Equal(expectedAudit.UnreadableStaleAfterCount, audit.UnreadableStaleAfterCount);
        Assert.Equal(expectedAudit.TrustCounts.ToArray(), audit.TrustCounts.ToArray());
        Assert.Equal(expectedAudit.StatusCounts.ToArray(), audit.StatusCounts.ToArray());
        Assert.Equal(expectedAudit.Findings, audit.Findings);
        Assert.Equal((await BundleValidator.ValidateAsync(loaded, Clock)).Diagnostics,
            (await BundleValidator.ValidateAsync(derived, Clock)).Diagnostics);
    }

    [Fact]
    public void Bundle_member_inventory_requires_explicit_review_of_the_equivalence_helper()
    {
        // Reflection checks the inventory only. All comparison values above are read explicitly.
        string[] compared =
        [
            "Backlinks", "BrokenLinks", "Concepts", "Contains", "Count", "DisplayPath",
            "EstimatedMemoryBytes", "ExecutableResources", "Get", "HasMalformedReplacementPath",
            "IndexFiles", "IndexKeys", "IsDeclaredComputationResource", "IsEmpty", "IsKeyAllowed", "LinksFrom",
            "LoadedVersionInvalidated", "Location", "LogFiles", "LogKeys", "Metadata", "NonConceptFiles", "ObjectVersions", "OkfVersion",
            "Options", "ParseErrors", "ParseProblems", "PortabilityIssues", "Provider", "RejectedKeys",
            "RejectedPrefixes", "ReplacementOf", "Root", "RootIndexVersion", "UsesEvictableBodies", "Version",
        ];
        // Cache access and mismatch callbacks belong to evictable images, which never derive.
        string[] operations =
        [
            "BuildGraph", "CanDeriveAfterWrite", "CaptureBodyResidency", "DeriveAfterWriteAsync", "EnumerateForBundle", "EvictableConceptList", "KeyByteBound", "ListNames", "ListNamesAsync",
            "Load", "Load", "LoadAsync", "LoadAsync", "MarkdownEncodingException", "OnLoadedVersionMismatch", "ReadAtLoadedVersionAsync", "ReadChunkBytes", "ReadResourceText", "ReadResourceText", "ReadResourceText",
            "ReadResourceTextAsync", "ReadResourceTextBoundedAsync", "ReadText", "ReadTextAt", "ReadTextAtAsync",
            "ReservedFilenames", "ResolveResourceKeyAsync", "ResolveRootIndexResourceAsync", "SnapshotWrite",
            "TryResolveResource", "TryResolveResourceKey",
        ];
        var actual = typeof(Bundle).GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(member => member switch
            {
                MethodBase method => !method.IsSpecialName && (method.IsPublic || method.IsAssembly),
                FieldInfo field => field.IsPublic || field.IsAssembly,
                PropertyInfo property => property.GetMethod is { IsPublic: true } or { IsAssembly: true },
                Type type => type.IsNestedPublic || type.IsNestedAssembly,
                _ => false,
            })
            .Select(member => member.Name);
        Assert.Equal(compared.Concat(operations).Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Repeated_host_writes_read_only_the_written_concept_and_share_unchanged_concepts()
    {
        using var root = new TempDir();
        for (var i = 0; i < 32; i++)
        {
            root.Write($"note-{i}.md", $"---\n{Frontmatter}---\nbody\n");
        }

        var storage = new CountingProvider(new FileSystemBundleProvider(root.Path));
        using var handle = new BundleHandle(storage, publishOwnWrites: true, refreshPolicy: BundleRefreshPolicy.OnAccess);
        var writer = new BundleConceptWriter(handle);
        var original = await handle.GetCurrentAsync();
        storage.Reads = 0;
        storage.Listings = 0;
        var tokensBefore = storage.TokenReads;

        const int writes = 8;
        for (var i = 0; i < writes; i++)
        {
            Assert.StartsWith("Written", await writer.WriteConceptAsync("note-0", Frontmatter, $"body {i}\n"));
            var current = await handle.GetCurrentAsync();
            Assert.Contains($"body {i}", current.Get(ConceptId.Parse("note-0"))!.Document.Body);
        }

        Assert.Equal(writes, storage.Reads);
        Assert.Equal(writes, storage.Listings);
        Assert.Equal(3 * writes, storage.TokenReads - tokensBefore); // two for each commit, one on access
        Assert.Same(original.Get(ConceptId.Parse("note-1")), (await handle.GetCurrentAsync()).Get(ConceptId.Parse("note-1")));
        Assert.Equal("body", original.Get(ConceptId.Parse("note-0"))!.Document.Body);
    }

    [Fact]
    public async Task Append_log_updates_the_handle_without_reopening_its_concepts()
    {
        using var root = new TempDir();
        root.Write("stable.md", Doc("stable\n"));
        var storage = new CountingProvider(new FileSystemBundleProvider(root.Path));
        using var handle = new BundleHandle(storage, publishOwnWrites: true);
        var original = await handle.GetCurrentAsync();
        var writer = new BundleConceptWriter(handle);

        Assert.StartsWith("Appended", await writer.AppendLogAsync("Update", "First.", Clock.Today));
        storage.ResetCounts();
        Assert.StartsWith("Appended", await writer.AppendLogAsync("Update", "Second.", Clock.Today));

        var derived = await handle.GetCurrentAsync();
        Assert.Equal(BundleKey.Parse("log.md"), Assert.Single(derived.LogKeys));
        Assert.Same(original.Concepts[0], derived.Concepts[0]);
        Assert.Equal(1, storage.Reads);
        Assert.Equal(1, storage.Listings);
        await AssertEquivalentAsync(await LoadForPublicationAsync(storage), derived, []);
    }

    [Theory]
    [InlineData("added object")]
    [InlineData("modified time")]
    [InlineData("written key replaced")]
    [InlineData("preexisting change")]
    [InlineData("listing exception")]
    [InlineData("non-default options")]
    [InlineData("invalidation")]
    [InlineData("cancellation")]
    public async Task A_committed_write_leaves_a_reload_pending_when_derivation_cannot_publish(string reason)
    {
        using var root = new TempDir();
        root.Write("a.md", Doc("old a\n"));
        var path = root.Write("b.md", Doc("old b\n"));
        var storage = new CountingProvider(new FileSystemBundleProvider(root.Path));
        using var handle = new BundleHandle(storage, publishOwnWrites: true, options: reason == "non-default options"
            ? new BundleLoadOptions { MemoryCeilingBytes = 1_000_000 }
            : null);
        using var cancellation = new CancellationTokenSource();
        var original = await handle.GetCurrentAsync();

        switch (reason)
        {
            case "added object":
                storage.AfterWrite = () => root.Write("external.md", Doc("external\n"));
                break;
            case "modified time":
                storage.AfterWrite = () =>
                {
                    var modified = File.GetLastWriteTimeUtc(path);
                    root.Write("b.md", Doc("new b\n")); // same length, distinct mtime
                    File.SetLastWriteTimeUtc(path, modified.AddSeconds(5));
                };
                break;
            case "preexisting change":
                root.Write("external.md", Doc("external\n"));
                break;
            case "written key replaced":
                storage.AfterWrite = () =>
                {
                    var written = System.IO.Path.Combine(root.Path, "a.md");
                    var modified = File.GetLastWriteTimeUtc(written);
                    root.Write("a.md", File.ReadAllText(written).Replace("new a", "ext a", StringComparison.Ordinal));
                    File.SetLastWriteTimeUtc(written, modified.AddSeconds(5));
                };
                break;
            case "listing exception":
                storage.OnListing = () => throw new InvalidOperationException("one failed verification listing");
                break;
            case "invalidation":
                storage.OnListing = handle.Invalidate;
                break;
            case "cancellation":
                storage.OnListing = cancellation.Cancel;
                break;
        }

        var writer = new BundleConceptWriter(handle);
        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n", cancellation.Token));
        Assert.True(handle.IsStale);
        storage.OnListing = null;
        var current = await handle.GetCurrentAsync();
        Assert.False(handle.IsStale);
        Assert.NotSame(original.Get(ConceptId.Parse("b")), current.Get(ConceptId.Parse("b")));
        await AssertEquivalentAsync(await LoadForPublicationAsync(storage, handle.Options), current, []);
    }

    [Fact]
    public async Task A_new_executable_resource_without_saved_probe_evidence_requires_a_reload()
    {
        using var root = new TempDir();
        root.Write("compute.md", Computation("first.sql", "check.py"));
        root.Write("first.sql", "select 1\n");
        root.Write("second.sql", "select 2\n");
        root.Write("check.py", "pass\n");
        var storage = new CountingProvider(new FileSystemBundleProvider(root.Path));
        using var handle = new BundleHandle(storage, publishOwnWrites: true);
        _ = await handle.GetCurrentAsync();
        var before = await handle.PrepareWriteAsync(CancellationToken.None);
        storage.ResetCounts();

        await CommitAsync(handle, before, BundleKey.Parse("compute.md"), Computation("second.sql", "check.py"));

        Assert.True(handle.IsStale);
        Assert.Equal(0, storage.Reads);
        var current = await handle.GetCurrentAsync();
        Assert.Equal(BundleKey.Parse("second.sql"), current.ExecutableResources[ConceptId.Parse("compute")].Computation.Key);
        Assert.True(storage.Reads > 0);
    }

    [Fact]
    public async Task A_writer_without_a_handle_leaves_existing_images_to_their_refresh_policy()
    {
        using var root = new TempDir();
        root.Write("a.md", Doc("old a\n"));
        var storage = new CountingProvider(new FileSystemBundleProvider(root.Path));
        using var handle = new BundleHandle(storage);
        var original = await handle.GetCurrentAsync();
        storage.ResetCounts();
        var notifications = 0;
        var writer = new BundleConceptWriter(storage, () => notifications++);

        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n"));

        Assert.Equal(1, notifications);
        Assert.Equal(0, storage.Listings);
        Assert.Same(original, await handle.GetCurrentAsync());
        Assert.Contains("new a", (await handle.RefreshAsync()).Concepts.Single().Document.Body);
    }

    [Fact]
    public async Task An_external_edit_that_preserves_listing_facts_is_visible_after_forced_reload()
    {
        using var root = new TempDir();
        root.Write("a.md", Doc("old a\n"));
        var path = root.Write("b.md", Doc("old b\n"));
        var storage = new CountingProvider(new FileSystemBundleProvider(root.Path));
        using var handle = new BundleHandle(storage, publishOwnWrites: true, refreshPolicy: BundleRefreshPolicy.OnAccess);
        var original = await handle.GetCurrentAsync();
        var modified = File.GetLastWriteTimeUtc(path);
        storage.AfterWrite = () =>
        {
            root.Write("b.md", Doc("new b\n"));
            File.SetLastWriteTimeUtc(path, modified);
        };
        var writer = new BundleConceptWriter(handle);

        Assert.StartsWith("Written", await writer.WriteConceptAsync("a", Frontmatter, "new a\n"));

        var derived = await handle.GetCurrentAsync();
        var b = ConceptId.Parse("b");
        Assert.False(handle.IsStale);
        Assert.Same(original.Get(b), derived.Get(b));
        Assert.Equal("old b", derived.Get(b)!.Document.Body);
        var forced = await handle.RefreshAsync();
        Assert.Equal(derived.Version, forced.Version);
        Assert.Equal("new b", forced.Get(b)!.Document.Body);
    }

    private sealed class CountingProvider(IBundleProvider inner) : SyncTestProvider
    {
        private int _reads;

        public override string Id => inner.Id;
        public override string Location => inner.Location;
        public override BundleProviderCapabilities Capabilities => inner.Capabilities;
        public override BundleKeyConstraints NativeConstraints => inner.NativeConstraints;
        internal int Reads { get => _reads; set => _reads = value; }
        internal int Listings { get; set; }
        internal int TokenReads { get; private set; }
        internal Action? AfterWrite { get; set; }
        internal Action? OnListing { get; set; }

        internal void ResetCounts()
        {
            Reads = 0;
            Listings = 0;
            TokenReads = 0;
        }

        protected override BundleVersion GetVersionSync(BundleLimits limits)
        {
            TokenReads++;
            return inner.GetVersion(limits);
        }

        protected override IEnumerable<BundleListing> EnumerateSync(BundleKey? prefix, BundleLimits limits)
        {
            Listings++;
            OnListing?.Invoke();
            return inner.Enumerate(prefix, limits);
        }

        protected override BundleObject ReadSync(BundleKey key, BundleObjectVersion? expected)
        {
            Interlocked.Increment(ref _reads);
            return inner.Read(key, expected);
        }

        protected override bool ExistsSync(BundleKey key) => inner.Exists(key);

        protected override BundleObjectVersion WriteSync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition)
        {
            var version = inner.Write(key, content, condition);
            AfterWrite?.Invoke();
            return version;
        }

        protected override void DeleteSync(BundleKey key, BundleWriteCondition condition) => inner.Delete(key, condition);
    }
}
