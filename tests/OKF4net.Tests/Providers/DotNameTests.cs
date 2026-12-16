// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using System.Text;
using OKF4net.Agents;
using OKF4net.Catalog;
using OKF4net.Cli;
using OKF4net.Providers;
using OKF4net.Providers.EmbeddedResources;
using OKF4net.Tests.Providers.S3;

namespace OKF4net.Tests.Providers;

/// <summary>OKF v0.3 §3.2: dot names are outside the bundle, but never outside scope erasure.</summary>
public class DotNameTests
{
    private const string Doc = "---\ntype: Note\ntitle: A\ndescription: A.\n---\nA\n";
    private static readonly Dictionary<string, string> Files = new()
    {
        ["a.md"] = Doc,
        [".github/x.md"] = "---\n[broken\n---\n",
        [".drafts/c.md"] = Doc,
        ["sub/.h.md"] = "not a concept",
        [".git/refs/heads/notes.md"] = "ref",
        [".drafts/index.md"] = "hidden index",
    };

    [Theory]
    [InlineData("filesystem")]
    [InlineData("embedded")]
    [InlineData("test")]
    public async Task Dot_files_and_directories_are_not_loaded(string backend)
    {
        using var tmp = new TempDir();
        var memory = new InMemoryBundleProvider();
        foreach (var (name, text) in Files)
        {
            tmp.Write(name, text);
            memory.Add(name, text);
        }

        IBundleProvider provider = backend switch
        {
            "filesystem" => new FileSystemBundleProvider(tmp.Path),
            "embedded" => new EmbeddedResourceBundleProvider(new ResourceAssembly(Files), "dots"),
            _ => memory,
        };
        var bundle = await Bundle.LoadAsync(provider);
        Assert.Equal(1, bundle.Count);
        Assert.Empty(bundle.ParseProblems);
        Assert.Empty(bundle.NonConceptFiles);
        Assert.Empty(bundle.IndexKeys);
        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics, d => d.Severity == Severity.Error);
        Assert.Equal(0, OkfCli.Run(["validate", tmp.Path], TextReader.Null, new StringWriter(), new StringWriter()));
    }

    [Fact]
    public void A_bundle_root_named_with_a_dot_loads_its_concepts()
    {
        using var tmp = new TempDir();
        tmp.Write(".knowledge/a.md", Doc);
        Assert.Equal(1, Bundle.Load(Path.Combine(tmp.Path, ".knowledge")).Count);
    }

    [Theory]
    [InlineData("filesystem")]
    [InlineData("readonly")]
    [InlineData("prefixed")]
    [InlineData("typeonly")]
    public async Task A_large_dot_directory_trips_no_bound(string wrapper)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        for (var i = 0; i < 20; i++)
        {
            tmp.Write($".git/deep/tree/{i}.md", Doc);
        }

        var filesystem = new FileSystemBundleProvider(wrapper == "prefixed" ? Path.GetDirectoryName(tmp.Path)! : tmp.Path);
        filesystem.BeforeWalkEntersDirectory = path => Assert.DoesNotContain(".git", path, StringComparison.Ordinal);
        IBundleProvider provider = wrapper switch
        {
            "readonly" => filesystem.AsReadOnly(),
            "prefixed" => new PrefixedBundleProvider(filesystem, BundleKey.Parse(Path.GetFileName(tmp.Path))),
            "typeonly" => new TypeOnlyFailuresProvider(filesystem),
            _ => filesystem,
        };
        var limits = wrapper == "prefixed"
            ? new BundleLimits { MaxEntries = 5, MaxDepth = 2 }
            : new BundleLimits { MaxEntries = 5, MaxDepth = 1, MaxKeyBytes = 10 };
        Assert.Equal(1, (await Bundle.LoadAsync(provider, new BundleLoadOptions { Limits = limits })).Count);
        await provider.GetVersionAsync(limits, default);
    }

    [Fact]
    public async Task Many_empty_dot_directories_trip_the_entry_bound_of_a_load_and_of_a_version()
    {
        // Copilot, PR #340: the contents of a dot directory are never walked, but its NAME is
        // still listed, sorted and examined, so the names count toward MaxEntries.
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        for (var i = 0; i < 50; i++)
        {
            Directory.CreateDirectory(Path.Combine(tmp.Path, $".h{i}"));
        }

        var provider = new FileSystemBundleProvider(tmp.Path);
        var limits = new BundleLimits { MaxEntries = 5 };
        var load = await Assert.ThrowsAsync<BundleLoadException>(async () =>
            await Bundle.LoadAsync(provider, new BundleLoadOptions { Limits = limits }));
        Assert.Equal(BundleBound.Entries, Assert.IsType<BundleLimitExceededException>(load.InnerException).Bound);
        var version = await Assert.ThrowsAsync<BundleLimitExceededException>(async () =>
            await provider.GetVersionAsync(limits, default));
        Assert.Equal(BundleBound.Entries, version.Bound);
    }

    [Fact]
    public async Task A_memo_filled_by_a_raw_walk_does_not_bypass_the_entry_bound_of_dot_directory_names()
    {
        // The scope's memo keeps every storage name, so the bound must be applied again when a
        // pruned walk reads it (the memo path, not the fresh one, which the test above covers).
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        for (var i = 0; i < 50; i++)
        {
            Directory.CreateDirectory(Path.Combine(tmp.Path, $".h{i}"));
        }

        var provider = new FileSystemBundleProvider(tmp.Path);
        using var scope = ProviderScopes.Begin(provider);
        await foreach (var _ in provider.EnumerateAsync(null, BundleLimits.Default, default))
        {
        }

        var listings = provider.DirectoryListings;
        var limits = new BundleLimits { MaxEntries = 5 };
        var names = await Assert.ThrowsAsync<BundleLimitExceededException>(async () =>
            await Bundle.ListNamesAsync(provider, limits, default));
        Assert.Equal(BundleBound.Entries, names.Bound);
        var version = await Assert.ThrowsAsync<BundleLimitExceededException>(async () =>
            await provider.GetVersionAsync(limits, default));
        Assert.Equal(BundleBound.Entries, version.Bound);
        Assert.Equal(listings, provider.DirectoryListings); // answered from the memo
    }

    [Fact]
    public async Task A_read_lookup_inside_a_scope_never_copies_more_names_than_the_memo_can_keep()
    {
        // PR #343 review: FindEntryMemoised listed a whole directory into memory before the memo
        // dropped it for passing its budget (the provider's MaxEntries). It now stops at the budget
        // and answers by streaming, so the answer is the same and the copy is bounded.
        using var tmp = new TempDir();
        for (var i = 0; i < 100; i++)
        {
            tmp.Write($"sub/f{i:000}.md", Doc);
        }

        var provider = new FileSystemBundleProvider(tmp.Path, limits: new BundleLimits { MaxEntries = 10 });
        using var scope = ProviderScopes.Begin(provider);
        var read = await provider.ReadAsync(BundleKey.Parse("sub/f077.md"), null, default);
        Assert.NotNull(read);
        // Budget 10, less 2 held for the root listing (1 + "sub"), less 1 for sub itself: room for 7.
        Assert.Equal(7, provider.PeakMaterializedNames);
        var listings = provider.DirectoryListings;
        await provider.ReadAsync(BundleKey.Parse("sub/f078.md"), null, default);
        Assert.True(provider.DirectoryListings > listings); // the memo kept nothing, as without a scope
    }

    [Fact]
    public async Task A_listing_that_exactly_fits_the_memo_is_still_kept()
    {
        // Frontier of the bound above: 7 names fit (root 2 + sub 1 + 7 = 10), so the second lookup
        // is answered from the memo, which has not been stopped.
        using var tmp = new TempDir();
        for (var i = 0; i < 7; i++)
        {
            tmp.Write($"sub/f{i:000}.md", Doc);
        }

        var provider = new FileSystemBundleProvider(tmp.Path, limits: new BundleLimits { MaxEntries = 10 });
        using var scope = ProviderScopes.Begin(provider);
        Assert.NotNull(await provider.ReadAsync(BundleKey.Parse("sub/f003.md"), null, default));
        Assert.Equal(7, provider.PeakMaterializedNames);
        var listings = provider.DirectoryListings;
        Assert.NotNull(await provider.ReadAsync(BundleKey.Parse("sub/f004.md"), null, default));
        Assert.Equal(listings, provider.DirectoryListings);
    }

    [Fact]
    public async Task A_host_decorator_counts_dot_directories_but_does_not_load_dot_concepts()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        for (var i = 0; i < 10; i++)
        {
            tmp.Write($".git/{i}.md", Doc);
        }

        var provider = new PlainHostDecorator(new FileSystemBundleProvider(tmp.Path));
        Assert.Equal(1, (await Bundle.LoadAsync(provider)).Count);
        var error = await Assert.ThrowsAsync<BundleLoadException>(async () => await Bundle.LoadAsync(provider,
            new BundleLoadOptions { Limits = new BundleLimits { MaxEntries = 5 } }));
        Assert.Equal(BundleBound.Entries, Assert.IsType<BundleLimitExceededException>(error.InnerException).Bound);
    }

    [Fact]
    public async Task Public_listing_includes_dot_directories_also_under_a_dot_prefix()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        tmp.Write(".x/y.md", Doc);
        tmp.Write("sub/.z/deep.md", Doc);
        var provider = new FileSystemBundleProvider(tmp.Path);
        var all = new List<string>();
        await foreach (var listing in provider.EnumerateAsync(null, BundleLimits.Default, default))
        {
            all.Add(listing.RawName);
        }

        Assert.Equal(new[] { ".x/y.md", "a.md", "sub/.z/deep.md" }, all);
        var underDot = new List<string>();
        await foreach (var listing in provider.EnumerateAsync(BundleKey.Parse(".x"), BundleLimits.Default, default))
        {
            underDot.Add(listing.RawName);
        }

        Assert.Equal(new[] { ".x/y.md" }, underDot);
    }

    [Fact]
    public async Task Erasing_a_scope_through_a_plain_host_decorator_removes_every_object()
    {
        using var tmp = new TempDir();
        var scope = new KnowledgeAccessScope(tenantId: "acme", userId: "alice");
        var prefix = MemoryPath.For(MemoryTier.User, scope);
        string[] names = ["memory/d.md", ".okf-write-0123456789abcdef0123456789abcdef.tmp", ".x/y.md", "sub/.z/deep.md"];
        foreach (var name in names)
        {
            tmp.Write(prefix + "/" + name, Doc);
        }

        var provider = new PlainHostDecorator(new FileSystemBundleProvider(tmp.Path));
        var store = new FileMemoryStore(new Dictionary<MemoryTier, IBundleProvider> { [MemoryTier.User] = provider });
        var result = await store.DeleteScopeAsync(scope, MemoryTier.User);

        Assert.Null(result.Error);
        var report = Assert.Single(result.Tiers).Report;
        Assert.Empty(report.Failed);
        Assert.Equal(names.Length, report.Deleted.Count);
        Assert.Empty(Directory.EnumerateFiles(tmp.Path, "*", SearchOption.AllDirectories));
    }

    private sealed class PlainHostDecorator(IBundleProvider inner) : IBundleProvider
    {
        public string Id => inner.Id;
        public string Location => inner.Location;
        public BundleProviderCapabilities Capabilities => inner.Capabilities;
        public BundleKeyConstraints NativeConstraints => inner.NativeConstraints;
        public ValueTask<BundleVersion> GetVersionAsync(BundleLimits limits, CancellationToken ct) => inner.GetVersionAsync(limits, ct);
        public IAsyncEnumerable<BundleListing> EnumerateAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) => inner.EnumerateAsync(prefix, limits, ct);
        public ValueTask<BundleObject> ReadAsync(BundleKey key, BundleObjectVersion? expected, CancellationToken ct) => inner.ReadAsync(key, expected, ct);
        public ValueTask<bool> ExistsAsync(BundleKey key, CancellationToken ct) => inner.ExistsAsync(key, ct);
        public ValueTask<BundleObjectVersion> WriteAsync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition, CancellationToken ct) => inner.WriteAsync(key, content, condition, ct);
        public ValueTask DeleteAsync(BundleKey key, BundleWriteCondition condition, CancellationToken ct) => inner.DeleteAsync(key, condition, ct);
    }

    [Fact]
    public async Task The_version_does_not_move_for_a_write_under_a_dot_directory()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        var provider = new FileSystemBundleProvider(tmp.Path);
        var before = await provider.GetVersionAsync(BundleLimits.Default, default);
        tmp.Write(".git/config", "secret");
        tmp.Write(".hidden", "secret");
        Assert.Equal(before, await provider.GetVersionAsync(BundleLimits.Default, default));
        tmp.Write("a.md", Doc + "changed");
        Assert.NotEqual(before, await provider.GetVersionAsync(BundleLimits.Default, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dot_names_skip_depth_and_key_bounds_but_still_count_as_listed_entries(bool embedded)
    {
        IBundleProvider provider = embedded
            ? new EmbeddedResourceBundleProvider(new ResourceAssembly(new Dictionary<string, string>
            {
                ["a.md"] = Doc,
                ["sub/.git/very/deep/long.md"] = Doc,
            }), "dots")
            : new InMemoryBundleProvider { ObeyLimits = false }.Add("a.md", Doc).Add("sub/.git/very/deep/long.md", Doc);
        var limits = new BundleLimits { MaxDepth = 1, MaxKeyBytes = 5 };
        Assert.Equal(1, (await Bundle.LoadAsync(provider, new BundleLoadOptions { Limits = limits })).Count);
        await Assert.ThrowsAsync<BundleLoadException>(async () => await Bundle.LoadAsync(provider,
            new BundleLoadOptions { Limits = limits with { MaxEntries = 1 } }));
    }

    [Fact]
    public async Task S3_dot_names_trip_no_depth_or_key_bound_but_still_count_as_entries()
    {
        using var fake = S3Test.Serving(S3Test.Objects(("kb/a.md", Doc), ("kb/.git/very/deep/long.md", Doc)));
        using var provider = S3Test.Provider(fake);
        var limits = new BundleLimits { MaxDepth = 1, MaxKeyBytes = 5 };
        await provider.GetVersionAsync(limits, default);
        Assert.Equal(1, (await Bundle.LoadAsync(provider, new BundleLoadOptions { Limits = limits })).Count);
        var error = await Assert.ThrowsAsync<BundleLimitExceededException>(async () =>
            await provider.GetVersionAsync(limits with { MaxEntries = 1 }, default));
        Assert.Equal(BundleBound.Entries, error.Bound);
    }

    [Theory]
    [InlineData("filesystem")]
    [InlineData("embedded")]
    [InlineData("test")]
    [InlineData("s3")]
    public async Task A_path_into_a_dot_name_is_missing(string backend)
    {
        var files = new Dictionary<string, string>
        {
            ["a.md"] = "---\ntype: Attested Computation\nresource: .env\ncomputation: .git/config\nattester: {resource: .x/a.py}\n---\n",
            [".env"] = "SECRET",
            [".git/config"] = "SECRET",
            [".x/a.py"] = "SECRET",
        };
        using var tmp = new TempDir();
        var memory = new InMemoryBundleProvider();
        foreach (var (name, text) in files)
        {
            tmp.Write(name, text);
            memory.Add(name, text);
        }

        using var fake = S3Test.Serving(files.ToDictionary(kv => "kb/" + kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value)));
        using var s3 = S3Test.Provider(fake);
        IBundleProvider provider = backend switch
        {
            "filesystem" => new FileSystemBundleProvider(tmp.Path),
            "embedded" => new EmbeddedResourceBundleProvider(new ResourceAssembly(files), "dots"),
            "s3" => s3,
            _ => memory,
        };
        var bundle = await Bundle.LoadAsync(provider);
        var concept = Assert.Single(bundle.Concepts);
        foreach (var path in new[] { ".env", ".git/config", ".x/a.py" })
        {
            var (key, status) = await bundle.ResolveResourceKeyAsync(concept, path);
            Assert.Null(key);
            Assert.Equal(ResourceResolutionStatus.Missing, status);
            await Assert.ThrowsAsync<FileNotFoundException>(async () => await bundle.ReadResourceTextAsync(BundleKey.Parse(path)));
        }

        var survey = bundle.ExecutableResources[concept.Id];
        Assert.Equal(ExecutableResourceState.Missing, survey.Computation.State);
        Assert.Equal(ExecutableResourceState.Missing, survey.Attester.State);
        using var handle = new BundleHandle(provider);
        Assert.DoesNotContain("SECRET", await new OkfBundleTools(handle).GetComputationAsync("a"), StringComparison.Ordinal);
        Assert.DoesNotContain(memory.Calls, call => call.StartsWith("read .", StringComparison.Ordinal) || call.StartsWith("exists .", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(".drafts")]
    [InlineData("sub/.drafts")]
    [InlineData("sub\\.drafts")]
    public async Task Browse_answers_not_found_for_a_dot_directory(string path)
    {
        var provider = new InMemoryBundleProvider().Add(path.Replace('\\', '/') + "/index.md", "SECRET");
        using var handle = new BundleHandle(provider);
        var text = await new OkfBundleTools(handle).BrowseAsync(path);
        Assert.Contains("not found in the bundle", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Obsolete_resource_reads_also_treat_dot_names_as_missing()
    {
        using var tmp = new TempDir();
        tmp.Write(".knowledge/a.md", Doc);
        var path = tmp.Write(".knowledge/.env", "SECRET");
        var bundle = Bundle.Load(Path.Combine(tmp.Path, ".knowledge"));
#pragma warning disable CS0618 // The retained path-based API must obey the same bundle membership rule.
        bundle.TryResolveResource(Assert.Single(bundle.Concepts), ".env", out _, out var status);
        Assert.Equal(ResourceResolutionStatus.Missing, status);
        Assert.Throws<FileNotFoundException>(() => bundle.ReadResourceText(path));
#pragma warning restore CS0618
    }

    [Fact]
    public async Task A_memory_scope_token_never_reads_dot_objects()
    {
        var storage = new InMemoryBundleProvider().Add("scope/a.md", Doc).Add("scope/.env", "SECRET");
        var scope = new PrefixedBundleProvider(storage, BundleKey.Parse("scope"));
        Assert.Equal(1, (await Bundle.LoadAsync(scope)).Count);
        Assert.DoesNotContain("read scope/.env", storage.Calls);
    }

    [Fact]
    public async Task Raw_and_normal_walks_can_share_a_filesystem_memo_in_either_order()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        tmp.Write(".x/y.md", Doc);
        var provider = new FileSystemBundleProvider(tmp.Path).AsReadOnly();
        foreach (var rawFirst in new[] { false, true })
        {
            using var scope = ProviderScopes.Begin(provider);
            foreach (var raw in new[] { rawFirst, !rawFirst })
            {
                var limits = raw ? BundleLimits.Default : new BundleLimits { MaxEntries = 2, MaxDepth = 1 }; // a.md and the NAME .x count; .x's contents never do
                var (names, _) = await Bundle.ListNamesAsync(provider, limits, default, includeDotNames: raw);
                Assert.Equal(raw ? new[] { ".x/y.md", "a.md" } : ["a.md"], names);
            }
        }
    }

    [Theory]
    [InlineData("roots", false)]
    [InlineData("filesystem", false)]
    [InlineData("memory", false)]
    [InlineData("roots", true)]
    [InlineData("filesystem", true)]
    [InlineData("memory", true)]
    public async Task Erasing_a_scope_still_removes_its_dot_objects(string backend, bool onlyDots)
    {
        using var tmp = new TempDir();
        var scope = new KnowledgeAccessScope(tenantId: "acme", userId: "alice");
        var prefix = MemoryPath.For(MemoryTier.User, scope);
        var memory = new InMemoryBundleProvider(canWrite: true);
        var names = new List<string> { ".okf-write-0123456789abcdef0123456789abcdef.tmp", ".x/y.md" };
        if (!onlyDots)
        {
            names.Add("memory/d.md");
        }

        foreach (var name in names)
        {
            tmp.Write(prefix + "/" + name, Doc);
            memory.Add(prefix + "/" + name, Doc);
        }

        IBundleProvider provider = backend == "memory" ? memory : new FileSystemBundleProvider(tmp.Path);
        var store = backend == "roots"
            ? new FileMemoryStore(new Dictionary<MemoryTier, string> { [MemoryTier.User] = tmp.Path })
            : new FileMemoryStore(new Dictionary<MemoryTier, IBundleProvider> { [MemoryTier.User] = provider });
        var result = await store.DeleteScopeAsync(scope, MemoryTier.User);
        Assert.Null(result.Error);
        var deleted = Assert.Single(result.Tiers).Report;
        Assert.Empty(deleted.Failed);
        Assert.Equal(names.Count, deleted.Deleted.Count);
        foreach (var name in names)
        {
            Assert.False(await provider.ExistsAsync(BundleKey.Parse(prefix + "/" + name), default));
        }
    }

    /// <summary>
    /// A host may wrap the filesystem provider in a decorator of its own, which knows only the public
    /// contract: the temporaries of a scope (the only dot names a memory store writes) must still be
    /// listed to it, or an erasure would leave memory behind without a word.
    /// </summary>
    [Fact]
    public async Task Erasing_a_scope_through_a_host_decorator_still_removes_its_temporaries()
    {
        using var tmp = new TempDir();
        var scope = new KnowledgeAccessScope(tenantId: "acme", userId: "alice");
        var prefix = MemoryPath.For(MemoryTier.User, scope);
        var temporary = tmp.Write(prefix + "/memory/.okf-write-0123456789abcdef0123456789abcdef.tmp", Doc);
        tmp.Write(prefix + "/memory/d.md", Doc);
        var provider = new CompletionTrackingProvider(new FileSystemBundleProvider(tmp.Path));
        var store = new FileMemoryStore(new Dictionary<MemoryTier, IBundleProvider> { [MemoryTier.User] = provider });

        var result = await store.DeleteScopeAsync(scope, MemoryTier.User);

        Assert.Null(result.Error);
        Assert.Equal(2, Assert.Single(result.Tiers).Report.Deleted.Count);
        Assert.False(File.Exists(temporary));
    }

    // An assembly manifest double supplies hostile names without modifying bundled fixtures.
    // The real embedded provider still performs its listing and reads through its public API.
    private sealed class ResourceAssembly(Dictionary<string, string> files) : Assembly
    {
        public override Module ManifestModule => typeof(DotNameTests).Assembly.ManifestModule;
        public override string FullName => "DotNames";
        public override AssemblyName GetName() => new("DotNames");
        public override string[] GetManifestResourceNames() => files.Keys.Select(k => "okf:dots/" + k).ToArray();
        public override Stream? GetManifestResourceStream(string name) =>
            files.TryGetValue(name["okf:dots/".Length..], out var text) ? new MemoryStream(Encoding.UTF8.GetBytes(text)) : null;
    }
}
