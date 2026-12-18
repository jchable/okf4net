// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // pins the obsolete path-based projections (lot D): the strings they always were, until their removal
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

/// <summary>
/// Tests for bundle loading and the cross-link graph, exercised against the
/// spec's Appendix A minimal example bundle.
/// </summary>
public class BundleTests
{
    /// <summary>
    /// Builds the Appendix A example bundle and returns its temp dir.
    /// </summary>
    private static TempDir AppendixA()
    {
        var tmp = new TempDir();
        tmp.Write(
            "datasets/sales.md",
            "---\n" +
            "type: BigQuery Dataset\n" +
            "title: Sales\n" +
            "description: All sales-related tables for the retail business.\n" +
            "resource: https://console.cloud.google.com/bigquery?p=acme&d=sales\n" +
            "tags: [sales]\n" +
            "timestamp: 2026-05-28T00:00:00Z\n" +
            "---\n\n" +
            "The sales dataset contains transactional tables, including\n" +
            "[orders](/tables/orders.md) and [customers](/tables/customers.md).\n");
        tmp.Write(
            "tables/orders.md",
            "---\n" +
            "type: BigQuery Table\n" +
            "title: Orders\n" +
            "description: One row per completed customer order.\n" +
            "resource: https://console.cloud.google.com/bigquery?p=acme&d=sales&t=orders\n" +
            "tags: [sales, orders]\n" +
            "timestamp: 2026-05-28T00:00:00Z\n" +
            "---\n\n" +
            "# Schema\n\n" +
            "Part of the [sales dataset](/datasets/sales.md). FK to [customers](/tables/customers.md).\n");
        tmp.Write(
            "tables/customers.md",
            "---\n" +
            "type: BigQuery Table\n" +
            "title: Customers\n" +
            "description: One row per customer.\n" +
            "timestamp: 2026-05-28T00:00:00Z\n" +
            "---\n\n" +
            "Linked from [orders](/tables/orders.md).\n");
        return tmp;
    }

    [Fact]
    public void Loads_all_concepts()
    {
        using var tmp = AppendixA();
        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(3, bundle.Count);
        Assert.True(bundle.Contains(ConceptId.Parse("tables/orders")));
        Assert.True(bundle.Contains(ConceptId.Parse("datasets/sales")));
        Assert.Empty(bundle.ParseErrors);
    }

    [Fact]
    public void Resolves_cross_links_and_backlinks()
    {
        using var tmp = AppendixA();
        var bundle = Bundle.Load(tmp.Path);

        var sales = ConceptId.Parse("datasets/sales");
        var orders = ConceptId.Parse("tables/orders");
        var customers = ConceptId.Parse("tables/customers");

        var salesLinks = bundle.LinksFrom(sales).Select(l => l.Target).ToList();
        Assert.Contains(orders, salesLinks);
        Assert.Contains(customers, salesLinks);
        Assert.All(bundle.LinksFrom(sales), l => Assert.True(l.Exists));

        // orders is linked from sales and customers.
        var backlinks = bundle.Backlinks(orders);
        Assert.Contains(sales, backlinks);
        Assert.Contains(customers, backlinks);

        Assert.Empty(bundle.BrokenLinks());
    }

