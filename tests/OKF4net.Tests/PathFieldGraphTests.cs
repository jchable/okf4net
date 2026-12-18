// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Agents;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;

namespace OKF4net.Tests;

public class PathFieldGraphTests
{
    private static readonly ConceptId Source = ConceptId.Parse("nested/source");
    private static readonly ConceptId Target = ConceptId.Parse("target");

    [Theory]
    [InlineData("/target.md", null)]
    [InlineData("target.md", null)]
    [InlineData("target.md", "0.2")]
    [InlineData("/target.md", "0.3")]
    public void A_path_field_to_a_concept_is_a_graph_edge(string path, string? version)
    {
        var store = Store($"resource: {path}\n").Add("target.md", Note());
        if (version is not null)
        {
            store.Add("index.md", $"---\nokf_version: \"{version}\"\n---\n# Index\n");
        }

        var bundle = Bundle.Load(store);
        var edge = Assert.Single(bundle.LinksFrom(Source));
        Assert.Equal("resource", edge.Field);
        Assert.Equal(Target, edge.Target);
        Assert.Equal(LinkTargetKind.Concept, edge.TargetKind);
        Assert.Equal("target.md", edge.Key?.ToString());
        Assert.Equal(path, edge.Raw);
        Assert.Single(SiteIndex.Build(bundle).Edges);
        Assert.Empty(SiteModel.Build(bundle).Pages.Single(page => page.Id.Equals(Source)).Links);
    }

    [Fact]
    public void A_directory_named_like_the_target_does_not_hide_the_root_fallback()
    {
        // nested/target.md/ is a directory, so the folder candidate is absent and §12.1 looks at the root.
        var bundle = Bundle.Load(Store("resource: target.md\n").Add("target.md", Note()).Add("nested/target.md/inner.md", Note()));
        var edge = Assert.Single(bundle.LinksFrom(Source), link => link.Field == "resource");
        Assert.Equal(Target, edge.Target);
        Assert.Equal("target.md", edge.Key?.ToString());
    }

    [Fact]
    public void Field_edges_resolve_all_six_fields_in_their_declared_order()
    {
        var bundle = Bundle.Load(Store("""
            resource: /target.md
            sources: [null, { resource: /my%20concept.md }]
            computation: /target.md
            executor: { resource: /target.md }
            attester: { resource: /target.md }
            status: deprecated
            superseded_by: /target.md

            """).Add("target.md", Note()).Add("my concept.md", Note()));

        var links = bundle.LinksFrom(Source);
        Assert.Equal(["resource", "sources[1].resource", "computation", "executor.resource", "attester.resource", "superseded_by"],
            links.Select(link => link.Field));
        Assert.Equal(ConceptId.Parse("my concept"), links[1].Target);
        Assert.Equal([Source], bundle.Backlinks(Target));
    }

    [Theory]
    [InlineData("0.3")]
    [InlineData("unreadable")]
    public void A_bare_field_does_not_fall_back_in_a_modern_or_unreadable_version(string version)
    {
        var bundle = Bundle.Load(Store("resource: target.md\n").Add("target.md", Note())
            .Add("index.md", $"---\nokf_version: \"{version}\"\n---\n# Index\n"));
        Assert.Empty(bundle.LinksFrom(Source));
        Assert.Empty(bundle.Backlinks(Target));
    }

    [Fact]
    public void A_local_non_concept_file_wins_over_a_legacy_root_concept()
    {
        var bundle = Bundle.Load(Store("resource: target.md\n")
            .Add("nested/target.md", "Non-concept")
            .Add("target.md", Note()));
        Assert.Empty(bundle.LinksFrom(Source));
        Assert.Empty(bundle.Backlinks(Target));
    }

    [Fact]
    public void A_path_field_to_a_missing_concept_is_not_a_broken_link()
    {
        var bundle = Bundle.Load(Store("resource: missing.md\nsources: [{ resource: /target.md }]\n")
            .Add("target.md", Note()));
        Assert.Equal("sources[0].resource", Assert.Single(bundle.LinksFrom(Source)).Field);
        Assert.Empty(bundle.BrokenLinks());
        Assert.Empty(SiteIndex.Build(bundle).Ghosts);
        Assert.Contains(BundleValidator.Validate(bundle).Diagnostics, d => d.Code == DiagnosticCode.FrontmatterPathMissing);
    }

