// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;
using OKF4net.Yaml;

namespace OKF4net.Tests.Viewer;

/// <summary>Tests for the viewer's pure Bundle -> display-model projection.</summary>
public class SiteModelTests
{
    [Fact]
    public async Task Synchronous_projection_refuses_an_evictable_image_even_when_empty()
    {
        var bundle = await Bundle.LoadAsync(new InMemoryBundleProvider(), EvictableBodyTests.Options());
        var error = Assert.Throws<InvalidOperationException>(() => SiteModel.Build(bundle));
        Assert.Contains("BuildAsync", error.Message);
    }

    [Fact]
    public async Task Async_projection_matches_the_resident_bodies_and_refuses_a_mixed_image()
    {
        var provider = new InMemoryBundleProvider().Add("a.md", "---\ntype: Note\ntitle: Note\n---\n\n# Note\n\nBody");
        var resident = SiteModel.Build(await Bundle.LoadAsync(provider));
        var image = await Bundle.LoadAsync(provider, EvictableBodyTests.Options());
        var site = await SiteModel.BuildAsync(image);
        Assert.Equal(resident.IndexMarkdown, site.IndexMarkdown);
        Assert.Equal(resident.Pages[0].DisplayBody, site.Pages[0].DisplayBody);
        Assert.Equal(resident.Pages[0].Body, site.Pages[0].Body);

        provider.Add("a.md", "---\ntype: Note\n---\n\nchanged");
        await Assert.ThrowsAsync<BundleVersionMismatchException>(async () => await SiteModel.BuildAsync(image));
    }

    [Fact]
    public void RelativeHref_between_two_root_concepts_is_a_bare_filename()
        => Assert.Equal("b.html",
            SiteModel.RelativeHref(ConceptId.Parse("a"), ConceptId.Parse("b")));

    [Fact]
    public void RelativeHref_from_nested_to_root_walks_up()
        => Assert.Equal("../b.html",
            SiteModel.RelativeHref(ConceptId.Parse("tables/users"), ConceptId.Parse("b")));

    [Fact]
    public void RelativeHref_from_root_to_nested_walks_down()
        => Assert.Equal("tables/users.html",
            SiteModel.RelativeHref(ConceptId.Parse("a"), ConceptId.Parse("tables/users")));

    [Fact]
    public void RelativeHref_within_the_same_directory_is_a_bare_filename()
        => Assert.Equal("orders.html",
            SiteModel.RelativeHref(ConceptId.Parse("tables/users"), ConceptId.Parse("tables/orders")));

    [Fact]
    public void RelativeHref_across_sibling_directories_walks_up_then_down()
        => Assert.Equal("../glossary/term.html",
            SiteModel.RelativeHref(ConceptId.Parse("tables/users"), ConceptId.Parse("glossary/term")));

    [Fact]
    public void RelativeHref_from_deeply_nested_walks_up_once_per_level()
        => Assert.Equal("../../b.html",
            SiteModel.RelativeHref(ConceptId.Parse("a/b/c"), ConceptId.Parse("b")));

    [Fact]
    public void RelativeHref_when_an_ancestor_segment_collides_with_a_shallower_concept_name()
    {
        // from = a/b/c lives in directory a/b. to = a/b is itself a concept,
        // but "a/b" is also a *directory prefix* of `from` -- the common-prefix
        // walk only compares fromDir against to's directory segments (all but
        // to's last), so common stops at 1 ("a") rather than matching "b" too:
        // toPath.Count - 1 = 1, so the loop bound never lets common reach 2.
        // That leaves one level to walk up (fromDir.Count - common = 2 - 1 = 1)
        // and "b" (to's own last segment) to walk back down to.
        Assert.Equal("../b.html",
            SiteModel.RelativeHref(ConceptId.Parse("a/b/c"), ConceptId.Parse("a/b")));
    }

