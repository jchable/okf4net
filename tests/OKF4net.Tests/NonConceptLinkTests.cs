// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using OKF4net.Agents;
using OKF4net.Cli;
using OKF4net.Viewer;

namespace OKF4net.Tests;

/// <summary>OKF v0.3 §6.1 and lot 3 §8: existing non-concepts are valid links, not edges.</summary>
public class NonConceptLinkTests
{
    [Theory]
    [InlineData("README.md")]
    [InlineData("nested/README.md")]
    [InlineData("index.md")]
    [InlineData("nested/index.md")]
    [InlineData("log.md")]
    [InlineData("nested/log.md")]
    public async Task Existing_non_concepts_are_neither_broken_nor_graph_edges(string target)
    {
        using var root = new TempDir();
        root.Write(target, "Read me.\n");
        root.Write("a.md", $"---\ntype: Note\n---\n[read](/{target}#section)\n");
        var bundle = Bundle.Load(root.Path);
        var id = ConceptId.Parse("a");
        var link = Assert.Single(bundle.LinksFrom(id));
        Assert.False(link.Exists);
        Assert.True(link.TargetIsNonConceptFile);
        Assert.Empty(bundle.BrokenLinks());
        Assert.Equal(LinkTargetKind.NonConceptFile, link.TargetKind);
        Assert.Empty(bundle.Backlinks(Assert.IsType<ConceptId>(link.Target)));
        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics, d => d.Code == DiagnosticCode.BrokenLink);
        Assert.DoesNotContain("-x", Cli("graph", root.Path), StringComparison.Ordinal);
        Assert.DoesNotContain(" -> ", Cli("graph", root.Path, "--dot"), StringComparison.Ordinal);
        Assert.Contains("1 internal (0 broken)", Cli("info", root.Path), StringComparison.Ordinal);
        using var info = JsonDocument.Parse(Cli("info", root.Path, "--json"));
        Assert.Equal(1, info.RootElement.GetProperty("linkCount").GetInt32());
        Assert.Equal(0, info.RootElement.GetProperty("brokenLinkCount").GetInt32());
        Assert.Empty(SiteIndex.Build(bundle).Ghosts);
        Assert.Empty(SiteIndex.Build(bundle).Edges);
        var tools = new OkfBundleTools(root.Path);
        var summary = await tools.GraphAsync();
        Assert.Contains("1 links", summary, StringComparison.Ordinal);
        Assert.Contains("0 broken links", summary, StringComparison.Ordinal);
        Assert.Contains(link.Target + " (not a concept)", await tools.GraphAsync("a"), StringComparison.Ordinal);
        Assert.Contains(link.Target + " (not a concept)", await tools.ReadConceptAsync("a"), StringComparison.Ordinal);
        using var site = new TempDir();
        HtmlWriter.Write(SiteModel.Build(bundle), site.Path);
        Assert.Contains("\"nonConcept\":true", File.ReadAllText(Path.Combine(site.Path, "a.html")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("no-type")]
    [InlineData("not-utf8")]
    public void Relative_links_classify_all_non_concept_reasons_but_not_absent_or_dot_targets(string kind)
    {
        using var root = new TempDir();
        var file = root.Write("README.md", kind == "no-type" ? "---\ntype: null\n---\n" : "Read me.");
        if (kind == "not-utf8")
        {
            File.WriteAllBytes(file, [0xff]);
        }

        root.Write(".hidden/README.md", "Read me.");
        root.Write("nested/a.md", "---\ntype: Note\n---\n[read](../README.md#section) [missing](../absent.md) [hidden](../.hidden/README.md)\n");
        var bundle = Bundle.Load(root.Path);
        var links = bundle.LinksFrom(ConceptId.Parse("nested/a"));
        Assert.True(links[0].TargetIsNonConceptFile);
        Assert.False(links[1].TargetIsNonConceptFile);
        Assert.DoesNotContain(links, l => l.Exists);
        Assert.DoesNotContain(bundle.BrokenLinks(), l => l.RawTarget == "../README.md#section");
        // Dot-name links may be rejected by ConceptId before graph resolution (lot 6).
        Assert.DoesNotContain(links.Skip(1), l => l.TargetIsNonConceptFile);
    }

    [Fact]
    public void Only_missing_targets_are_broken_and_concepts_keep_backlinks()
    {
        using var root = new TempDir();
        root.Write("bad.md", "---\ntype: [\n---\n");
        root.Write("b.md", "---\ntype: Note\n---\n");
        root.Write("a.md", "---\ntype: Note\n---\n[bad](bad.md) [missing](missing.md) [b](b.md)\n");
        var bundle = Bundle.Load(root.Path);
        Assert.Equal((ConceptId.Parse("a"), "missing.md"), Assert.Single(bundle.BrokenLinks()));
        Assert.Equal(LinkTargetKind.NonConceptFile, bundle.LinksFrom(ConceptId.Parse("a"))[0].TargetKind);
        Assert.Equal("a", Assert.Single(bundle.Backlinks(ConceptId.Parse("b"))).ToString());
        Assert.Single(SiteIndex.Build(bundle).Ghosts);
        Assert.Equal(2, SiteIndex.Build(bundle).Edges.Count);
    }

    private static string Cli(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, OkfCli.Run(args, TextReader.Null, output, error));
        Assert.Equal("", error.ToString());
        return output.ToString();
    }
}
