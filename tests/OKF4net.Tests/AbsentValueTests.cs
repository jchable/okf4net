// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;
using OKF4net.Yaml;

namespace OKF4net.Tests;

// OKF v0.3 §11.2 rule 1, lot 4 design §5: absence is a read-time rule only.
public class AbsentValueTests
{
    private const string Fields = """
        type: Attested Computation
        title: Example
        description: Example description
        resource: https://example.com
        tags: [example]
        timestamp: '2026-01-01'
        generated: {by: 'process:build', at: '2026-01-01'}
        verified: [{by: 'human:ada', at: '2026-01-02'}]
        sources:
          - id: source
            resource: https://example.com/source
            title: Source
            author: human:ada
            usage_count: 1
            last_modified: '2026-01-01'
            usage_window: {from: '2026-01-01', to: '2026-01-02'}
        usage_window: {from: '2026-01-01', to: '2026-01-03'}
        status: stable
        stale_after: '2099-01-01'
        runtime: python
        parameters: [{name: limit, type: integer, required: true}]
        computation: code.py
        executor: {resource: executor.py, receipt: [result]}
        attester: {resource: attester.py}
        """;

    public static IEnumerable<object[]> EmptyFields()
    {
        string[] paths =
        [
            "type", "title", "description", "resource", "tags", "timestamp",
            "generated", "generated.by", "generated.at", "verified", "verified.by", "verified.at",
            "sources", "sources.id", "sources.resource", "sources.title", "sources.author",
            "sources.usage_count", "sources.last_modified", "sources.usage_window",
            "sources.usage_window.from", "sources.usage_window.to",
            "usage_window", "usage_window.from", "usage_window.to", "status", "stale_after",
            "runtime", "parameters", "parameters.name", "parameters.type", "parameters.required",
            "computation", "executor", "executor.resource", "executor.receipt", "attester", "attester.resource",
        ];
        foreach (var path in paths)
        {
            foreach (var empty in new[] { "~", "\"\"", "[]" })
            {
                yield return [path, empty];
            }
        }
    }

    [Theory]
    [MemberData(nameof(EmptyFields))]
    public void Empty_values_read_as_absent_keys(string path, string empty)
    {
        var absent = WithField(path, null);
        var explicitEmpty = WithField(path, YamlValue.Parse(empty));
        var stored = explicitEmpty.AsMapping().ToYamlString();

        Assert.Equivalent(Projection(absent), Projection(explicitEmpty), strict: true);
        Assert.Equal(Diagnostics(absent), Diagnostics(explicitEmpty));
        Assert.Equal(stored, explicitEmpty.AsMapping().ToYamlString());
    }

    [Theory]
    [InlineData("~")]
    [InlineData("\"\"")]
    [InlineData("[]")]
    public void An_empty_title_falls_back_to_the_file_stem_in_the_index(string empty)
    {
        var storage = Storage($"---\ntype: Note\ntitle: {empty}\n---\nBody.\n");
        Assert.True(IndexGenerator.RegenerateIndexes(storage).Succeeded);
        using var obj = storage.Read(BundleKey.Parse("index.md"));
        using var reader = new StreamReader(obj.Content);
        Assert.Contains("[example](example.md)", reader.ReadToEnd());
    }

    [Fact]
    public void Empty_stale_after_and_status_are_absent()
    {
        var fm = OkfDocument.Parse("---\ntype: Note\nstatus: \"\"\nstale_after: \"\"\n---\n").Frontmatter;
        Assert.Equal(Lifecycle.From((string?)null, null), fm.Lifecycle);
        Assert.Equal(Lifecycle.From((string?)null, null), Lifecycle.From("", ""));
        Assert.False(fm.Lifecycle.StaleAfterMalformed);
        Assert.True(fm.Lifecycle.StatusIsKnown);
        Assert.Equal(ConceptStatus.Stable, fm.Lifecycle.Status);

        var bundle = Bundle.Load(Storage("---\n" + fm.AsMapping().ToYamlString() + "---\nBody.\n"));
        Assert.Single(ConceptAudit.Run(bundle, new AuditQuery(Status: ConceptStatus.Stable)).Findings);
        Assert.Empty(ConceptAudit.Run(bundle, new AuditQuery(StaleOnly: true)).Findings);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("[\"\"]")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("[null, [], \"\"]")]
    public void Empty_tags_give_no_tag(string tags)
    {
        var bundle = Bundle.Load(Storage($"---\ntype: Note\ntags: {tags}\n---\nNeedle.\n"));
        Assert.Empty(Assert.Single(bundle.Concepts).Document.Frontmatter.Tags);
        Assert.Equal(1, Assert.Single(ConceptSearch.Search(bundle.Concepts, "Needle")).Score);
        Assert.Empty(ConceptSearch.Search(bundle.Concepts, "Needle", "example"));
        Assert.Empty(Assert.Single(SiteIndex.Build(bundle).Concepts).Tags);
    }

