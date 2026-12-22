// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // the obsolete synchronous tool methods are the subject (#152): kept one version, bridged over a provider that completes synchronously
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Agents.Internal;
using OKF4net.Attestation;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests.Agents;

/// <summary>
/// The observation registry and the write it conditions (spec §4, §5.4; D1, D5): a session
/// rewrites only what <c>okf_read_concept</c> showed it in full, at the version it was shown,
/// and creates only what that tool showed absent; a context injection, a host's direct call
/// of the public method, <c>okf_get_computation</c> and an evicted entry authorise nothing.
/// The exposed functions are reached through their internal wrappers
/// (<see cref="OkfBundleTools.ReadConceptTool"/>, <see cref="OkfBundleTools.WriteConceptTool"/>,
/// <see cref="OkfBundleTools.GetComputationTool"/>), which <see cref="OkfBundleTools.GetTools()"/>
/// binds, so the tests say exactly which boundary records what.
/// </summary>
public class ObservationTests
{
    private const string Fm = "type: Note\ntitle: A\ndescription: a.\n";
    private const string Doc = "---\n" + Fm + "---\n\nA.\n";
    private const string ComputationFm = "type: Attested Computation\ntitle: Revenue\ndescription: Revenue.\n";
    private const string ComputationDoc = "---\n" + ComputationFm + "---\n# Computation\n\n```sql\nSELECT 1\n```\n";
    private const string Refusal = "Error: 'notes/a' has not been read by this session; read it first with okf_read_concept (a context block injected for you, or okf_get_computation, does not count), then write it.";

    private static BundleKey K(string s) => BundleKey.Parse(s);

    [Fact]
    public async Task An_evictable_concept_read_authorizes_a_write_only_after_the_pinned_body_is_shown()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("notes/a.md", Doc);
        var gated = new GatedProvider(storage, canWrite: true);
        gated.Gate.SetResult();
        using var handle = new BundleHandle(gated, EvictableBodyTests.Options(), BundleRefreshPolicy.Manual);
        var tools = new OkfBundleTools(handle);
        gated.PinnedRead = (_, _, _) => ValueTask.FromException<BundleObject>(new IOException("private\nendpoint"));
        var failure = await tools.ReadConceptTool("notes/a");
        Assert.DoesNotContain("private", failure, StringComparison.Ordinal);
        Assert.Contains("could not be read", failure, StringComparison.Ordinal);
        Assert.Equal(Refusal, await tools.WriteConceptTool("notes/a", Fm, "Changed.\n"));

