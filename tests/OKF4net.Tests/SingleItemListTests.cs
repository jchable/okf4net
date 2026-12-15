// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Attestation;
using OKF4net.Internal;
using OKF4net.Tests.Attestation;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

// OKF v0.3 §11.2 rule 2 and §10.2: singleton lists are a read-time rule.
public class SingleItemListTests
{
    [Theory]
    [InlineData("a, b", "a, b")]
    [InlineData("solo", "solo")]
    [InlineData("false", "false")]
    [InlineData("0", "0")]
    public void A_scalar_tags_value_is_one_tag_not_split(string yaml, string tag)
    {
        var fm = Document($"tags: {yaml}").Frontmatter;
        Assert.Equal(new[] { tag }, fm.Tags);
        Assert.IsNotType<YamlSequence>(fm.Get("tags"));
    }

    [Theory]
    [InlineData("/source.txt", false)]
    [InlineData("/missing.txt", true)]
    public void A_single_sources_mapping_is_one_source_with_its_path_checked(string resource, bool missing)
    {
        var text = $"---\ntype: Note\nsources: {{id: evidence, resource: '{resource}'}}\n---\nEvidence[^evidence].\n";
        var bundle = Bundle.Load(new InMemoryBundleProvider().Add("example.md", text).Add("source.txt", "Evidence"));
        var source = Assert.Single(bundle.Get(ConceptId.Parse("example"))!.Document.Frontmatter.Sources);
        Assert.Equal(resource, source.Resource);
        var report = BundleValidator.Validate(bundle);
        Assert.DoesNotContain(report.Diagnostics, d => d.Code is DiagnosticCode.SourcesMalformed or DiagnosticCode.CitationMissingSourceId);
        Assert.Equal(missing, report.Diagnostics.Any(d => d.Code == DiagnosticCode.FrontmatterPathMissing && d.Field == "sources[0].resource"));
    }

    [Fact]
    public void A_single_parameter_mapping_is_one_parameter()
    {
        var fm = Document("parameters: {name: year, type: integer, required: true}").Frontmatter;
        Assert.Equal(new ComputationParameter("year", "integer", true), Assert.Single(fm.ComputationContract.Parameters));
    }

    [Fact]
    public void A_single_verified_mapping_is_one_event()
    {
        var fm = Document("verified: {by: 'human:ada', at: '2026-01-01'}").Frontmatter;
        Assert.Equal("human:ada", Assert.Single(fm.Verified).By!.Value.Raw);
        Assert.Equal(TrustTier.HumanReviewed, fm.TrustTier);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_scalar_receipt_is_enforced(bool hasField)
    {
        const string text = "---\ntype: Attested Computation\nruntime: fake\nexecutor: {receipt: job_id}\nattester: {resource: att.py}\n---\n# Computation\n\n```sql\nSELECT 1\n```\n";
        var bundle = Bundle.Load(new InMemoryBundleProvider().Add("example.md", text).Add("att.py", "attester"));
        var fields = new Dictionary<string, object?>();
        if (hasField)
        {
            fields.Add("job_id", "j1");
        }

        var attested = false;
        var runtime = FakeRuntime.Passing(receipt: new Receipt(fields));
        runtime.AttestFunc = (_, _) =>
        {
            attested = true;
            return ValueTask.FromResult(new AttestationVerdict(true, null));
        };
        var orchestrator = new AttestationOrchestrator(new AttestationRuntimeRegistry(
            new Dictionary<string, IAttestationRuntime> { ["fake"] = runtime }));
        var outcome = await orchestrator.RunAsync(bundle, ConceptId.Parse("example"), new Dictionary<string, object?>());

        Assert.Equal(hasField, outcome.ReceiptShapeOk);
        Assert.Equal(hasField, outcome.Displayable);
        Assert.Equal(hasField, attested);
        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics, d => d.Code == DiagnosticCode.ExecutorReceiptInvalid);
        Assert.Equal(new[] { "job_id" }, bundle.Get(ConceptId.Parse("example"))!.Document.Frontmatter.ComputationContract.Executor!.Value.Receipt);
    }

