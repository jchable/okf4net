// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Agents;
using OKF4net.Attestation;
using OKF4net.Catalog;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Tests.Attestation;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;
using OKF4net.Yaml;

namespace OKF4net.Tests;

// OKF v0.3 §11.2 rule 3: incomplete entries are ignored on read, never deleted on write.
public class IncompleteEntryTests
{
    [Theory]
    [InlineData("year")]
    [InlineData("[year]")]
    [InlineData("[year, {name: valid, type: integer}]")]
    public void A_non_mapping_parameter_warns_about_its_missing_name_and_type(string value)
    {
        var bundle = Load($"parameters: {value}");
        Assert.True(Concept(bundle).Document.Frontmatter.ComputationContract.HasIgnoredParameters);
        Warning(bundle, "ComputationParameterMissingName");
        Warning(bundle, "ComputationParameterMissingType");
    }

    [Fact]
    public void Every_contract_with_ignored_parameters_draws_a_parameter_warning()
    {
        // §11.2: cover each YAML value kind, nested lists, missing/empty fields,
        // and a valid neighbour so one good entry cannot hide an ignored one.
        string[] entries = ["year", "42", "1.5", "true", "[year]", "{}", "{name: year}", "{type: integer}",
            "{name: [], type: integer}", "{name: year, type: null}", "{name: {}, type: integer}", "{name: year, type: [integer]}"];
        foreach (var entry in entries)
        {
            foreach (var value in new[] { entry, $"[{entry}]", $"[null, '', [], {entry}, {{name: valid, type: integer}}]" })
            {
                var bundle = Load($"parameters: {value}");
                Assert.True(Concept(bundle).Document.Frontmatter.ComputationContract.HasIgnoredParameters, value);
                Assert.Contains(BundleValidator.Validate(bundle).Diagnostics,
                    d => d.Severity == Severity.Warning && d.Code is DiagnosticCode.ComputationParameterMissingName or DiagnosticCode.ComputationParameterMissingType);
            }
        }
    }

    [Theory]
    [InlineData("{by: 'human:ada'}", "VerifiedMissingAt")]
    [InlineData("{at: 2026-01-01}", "VerifiedMissingBy")]
    [InlineData("{by: 'human:ada', at: null}", "VerifiedMissingAt")]
    [InlineData("{by: 'human:ada', at: ''}", "VerifiedMissingAt")]
    [InlineData("{by: 'human:ada', at: []}", "VerifiedMissingAt")]
    [InlineData("{by: '', at: 2026-01-01}", "VerifiedMissingBy")]
    public void An_event_without_by_or_at_does_not_count(string entry, string code)
    {
        foreach (var value in new[] { entry, $"[{entry}]" })
        {
            var bundle = Load($"verified: {value}");
            var fm = Concept(bundle).Document.Frontmatter;
            Assert.Empty(fm.Verified);
            Assert.Equal(TrustTier.Unverified, fm.TrustTier);
            Warning(bundle, code);
        }
    }

    [Fact]
    public void Ignoring_an_incomplete_human_event_keeps_the_complete_machine_event()
    {
        var fm = Concept(Load("verified: [{by: 'human:ada'}, {by: 'bot/1', at: 2026-01-01}]")).Document.Frontmatter;
        Assert.Equal("bot/1", Assert.Single(fm.Verified).By!.Value.Raw);
        Assert.Equal(TrustTier.MachineConfirmed, fm.TrustTier);
    }

    [Theory]
    [InlineData("{id: missing}")]
    [InlineData("{id: missing, resource: null}")]
    [InlineData("{id: missing, resource: ''}")]
    [InlineData("{id: missing, resource: []}")]
    public void A_source_without_resource_is_ignored_and_warned(string entry)
    {
        var bundle = Load($"sources: [{entry}, {{id: good, resource: 'https://example.com'}}]");
        var fm = Concept(bundle).Document.Frontmatter;
        Assert.Equal("https://example.com", Assert.Single(fm.Sources).Resource);
        Warning(bundle, "SourceMissingResource");
        Assert.DoesNotContain(Concept(bundle).Document.FrontmatterResources(), r => r.RawPath.Length == 0);
    }

