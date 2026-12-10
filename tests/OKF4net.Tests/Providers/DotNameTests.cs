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

    [Fact]
    public async Task A_large_dot_directory_trips_no_bound()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc);
        for (var i = 0; i < 20; i++)
        {
            tmp.Write($".git/deep/tree/{i}.md", Doc);
        }

        var provider = new FileSystemBundleProvider(tmp.Path);
        provider.BeforeWalkEntersDirectory = path => Assert.DoesNotContain(".git", path, StringComparison.Ordinal);
        var limits = new BundleLimits { MaxEntries = 5, MaxDepth = 1, MaxKeyBytes = 10 };
        Assert.Equal(1, (await Bundle.LoadAsync(provider, new BundleLoadOptions { Limits = limits })).Count);
        await provider.GetVersionAsync(limits, default);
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
                var limits = raw ? BundleLimits.Default : new BundleLimits { MaxEntries = 1, MaxDepth = 1 };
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