        gated.PinnedRead = null;
        Assert.Contains("A.", await tools.ReadConceptTool("notes/a"), StringComparison.Ordinal);
        Assert.StartsWith("Written", await tools.WriteConceptTool("notes/a", Fm, "Changed.\n"), StringComparison.Ordinal);
    }

    private static (InMemoryBundleProvider Storage, OkfBundleTools Tools) ToolsOver(params (string Key, string Text)[] objects)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        foreach (var (key, text) in objects)
        {
            storage.Add(key, text);
        }

        return (storage, new OkfBundleTools(new BundleHandle(storage)));
    }

    [Theory]
    [InlineData(null, ComputationFm)]
    [InlineData(Doc, ComputationFm)]
    [InlineData(ComputationDoc, ComputationFm)]
    [InlineData(ComputationDoc, Fm)]
    [InlineData(null, "{title: Revenue, description: Revenue, x-kind: &kind 'Attested Computation', type: *kind}")]
    public async Task okf_write_concept_refuses_an_attested_computation_by_default(string? existing, string wanted)
    {
        var (storage, tools) = existing is null ? ToolsOver() : ToolsOver(("target.md", existing));
        await tools.ReadConceptTool("target");

        var result = await InvokeWrite(tools, "target", wanted);

        Assert.Contains("computation writes are disabled", result, StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("computation: ../code/target.md\n")]
    [InlineData("attester: {resource: /code/%74arget.md}\n")]
    [InlineData("executor: {resource: /code/./%74arget.md}\n")]
    public async Task okf_write_concept_refuses_the_concept_that_names_a_computation_file(string reference)
    {
        var (storage, tools) = ToolsOver(
            ("c/revenue.md", "---\n" + ComputationFm + reference + "---\n"),
            ("code/target.md", Doc));
        await tools.ReadConceptTool("code/target");

        var result = await InvokeWrite(tools, "code/target", Fm);

        Assert.Contains("computation writes are disabled", result, StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("computation: ./%74arget.md\n", true)]
    [InlineData("attester: {resource: ./%74arget.md}\n", true)]
    [InlineData("executor: {resource: ./%74arget.md}\n", false)]
    public async Task okf_write_concept_cannot_create_a_declared_resource(string reference, bool neededByCapture)
    {
        var (storage, tools) = ToolsOver(
            ("index.md", "---\nokf_version: '0.3'\n---\n"),
            ("c/att.py", "attester"),
            ("c/revenue.md", "---\n" + ComputationFm + "runtime: python\n"
                + (reference.StartsWith("attester:", StringComparison.Ordinal) ? "" : "attester: {resource: ./att.py}\n")
                + reference + "---\n# Computation\n\n~~~\nSANCTIONED\n~~~\n"));
        await tools.ReadConceptTool("c/target");

        var result = await InvokeWrite(tools, "c/target", Fm);

        Assert.Contains("computation writes are disabled", result, StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));

        var bundle = await tools.Handle.RefreshAsync();
        var declaringConcept = bundle.Get(ConceptId.Parse("c/revenue"))!;
        if (neededByCapture)
        {
            Assert.Null(AttestationOrchestrator.Capture(bundle, declaringConcept).Capture);
        }
        else
        {
            var instructions = declaringConcept.Document.Frontmatter.ComputationContract.Executor!.Value.Resource!;
            var (_, status) = await bundle.ResolveResourceKeyAsync(declaringConcept, instructions);
            Assert.Equal(ResourceResolutionStatus.Missing, status);
        }
    }

    [Theory]
    [InlineData("target")]
    [InlineData("c/target")]
    public async Task okf_write_concept_cannot_supply_a_missing_legacy_path_candidate(string target)
    {
        var (storage, tools) = ToolsOver(
            ("c/revenue.md", "---\n" + ComputationFm + "computation: ./%74arget.md\n---\n"));
        await tools.ReadConceptTool(target);

        var result = await InvokeWrite(tools, target, Fm);

        Assert.Contains("computation writes are disabled", result, StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task okf_write_concept_sees_a_declaration_added_after_the_manual_image_was_loaded()
    {
        using var tmp = new TempDir();
        var path = tmp.Write("target.md", Doc);
        var tools = new OkfBundleTools(tmp.Path);
        await tools.ReadConceptTool("target");
        tmp.Write("revenue.md", "---\n" + ComputationFm + "computation: ./target.md\n---\n");

        var result = await InvokeWrite(tools, "target", Fm);

        Assert.Contains("computation writes are disabled", result, StringComparison.Ordinal);
        Assert.Equal(Doc, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("okf_regenerate_indexes", "index.md", "computation: /index.md\n", "# Original index\n")]
    [InlineData("okf_regenerate_indexes", "c/index.md", "executor: {resource: ./%69ndex.md}\n", null)]
    [InlineData("okf_append_log", "log.md", "attester: {resource: /log.md}\n", "# Original log\n")]
    public async Task Bound_reserved_file_tools_refuse_to_write_declared_resources(string tool, string path, string reference, string? original)
    {
        var (storage, tools) = ToolsOver(("c/revenue.md", "---\n" + ComputationFm + reference + "---\n"));
        if (original is not null)
        {
            storage.Add(path, original);
        }

        var args = tool == "okf_append_log" ? new AIFunctionArguments { ["kind"] = "Update", ["text"] = "A change." } : new AIFunctionArguments();

        var result = await InvokeTool(tools, tool, args);

        Assert.Contains("computation writes are disabled", result, StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));

        tools.AllowComputationWrites = true;
        await InvokeTool(tools, tool, args);
        Assert.Contains(storage.Calls, c => c.StartsWith($"write {path} ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_host_can_allow_computation_writes()
    {
        var (storage, tools) = ToolsOver(("target.md", ComputationDoc));
        Assert.False(tools.AllowComputationWrites);
        tools.AllowComputationWrites = true;

        Assert.Contains("has not been read", await InvokeWrite(tools, "target", ComputationFm), StringComparison.Ordinal);
        await tools.ReadConceptTool("target");
        Assert.StartsWith("Written", await InvokeWrite(tools, "target", ComputationFm), StringComparison.Ordinal);
        Assert.Contains("write target.md IfMatch", storage.Calls);
    }

    [Fact]
    public async Task The_public_WriteConcept_is_unaffected()
    {
        var (storage, tools) = ToolsOver();
        Assert.StartsWith("Written", tools.WriteConcept("target", ComputationFm, "Creation."), StringComparison.Ordinal);
        Assert.StartsWith("Written", await tools.WriteConceptAsync("target", ComputationFm, "Update."), StringComparison.Ordinal);
        Assert.Contains("write target.md IfMatch", storage.Calls);
        Assert.Equal(0, tools.Observations.Count);
    }

    private static Task<string> InvokeWrite(OkfBundleTools tools, string id, string frontmatter) =>
        InvokeTool(tools, "okf_write_concept", new AIFunctionArguments
        {
            ["conceptId"] = id,
            ["frontmatterYaml"] = frontmatter,
            ["body"] = "Replacement.",
        });

    private static async Task<string> InvokeTool(OkfBundleTools tools, string name, AIFunctionArguments args)
    {
        var function = tools.GetTools().OfType<AIFunction>().Single(f => f.Name == name);
        var result = await function.InvokeAsync(args);
        return Assert.IsType<JsonElement>(result).GetString()!;
    }

    [Fact]
    public void The_registry_keeps_three_purposes_and_evicts_the_least_recently_used()
    {
        var registry = new ObservationRegistry(capacity: 2);
        var v1 = new BundleObjectVersion("1");
        var v2 = new BundleObjectVersion("2");

        registry.RecordFullConcept(K("a.md"), v1);
        registry.RecordCode(K("a.md"), v2);
        Assert.True(registry.TryGetFullConcept(K("a.md"), out var full) && full == v1);
        Assert.True(registry.TryGetCode(K("a.md"), out var code) && code == v2);
        Assert.False(registry.IsAbsent(K("a.md")));

        registry.RecordAbsent(K("a.md")); // clears both
        Assert.True(registry.IsAbsent(K("a.md")));
        Assert.False(registry.TryGetFullConcept(K("a.md"), out _));
        Assert.False(registry.TryGetCode(K("a.md"), out _));
        registry.RecordFullConcept(K("a.md"), v2); // clears absent
        Assert.False(registry.IsAbsent(K("a.md")));

        registry.RecordFullConcept(K("b.md"), v1);
        Assert.True(registry.TryGetFullConcept(K("a.md"), out _)); // a is now the most recent
        registry.RecordFullConcept(K("c.md"), v1); // evicts b, the least recently used
        Assert.Equal(2, registry.Count);
        Assert.False(registry.TryGetFullConcept(K("b.md"), out _));
        Assert.True(registry.TryGetFullConcept(K("a.md"), out _));

        registry.Forget(K("a.md"));
        Assert.False(registry.TryGetFullConcept(K("a.md"), out _));
        Assert.Equal(1, registry.Count);
        Assert.Equal(ObservationRegistry.DefaultCapacity, new ObservationRegistry().Capacity);
        Assert.Equal(10_000, ObservationRegistry.DefaultCapacity);
    }

    [Fact]
    public void A_rewrite_needs_a_full_read_and_a_committed_write_consumes_it()
    {
        var (storage, tools) = ToolsOver(("notes/a.md", Doc));

        Assert.Equal(Refusal, tools.WriteConceptTool("notes/a", Fm, "Changed.\n").Sync());
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));

        Assert.Contains("A.", tools.ReadConceptTool("notes/a").Sync(), StringComparison.Ordinal);
        var written = tools.WriteConceptTool("notes/a", Fm, "Changed.\n").Sync();
        Assert.StartsWith("Written", written, StringComparison.Ordinal);
        Assert.Contains(storage.Calls, c => c == "write notes/a.md IfMatch");

        Assert.Equal(Refusal, tools.WriteConceptTool("notes/a", Fm, "Changed twice.\n").Sync());
        Assert.Contains("Changed.", tools.ReadConceptTool("notes/a").Sync(), StringComparison.Ordinal);
        Assert.StartsWith("Written", tools.WriteConceptTool("notes/a", Fm, "Changed twice.\n").Sync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>okf_write_concept</c> over a concept the session read edits it (design §6.5): the model
    /// sends plain values, the file keeps its comments, quotes and line breaks, and only the
    /// changed scalar is rewritten, under the version the gate saw. The tools stamp
    /// <c>generated</c>, which goes in as one key at the end, in the file's line break.
    /// </summary>
    [Fact]
    public void A_rewrite_through_the_tool_changes_only_what_differs()
    {
        const string Hand = "---\r\n# kept\r\ntype: Note   # kind\r\ntitle: 'A'\r\ndescription: a.\r\n---\r\n\r\nA.\r\n";
        var (storage, tools) = ToolsOver(("notes/a.md", Hand));

        tools.ReadConceptTool("notes/a").Sync();
        var written = tools.WriteConceptTool("notes/a", "type: Note\ntitle: B\ndescription: a.\n", "A.").Sync();

        Assert.StartsWith("Written", written, StringComparison.Ordinal);
        Assert.Contains(storage.Calls, c => c == "write notes/a.md IfMatch");
        using var obj = storage.Read(K("notes/a.md"));
        var text = new StreamReader(obj.Content).ReadToEnd();
        var stampStart = text.IndexOf("generated:\r\n", StringComparison.Ordinal);
        var stampEnd = text.IndexOf("---\r\n\r\nA.", StringComparison.Ordinal);
        Assert.True(stampStart > 0 && stampEnd > stampStart, text);
        Assert.Equal(Hand.Replace("title: 'A'", "title: B", StringComparison.Ordinal), text.Remove(stampStart, stampEnd - stampStart));
        Assert.Matches(@"^generated:\r\n  by: \S+\r\n  at: \S+\r\n$", text[stampStart..stampEnd]);
    }

    [Fact]
    public void A_concept_changed_since_it_was_read_is_a_conflict_and_the_image_is_refreshed()
    {
        var (storage, tools) = ToolsOver(("notes/a.md", Doc));
        tools.ReadConceptTool("notes/a").Sync();
        storage.Add("notes/a.md", "---\n" + Fm + "---\n\nChanged elsewhere.\n");

        var refused = tools.WriteConceptTool("notes/a", Fm, "Mine.\n").Sync();

        Assert.Equal("Error: 'notes/a' changed since it was read, or no longer exists; the write was refused. Read it again before writing it.", refused);
        Assert.Contains("Changed elsewhere.", tools.ReadConceptTool("notes/a").Sync(), StringComparison.Ordinal); // the image was refreshed
        Assert.StartsWith("Written", tools.WriteConceptTool("notes/a", Fm, "Mine.\n").Sync(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_concept_shown_absent_can_be_created_and_a_deletion_seen_is_a_conflict_then_a_creation()
    {
        var (storage, tools) = ToolsOver(("notes/a.md", Doc));

        Assert.Equal(Refusal.Replace("notes/a", "notes/b", StringComparison.Ordinal), tools.WriteConceptTool("notes/b", Fm, "B.\n").Sync());
        Assert.Contains("not found", tools.ReadConceptTool("notes/b").Sync(), StringComparison.Ordinal);
        Assert.StartsWith("Written", tools.WriteConceptTool("notes/b", Fm, "B.\n").Sync(), StringComparison.Ordinal);
        Assert.Contains(storage.Calls, c => c == "write notes/b.md MustNotExist");

        tools.ReadConceptTool("notes/a").Sync();
        storage.Delete(K("notes/a.md"), BundleWriteCondition.None);
        Assert.StartsWith("Error: 'notes/a' changed since it was read, or no longer exists", tools.WriteConceptTool("notes/a", Fm, "Again.\n").Sync(), StringComparison.Ordinal);
        Assert.Contains("not found", tools.ReadConceptTool("notes/a").Sync(), StringComparison.Ordinal);
        Assert.StartsWith("Written", tools.WriteConceptTool("notes/a", Fm, "Again.\n").Sync(), StringComparison.Ordinal);
        Assert.Contains(storage.Calls, c => c == "write notes/a.md MustNotExist");
    }

    [Fact]
    public void Neither_the_public_method_nor_get_computation_nor_a_context_injection_authorises_a_write()
    {
        var (_, tools) = ToolsOver(
            ("notes/a.md", Doc),
            ("c/rev.md", "---\ntype: Attested Computation\nruntime: bigquery\nattester: { resource: att.py }\n---\n# Computation\n\n```sql\nSELECT 1\n```\n"),
            ("att.py", "def attest(**_):\n    return {}\n"));
        tools.AllowComputationWrites = true; // Exercise the observation gate independently of §10.3's write policy.

        Assert.Contains("A.", tools.ReadConcept("notes/a"), StringComparison.Ordinal); // the public method, as a host calls it
        Assert.Equal(Refusal, tools.WriteConceptTool("notes/a", Fm, "Changed.\n").Sync());
        Assert.Equal(0, tools.Observations.Count);

        Assert.Contains("SELECT 1", tools.GetComputationTool("c/rev").Sync(), StringComparison.Ordinal);
        Assert.True(tools.Observations.TryGetCode(K("c/rev.md"), out _)); // the exposed function recorded the code it showed
        Assert.False(tools.Observations.TryGetFullConcept(K("c/rev.md"), out _)); // ... and that is no full-concept observation
        Assert.Equal(Refusal.Replace("notes/a", "c/rev", StringComparison.Ordinal), tools.WriteConceptTool("c/rev", "type: Attested Computation\ntitle: R\ndescription: r.\n", "Rewritten.\n").Sync());

        Assert.Equal(Refusal, tools.WriteConceptTool("notes/a", Fm, "Changed.\n").Sync());
    }

    /// <summary>D5: a concept the context provider injects, whole or truncated, is not an observation.</summary>
    [Fact]
    public async Task A_context_injection_is_never_an_observation()
    {
        var (_, tools) = ToolsOver(("notes/a.md", Doc));
        var provider = new OkfContextProvider(tools, new OkfContextProviderOptions { TokenBudget = 100_000 });

        var context = await provider.ProvideForTest(InvokingContext("a"), CancellationToken.None);

        var injected = Assert.Single(context.Messages!).Text;
        Assert.Contains("A.", injected, StringComparison.Ordinal); // the whole concept was injected
        Assert.Equal(0, tools.Observations.Count);
        Assert.Equal(Refusal, tools.WriteConceptTool("notes/a", Fm, "Changed.\n").Sync());
    }

    [Fact]
    public void Another_tool_sets_read_does_not_replace_this_sessions_observation()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("notes/a.md", Doc);
        using var handle = new BundleHandle(storage);
        var first = new OkfBundleTools(handle);
        var second = new OkfBundleTools(handle);

        first.ReadConceptTool("notes/a").Sync();
        storage.Add("notes/a.md", "---\n" + Fm + "---\n\nv2.\n");
        handle.Invalidate();
        Assert.Contains("v2.", second.ReadConceptTool("notes/a").Sync(), StringComparison.Ordinal);

        Assert.StartsWith("Error: 'notes/a' changed since it was read", first.WriteConceptTool("notes/a", Fm, "From first.\n").Sync(), StringComparison.Ordinal);
        Assert.StartsWith("Written", second.WriteConceptTool("notes/a", Fm, "From second.\n").Sync(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_observation_evicted_by_ten_thousand_later_reads_authorises_nothing()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("n/c0.md", Doc);
        for (var i = 1; i <= ObservationRegistry.DefaultCapacity; i++)
        {
            storage.Add($"n/c{i}.md", Doc);
        }

        var tools = new OkfBundleTools(new BundleHandle(storage));
        tools.ReadConceptTool("n/c0").Sync();
        for (var i = 1; i <= ObservationRegistry.DefaultCapacity; i++)
        {
            tools.ReadConceptTool($"n/c{i}").Sync();
        }

        Assert.Equal(ObservationRegistry.DefaultCapacity, tools.Observations.Count);
        Assert.StartsWith("Error: 'n/c0' has not been read by this session", tools.WriteConceptTool("n/c0", Fm, "Changed.\n").Sync(), StringComparison.Ordinal);
        tools.ReadConceptTool("n/c0").Sync();
        Assert.StartsWith("Written", tools.WriteConceptTool("n/c0", Fm, "Changed.\n").Sync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// An object that exists but is no concept is never shown absent: that made the write a
    /// MustNotExist the storage refused, and the re-read said "not found" again, for ever.
    /// It is shown as read, at the image's version, so the repair is an IfMatch rewrite.
    /// </summary>
    [Fact]
    public void A_file_that_exists_but_is_no_concept_can_be_repaired_and_is_never_shown_absent()
    {
        var (storage, tools) = ToolsOver(("notes/broken.md", "---\ntype: Note\ntitle: B\n\nno closing fence\n"));

        var shown = tools.ReadConceptTool("notes/broken").Sync();

        Assert.StartsWith("Concept 'notes/broken' exists but could not be read as a concept: ", shown, StringComparison.Ordinal);
        Assert.Contains("It can be rewritten with okf_write_concept.", shown, StringComparison.Ordinal);
        Assert.Contains("no closing fence", shown, StringComparison.Ordinal); // what is rewritten was shown (R37)
        Assert.DoesNotContain("not found", shown, StringComparison.Ordinal);
        Assert.False(tools.Observations.IsAbsent(K("notes/broken.md")));
        Assert.True(tools.Observations.TryGetFullConcept(K("notes/broken.md"), out _));

        var written = tools.WriteConceptTool("notes/broken", Fm, "Repaired.\n").Sync();

        Assert.StartsWith("Written", written, StringComparison.Ordinal);
        Assert.Contains(storage.Calls, c => c == "write notes/broken.md IfMatch");
        Assert.DoesNotContain(storage.Calls, c => c == "write notes/broken.md MustNotExist");
        Assert.Contains("Repaired.", tools.ReadConceptTool("notes/broken").Sync(), StringComparison.Ordinal); // the loop is closed: now a concept
    }

    /// <summary>
    /// Files the reader refuses as concepts but that are text, each hiding <c>SECRET-UNSEEN-VALUE</c>.
    /// </summary>
    public static TheoryData<string, string> UnreadableConcepts => new()
    {
        { "unterminated fence", "---\ntype: Note\ntitle: B\nkeep: SECRET-UNSEEN-VALUE\n\nno closing fence\n" },
        { "duplicate key", "---\ntype: Note\ntitle: B\nkeep: SECRET-UNSEEN-VALUE\ntitle: C\n---\n\nBody.\n" },
        { "integer beyond 64 bits", "---\ntype: Note\ntitle: B\nkeep: SECRET-UNSEEN-VALUE\nn: 99999999999999999999999\n---\n\nBody.\n" },
        { "nesting 1001", "---\ntype: Note\nkeep: SECRET-UNSEEN-VALUE\nn: " + new string('[', 1001) + new string(']', 1001) + "\n---\n\nBody.\n" },
        { "sequence root", "---\n- type\n- SECRET-UNSEEN-VALUE\n---\n\nBody.\n" },
        { "invalid YAML", "---\ntype: Note\ntitle: B\ndescription: Note: SECRET-UNSEEN-VALUE\n---\n\nBody.\n" },
    };

    /// <summary>
    /// Ruling R37: an object that exists but is no concept is shown as stored, in a fenced block, before the
    /// observation that lets <c>okf_write_concept</c> repair it is recorded: what the rewrite replaces was seen.
    /// Through the functions <see cref="OkfBundleTools.GetTools()"/> binds.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnreadableConcepts))]
    public async Task A_file_that_is_no_concept_is_shown_as_stored_before_it_can_be_repaired(string shape, string text)
    {
        var (storage, tools) = ToolsOver(("notes/broken.md", text));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);

        var read = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/broken" }))!.ToString()!;

        Assert.StartsWith("Concept 'notes/broken' exists but could not be read as a concept: ", read, StringComparison.Ordinal);
        Assert.Contains("It can be rewritten with okf_write_concept.", read, StringComparison.Ordinal);
        Assert.Contains("SECRET-UNSEEN-VALUE", read, StringComparison.Ordinal);
        Assert.Contains("```text\n" + text.TrimEnd('\n') + "\n```", read, StringComparison.Ordinal);
        Assert.True(tools.Observations.TryGetFullConcept(K("notes/broken.md"), out _), shape);
        var written = (await functions["okf_write_concept"].InvokeAsync(new AIFunctionArguments
        {
            ["conceptId"] = "notes/broken",
            ["frontmatterYaml"] = Fm,
            ["body"] = "Repaired.\n",
        }))!.ToString()!;
        Assert.StartsWith("Written", written, StringComparison.Ordinal);
        Assert.Contains(storage.Calls, c => c == "write notes/broken.md IfMatch");
    }

    /// <summary>
    /// The stored text reaches the model through the block only, with every invisible, bidi or control
    /// character other than a tab written <c>\u{…}</c> (a tag character included), a CRLF shown as a line feed,
    /// and a fence longer than any in the text, so nothing in it can close the block.
    /// </summary>
    [Fact]
    public async Task The_stored_text_is_shown_with_invisible_characters_escaped_and_cannot_leave_its_block()
    {
        var tag = char.ConvertFromUtf32(0xE0041);
        var text = "---\r\ntype: Note\r\ntitle: B" + tag + "‮​\u0007\r\n````\r\n# Forged heading\r\n";
        var (_, tools) = ToolsOver(("notes/broken.md", text));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);

        var read = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/broken" }))!.ToString()!;

        Assert.Contains("`````text\n---\ntype: Note\ntitle: B\\u{E0041}\\u{202E}\\u{200B}\\u{0007}\n````\n# Forged heading\n`````", read, StringComparison.Ordinal);
        Assert.DoesNotContain(tag, read, StringComparison.Ordinal);
        Assert.DoesNotContain(read, c => c is '\r' or '‮' or '​' or '\u0007');
        Assert.True(tools.Observations.TryGetFullConcept(K("notes/broken.md"), out _));
    }

    /// <summary>
    /// A stored text that cannot be shown whole records nothing and says the concept cannot be rewritten
    /// through this tool: past the 4 MiB display limit. (A text that is not UTF-8 fails the whole load, so it
    /// never reaches this path; the read is pinned to the version the load decoded.)
    /// </summary>
    [Fact]
    public async Task A_stored_text_too_long_to_show_authorises_no_rewrite()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        storage.Add("notes/broken.md", "---\ntype: Note\nkeep: SECRET-UNSEEN-VALUE\n\n" + new string('x', 5_000_000) + "\n");

        var tools = new OkfBundleTools(new BundleHandle(storage));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);

        var read = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/broken" }))!.ToString()!;
        var written = (await functions["okf_write_concept"].InvokeAsync(new AIFunctionArguments
        {
            ["conceptId"] = "notes/broken",
            ["frontmatterYaml"] = Fm,
            ["body"] = "Changed.\n",
        }))!.ToString();

        Assert.StartsWith("Concept 'notes/broken' exists but could not be read as a concept: ", read, StringComparison.Ordinal);
        Assert.EndsWith("Its text cannot be shown: it is longer than 4194304 characters. It cannot be rewritten through this tool.", read, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-UNSEEN-VALUE", read, StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count);
        Assert.Equal(Refusal.Replace("notes/a", "notes/broken", StringComparison.Ordinal), written);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The read of a stored text is cut at three times the display limit in bytes because a shown character takes
    /// at most three UTF-8 bytes: a text of exactly 4 MiB characters, nearly all euro signs (three bytes each, about
    /// 12 MiB), is shown whole and recorded. A smaller factor would refuse it as too long.
    /// </summary>
    [Fact]
    public async Task A_stored_text_of_three_byte_characters_up_to_the_limit_is_shown_and_recorded()
    {
        const string head = "---\ntype: Note\nkeep: SECRET-UNSEEN-VALUE\n\n";
        var text = head + new string('€', YamlEmitter.MaxDisplayChars - head.Length);
        Assert.Equal(YamlEmitter.MaxDisplayChars, text.Length);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) > 2L * YamlEmitter.MaxDisplayChars);
        var (_, tools) = ToolsOver(("notes/broken.md", text));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);

        var read = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/broken" }))!.ToString()!;

        Assert.Contains("It can be rewritten with okf_write_concept.", read, StringComparison.Ordinal);
        Assert.Contains("SECRET-UNSEEN-VALUE", read, StringComparison.Ordinal);
        Assert.EndsWith(new string('€', 64) + "\n```\n", read, StringComparison.Ordinal);
        Assert.True(tools.Observations.TryGetFullConcept(K("notes/broken.md"), out _));
    }

    /// <summary>
    /// A stored text that changed since the load is not shown at its new version under the old one: nothing is
    /// recorded, the image is refreshed, and the next read shows the new text and records it.
    /// </summary>
    [Fact]
    public async Task A_stored_text_changed_since_the_load_is_read_again_before_it_counts()
    {
        var (storage, tools) = ToolsOver(("notes/broken.md", "---\ntype: Note\n\nold, unterminated\n"));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);
        _ = await tools.Handle.GetCurrentAsync(CancellationToken.None);
        storage.Add("notes/broken.md", "---\ntype: Note\nkeep: SECRET-UNSEEN-VALUE\n\nnew, unterminated\n");

        var first = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/broken" }))!.ToString()!;
        Assert.EndsWith("It changed since the bundle was loaded; read it again.", first, StringComparison.Ordinal);
        Assert.DoesNotContain("unterminated", first, StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count);

        var second = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/broken" }))!.ToString()!;
        Assert.Contains("SECRET-UNSEEN-VALUE", second, StringComparison.Ordinal);
        Assert.True(tools.Observations.TryGetFullConcept(K("notes/broken.md"), out _));
    }


    [Fact]
    public void An_oversized_object_exists_without_a_version_and_nothing_authorises_its_rewrite()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("notes/big.md", "---\n" + Fm + "---\n\n" + new string('x', 600) + "\n");
        var tools = new OkfBundleTools(new BundleHandle(storage, new BundleLoadOptions { Limits = new BundleLimits { MaxObjectBytes = 300 } }));

        var shown = tools.ReadConceptTool("notes/big").Sync();

        Assert.StartsWith("Concept 'notes/big' exists but could not be read as a concept: ", shown, StringComparison.Ordinal);
        Assert.EndsWith("It cannot be rewritten through this tool.", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("not found", shown, StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count); // not absent, not read: nothing recorded
        Assert.Equal(Refusal.Replace("notes/a", "notes/big", StringComparison.Ordinal), tools.WriteConceptTool("notes/big", Fm, "Changed.\n").Sync());
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bundle_index_is_not_a_concept_and_is_not_shown_absent()
    {
        var (storage, tools) = ToolsOver(("notes/a.md", Doc), ("notes/index.md", "# Notes\n"));

        Assert.Equal("'notes/index' is not a concept: that name is a bundle index or log file.", tools.ReadConceptTool("notes/index").Sync());

        Assert.Equal(0, tools.Observations.Count);
        Assert.Equal(Refusal.Replace("notes/a", "notes/index", StringComparison.Ordinal), tools.WriteConceptTool("notes/index", Fm, "Changed.\n").Sync());
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Nothing changes for a host: the public method keeps the text it always had for an object
    /// that exists but is no concept (an unparseable file, an oversized one, an index), the plain
    /// "not found"; the honest texts and the observations belong to the exposed function only.
    /// </summary>
    [Fact]
    public void The_public_method_keeps_its_not_found_text_for_an_object_that_is_no_concept()
    {
        var storage = new InMemoryBundleProvider(canWrite: true)
            .Add("notes/broken.md", "---\ntype: Note\ntitle: B\n\nno closing fence\n")
            .Add("notes/big.md", "---\n" + Fm + "---\n\n" + new string('x', 600) + "\n")
            .Add("notes/index.md", "# Notes\n");
        var tools = new OkfBundleTools(new BundleHandle(storage, new BundleLoadOptions { Limits = new BundleLimits { MaxObjectBytes = 300 } }));

        foreach (var id in new[] { "notes/broken", "notes/big", "notes/index" })
        {
            Assert.Equal($"Concept '{id}' not found. Use okf_browse to list available concepts.", tools.ReadConcept(id));
        }

        Assert.Equal(0, tools.Observations.Count); // the public method records nothing
        Assert.StartsWith("Concept 'notes/broken' exists but could not be read as a concept: ", tools.ReadConceptTool("notes/broken").Sync(), StringComparison.Ordinal);
        Assert.Contains("It cannot be rewritten through this tool.", tools.ReadConceptTool("notes/big").Sync(), StringComparison.Ordinal);
        Assert.Equal("'notes/index' is not a concept: that name is a bundle index or log file.", tools.ReadConceptTool("notes/index").Sync());
        Assert.Equal("Concept 'notes/broken' not found. Use okf_browse to list available concepts.", tools.ReadConcept("notes/broken"));
        Assert.Equal(1, tools.Observations.Count); // only the exposed function recorded (notes/broken, with its version)
    }

    /// <summary>The observation survives a write the writer refused: nothing was written, and IfMatch still guards the retry.</summary>
    [Fact]
    public void A_write_that_answers_an_error_keeps_the_observation()
    {
        var (storage, tools) = ToolsOver(("notes/a.md", Doc));
        tools.ReadConceptTool("notes/a").Sync();

        var refused = tools.WriteConceptTool("notes/a", "type: Note\ntitle: A\n", "Changed.\n").Sync(); // no description: refused before any write

        Assert.StartsWith("Error:", refused, StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
        Assert.True(tools.Observations.TryGetFullConcept(K("notes/a.md"), out _));
        Assert.StartsWith("Written", tools.WriteConceptTool("notes/a", Fm, "Changed.\n").Sync(), StringComparison.Ordinal); // no new read needed
    }

    /// <summary>A smoke test of the lock, deterministic in what it asserts: the bound holds and nothing throws.</summary>
    [Fact]
    public void The_registry_stays_bounded_under_concurrent_records()
    {
        var registry = new ObservationRegistry(capacity: 100);
        var version = new BundleObjectVersion("1");

        Parallel.For(0, 4000, i =>
        {
            registry.RecordFullConcept(K($"n/c{i % 500}.md"), version);
            registry.TryGetFullConcept(K($"n/c{(i * 7) % 500}.md"), out _);
            registry.IsAbsent(K($"n/c{(i * 3) % 500}.md"));
        });

        Assert.Equal(100, registry.Count);
    }

    [Fact]
    public void The_exposed_functions_are_the_recording_ones_and_keep_their_descriptions()
    {
        var (_, tools) = ToolsOver(("notes/a.md", Doc));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);

        Assert.Equal(nameof(OkfBundleTools.ReadConceptTool), functions["okf_read_concept"].UnderlyingMethod!.Name);
        Assert.Equal(nameof(OkfBundleTools.WriteConceptTool), functions["okf_write_concept"].UnderlyingMethod!.Name);
        Assert.Equal(nameof(OkfBundleTools.GetComputationTool), functions["okf_get_computation"].UnderlyingMethod!.Name);
        // The model sees what the public asynchronous methods say (the recording wrappers only add the observation).
        Assert.Equal(AIFunctionFactory.Create(tools.ReadConceptAsync, "okf_read_concept").JsonSchema.GetRawText(), functions["okf_read_concept"].JsonSchema.GetRawText());
        Assert.Equal(AIFunctionFactory.Create(tools.WriteConceptAsync, "okf_write_concept").JsonSchema.GetRawText(), functions["okf_write_concept"].JsonSchema.GetRawText());
        Assert.Equal(AIFunctionFactory.Create(tools.GetComputationAsync, "okf_get_computation").Description, functions["okf_get_computation"].Description);
    }

    /// <summary>
    /// Frontmatters <c>okf_read_concept</c> cannot show in full, each holding a key the model would
    /// never see: past the 4 MiB display limit (a value nested 990 deep; a 5 MB description), and a
    /// tag only a <c>%TAG</c> directive can write.
    /// </summary>
    public static TheoryData<string, string> UnshownFrontmatters => new()
    {
        { "nested past the display limit", "---\ntype: Note\ntitle: A\ndescription: a.\nkeep: SECRET-UNSEEN-VALUE\ndeep: " + OKF4net.Tests.Viewer.SiteModelTests.NestedAround(990, 3_000) + "\n---\n\nA.\n" },
        { "a 5 MB description", "---\ntype: Note\ntitle: A\ndescription: " + new string('d', 5_000_000) + "\nkeep: SECRET-UNSEEN-VALUE\n---\n\nA.\n" },
        { "a tag only %TAG can write", "---\n%TAG !e! foo\n--- # tags\ntype: Note\ntitle: A\ndescription: a.\nkeep: SECRET-UNSEEN-VALUE\nx: !e!bar v\n---\n\nA.\n" },
    };

    /// <summary>
    /// Ruling R35: a read whose frontmatter was not shown records no observation, says the concept
    /// cannot be rewritten through this tool, and the write that follows is refused, writing nothing,
    /// so a key the model never saw cannot be dropped by a rewrite. Through the functions
    /// <see cref="OkfBundleTools.GetTools()"/> binds.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnshownFrontmatters))]
    public async Task A_read_that_could_not_show_the_frontmatter_authorises_no_rewrite(string shape, string text)
    {
        var (storage, tools) = ToolsOver(("notes/a.md", text));
        var functions = tools.GetTools().Cast<AIFunction>().ToDictionary(f => f.Name, StringComparer.Ordinal);

        var read = (await functions["okf_read_concept"].InvokeAsync(new AIFunctionArguments { ["conceptId"] = "notes/a" }))!.ToString()!;
        var written = (await functions["okf_write_concept"].InvokeAsync(new AIFunctionArguments
        {
            ["conceptId"] = "notes/a",
            ["frontmatterYaml"] = Fm,
            ["body"] = "Changed.\n",
        }))!.ToString();

        Assert.Contains("(frontmatter not shown: ", read, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-UNSEEN-VALUE", read, StringComparison.Ordinal);
        Assert.Contains("It cannot be rewritten through this tool", read, StringComparison.Ordinal);
        Assert.True(Refusal == written, shape + ": " + written);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    private static AIContextProvider.InvokingContext InvokingContext(string userMessageText)
    {
        var agent = new ScriptedChatClient([]).AsAIAgent();
        var aiContext = new AIContext { Messages = [new ChatMessage(ChatRole.User, userMessageText)] };
#pragma warning disable MAAI001 // InvokingContext's public ctor is marked [Experimental].
        return new AIContextProvider.InvokingContext(agent, session: null, aiContext);
#pragma warning restore MAAI001
    }
}