    [Fact]
    public void Broken_links_are_detected_but_not_fatal()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "a.md",
            "---\ntype: Note\n---\nSee [missing](/does/not/exist.md).\n");
        var bundle = Bundle.Load(tmp.Path);
        var broken = bundle.BrokenLinks();
        Assert.Single(broken);
        Assert.Equal("/does/not/exist.md", broken[0].RawTarget);

        // Broken links are informational, not conformance errors.
        var report = BundleValidator.Validate(bundle);
        Assert.True(report.IsConformant);
        Assert.Contains(report.Of(Severity.Info), d => d.Message.Contains("does/not/exist"));
    }

    [Fact]
    public void Appendix_a_is_conformant()
    {
        using var tmp = AppendixA();
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);
        Assert.True(report.IsConformant);
        Assert.Equal(0, report.ErrorCount);
    }

    [Fact]
    public void Missing_type_is_a_non_concept_warning()
    {
        using var tmp = new TempDir();
        tmp.Write("bad.md", "---\ntitle: No Type\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var report = BundleValidator.Validate(bundle);
        Assert.True(report.IsConformant);
        Assert.Empty(bundle.Concepts);
        Assert.Equal(DiagnosticCode.MissingType, Assert.Single(report.Of(Severity.Warning)).Code);
    }

    [Fact]
    public void Reserved_files_are_recognized_not_concepts()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("index.md", "# Listing\n\n* [a](a.md)\n");
        tmp.Write("log.md", "# Log\n\n## 2026-05-22\n* **Update**: did a thing.\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(1, bundle.Count); // only a.md is a concept
        Assert.Single(bundle.IndexFiles);
        Assert.Single(bundle.LogFiles);
    }

    [Fact]
    public void Okf_version_read_from_root_index()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("index.md", "---\nokf_version: \"0.1\"\n---\n\n# Listing\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal("0.1", bundle.OkfVersion);
    }

    [Fact]
    public void Okf_version_reflects_the_load_time_snapshot_not_the_current_file()
    {
        // OkfVersion must be captured while Load builds the bundle, so it
        // stays consistent with the rest of the (immutable) snapshot. If it
        // were read lazily on first access, overwriting the root index.md
        // between Load and the first access would leak the newer on-disk
        // value ("0.2") into an instance that otherwise represents the "0.1"
        // load. Deleting it entirely likewise must not turn the value null.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        var indexPath = tmp.Write("index.md", "---\nokf_version: \"0.1\"\n---\n\n# Listing\n");
        var bundle = Bundle.Load(tmp.Path);

        // Mutate the file *before* the first OkfVersion read.
        File.WriteAllText(indexPath, "---\nokf_version: \"0.2\"\n---\n\n# Listing\n");
        Assert.Equal("0.1", bundle.OkfVersion);

        // And a later disappearance of the file does not change the answer.
        File.Delete(indexPath);
        Assert.Equal("0.1", bundle.OkfVersion);
    }

    [Fact]
    public void Walk_order_is_component_wise_not_a_flat_string_sort()
    {
        // Regression: a directory `orders/` containing `extra.md`, plus a
        // sibling file `orders.md`. The per-directory walk visits the
        // `orders` directory before the `orders.md` file (the directory
        // name "orders" sorts before "orders.md" since it's a string
        // prefix), so the correct concept order is `orders/extra` before
        // `orders` -- component-wise path ordering (directories sort before
        // sibling files). A flat ordinal sort of full path strings would
        // invert this, since '.' (0x2E) sorts before '\' (0x5C).
        using var tmp = new TempDir();
        tmp.Write("orders/extra.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("orders.md", "---\ntype: Note\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(2, bundle.Count);
        Assert.Equal("orders/extra", bundle.Concepts[0].Id.ToString());
        Assert.Equal("orders", bundle.Concepts[1].Id.ToString());
    }

    [Fact]
    public void Invalid_utf8_without_an_opening_fence_is_a_non_concept()
    {
        // Regression: File.ReadAllText silently substitutes U+FFFD for
        // invalid UTF-8 byte sequences instead of failing. Under OKF v0.3 §3.2,
        // a file without an opening fence is skipped, never decoded with replacement.
        using var tmp = new TempDir();
        File.WriteAllBytes(System.IO.Path.Combine(tmp.Path, "bad.md"), [0xC3, 0x28]);
        var bundle = Bundle.Load(tmp.Path);
        Assert.True(bundle.IsEmpty);
        Assert.Equal(NonConceptReason.NotUtf8, Assert.Single(bundle.NonConceptFiles).Reason);
    }

    [Fact]
    public void Dotfile_named_dot_md_is_not_treated_as_a_markdown_file()
    {
        // Regression: a file named EXACTLY ".md" has no extension -- a
        // leading-dot-only filename is a dotfile, not a "stem.ext" split --
        // so it must not be treated as a markdown file. Both .NET's
        // Path.GetExtension(".md") and a naive EndsWith(".md") check
        // return/match ".md", wrongly treating it as a markdown file. If
        // collected, it would even fail to parse -- FromPath strips ".md",
        // leaving an empty segment, which segment validation rejects --
        // surfacing as a spurious ParseErrors entry instead of being
        // silently skipped like any other non-.md file.
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\n---\nbody\n");
        File.WriteAllText(System.IO.Path.Combine(tmp.Path, ".md"), "not a real concept file");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Empty(bundle.ParseErrors);
        Assert.Equal(1, bundle.Count);
        Assert.Equal("a", bundle.Concepts[0].Id.ToString());
    }

    /// <summary>
    /// A YAML alias in one concept's frontmatter is a parse error for that file
    /// only: it lands in <see cref="Bundle.ParseErrors"/> with a message naming the
    /// feature, and the rest of the bundle still loads (permissive loading by design).
    /// </summary>
    [Fact]
    public void A_yaml_alias_lands_in_parse_errors_and_the_rest_loads()
    {
        using var tmp = new TempDir();
        tmp.Write("good.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("bad.md", "---\ntype: Note\nk: *a\n---\nbody\n");

        var bundle = Bundle.Load(tmp.Path);

        Assert.Equal(1, bundle.Count);
        Assert.Equal("good", bundle.Concepts[0].Id.ToString());
        var (path, error) = Assert.Single(bundle.ParseErrors);
        Assert.EndsWith("bad.md", path, StringComparison.Ordinal);
        Assert.Contains("alias", error, StringComparison.Ordinal);
        Assert.Contains("line 2", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// H3 review I1 (§4): the reviewer's two shapes of a closing fence typed with a
    /// leading space and a later column-0 <c>---</c> in the body. They used to land in
    /// <see cref="Bundle.ParseErrors"/> with an indented-fence message of their own.
    /// OKF v0.3 §4 and design §6.3 make an indented <c>---</c> YAML content, valid or
    /// not by the grammar. Porting rule (i) for the first shape, valid YAML 1.2: it
    /// loads, its title continued by <c>---</c> and its <c># Heading</c> line read as
    /// a YAML comment, as any YAML reader reads it. Porting rule (ii) for the second:
    /// still refused, by the grammar, on the line of <c>Some text.</c> (block line 7).
    /// </summary>
    [Fact]
    public void An_indented_closing_fence_is_yaml_content()
    {
        using var tmp = new TempDir();
        tmp.Write("good.md", "---\ntype: Note\n---\nbody\n");
        tmp.Write("first.md", "---\ntype: Metric\ntitle: T\n ---\n\n# Heading\n\n---\n\n## Section\ntext\n");
        tmp.Write("second.md", "---\ntype: Metric\ntitle: T\n ---\n\n# Heading\n\nSome text.\n\n---\n\nMore.\n");

        var bundle = Bundle.Load(tmp.Path);

        Assert.Equal(["first", "good"], bundle.Concepts.Select(c => c.Id.ToString()).Order(StringComparer.Ordinal));
        var first = bundle.Concepts.Single(c => c.Id.ToString() == "first");
        Assert.Equal("T ---", first.Document.Frontmatter.Title);
        Assert.Equal("## Section\ntext", first.Document.Body);
        var (path, error) = Assert.Single(bundle.ParseErrors);
        Assert.EndsWith("second.md", path, StringComparison.Ordinal);
        Assert.Equal("Invalid YAML in frontmatter: YAML error at line 7: expected ':' after a mapping key on the same line", error);
    }

    // ----------------------------------------------------------------
    // A2: symlink walk fidelity. The bundle walk classifies each directory
    // entry by its own type via lstat-based detection, reporting the type of
    // the entry ITSELF rather than its target. A symlink is neither a
    // directory nor a regular file, so it matches neither arm and the entry
    // is skipped outright -- different from Directory.Exists/File.Exists,
    // which resolve through the link.
    //
    // Both tests require symlink-creation privilege
    // (SeCreateSymbolicLinkPrivilege on Windows, absent without Developer
    // Mode or an elevated process). When it is unavailable they SKIP, via
    // Xunit.SkippableFact, so the run summary shows the missing prerequisite.
    // They used to return early on TempDir.TryCreate*Symlink's bool instead,
    // which counted as PASSED while verifying nothing -- once justified by
    // xunit v2 having no Assert.Skip, and not since the package arrived.
    // ----------------------------------------------------------------

    [SkippableFact]
    public void Symlinked_markdown_file_is_skipped_not_loaded_as_a_concept()
    {
        using var tmp = new TempDir();
        tmp.Write("real.md", "---\ntype: Note\ntitle: Real\n---\nbody\n");
        Skip.IfNot(tmp.TryCreateFileSymlink("link.md", "real.md"), "no symlink privilege on this machine");

        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(1, bundle.Count);
        Assert.Equal("real", bundle.Concepts[0].Id.ToString());
        Assert.False(bundle.Contains(ConceptId.Parse("link")));
        Assert.Empty(bundle.ParseErrors);
    }

    [SkippableFact]
    public void Symlinked_directory_is_not_descended_into()
    {
        using var tmp = new TempDir();
        tmp.Write("real/a.md", "---\ntype: Note\ntitle: A\n---\nbody\n");
        Skip.IfNot(tmp.TryCreateDirectorySymlink("linked", "real"), "no symlink privilege on this machine");

        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(1, bundle.Count);
        Assert.Equal("real/a", bundle.Concepts[0].Id.ToString());
        Assert.DoesNotContain(bundle.Concepts, c => c.Id.ToString().StartsWith("linked", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bundle_of_aliases_is_refused_at_the_memory_ceiling() =>
        AssertRefusedAtTheCeilingUnlikeItsPlainTwin(SnapshotMemoryCalibrationTests.BuildAliases(count: 5, entries: 50, aliases: 40));

    [Fact]
    public void A_bundle_of_expanded_tags_is_refused_at_the_memory_ceiling() =>
        AssertRefusedAtTheCeilingUnlikeItsPlainTwin(SnapshotMemoryCalibrationTests.BuildResolvedTags(count: 5, prefixChars: 1_000, tags: 40));

    [Fact]
    public void A_bundle_of_aliased_small_collections_is_refused_beyond_what_its_nodes_count()
    {
        // Five concepts, each copying a hundred one-entry mappings forty times: 12,040 nodes, 4,040 of them new objects.
        var provider = SnapshotMemoryCalibrationTests.BuildAliasedItems(count: 5, "{a: b}", items: 100, aliases: 40);
        var bytes = provider.Enumerate(null, BundleLimits.Default).Sum(l => SnapshotMemory.OfObject(l.Length!.Value));
        var options = new BundleLoadOptions { MemoryCeilingBytes = 2 * (bytes + (5 * SnapshotMemory.OfAliasCopies(12_040))) };
        Assert.Empty(Bundle.Load(provider).ParseProblems);

        var failure = Assert.Throws<BundleLoadException>(() => Bundle.Load(provider, options));

        Assert.IsType<BundleMemoryCeilingExceededException>(failure.InnerException);
    }

    /// <summary>
    /// A ceiling of twice what the byte term gives the declared sizes: <paramref name="provider"/> loads without a
    /// ceiling and is refused under it, while plain concepts of the same keys and sizes load under it.
    /// </summary>
    private static void AssertRefusedAtTheCeilingUnlikeItsPlainTwin(InMemoryBundleProvider provider)
    {
        var listings = provider.Enumerate(null, BundleLimits.Default).ToList();
        var options = new BundleLoadOptions { MemoryCeilingBytes = 2 * listings.Sum(l => SnapshotMemory.OfObject(l.Length!.Value)) };
        var unbounded = Bundle.Load(provider);
        Assert.Empty(unbounded.ParseProblems);

        var failure = Assert.Throws<BundleLoadException>(() => Bundle.Load(provider, options));

        Assert.IsType<BundleMemoryCeilingExceededException>(failure.InnerException);
        const string Head = "---\ntype: Note\n---\n\n";
        var twin = new InMemoryBundleProvider();
        foreach (var listing in listings)
        {
            twin.Add(listing.RawName, Head + new string('x', (int)listing.Length!.Value - Head.Length));
        }

        var plain = Bundle.Load(twin, options);
        Assert.Equal(listings.Count, plain.Count);
        Assert.Empty(plain.ParseProblems);
    }
}
