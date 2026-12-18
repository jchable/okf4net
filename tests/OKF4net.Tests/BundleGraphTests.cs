// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Tests.Providers;
using OKF4net.Viewer;

namespace OKF4net.Tests;

/// <summary>Body links and the bundle graph (OKF v0.3 §6–§6.1).</summary>
[Collection(GoldenUpdate.CollectionName)]
public class BundleGraphTests
{
    private static readonly ConceptId Source = ConceptId.Parse("nested/source");
    private const string Header = "---\ntype: Note\n---\n";

    [Fact]
    public void Graph_dot_and_info_goldens_are_unchanged()
    {
        var golden = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "golden");
        var results = GoldenParityTests.WithRepoRootAsCwd(() => (
            Graph: TestPaths.Run("graph", "tests/fixtures/appendix_a", "--dot"),
            Info: TestPaths.Run("info", "tests/fixtures/appendix_a")));
        Assert.Equal(0, results.Graph.Code);
        Assert.Equal(0, results.Info.Code);
        Assert.Equal(File.ReadAllText(Path.Combine(golden, "graph.dot")), results.Graph.Out);
        Assert.Equal(File.ReadAllText(Path.Combine(golden, "info.out")), results.Info.Out);
    }

    [Fact]
    public void A_link_to_an_existing_asset_is_valid_not_broken_not_an_edge()
    {
        var store = Store("[asset](../images/my%20r%C3%A9sum%C3%A9.png)").Add("images/my résumé.png", "asset");
        var bundle = Bundle.Load(store);

        Assert.Empty(bundle.BrokenLinks());
        var link = Assert.Single(bundle.LinksFrom(Source));
        Assert.Equal(LinkTargetKind.Asset, link.TargetKind);
        Assert.Equal("images/my résumé.png", link.Key?.ToString());
        Assert.Null(link.Target);
        Assert.Null(link.Field);
        Assert.Empty(SiteIndex.Build(bundle).Edges);
        Assert.DoesNotContain(store.Calls, call => call.EndsWith("résumé.png", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../folder")]
    [InlineData("../folder/")]
    [InlineData("../folder.md")]
    [InlineData("/")]
    public void A_link_to_a_directory_is_valid_not_an_edge(string path)
    {
        var bundle = Bundle.Load(Store($"[directory]({path})").Add("folder/item.md", Header).Add("folder.md/item.md", Header));

        var link = Assert.Single(bundle.LinksFrom(Source));
        Assert.Equal(LinkTargetKind.Directory, link.TargetKind);
        Assert.Null(link.Target);
        Assert.Equal(path == "/" ? null : path[3..].TrimEnd('/'), link.Key?.ToString());
        Assert.Empty(bundle.BrokenLinks());
        Assert.Empty(SiteIndex.Build(bundle).Edges);
    }

    [Fact]
    public void A_missing_md_target_is_broken_and_a_ghost()
    {
        var bundle = Bundle.Load(Store("[missing](missing.md) [asset](missing.png)"));

        Assert.Equal((Source, "missing.md"), Assert.Single(bundle.BrokenLinks()));
        Assert.All(bundle.LinksFrom(Source), link => Assert.Equal(LinkTargetKind.Missing, link.TargetKind));
        Assert.Single(SiteIndex.Build(bundle).Ghosts);
        Assert.Single(SiteIndex.Build(bundle).Edges);
        Assert.Contains(BundleValidator.Validate(bundle).Diagnostics, d => d.Code == DiagnosticCode.BrokenLink && d.Message.Contains("missing.md", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../../../etc/passwd")]
    [InlineData("%2e%2e/%2e%2e/x.md")]
    [InlineData("%2F")]
    [InlineData("%00")]
    [InlineData("%")]
    [InlineData("%zz")]
    [InlineData("%C3%28")]
    [InlineData("..%2f..")]
    [InlineData("//host")]
    [InlineData("C:/x")]
    [InlineData("urn:x")]
    [InlineData("a:b.md")]
    public void Rejected_body_paths_never_become_edges_or_trigger_provider_reads(string path)
    {
        var store = Store($"[target]({path})").Add("x.md", Header);
        var bundle = Bundle.Load(store);

        Assert.Empty(bundle.LinksFrom(Source));
        Assert.Empty(bundle.BrokenLinks());
        Assert.Empty(bundle.Backlinks(ConceptId.Parse("x")));
        Assert.Equal(StoreWithNoLinkCalls(), store.Calls);
    }

    [Fact]
    public void Long_and_deep_body_paths_do_not_trigger_provider_reads()
    {
        Rejected_body_paths_never_become_edges_or_trigger_provider_reads(new string('a', 100_000) + ".md");
        Rejected_body_paths_never_become_edges_or_trigger_provider_reads(string.Concat(Enumerable.Repeat("../", 10_000)) + "x.md");
    }

    [Fact]
    public void Listed_targets_keep_case_unicode_form_and_literal_percent_signs()
    {
        var store = Store("[A](/Case.md) [a](/case.md) [NFC](/%C3%A9.png) [NFD](/e%CC%81.png) [encoded twice](/my%2520file.png) [once](</my file.png>)")
            .Add("Case.md", Header)
            .Add("case.md", Header)
            .Add("é.png", "NFC")
            .Add("e\u0301.png", "NFD")
            .Add("my%20file.png", "literal %20")
            .Add("my file.png", "literal space");
        var bundle = Bundle.Load(store);

        Assert.Equal(["Case.md", "case.md", "é.png", "e\u0301.png", "my%20file.png", "my file.png"],
            bundle.LinksFrom(Source).Select(link => link.Key?.ToString()));
        Assert.Equal([Source], bundle.Backlinks(ConceptId.Parse("Case")));
        Assert.Equal([Source], bundle.Backlinks(ConceptId.Parse("case")));
        Assert.Empty(bundle.BrokenLinks());
    }

    [Fact]
    public void Body_links_do_not_use_the_legacy_field_fallback()
    {
        var bundle = Bundle.Load(Store("[root](x.md) [explicit root](/x.md)").Add("x.md", Header));

        Assert.Equal((Source, "x.md"), Assert.Single(bundle.BrokenLinks()));
        Assert.Equal(["nested/x.md", "x.md"], bundle.LinksFrom(Source).Select(link => link.Key?.ToString()));
    }

    [Theory]
    [InlineData("/x.md/.")]
    [InlineData("/x.md/placeholder/..")]
    [InlineData("/x.md/%2e?rev=1#heading")]
    [InlineData("/x.md/placeholder/..#heading?ignored")]
    public void A_terminal_dot_segment_is_a_directory_even_when_the_file_exists(string path)
    {
        var bundle = Bundle.Load(Store($"[directory]({path})").Add("x.md", Header));
        var link = Assert.Single(bundle.LinksFrom(Source));
        Assert.Equal(LinkTargetKind.Directory, link.TargetKind);
        Assert.Equal("x.md", link.Key?.ToString());
        Assert.Null(link.Target);
        Assert.Empty(bundle.BrokenLinks());
        Assert.Empty(SiteIndex.Build(bundle).Edges);
    }

    [Fact]
    public void CommonMark_destinations_decode_escapes_and_character_references_once()
    {
        var bundle = Bundle.Load(Store("""
            [numeric](</target&#46;md>) [named](/plus&amp;name.md)
            [escape](/target\.md) [reference][ref] [escaped amp](</target\&#46;md>)

            [ref]: </target&#x2e;md>
            """)
            .Add("target.md", Header)
            .Add("plus&name.md", Header));

        var links = bundle.LinksFrom(Source).Where(link => link.TargetKind == LinkTargetKind.Concept);
        Assert.Equal(["target.md", "plus&name.md", "target.md", "target.md"],
            links.Select(link => link.Key?.ToString()));
    }

    private static IReadOnlyList<string> StoreWithNoLinkCalls()
    {
        var store = Store("").Add("x.md", Header);
        Bundle.Load(store);
        return store.Calls;
    }

    private static InMemoryBundleProvider Store(string body) =>
        new InMemoryBundleProvider().Add("nested/source.md", Header + body);
}