    [Fact]
    public void RelativeHref_reverse_when_the_target_nests_under_a_same_named_concept()
    {
        // from = a/b sits in directory a (fromDir = ["a"]). to = a/b/c's
        // directory prefix is ["a","b"]; the common-prefix walk matches only
        // "a" (common = 1) since fromDir has just one segment to offer, so no
        // "../" is needed (fromDir.Count - common = 0) and the remaining
        // "b/c" of to's path is walked straight down to.
        Assert.Equal("b/c.html",
            SiteModel.RelativeHref(ConceptId.Parse("a/b"), ConceptId.Parse("a/b/c")));
    }

    private static Bundle LoadBundle(TempDir tmp)
    {
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        tmp.Write("tables/users.md",
            "---\ntype: table\ntitle: Users\ndescription: The users table\ntags:\n  - core\n---\nBody line about users.\n");
        return Bundle.Load(tmp.Path);
    }

    [Fact]
    public void Build_emits_one_page_per_concept()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        var page = Assert.Single(site.Pages);
        Assert.Equal("tables/users", page.Id.ToString());
    }

    [Fact]
    public void Build_uses_the_frontmatter_title_as_the_page_title()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        Assert.Equal("Users", site.Pages[0].Title);
    }

    [Fact]
    public void Build_falls_back_to_the_concept_id_when_the_title_is_missing()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("untitled.md", "---\ntype: note\ntitle: \"\"\ndescription: d\n---\nBody\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        Assert.Equal("untitled", Assert.Single(site.Pages).Title);
    }

    [Fact]
    public void Build_maps_the_concept_id_to_an_html_path()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        Assert.Equal("tables/users.html", site.Pages[0].RelativeHtmlPath);
    }

    [Fact]
    public void Build_carries_the_raw_markdown_body_unmodified()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        // OkfDocument.Parse strips the trailing newline (see DocumentTests'
        // "trailing newline is dropped on parse"), so the projected body
        // does not carry one back either.
        Assert.Equal("Body line about users.", site.Pages[0].Body);
    }

    [Fact]
    public void Build_preserves_frontmatter_key_order()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        Assert.Equal(
            ["type", "title", "description", "tags"],
            site.Pages[0].Frontmatter.Select(e => e.Key).ToArray());
    }

    [Fact]
    public void Build_renders_a_non_scalar_frontmatter_value_rather_than_dropping_it()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        // `tags` is a sequence: AsDisplayString() returns null for non-scalars,
        // so the projection must fall back rather than emit an empty cell.
        var tags = site.Pages[0].Frontmatter.Single(e => e.Key == "tags");
        Assert.Contains("core", tags.Value);
    }

    /// <summary>
    /// A frontmatter the reader accepts can hold a value the emitter refuses to write: here a
    /// mapping, as a value and as a key, tagged with a tag only a <c>%TAG</c> directive can
    /// write. The page shows a short fixed note in that value's place (ruling R21 d) instead of
    /// the build dying, and the note says why.
    /// </summary>
    [Fact]
    public void Build_shows_a_fixed_note_for_a_value_the_emitter_refuses()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        tmp.Write("c.md", UnwritableValueConcept());
        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var entries = site.Pages.Single(p => p.Title == "T").Frontmatter;
        var y = entries.Single(e => e.Key == "y");
        Assert.Equal(SiteModel.UnwritableValueNote, y.Value);
        Assert.Equal("(not shown: this value cannot be written as YAML)", SiteModel.UnwritableValueNote);
        Assert.False(y.Structured);
        Assert.Equal("k", entries.Single(e => e.Key == SiteModel.UnwritableValueNote).Value);
        Assert.Equal("plain", entries.Single(e => e.Key == "s").Value);
    }

    /// <summary>
    /// The concept of <see cref="Build_shows_a_fixed_note_for_a_value_the_emitter_refuses"/>: read
    /// by the reader, refused by the emitter (a tag resolved from <c>%TAG !e! foo</c> is neither
    /// local nor a URI, so no form without the directive gives it back).
    /// </summary>
    internal static string UnwritableValueConcept() =>
        "---\n%TAG !e! foo\n--- # tags\ntype: note\ntitle: T\ndescription: D\ns: plain\ny: !e!bar {a: 1}\n? !e!bar {b: 2}\n: k\n---\nBody.\n";

    /// <summary>
    /// Ruling R31: a value nested 990 deep around 3 000 scalars, 8 KB of valid YAML, is written with
    /// about 2 000 characters of indentation per scalar, 6.9 MB. A page shows its structured values under
    /// one budget of <see cref="YamlEmitter.MaxDisplayChars"/>: this one passes it alone and is shown as the
    /// note, while the concept's other values stay shown.
    /// </summary>
    [Fact]
    public void Build_shows_the_note_for_a_value_whose_text_passes_the_display_limit()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        tmp.Write("c.md", $"---\ntype: note\ntitle: T\ndescription: D\nsmall: {{a: [1, 2]}}\ndeep: {NestedAround(990, 3_000)}\n---\nBody.\n");
        var bundle = Bundle.Load(tmp.Path);
        var deep = bundle.Concepts.Single().Document.Frontmatter.AsMapping().Get("deep")!;
        Assert.InRange(YamlEmitter.Emit(deep).Length, YamlEmitter.MaxDisplayChars + 1, 16 * 1024 * 1024); // not vacuous

        var entries = SiteModel.Build(bundle).Pages.Single(p => p.Title == "T").Frontmatter;

        Assert.Equal(SiteModel.PageLimitNote, entries.Single(e => e.Key == "deep").Value);
        Assert.Equal("(not shown: this value's text would pass the 4 MiB of frontmatter a page shows)", SiteModel.PageLimitNote);
        Assert.Equal("a:\n  - 1\n  - 2", entries.Single(e => e.Key == "small").Value);
    }

    /// <summary>
    /// The budget is the page's, not each value's: three values of about 3 MB each, 4 KB of text each, would
    /// otherwise make a page of 9 MB (and a thousand of them one of 3 GB). The first values that fit are shown,
    /// the rest are the note, and the page's emitted text stays within the budget.
    /// </summary>
    [Fact]
    public void Build_shows_a_page_s_structured_values_under_one_budget()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        var values = string.Concat(Enumerable.Range(1, 3).Select(i => $"deep{i}: {NestedAround(990, 1_000)}\n"));
        tmp.Write("c.md", $"---\ntype: note\ntitle: T\ndescription: D\n{values}---\nBody.\n");

        var entries = SiteModel.Build(Bundle.Load(tmp.Path)).Pages.Single(p => p.Title == "T").Frontmatter;

        var shown = entries.Where(e => e.Key.StartsWith("deep", StringComparison.Ordinal) && e.Value != SiteModel.PageLimitNote).ToList();
        Assert.Equal(["deep1"], shown.Select(e => e.Key));
        Assert.Equal(SiteModel.PageLimitNote, entries.Single(e => e.Key == "deep2").Value);
        Assert.Equal(SiteModel.PageLimitNote, entries.Single(e => e.Key == "deep3").Value);
        Assert.True(entries.Sum(e => (long)e.Key.Length + e.Value.Length) <= YamlEmitter.MaxDisplayChars);
    }

    /// <summary>
    /// Ruling R36: besides each page's limit, the site shows at most
    /// <see cref="SiteModel.MaxSiteDisplayChars"/> (64 MiB) of emitted frontmatter, so a bundle of many
    /// such pages cannot hold gigabytes in memory or on disk. Pinned with a smaller site budget (the
    /// internal overload): three pages of one 2.96 MB value each, under 8 MiB, show the first two and
    /// the site note on the third.
    /// </summary>
    [Fact]
    public void Build_shows_the_site_s_structured_values_under_one_budget()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        for (var i = 1; i <= 3; i++)
        {
            tmp.Write($"c{i}.md", $"---\ntype: note\ntitle: T{i}\ndescription: D\ndeep: {NestedAround(990, 1_000)}\n---\nBody.\n");
        }

        var site = SiteModel.Build(Bundle.Load(tmp.Path), siteDisplayChars: 8 * 1024 * 1024);

        string Deep(int i) => site.Pages.Single(p => p.Title == $"T{i}").Frontmatter.Single(e => e.Key == "deep").Value;
        Assert.True(Deep(1).Length > 2_000_000);
        Assert.True(Deep(2).Length > 2_000_000);
        Assert.Equal(SiteModel.SiteLimitNote, Deep(3));
        Assert.Equal("(not shown: this value's text would pass the 64 MiB of frontmatter the site shows)", SiteModel.SiteLimitNote);
        Assert.Equal(64 * 1024 * 1024, SiteModel.MaxSiteDisplayChars);
    }

    /// <summary>
    /// A Codex review found a list of scalars and a scalar value outside the budget: aliases copy a 1 KiB scalar, so
    /// 25 KB of file made an 8 MB joined list (nine such files, 75 MB, past the site's 64 MiB), and 5 000 entries
    /// <c>k: *s</c> made 5 MB on a page. Every text a page shows, a key, a scalar, a joined list, is taken from the
    /// page's and the site's budget before it is built.
    /// </summary>
    [Fact]
    public void Build_counts_a_joined_list_and_a_scalar_under_the_page_budget()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        var fan = string.Join(",", Enumerable.Repeat("*s", 8192));
        var many = string.Concat(Enumerable.Range(0, 5000).Select(i => $"k{i}: *s\n"));
        tmp.Write("c.md", $"---\ntype: note\ntitle: T\ndescription: D\nseed: &s {new string('a', 1024)}\nfanout: [{fan}]\n{many}---\nBody.\n");

        var entries = SiteModel.Build(Bundle.Load(tmp.Path)).Pages.Single(p => p.Title == "T").Frontmatter;

        Assert.Equal(SiteModel.PageLimitNote, entries.Single(e => e.Key == "fanout").Value);
        var notes = entries.Count(e => e.Value == SiteModel.PageLimitNote);
        Assert.InRange(notes, 900, 1_000);   // 5 000 KiB asked, 4 MiB shown: the entries past the budget
        Assert.Equal("aaaa", entries.Single(e => e.Key == "k0").Value[..4]);
        Assert.True(entries.Where(e => e.Value != SiteModel.PageLimitNote).Sum(e => (long)e.Key.Length + e.Value.Length) <= YamlEmitter.MaxDisplayChars);
    }

    [Fact]
    public void Build_counts_a_joined_list_under_the_site_budget()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root index\nokf_version: \"0.2\"\n---\n");
        var list = string.Join(",", Enumerable.Repeat("*s", 2048));   // 2 MiB joined per page
        for (var i = 1; i <= 3; i++)
        {
            tmp.Write($"c{i}.md", $"---\ntype: note\ntitle: T{i}\ndescription: D\nseed: &s {new string('a', 1024)}\nlist: [{list}]\n---\nBody.\n");
        }

        var site = SiteModel.Build(Bundle.Load(tmp.Path), siteDisplayChars: 5 * 1024 * 1024);

        string List(int i) => site.Pages.Single(p => p.Title == $"T{i}").Frontmatter.Single(e => e.Key == "list").Value;
        Assert.True(List(1).Length > 2_000_000);
        Assert.True(List(2).Length > 2_000_000);
        Assert.Equal(SiteModel.SiteLimitNote, List(3));
    }

    /// <summary>A flow value: <paramref name="depth"/> nested sequences around <paramref name="scalars"/> scalars.</summary>
    internal static string NestedAround(int depth, int scalars) =>
        new string('[', depth) + string.Join(",", Enumerable.Repeat("a", scalars)) + new string(']', depth);

    [Fact]
    public void Build_records_the_bundle_root()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        Assert.Equal(tmp.Path, site.BundleRoot);
    }

    private static Bundle LoadLinkedBundle(TempDir tmp)
    {
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("tables/users.md",
            "---\ntype: table\ntitle: Users\ndescription: d\n---\n"
            + "See [term](../glossary/term.md) and [gone](../glossary/missing.md).\n"
            + "External [site](https://example.com) and [anchor](#section).\n");
        tmp.Write("glossary/term.md", "---\ntype: term\ntitle: Term\ndescription: d\n---\nA term.\n");
        return Bundle.Load(tmp.Path);
    }

    [Fact]
    public void Build_resolves_an_internal_link_to_the_target_pages_relative_href()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadLinkedBundle(tmp));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = users.Links.Single(l => l.RawTarget == "../glossary/term.md");
        Assert.Equal("../glossary/term.html", link.Href);
        Assert.True(link.Exists);
    }

    [Fact]
    public void Build_uses_the_title_stripped_link_destination_as_the_table_key()
    {
        // RawTarget is ResolvedLink.Raw, which Links.cs's StripTitle has
        // already trimmed and stripped of an optional "title" suffix -- not
        // the literal markdown source text. That is the right key for a
        // target like this one, whose path contains nothing marked's
        // client-side cleanUrl step (encodeURI) would rewrite: a
        // CommonMark renderer (including marked) then puts exactly this
        // title-stripped string in the rendered anchor's href, so it is
        // what viewer.js looks the link up by at render time. That
        // byte-for-byte match is NOT a universal guarantee, though -- see
        // Build_does_not_encode_a_non_ascii_fragment_in_the_table_key below
        // for the case where a fragment defeats it, and viewer.js's
        // decodeURI fallback that recovers from it.
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("a/b.md", "---\ntype: note\ntitle: B\ndescription: d\n---\nB.\n");
        tmp.Write("tables/users.md",
            "---\ntype: table\ntitle: Users\ndescription: d\n---\n"
            + "See [x](../a/b.md \"Title\").\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = Assert.Single(users.Links);
        Assert.Equal("../a/b.md", link.RawTarget);
    }

    /// <summary>
    /// The two gaps viewer.js used to document: a reference-style link and an
    /// angle-bracket destination never reached the rewiring table, so the rendered page
    /// kept a dead link to a <c>.md</c> file. marked puts the definition's destination —
    /// and the destination without its angle brackets — in the href, which is exactly the
    /// key the table now carries.
    /// </summary>
    [Theory]
    [InlineData("See [the term][t].\n\n[t]: ../glossary/term.md\n")]
    [InlineData("See [term].\n\n[term]: ../glossary/term.md \"Term\"\n")]
    [InlineData("See [the term](<../glossary/term.md>).\n")]
    public void Build_rewires_reference_and_angle_bracket_links(string body)
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("glossary/term.md", "---\ntype: term\ntitle: Term\ndescription: d\n---\nA term.\n");
        tmp.Write("tables/users.md", "---\ntype: table\ntitle: Users\ndescription: d\n---\n" + body);

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = Assert.Single(users.Links);
        Assert.Equal("../glossary/term.md", link.RawTarget);
        Assert.Equal("../glossary/term.html", link.Href);
        Assert.True(link.Exists);
    }

    [Fact]
    public void Build_marks_a_link_to_a_missing_concept_as_broken()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadLinkedBundle(tmp));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = users.Links.Single(l => l.RawTarget == "../glossary/missing.md");
        Assert.False(link.Exists);
    }

    [Fact]
    public void Build_preserves_a_fragment_onto_the_rewired_href_for_an_existing_target()
    {
        // I1: `RelativeHref` operates on the resolved `ConceptId`, which
        // never carries a fragment (concept ids cannot contain `#`), so a
        // deep link's `#usage` must be re-attached from the raw target
        // string onto the generated href -- otherwise every deep link lands
        // on the top of the target page instead of the section it named.
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("a/b.md", "---\ntype: note\ntitle: B\ndescription: d\n---\n## Usage\nBody.\n");
        tmp.Write("tables/users.md",
            "---\ntype: table\ntitle: Users\ndescription: d\n---\n"
            + "See [the usage section](../a/b.md#usage).\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = users.Links.Single(l => l.RawTarget == "../a/b.md#usage");
        Assert.True(link.Exists);
        Assert.Equal("../a/b.html#usage", link.Href);
    }

    [Fact]
    public void Build_still_flags_a_fragment_link_to_a_missing_concept_as_broken()
    {
        // I1, the broken-link half: splitting off the fragment must not
        // change the existence check (ConceptLink.Resolve already strips it
        // before resolving), and a fragment tagging along on a broken
        // link's href is harmless -- viewer.js never reads href when
        // exists is false.
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("tables/users.md",
            "---\ntype: table\ntitle: Users\ndescription: d\n---\n"
            + "See [gone](../glossary/missing.md#usage).\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = users.Links.Single(l => l.RawTarget == "../glossary/missing.md#usage");
        Assert.False(link.Exists);
    }

    [Fact]
    public void Build_does_not_encode_a_non_ascii_fragment_in_the_table_key()
    {
        // I2: the table key is `ResolvedLink.Raw`, verbatim -- it is never
        // run through anything resembling marked's client-side `encodeURI`
        // step. Given ConceptId's restricted segment charset, a fragment is
        // the only place a raw target can carry a character `encodeURI`
        // would rewrite, so this locks in that the C# side does not attempt
        // to pre-encode it: viewer.js is responsible for reconciling the
        // (possibly percent-encoded) DOM href against this raw key.
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("a/b.md", "---\ntype: note\ntitle: B\ndescription: d\n---\nB.\n");
        tmp.Write("tables/users.md",
            "---\ntype: table\ntitle: Users\ndescription: d\n---\n"
            + "See [x](../a/b.md#café).\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        var link = Assert.Single(users.Links);
        Assert.Equal("../a/b.md#café", link.RawTarget);
    }

    [Fact]
    public void Build_leaves_external_and_anchor_links_out_of_the_rewiring_table()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadLinkedBundle(tmp));

        var users = site.Pages.Single(p => p.Id.ToString() == "tables/users");
        Assert.DoesNotContain(users.Links, l => l.RawTarget.StartsWith("https://", StringComparison.Ordinal));
        Assert.DoesNotContain(users.Links, l => l.RawTarget.StartsWith("#", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_records_backlinks_pointing_at_a_concept()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadLinkedBundle(tmp));

        var term = site.Pages.Single(p => p.Id.ToString() == "glossary/term");
        var backlink = Assert.Single(term.Backlinks);
        Assert.Equal("../tables/users.html", backlink.Href);
        Assert.True(backlink.Exists);
    }

    [Fact]
    public void Build_generates_index_markdown_linking_to_generated_pages()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        Assert.Contains("[Users](tables/users.html)", site.IndexMarkdown);
    }

    [Fact]
    public void Build_groups_index_entries_by_concept_type()
    {
        using var tmp = new TempDir();
        var site = SiteModel.Build(LoadBundle(tmp));

        Assert.Contains("# table", site.IndexMarkdown);
    }

    [Fact]
    public void Build_surfaces_parse_errors_rather_than_dropping_them()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");
        tmp.Write("good.md", "---\ntype: note\ntitle: Good\ndescription: d\n---\nBody\n");
        // A mapping that omits `type` is a non-concept (§3.2). An unterminated
        // frontmatter block is a parse failure (§11.1) that Bundle.Load records.
        tmp.Write("broken.md", "---\ntitle: No closing delimiter\nBody\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        var error = Assert.Single(site.ParseErrors);
        Assert.Contains("broken.md", error.Path);
        Assert.False(string.IsNullOrWhiteSpace(error.Error));
    }

    [Fact]
    public void Build_on_an_empty_bundle_yields_an_empty_site_not_an_error()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "---\ntype: index\ntitle: Root\ndescription: Root\n---\n");

        var site = SiteModel.Build(Bundle.Load(tmp.Path));

        Assert.Empty(site.Pages);
        Assert.Empty(site.ParseErrors);
    }
}