    [Fact]
    public void A_scalar_sources_value_is_still_malformed()
    {
        var doc = Document("sources: not-a-mapping");
        Assert.Empty(doc.Frontmatter.Sources);
        Assert.Contains(Validate(doc), d => d.Code == DiagnosticCode.SourcesMalformed && d.Severity == Severity.Warning);
    }

    [Fact]
    public void A_mapping_receipt_is_still_malformed()
    {
        var doc = Document("executor: {receipt: {field: job_id}}");
        Assert.Empty(doc.Frontmatter.ComputationContract.Executor!.Value.Receipt);
        Assert.Contains(Validate(doc), d => d.Code == DiagnosticCode.ExecutorReceiptInvalid && d.Severity == Severity.Warning);
    }

    [Theory]
    [InlineData("tags: 1", "tags")]
    [InlineData("sources: {resource: 1}", "sources.resource")]
    [InlineData("sources: {resource: 'https://example.com', usage_window: {from: 2026}}", "sources.usage_window.from")]
    [InlineData("verified: {by: 'human:ada', at: 2026}", "verified.at")]
    [InlineData("parameters: {name: 1, type: integer}", "parameters.name")]
    [InlineData("parameters: {name: year, type: 1}", "parameters.type")]
    [InlineData("executor: {receipt: 1}", "executor.receipt")]
    public void A_single_item_keeps_the_same_scalar_to_text_warning_as_a_list(string fields, string field)
    {
        var warning = Assert.Single(Validate(Document(fields)), d => d.Code == DiagnosticCode.ScalarNotText);
        Assert.Equal(field, warning.Field);
        Assert.Equal(Severity.Warning, warning.Severity);
    }

    [Fact]
    public void Empty_list_items_are_ignored_without_shape_warnings()
    {
        var doc = Document("""
            tags: [null, "", [], a]
            sources: [null, "", [], {resource: 'https://example.com'}]
            verified: [null, "", [], {by: 'human:ada', at: '2026-01-01'}]
            parameters: [null, "", [], {name: year, type: integer}]
            executor: {receipt: [null, "", [], job_id]}
            """);
        var fm = doc.Frontmatter;
        Assert.Equal(new[] { "a" }, fm.Tags);
        Assert.Single(fm.Sources);
        Assert.Single(fm.Verified);
        Assert.Single(fm.ComputationContract.Parameters);
        Assert.Equal(new[] { "job_id" }, fm.ComputationContract.Executor!.Value.Receipt);
        Assert.DoesNotContain(Validate(doc), d => d.Code is DiagnosticCode.SourceEntryNotMapping or DiagnosticCode.VerifiedEntryNotMapping or DiagnosticCode.ExecutorReceiptInvalid);
    }

    [Fact]
    public void Reading_singletons_and_editing_another_field_keeps_their_yaml()
    {
        const string original = "---\ntype: Note\ntitle: Before\ntags: a, b # one tag\nsources: {resource: '/source.txt'}\nverified: {by: 'human:ada', at: '2026-01-01'}\nparameters: {name: year, type: integer}\nexecutor: {receipt: job_id}\n---\nBody.\n";
        var doc = OkfDocument.Parse(original);
        Assert.Single(doc.Frontmatter.Tags);
        Assert.Single(doc.Frontmatter.Sources);
        Assert.Single(doc.Frontmatter.Verified);
        Assert.Single(doc.Frontmatter.ComputationContract.Parameters);
        Assert.Single(doc.Frontmatter.ComputationContract.Executor!.Value.Receipt);
        doc.Frontmatter.Set("title", new YamlString("After"));
        var edit = FrontmatterEdit.Apply(original, doc.Frontmatter.AsMapping(), doc.Body);
        Assert.Equal(original.Replace("title: Before", "title: After", StringComparison.Ordinal), edit.Text);
        Assert.Equal(0, edit.UnannouncedEscalations);
    }

    private static OkfDocument Document(string fields) => OkfDocument.Parse($"---\ntype: Attested Computation\n{fields}\n---\nBody.\n");

    private static IReadOnlyList<Diagnostic> Validate(OkfDocument doc) => BundleValidator.Validate(
        Bundle.Load(new InMemoryBundleProvider().Add("example.md", doc.Serialize()))).Diagnostics;
}