    [Fact]
    public void A_scope_descriptor_in_sources_is_not_resolved_and_informs()
    {
        var store = Store("sources: [null, { resource: all queries in BigQuery project X }]\n")
            .Add("nested/all queries in BigQuery project X", "asset");
        var bundle = Bundle.Load(store);
        var concept = Assert.Single(bundle.Concepts);
        var field = Assert.Single(concept.Document.FrontmatterResources());
        Assert.Equal("sources[1].resource", field.Field);
        Assert.Equal(FrontmatterResourceKind.ScopeDescriptor, field.Kind);
        Assert.Empty(bundle.LinksFrom(Source));

        store.ClearCalls();
        var diagnostic = Assert.Single(BundleValidator.Validate(bundle).Diagnostics, d => d.Field == field.Field);
        Assert.Equal(DiagnosticCode.SourceScopeDescriptor, diagnostic.Code);
        Assert.Equal(Severity.Info, diagnostic.Severity);
        Assert.DoesNotContain(store.Calls, call => call.Contains("all queries", StringComparison.Ordinal));
    }

    [Fact]
    public void Superseded_by_is_a_path_field_and_an_edge()
    {
        var bundle = Bundle.Load(Store("status: deprecated\nsuperseded_by: /target.md\n").Add("target.md", Note()));
        var document = bundle.Get(Source)!.Document;
        var field = Assert.Single(document.FrontmatterResources());
        Assert.Equal("superseded_by", field.Field);
        Assert.Equal("/target.md", field.RawPath);
        Assert.Equal(field.RawPath, document.Frontmatter.SupersededBy);
        Assert.DoesNotContain("superseded_by", document.Frontmatter.ExtensionKeys);
        var link = Assert.Single(bundle.LinksFrom(Source));
        Assert.Equal(Target, link.Target);
        Assert.Equal(field.Field, link.Field);
    }

