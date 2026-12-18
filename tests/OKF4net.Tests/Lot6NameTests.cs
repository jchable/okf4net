// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Agents;
using OKF4net.Catalog;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;

namespace OKF4net.Tests;

public class Lot6NameTests
{
    private const string Note = "---\ntype: Note\n---\n";

    [Theory]
    [InlineData("")]
    [InlineData(".-")]
    public void An_oversized_slug_is_truncated_to_a_valid_segment(string punctuation)
    {
        var stem = new string('a', BundleKey.MaxUtf8Bytes - punctuation.Length);
        var slug = ConceptId.Slugify(stem + punctuation + "suffix");
        Assert.Equal(stem, slug);
        ConceptId.ValidateSegment(slug);
    }

    [Theory]
    [InlineData("index.html/x")]
    [InlineData("x.html/y")]
    [InlineData("assets/viewer.js/x")]
    [InlineData("~okf-images/x")]
    [InlineData("graph.html/g")]
    public void Generated_directories_avoid_generated_files_and_reserved_image_paths(string id)
    {
        var store = new InMemoryBundleProvider().Add(id + ".md", Note);
        if (id == "x.html/y")
        {
            store.Add("x.md", Note + $"[target](/{id}.md)");
        }

        var bundle = Bundle.Load(store);
        var site = SiteModel.Build(bundle);
        var page = Assert.Single(site.Pages, p => p.Id.ToString() == id);
        if (id == "x.html/y")
        {
            var href = Assert.Single(Assert.Single(site.Pages, p => p.Id.Name == "x").Links).Href;
            Assert.Equal(page.RelativeHtmlPath, Uri.UnescapeDataString(href));
        }
        Assert.Equal(page.RelativeHtmlPath, Assert.Single(site.Index!.Concepts, c => c.Id.Equals(page.Id)).Path);
        Assert.Contains(page.RelativeHtmlPath.Split('/'), segment => segment.StartsWith('~'));
        Assert.DoesNotContain("~okf-images/", page.RelativeHtmlPath);
        using var output = new TempDir();
        var written = HtmlWriter.Write(site, output.Path);
        Assert.All(written, path => Assert.True(File.Exists(Path.Combine(output.Path, path))));
    }

    [Theory]
    [InlineData("index.html/x.html")]
    [InlineData("x.html/y.html")]
    [InlineData("assets/viewer.js/x.html")]
    [InlineData("~okf-images")]
    [InlineData("~okf-images/x.html")]
    [InlineData("graph.html/g.html")]
    public void Conflicting_explicit_output_paths_fail_before_writing(string path)
    {
        using var output = new TempDir();
        var site = SiteModel.Build(Bundle.Load(new InMemoryBundleProvider().Add("x.md", Note).Add("y.md", Note)));
        var pages = site.Pages.Select(p => p.Id.Name == "y" ? p with { RelativeHtmlPath = path } : p).ToList();
        Assert.Throws<ArgumentException>(() => HtmlWriter.Write(site with { Pages = pages }, output.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output.Path));
    }

    [Fact]
    public void The_viewer_projects_encoded_colon_links_and_authorizes_generated_index_links()
    {
        using var output = new TempDir();
        var site = SiteModel.Build(Bundle.Load(new InMemoryBundleProvider()
            .Add("source.md", Note + "[target](a%3Ab.md) [asset](/asset.png) [outside](../../canary.md)")
            .Add("a:b.md", Note).Add("asset.png", "image")));
        var target = Assert.Single(site.Pages, p => p.Id.Name == "a:b");
        var link = Assert.Single(Assert.Single(site.Pages, p => p.Id.Name == "source").Links);
        Assert.Equal("a%3Ab.md", link.RawTarget);
        Assert.Equal(target.RelativeHtmlPath, link.Href);
        HtmlWriter.Write(site, output.Path);
        var html = File.ReadAllText(Path.Combine(output.Path, "index.html"));
        Assert.Contains($"\"{target.RelativeHtmlPath}\":{{\"href\":\"{target.RelativeHtmlPath}\",\"exists\":true}}", html);
    }

