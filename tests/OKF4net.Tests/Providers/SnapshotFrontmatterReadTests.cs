// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Agents;
using OKF4net.Providers;
using OKF4net.Viewer;

namespace OKF4net.Tests.Providers;

/// <summary>Checks defensive copy counts on the read paths of a loaded bundle.</summary>
[Collection(nameof(FrontmatterCopyCountCollection))]
public class SnapshotFrontmatterReadTests
{
    /// <summary>Exercises the public read paths and counts the first materialisation for editing.</summary>
    [Fact]
    public async Task Read_paths_do_not_copy_snapshot_frontmatter()
    {
        using var root = new TempDir();
        root.Write("alpha.md", "---\ntype: Note\ntitle: Alpha title\ntags: [example]\nextra: {nested: [value]}\n---\n[Beta](beta.md)\n");
        root.Write("beta.md", "---\ntype: Note\ntitle: Beta title\n---\n");
        using var handle = new BundleHandle(new FileSystemBundleProvider(root.Path));
        var tools = new OkfBundleTools(handle);
        var before = Interlocked.Read(ref OkfDocument.FrontmatterCopyCount);

        var bundle = await handle.GetCurrentAsync(CancellationToken.None);
        var alpha = ConceptId.Parse("alpha");
        var beta = ConceptId.Parse("beta");
        Assert.Equal(beta, Assert.Single(bundle.LinksFrom(alpha)).Target);
        Assert.Equal(alpha, Assert.Single(bundle.Backlinks(beta)));
        Assert.Empty(bundle.BrokenLinks());
        AssertNoCopies("Bundle load and graph");

        var document = Assert.Single(ConceptSearch.Search(bundle.Concepts, "Alpha", "example")).Concept.Document;
        AssertNoCopies(nameof(ConceptSearch));
        Assert.True(BundleValidator.Validate(bundle).IsConformant);
        AssertNoCopies(nameof(BundleValidator));
        Assert.Equal(2, ConceptAudit.Run(bundle).Findings.Count);
        AssertNoCopies(nameof(ConceptAudit));

        Assert.Contains("Alpha title", await tools.SearchAsync("Alpha"));
        AssertNoCopies(nameof(OkfBundleTools.SearchAsync));
        Assert.Contains("Alpha title", await tools.BrowseAsync());
        AssertNoCopies(nameof(OkfBundleTools.BrowseAsync));
        Assert.Contains("1 links", await tools.GraphAsync());
        Assert.Contains("beta", await tools.GraphAsync("alpha"));
        AssertNoCopies(nameof(OkfBundleTools.GraphAsync));

        Assert.Equal(2, SiteIndex.Build(bundle).Concepts.Count);
        AssertNoCopies(nameof(SiteIndex));
        Assert.Equal(2, SiteModel.Build(bundle).Pages.Count);
        AssertNoCopies(nameof(SiteModel));

        foreach (var verb in new[] { "audit", "info" })
        {
            var result = TestPaths.Run(verb, root.Path, "--json");
            Assert.Equal(0, result.Code);
            Assert.StartsWith("{", result.Out);
            AssertNoCopies($"{verb} --json");
        }

        var frontmatter = document.Frontmatter;
        Assert.Equal("Alpha title", frontmatter.Title);
        AssertNoCopies("Typed frontmatter read");
        Assert.Same(frontmatter.AsMapping(), frontmatter.AsMapping());
        Assert.Equal(before + 1, Interlocked.Read(ref OkfDocument.FrontmatterCopyCount));

        void AssertNoCopies(string operation)
        {
            var copies = Interlocked.Read(ref OkfDocument.FrontmatterCopyCount) - before;
            Assert.True(copies == 0, $"{operation} made {copies} defensive frontmatter copies.");
        }
    }

    [Fact]
    public void Typed_frontmatter_reads_allocate_independently_of_alias_expansion()
    {
        var provider = SnapshotMemoryCalibrationTests.BuildAliasedItems(count: 1, "{a: b}", items: 100, aliases: 40);
        var document = Assert.Single(Bundle.Load(provider).Concepts).Document;
        Assert.True(document.AliasCopiedCollections > 4_000);
        Assert.Equal("Concept 0", document.Frontmatter.Title); // warm the typed read

        const int Reads = 32;
        var before = Interlocked.Read(ref OkfDocument.FrontmatterCopyCount);
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Reads; i++)
        {
            Assert.Equal("Concept 0", document.Frontmatter.Title);
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;

        Assert.True(bytes < 16_384, $"Typed reads allocated {bytes:N0} bytes.");
        Assert.Equal(before, Interlocked.Read(ref OkfDocument.FrontmatterCopyCount));
    }

    [Theory]
    [InlineData("AsMapping")]
    [InlineData("Get")]
    [InlineData("Set")]
    public void First_raw_access_materialises_one_isolated_copy(string access)
    {
        var provider = SnapshotMemoryCalibrationTests.BuildAliasedItems(count: 1, "{a: b}", items: 100, aliases: 40);
        var document = Assert.Single(Bundle.Load(provider).Concepts).Document;
        var before = Interlocked.Read(ref OkfDocument.FrontmatterCopyCount);
        var editable = document.Frontmatter;
        var second = document.Frontmatter;
        Assert.Equal(editable, second);
        Assert.Equal(editable.GetHashCode(), second.GetHashCode());
        Assert.Equal(before, Interlocked.Read(ref OkfDocument.FrontmatterCopyCount));

        switch (access)
        {
            case "AsMapping": editable.AsMapping().Insert("title", "Changed"); break;
            case "Get": editable.Get("c00")!.AsSequence()![0].AsMapping()!.Insert("a", "Changed"); break;
            case "Set": editable.Set("title", "Changed"); break;
        }

        Assert.NotEqual(second, editable);
        Assert.Same(editable.AsMapping(), editable.AsMapping());
        Assert.Equal(before + 1, Interlocked.Read(ref OkfDocument.FrontmatterCopyCount));
        Assert.Equal("Concept 0", second.Title);
        Assert.Equal(second, document.Frontmatter);
        Assert.Equal("b", second.Get("c00")!.AsSequence()![0].AsMapping()!.Get("a")!.AsString());
    }

    [Fact]
    public void Snapshot_frontmatter_equality_preserves_nan_semantics()
    {
        var provider = new InMemoryBundleProvider().Add("note.md", "---\ntype: Note\nvalue: .nan\n---\n");
        var document = Assert.Single(Bundle.Load(provider).Concepts).Document;
        var before = Interlocked.Read(ref OkfDocument.FrontmatterCopyCount);
        var frontmatter = document.Frontmatter;
        Assert.True(frontmatter.Equals(frontmatter));
        Assert.False(frontmatter.Equals(document.Frontmatter));
        Assert.Equal(frontmatter.GetHashCode(), document.Frontmatter.GetHashCode());
        Assert.Equal(before, Interlocked.Read(ref OkfDocument.FrontmatterCopyCount));
    }
}

/// <summary>Isolates the process-wide frontmatter copy count from other tests.</summary>
[CollectionDefinition(nameof(FrontmatterCopyCountCollection), DisableParallelization = true)]
public sealed class FrontmatterCopyCountCollection;
