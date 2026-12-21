// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Agents;
using OKF4net.Providers;
using OKF4net.Viewer;

namespace OKF4net.Tests.Providers;

/// <summary>Checks defensive copy counts on the read paths of a loaded bundle.</summary>
[Collection(nameof(FrontmatterCopyCountCollection))]
public class SnapshotFrontmatterReadTests
{
    /// <summary>Exercises the public read paths and checks that an explicit frontmatter read is counted.</summary>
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

        Assert.Equal("Alpha title", document.Frontmatter.Title);
        Assert.Equal(before + 1, Interlocked.Read(ref OkfDocument.FrontmatterCopyCount));

        void AssertNoCopies(string operation)
        {
            var copies = Interlocked.Read(ref OkfDocument.FrontmatterCopyCount) - before;
            Assert.True(copies == 0, $"{operation} made {copies} defensive frontmatter copies.");
        }
    }
}

/// <summary>Isolates the process-wide frontmatter copy count from other tests.</summary>
[CollectionDefinition(nameof(FrontmatterCopyCountCollection), DisableParallelization = true)]
public sealed class FrontmatterCopyCountCollection;