    [Theory]
    [InlineData("~")]
    [InlineData("\"\"")]
    [InlineData("[]")]
    public void A_rewrite_keeps_the_empty_value_as_written(string empty)
    {
        var original = $"---\ntype: Note\ntitle: Before\ndescription: {empty} # keep spelling\ngenerated: {{by: {empty}, at: {empty}}}\nx-extra: {empty}\n---\nBody.\n";
        var doc = OkfDocument.Parse(original);
        Assert.Null(doc.Frontmatter.Description);
        Assert.NotNull(doc.Frontmatter.Get("description"));
        Assert.Equal(YamlValue.Parse(empty), doc.Frontmatter.Get("x-extra"));
        doc.Frontmatter.Set("title", new YamlString("After"));
        var rewritten = FrontmatterEdit.Apply(original, doc.Frontmatter.AsMapping(), doc.Body);
        Assert.Equal(original.Replace("title: Before", "title: After", StringComparison.Ordinal), rewritten.Text);
        Assert.Equal(0, rewritten.UnannouncedEscalations);
    }

    [Theory]
    [InlineData("~")]
    [InlineData("\"\"")]
    [InlineData("[]")]
    public void An_empty_bundle_version_reads_as_absent(string empty)
    {
        var storage = Storage("---\ntype: Note\n---\n");
        storage.Add("index.md", $"---\nokf_version: {empty}\n---\n# Bundle\n");
        var bundle = Bundle.Load(storage);
        Assert.Null(bundle.OkfVersion);
        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics, d => d.Code == DiagnosticCode.UnsupportedOkfVersion);
    }

    [Fact]
    public void An_empty_mapping_is_still_present_and_zero_and_false_keep_their_values()
    {
        var fm = OkfDocument.Parse("""
            ---
            type: Attested Computation
            resource: {}
            generated: {}
            usage_window: {from: '2026-01-01'}
            sources: [{resource: 'https://example.com', usage_count: 0, usage_window: {}}]
            parameters: [{name: n, type: integer, required: false}]
            ---
            """).Frontmatter;
        Assert.NotNull(fm.Generated);
        Assert.Contains("resource", Frontmatter.RecommendedFieldsFor(fm));
        var source = Assert.Single(fm.Sources);
        Assert.Equal(0, source.UsageCount);
        Assert.Equal(new UsageWindow(null, null), fm.EffectiveUsageWindow(source));
        Assert.False(Assert.Single(fm.ComputationContract.Parameters).Required);
    }

    private static Frontmatter WithField(string path, YamlValue? value)
    {
        var root = (YamlMapping)YamlValue.Parse(Fields);
        var map = root;
        var parts = path.Split('.');
        foreach (var part in parts[..^1])
        {
            var child = map.Get(part);
            map = child is YamlSequence sequence ? (YamlMapping)sequence.Items[0] : (YamlMapping)child!;
        }

        if (value is null)
        {
            map.Remove(parts[^1]);
        }
        else
        {
            map.Insert(parts[^1], value);
        }

        return Frontmatter.FromMapping(root);
    }

    private static object Projection(Frontmatter fm) => new
    {
        fm.Type,
        fm.Title,
        fm.Description,
        fm.Resource,
        fm.Tags,
        fm.Timestamp,
        fm.Generated,
        fm.GeneratedAt,
        fm.LastChangedAt,
        fm.Verified,
        fm.TrustTier,
        fm.Sources,
        fm.UsageWindow,
        fm.Lifecycle,
        fm.IsAttestedComputation,
        fm.ComputationContract,
        EffectiveWindows = fm.Sources.Select(fm.EffectiveUsageWindow).ToArray(),
    };

    private static Diagnostic[] Diagnostics(Frontmatter fm) =>
        BundleValidator.Validate(Bundle.Load(Storage("---\n" + fm.AsMapping().ToYamlString() + "---\nBody.\n"))).Diagnostics.ToArray();

    private static InMemoryBundleProvider Storage(string text)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        storage.Add("example.md", text);
        return storage;
    }
}