    [Theory]
    [InlineData("{type: integer}", "ComputationParameterMissingName")]
    [InlineData("{name: year}", "ComputationParameterMissingType")]
    [InlineData("{name: year, type: ''}", "ComputationParameterMissingType")]
    [InlineData("{name: [], type: integer}", "ComputationParameterMissingName")]
    public void A_parameter_without_name_or_type_is_ignored_and_warned(string entry, string code)
    {
        var bundle = Load($"parameters: [{entry}, {{name: valid, type: integer}}]");
        var contract = Concept(bundle).Document.Frontmatter.ComputationContract;
        Assert.Equal("valid", Assert.Single(contract.Parameters).Name);
        Assert.True(contract.HasIgnoredParameters);
        Warning(bundle, code);
    }

    [Theory]
    [InlineData("'false'")]
    [InlineData("1")]
    [InlineData("{}")]
    [InlineData("[false]")]
    public void A_required_that_is_not_a_boolean_means_required(string value)
    {
        var bundle = Load($"parameters: {{name: year, type: integer, required: {value}}}");
        Assert.True(Assert.Single(Concept(bundle).Document.Frontmatter.ComputationContract.Parameters).Required);
        Warning(bundle, "ComputationParameterRequiredNotBoolean");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("''")]
    [InlineData("[]")]
    [InlineData("false")]
    public void An_absent_or_false_required_remains_optional(string value)
    {
        var bundle = Load($"parameters: {{name: year, type: integer, required: {value}}}");
        Assert.False(Assert.Single(Concept(bundle).Document.Frontmatter.ComputationContract.Parameters).Required);
        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics, d => d.Code.ToString() == "ComputationParameterRequiredNotBoolean");
    }

    [Fact]
    public void A_generated_without_by_keeps_its_date()
    {
        var bundle = Load("generated: {at: 2026-06-30}");
        Assert.Equal("2026-06-30", Concept(bundle).Document.Frontmatter.GeneratedAt);
        Warning(bundle, "GeneratedMissingBy");
    }

    [Fact]
    public async Task Consumers_omit_incomplete_entries_but_still_expose_the_raw_document()
    {
        var storage = new InMemoryBundleProvider().Add("example.md", StoredDocument);
        using var handle = new BundleHandle(storage);
        var bundle = await handle.GetCurrentAsync();
        var finding = Assert.Single(ConceptAudit.Run(bundle).Findings);
        Assert.Equal(TrustTier.Unverified, finding.Trust);
        Assert.Null(finding.LastVerifiedAt);
        var page = Assert.Single(SiteModel.Build(bundle).Pages);
        Assert.Equal("unverified", page.Head!.Trust);
        Assert.Null(page.Head.Verifier);
        Assert.Null(page.Head.VerifiedDate);
        var source = new OkfBundleKnowledgeSource("test", handle);
        Assert.Equal(TrustTier.Unverified, Assert.Single((await source.SearchAsync(new KnowledgeQuery("Before"))).Passages).TrustTier);
        var tools = new OkfBundleTools(handle) { UtcNow = () => new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc) };
        var shown = await tools.ReadConceptAsync("example");
        Assert.Contains("Unlocated", shown, StringComparison.Ordinal); // Raw frontmatter remains inspectable.
        Assert.DoesNotContain("human-reviewed", shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[null, '', []]")]
    [InlineData("{name: year, type: integer}")]
    public void Empty_items_and_complete_parameters_do_not_mark_the_contract_ignored(string value)
    {
        Assert.False(Concept(Load($"parameters: {value}")).Document.Frontmatter.ComputationContract.HasIgnoredParameters);
    }

    [Theory]
    [InlineData("{name: year}")]
    [InlineData("{type: integer}")]
    [InlineData("5")]
    public async Task A_computation_with_an_ignored_parameter_is_not_run(string entry)
    {
        var bundle = Load($"runtime: fake\nparameters: [{entry}]\nattester: {{resource: att.py}}", "# Computation\n\n```sql\nSELECT 1\n```\n");
        var executed = false;
        var runtime = FakeRuntime.Passing();
        runtime.ExecuteFunc = (_, _, _) =>
        {
            executed = true;
            return ValueTask.FromResult(new Receipt(new Dictionary<string, object?>()));
        };
        var orchestrator = new AttestationOrchestrator(new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime> { ["fake"] = runtime }));
        var outcome = await orchestrator.RunAsync(bundle, Concept(bundle).Id, new Dictionary<string, object?>());
        Assert.False(executed);
        Assert.False(outcome.Displayable);
        var capture = AttestationOrchestrator.Capture(bundle, Concept(bundle));
        Assert.Null(capture.Capture);
        Assert.False(capture.ImageOutdated);
        Assert.Contains(capture.Failure!.Reasons, r => r.Contains("ignored", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Verify_keeps_the_entries_it_ignores()
    {
        const string entries = "verified:\r\n  - by: 'human:ada' # no date, same actor\r\n    extra: keep\r\n  - at: 2026-01-01 # no actor\r\n  - by: 'human:ada'\r\n    at: 2025-01-01\r\n";
        var before = "---\r\ntype: Note\r\n" + entries + "---\r\nBody.\r\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("example.md", before);
        var writer = new BundleConceptWriter(storage) { UtcNow = () => new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc) };
        var result = writer.RecordVerifications(["example"], "human:ada");
        Assert.True(result.Recorded, result.Message);
        Assert.Equal(Encoding.UTF8.GetBytes(before.Replace("    at: 2025-01-01\r\n", "    at: 2025-01-01\r\n  -\r\n    by: human:ada\r\n    at: 2026-12-11T00:00:00Z\r\n", StringComparison.Ordinal)), Bytes(storage));
    }

    [Fact]
    public void Verify_appends_after_incomplete_and_empty_entries_without_rewriting_them()
    {
        const string prefix = "---\ntype: Note\nverified:\n  - by: 'human:ada' # no date\n  - at: 2026-01-01 # no actor\n  - null # absent\n  - '' # empty\n  - [] # empty list\n  - scalar # malformed\n";
        const string suffix = "---\nBody.\n";
        var storage = new InMemoryBundleProvider(canWrite: true).Add("example.md", prefix + suffix);
        var result = new BundleConceptWriter(storage) { UtcNow = () => new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc) }
            .RecordVerifications(["example"], "human:ada");
        Assert.True(result.Recorded, result.Message);
        const string added = "  -\n    by: human:ada\n    at: 2026-12-11T00:00:00Z\n";
        Assert.Equal(Encoding.UTF8.GetBytes(prefix + added + suffix), Bytes(storage));
    }

    internal const string IgnoredFields = "verified:\n  - by: 'human:ada' # keep verifier\nsources:\n  - title: 'Unlocated' # keep source\nparameters:\n  - name: 'year' # keep parameter\n";
    internal const string StoredDocument = "---\ntype: Note\ntitle: Before\ndescription: Example.\ngenerated: {by: 'bot/1', at: 2026-01-01}\n" + IgnoredFields + "---\nBody.\n";

    [Theory]
    [InlineData("append")]
    [InlineData("edit")]
    [InlineData("tool")]
    public async Task Writers_keep_ignored_entries_in_stored_bytes(string path)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("example.md", StoredDocument);
        var doc = OkfDocument.Parse(StoredDocument);
        var writer = new BundleConceptWriter(storage) { UtcNow = () => new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc) };
        string result;
        if (path == "append")
        {
            result = writer.AppendToConceptAtomic("example", "type: Note\ntitle: Before\ndescription: Example.\n", body => body + "\nMore.\n");
        }
        else
        {
            doc.Frontmatter.Set("title", new YamlString("After"));
            if (path == "tool")
            {
                using var handle = new BundleHandle(storage);
                var tools = new OkfBundleTools(handle) { UtcNow = () => new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc) };
                await tools.ReadConceptTool("example");
                result = await tools.WriteConceptTool("example", doc.Frontmatter.AsMapping().ToYamlString(), doc.Body);
            }
            else
            {
                result = writer.WriteConcept("example", doc.Frontmatter, doc.Body);
            }
        }

        Assert.StartsWith("Written", result, StringComparison.Ordinal);
        var expected = path == "append" ? StoredDocument + "More.\n" : StoredDocument.Replace("title: Before", "title: After", StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(expected.Replace("at: 2026-01-01", "at: 2026-12-16T10:00:00Z", StringComparison.Ordinal)), Bytes(storage));
    }

    private static byte[] Bytes(InMemoryBundleProvider storage)
    {
        using var read = storage.Read(BundleKey.Parse("example.md"));
        using var bytes = new MemoryStream();
        read.Content.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static Bundle Load(string fields, string body = "Body.\n") => Bundle.Load(new InMemoryBundleProvider()
        .Add("example.md", $"---\ntype: Attested Computation\n{fields}\n---\n{body}").Add("att.py", "attester"));

    private static Concept Concept(Bundle bundle) => bundle.Get(ConceptId.Parse("example"))!;

    private static void Warning(Bundle bundle, string code) => Assert.Equal(Severity.Warning,
        Assert.Single(BundleValidator.Validate(bundle).Diagnostics, d => d.Code.ToString() == code).Severity);
}