    [Theory]
    [InlineData("my concept")]
    [InlineData("café")]
    [InlineData("département/my concept")]
    [InlineData("-draft")]
    [InlineData("a:b")]
    public void A_concept_named_with_a_space_or_an_accent_is_a_concept(string name)
    {
        var bundle = Bundle.Load(new InMemoryBundleProvider().Add(name + ".md", Note));
        var concept = Assert.Single(bundle.Concepts);
        Assert.Equal(name, concept.Id.ToString());
        Assert.Equal(name + ".md", concept.Id.ToKey().ToString());
        Assert.True(BundleValidator.Validate(bundle).IsConformant);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("a\u0000b")]
    [InlineData("a\u0085b")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void ConceptId_still_refuses_dot_names_and_controls(string segment)
        => Assert.Throws<ConceptIdException>(() => ConceptId.ValidateSegment(segment));

    [Fact]
    public void Names_keep_their_unicode_forms_and_the_bundle_key_length_limit()
    {
        var bundle = Bundle.Load(new InMemoryBundleProvider()
            .Add("café.md", Note)
            .Add("cafe\u0301.md", Note));
        Assert.Equal(2, bundle.Concepts.Count);
        Assert.NotEqual(ConceptId.Parse("café"), ConceptId.Parse("cafe\u0301"));
        Assert.Throws<ConceptIdException>(() => ConceptId.ValidateSegment(new string('a', 100_000)));
    }

    [Fact]
    public void A_drive_like_id_keeps_the_bundle_root_when_projected_to_a_path()
    {
        var root = Path.GetFullPath("bundle");
        Assert.Equal(Path.Join(root, "c:x.md"), ConceptId.Parse("c:x").ToPath(root));
        Assert.Equal(Path.Combine("c:", "x.md"), ConceptId.Parse("x").ToPath("c:"));
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("café")]
    [InlineData("-draft")]
    public void Catalog_identifiers_keep_the_ascii_rule(string identifier)
    {
        using var root = new TempDir();
        var manifest = $"{{\"version\":1,\"sources\":[{{\"id\":\"{identifier}\",\"path\":\"./docs\"}}]}}";
        Assert.False(CatalogManifestParser.TryParse(manifest, root.Path, out _, out var diagnostics));
        Assert.Contains(diagnostics, d => d.Code == CatalogDiagnosticCode.InvalidSourceId);
        Assert.Throws<ArgumentException>(() => new KnowledgeAccessScope(tenantId: identifier));
#pragma warning disable CS0618 // Exercise the retained V1 memory directory.
        Assert.Throws<ArgumentException>(() => new OkfContextProvider(new OkfBundleTools(root.Path),
            new OkfContextProviderOptions { MemoryDirectory = identifier }));
#pragma warning restore CS0618
    }

    [Fact]
    public void The_index_writes_percent_encoded_links_and_they_resolve()
    {
        var store = new InMemoryBundleProvider(canWrite: true)
            .Add("my folder/café %20#(1).md", Note)
            .Add("a:b.md", Note);
        Assert.True(IndexGenerator.RegenerateIndexes(store).Succeeded);

        CheckIndex("index.md", ("a%3Ab.md", "a:b.md"), ("my%20folder/index.md", "my folder/index.md"));
        CheckIndex("my folder/index.md", ("caf%C3%A9%20%2520%23%281%29.md", "my folder/café %20#(1).md"));

        void CheckIndex(string name, params (string Href, string Key)[] expected)
        {
            var index = BundleKey.Parse(name);
            using var obj = store.Read(index);
            using var reader = new StreamReader(obj.Content);
            var links = LinkScanner.ExtractLinks(reader.ReadToEnd());
            Assert.Equal(expected.Select(e => e.Href), links.Select(l => l.Target));
            foreach (var (href, key) in expected)
            {
                Assert.Equal(ResourceKeyOutcome.Candidate, ResourceKeyResolver.Resolve(index, href, out var actual));
                Assert.Equal(BundleKey.Parse(key), actual);
                Assert.True(store.Exists(actual!));
            }
        }
    }

    [Fact]
    public void The_index_keeps_links_whose_file_names_contain_label_delimiters()
    {
        var store = new InMemoryBundleProvider(canWrite: true).Add("a]b/c[d.md", Note);
        Assert.True(IndexGenerator.RegenerateIndexes(store).Succeeded);
        foreach (var (index, href) in new[] { ("index.md", "a%5Db/index.md"), ("a]b/index.md", "c%5Bd.md") })
        {
            using var obj = store.Read(BundleKey.Parse(index));
            using var reader = new StreamReader(obj.Content);
            Assert.Equal(href, Assert.Single(LinkScanner.ExtractLinks(reader.ReadToEnd())).Target);
        }

        var site = SiteModel.Build(Bundle.Load(store));
        Assert.Equal("a%5Db/c%5Bd.html", Assert.Single(LinkScanner.ExtractLinks(site.IndexMarkdown)).Target);
    }

    [Theory]
    [InlineData(BundleKeyPolicy.Native, "Folder/existing.md", "folder/new")]
    [InlineData(BundleKeyPolicy.Strict, "Folder/existing.md", "folder/new")]
    [InlineData(BundleKeyPolicy.Native, "Folder/Existing.md", "Folder/existing")]
    [InlineData(BundleKeyPolicy.Strict, "Folder/Existing.md", "Folder/existing")]
    public void A_creation_next_to_a_case_twin_is_refused_whatever_the_policy(BundleKeyPolicy policy, string existing, string id)
    {
        var store = new InMemoryBundleProvider(canWrite: true).Add(existing, Note);
        var writer = new BundleConceptWriter(store, options: new BundleLoadOptions { KeyPolicy = policy });
        var result = writer.WriteConcept(id, "type: Note\ntitle: New\ndescription: New.", "body");
        Assert.Contains("differs", result);
        Assert.False(store.Exists(BundleKey.Parse(id + ".md")));
    }

    [Fact]
    public void A_page_for_a_name_with_a_space_has_an_encoded_href_and_a_safe_file_name()
    {
        const string id = "my folder/café %20#";
        const string path = id + ".html";
        const string href = "my%20folder/caf%C3%A9%20%2520%23.html";
        var bundle = Bundle.Load(new InMemoryBundleProvider()
            .Add(id + ".md", Note)
            .Add("source.md", Note + $"[target]({href[..^5]}.md#usage)\n"));
        var site = SiteModel.Build(bundle);
        var page = Assert.Single(site.Pages, p => p.Id.ToString() == id);
        Assert.Equal(path, page.RelativeHtmlPath);
        Assert.Equal(path, Assert.Single(site.Index!.Concepts, c => c.Id.Equals(page.Id)).Path);
        Assert.Equal(href + "#usage", Assert.Single(Assert.Single(site.Pages, p => p.Id.Name == "source").Links).Href);
        Assert.Contains($"({href})", site.IndexMarkdown);
        using var output = new TempDir();
        HtmlWriter.Write(site, output.Path);
        Assert.True(File.Exists(Path.Combine(output.Path, path)));
    }

    [Fact]
    public void A_site_can_write_names_the_output_filesystem_cannot_represent_verbatim()
    {
        var bundle = Bundle.Load(new InMemoryBundleProvider()
            .Add("CON/a:b.md", Note)
            .Add("COM1.md", Note)
            .Add(new string('a', 300) + ".md", Note)
            .Add("café.md", Note)
            .Add("cafe\u0301.md", Note));
        var site = SiteModel.Build(bundle);
        Assert.Equal(5, site.Pages.Count);
        using var output = new TempDir();
        HtmlWriter.Write(site, output.Path);
        foreach (var page in site.Pages)
        {
            Assert.True(File.Exists(Path.Combine(output.Path, page.RelativeHtmlPath)));
            Assert.Equal(page.RelativeHtmlPath, Uri.UnescapeDataString(SiteModel.RelativeHref(ConceptId.Parse("source"), page.Id)));
        }

        Assert.Equal(5, site.Pages.Select(p => p.RelativeHtmlPath.Normalize()).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