    [Fact]
    public async Task Superseded_by_without_deprecated_is_ignored_and_warned()
    {
        var store = Store("superseded_by: /target.md\n").Add("target.md", Note());
        var bundle = Bundle.Load(store);
        var warning = Assert.Single(BundleValidator.Validate(bundle).Diagnostics, d => d.Field == "superseded_by");
        Assert.Equal(DiagnosticCode.SupersededByWithoutDeprecated, warning.Code);
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Equal(Target, Assert.Single(bundle.LinksFrom(Source)).Target);
        Assert.Equal(new ReplacementResult(null, ReplacementReason.None), bundle.ReplacementOf(Source));
        Assert.DoesNotContain("superseded by target", await Tools(store).ReadConceptAsync(Source.ToString()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replacement_chain_is_followed_to_the_first_non_deprecated_concept()
    {
        var store = Store("status: deprecated\nsuperseded_by: /intermediate.md\n")
            .Add("intermediate.md", Note("status: deprecated\nsuperseded_by: target.md\n"))
            .Add("target.md", Note("status: draft\nsuperseded_by: /intermediate.md\n"));
        var output = await Tools(store).ReadConceptAsync(Source.ToString());
        Assert.Equal(new ReplacementResult(Target, ReplacementReason.Followed), Bundle.Load(store).ReplacementOf(Source));
        Assert.Contains("superseded by target", output, StringComparison.Ordinal);
        Assert.DoesNotContain("superseded by intermediate", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_superseded_by_cycle_terminates_with_no_replacement()
    {
        var store = Store("status: deprecated\nsuperseded_by: /target.md\n")
            .Add("target.md", Note("status: deprecated\nsuperseded_by: /nested/source.md\n"));
        var bundle = Bundle.Load(store);
        var warnings = BundleValidator.Validate(bundle).Diagnostics.Where(d => d.Code == DiagnosticCode.SupersededByCycle);
        Assert.Equal(2, warnings.Count());
        Assert.All(warnings, d => Assert.Equal(Severity.Warning, d.Severity));
        Assert.Equal(new ReplacementResult(null, ReplacementReason.Cycle), bundle.ReplacementOf(Source));
        Assert.DoesNotContain("superseded by target", await Tools(store).ReadConceptAsync(Source.ToString()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_and_read_concept_name_the_replacement_with_a_model_safe_text()
    {
        var store = Store("title: Retired metric\nstatus: deprecated\nsuperseded_by: /new%E2%80%A8%23%20heading%7Cvalue.md\n")
            .Add("new\u2028# heading|value.md", Note());
        var tools = Tools(store);
        foreach (var output in new[] { await tools.SearchAsync("Retired metric"), await tools.ReadConceptAsync(Source.ToString()) })
        {
            Assert.Contains(@"superseded by new # heading\|value", output, StringComparison.Ordinal);
            Assert.DoesNotContain("superseded by new\u2028", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Backlinks_include_field_edges_without_duplicates()
    {
        var bundle = Bundle.Load(Store("resource: /target.md\nsources: [{ resource: /target.md }]\n", "[target](/target.md)")
            .Add("other.md", Note("resource: target.md\n"))
            .Add("target.md", Note()));

        Assert.Equal([null, "resource", "sources[0].resource"], bundle.LinksFrom(Source).Select(edge => edge.Field));
        Assert.Equal([Source, ConceptId.Parse("other")], bundle.Backlinks(Target));
    }

    [Theory]
    [InlineData("[/target.md]", DiagnosticCode.SupersededByNotAPath, ReplacementReason.None)]
    [InlineData("false", DiagnosticCode.SupersededByNotAPath, ReplacementReason.None)]
    [InlineData("raw space.md", DiagnosticCode.SupersededByNotAPath, ReplacementReason.None)]
    [InlineData("'%zz'", DiagnosticCode.SupersededByNotAPath, ReplacementReason.None)]
    [InlineData("/missing.md", DiagnosticCode.SupersededByTargetInvalid, ReplacementReason.Missing)]
    [InlineData("/asset.sql", DiagnosticCode.SupersededByTargetInvalid, ReplacementReason.NotAConcept)]
    [InlineData("/notes.md", DiagnosticCode.SupersededByTargetInvalid, ReplacementReason.NotAConcept)]
    [InlineData("/folder/", DiagnosticCode.SupersededByTargetInvalid, ReplacementReason.NotAConcept)]
    [InlineData("../../../target.md", DiagnosticCode.SupersededByTargetInvalid, ReplacementReason.NotAConcept)]
    [InlineData("https://example.com/target.md", DiagnosticCode.SupersededByTargetInvalid, ReplacementReason.NotAConcept)]
    public void An_invalid_superseded_by_warns(string value, DiagnosticCode code, ReplacementReason reason)
    {
        var bundle = Bundle.Load(Store($"status: deprecated\nsuperseded_by: {value}\n")
            .Add("asset.sql", "asset")
            .Add("notes.md", "Non-concept")
            .Add("folder/item.md", Note()));

        var warning = Assert.Single(BundleValidator.Validate(bundle).Diagnostics, d => d.Field == "superseded_by");
        Assert.Equal(code, warning.Code);
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Empty(bundle.LinksFrom(Source));
        Assert.Equal(new ReplacementResult(null, reason), bundle.ReplacementOf(Source));
    }

    [Theory]
    [InlineData("")]
    [InlineData("superseded_by: [unreadable]\n")]
    [InlineData("superseded_by: '%zz'\n")]
    public void A_chain_stops_at_a_deprecated_concept_without_a_readable_replacement(string fields)
    {
        var bundle = Bundle.Load(Store("status: deprecated\nsuperseded_by: /target.md\n")
            .Add("target.md", Note("status: deprecated\n" + fields)));
        Assert.Equal(new ReplacementResult(Target, ReplacementReason.Followed), bundle.ReplacementOf(Source));
        Assert.Equal(new ReplacementResult(null, ReplacementReason.None), bundle.ReplacementOf(Target));
    }

    [Fact]
    public void The_builder_sets_a_readable_superseded_by_path()
    {
        var document = OkfDocumentBuilder.ForType("Note").SupersededBy("/older.md").SupersededBy("/target.md").Body("").Build();
        Assert.Equal("/target.md", OkfDocument.Parse(document.Serialize()).Frontmatter.SupersededBy);
    }

    private static string Note(string fields = "", string body = "") => $"---\ntype: Note\n{fields}---\n{body}";

    private static InMemoryBundleProvider Store(string fields, string body = "") =>
        new InMemoryBundleProvider().Add("nested/source.md", Note(fields, body));

    private static OkfBundleTools Tools(InMemoryBundleProvider store) => new(new BundleHandle(store));
}
