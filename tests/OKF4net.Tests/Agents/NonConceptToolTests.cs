// SPDX-License-Identifier: LGPL-3.0-or-later
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Attestation;
using OKF4net.Catalog;
using OKF4net.Cli;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;
using OKF4net.Yaml;

namespace OKF4net.Tests.Agents;

/// <summary>OKF v0.3 §3.2 and lot 3 design §4.4: existing non-concepts are not absent or knowledge.</summary>
public class NonConceptToolTests
{
    private const string Frontmatter = "type: Note\ntitle: Orders\ndescription: Orders reference.\n";
    private const string Marker = "NONCONCEPTSECRET";
    private static readonly BundleKey Key = BundleKey.Parse("README.md");

    private static OkfBundleTools Tools(InMemoryBundleProvider storage) =>
        new(new BundleHandle(storage), new AttestationOrchestrator(
            new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime>())));

    [Theory]
    [InlineData("# Read me\r\nStored instructions.\r\n", "no frontmatter")]
    [InlineData("---\ntitle: Read me\n---\nStored instructions.\n", "no non-empty type")]
    [InlineData("---\ntype: false\n---\nStored instructions.\n", "no non-empty type")]
    public async Task Reading_a_non_concept_shows_its_stored_text_and_says_why(string stored, string reason)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", stored);
        var tools = Tools(storage);
        var bundle = await tools.Handle.GetCurrentAsync();
        storage.ClearCalls();

        var shown = await tools.ReadConceptTool("README");

        Assert.Contains(reason, shown, StringComparison.Ordinal);
        Assert.Contains(stored.Replace("\r\n", "\n", StringComparison.Ordinal), shown, StringComparison.Ordinal);
        Assert.DoesNotContain("not found", shown, StringComparison.Ordinal);
        Assert.Contains("It can be rewritten with okf_write_concept.", shown, StringComparison.Ordinal);
        Assert.Contains("read README.md", storage.Calls);
        Assert.False(tools.Observations.IsAbsent(Key));
        Assert.True(tools.Observations.TryGetFullConcept(Key, out var version));
        Assert.Equal(bundle.ObjectVersions[Key], version);
    }

    [Fact]
    public async Task Writing_over_a_non_concept_without_reading_it_is_refused()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", "Stored instructions.");
        var tools = Tools(storage);

        Assert.Contains("has not been read by this session", await tools.WriteConceptTool("README", Frontmatter, "Changed."), StringComparison.Ordinal);
        Assert.False(tools.Observations.IsAbsent(Key));
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Stored instructions.")]
    [InlineData("---\ntitle: Read me\n---\nStored instructions.")]
    public async Task Writing_after_reading_it_succeeds_and_it_becomes_a_concept(string stored)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", stored);
        var tools = Tools(storage);
        await tools.ReadConceptTool("README");

        Assert.StartsWith("Written", await tools.WriteConceptTool("README", Frontmatter, "Changed."), StringComparison.Ordinal);
        Assert.Contains("write README.md IfMatch", storage.Calls);
        Assert.DoesNotContain("write README.md MustNotExist", storage.Calls);
        var bundle = await tools.Handle.GetCurrentAsync();
        Assert.NotNull(bundle.Get(ConceptId.Parse("README")));
        Assert.Empty(bundle.NonConceptFiles);
    }

    [Fact]
    public async Task A_non_utf8_non_concept_cannot_be_rewritten_through_the_tool()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", new byte[] { 0xff, 0xfe, 0x41, 0 });
        var tools = Tools(storage);

        var shown = await tools.ReadConceptTool("README");
        Assert.Contains("not valid UTF-8", shown, StringComparison.Ordinal);
        Assert.Contains("cannot be rewritten", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("not found", shown, StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count);
        Assert.Contains("has not been read", await tools.WriteConceptTool("README", Frontmatter, "Changed."), StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("no type")]
    [InlineData("non UTF-8")]
    public async Task Verifying_a_non_concept_refuses_it_without_claiming_absence_or_writing(string kind)
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        if (kind == "non UTF-8")
        {
            storage.Add("README.md", new byte[] { 0xff, 0xfe, 0x41, 0 });
        }
        else
        {
            storage.Add("README.md", kind == "plain" ? "Stored instructions." : "---\ntitle: Read me\n---\nStored instructions.");
        }

        var tools = Tools(storage);
        var shown = await tools.VerifyAsync("README", "human:reviewer");

        Assert.StartsWith("Error:", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("not found", shown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("does not exist", shown, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, tools.Observations.Count);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("read")]
    [InlineData("get")]
    [InlineData("run")]
    [InlineData("graph")]
    public async Task Every_id_lookup_reports_a_non_concept_as_existing_without_authorising_a_write(string operation)
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", "Stored instructions.");
        var tools = Tools(storage);

        var shown = operation switch
        {
            "read" => await tools.ReadConceptAsync("README"), // host read records nothing
            "get" => await tools.GetComputationTool("README"),
            "run" => await tools.RunComputationToolAsync("README", new Dictionary<string, object?>()),
            "graph" => await tools.GraphAsync("README"),
            _ => throw new InvalidOperationException(),
        };

        Assert.Contains("exists", shown, StringComparison.Ordinal);
        Assert.Contains("no frontmatter", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("not found", shown, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, tools.Observations.Count);
        Assert.Contains("has not been read", await tools.WriteConceptTool("README", Frontmatter, "Changed."), StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_non_concept_changed_after_loading_or_reading_requires_a_new_read()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", "Original.");
        var tools = Tools(storage);
        _ = await tools.Handle.GetCurrentAsync();
        storage.Add("README.md", "Changed before reading.");

        Assert.Contains("changed since the bundle was loaded", await tools.ReadConceptTool("README"), StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count);
        Assert.Contains("Changed before reading.", await tools.ReadConceptTool("README"), StringComparison.Ordinal);
        storage.Add("README.md", "Changed after reading.");
        Assert.Contains("changed since it was read", await tools.WriteConceptTool("README", Frontmatter, "Mine."), StringComparison.Ordinal);
        Assert.Contains("Changed after reading.", await tools.ReadConceptTool("README"), StringComparison.Ordinal);
        Assert.StartsWith("Written", await tools.WriteConceptTool("README", Frontmatter, "Mine."), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_non_concept_too_long_to_show_does_not_authorise_a_write()
    {
        var storage = new InMemoryBundleProvider(canWrite: true).Add("README.md", new string('x', YamlEmitter.MaxDisplayChars + 1));
        var tools = Tools(storage);
        Assert.Contains("longer than", await tools.ReadConceptTool("README"), StringComparison.Ordinal);
        Assert.Equal(0, tools.Observations.Count);
        Assert.Contains("has not been read", await tools.WriteConceptTool("README", Frontmatter, "Mine."), StringComparison.Ordinal);
        Assert.DoesNotContain(storage.Calls, c => c.StartsWith("write ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("search")]
    [InlineData("context")]
    [InlineData("catalog")]
    [InlineData("memory")]
    [InlineData("audit")]
    [InlineData("graph")]
    [InlineData("viewer")]
    public async Task A_non_concept_reaches_no_search_context_catalog_memory_audit_graph_or_viewer_output(string surface)
    {
        using var root = new TempDir();
        const string NonConcept = "---\ntitle: " + Marker + "\ndescription: orders " + Marker + "\n---\norders " + Marker;
        root.Write("README.md", NonConcept);
        root.Write("orders.md", "---\n" + Frontmatter + "---\norders reference. [Orders](orders.md)");
        var tools = new OkfBundleTools(root.Path);
        string output;
        switch (surface)
        {
            case "search":
                output = await tools.SearchAsync("orders");
                Assert.Contains("orders", output, StringComparison.OrdinalIgnoreCase);
                break;
            case "context":
                var provider = new OkfContextProvider(tools, new OkfContextProviderOptions { TokenBudget = 100_000 });
                var agent = new ScriptedChatClient([]).AsAIAgent();
#pragma warning disable MAAI001 // Construct the real framework invocation as the existing context tests do.
                var invocation = new AIContextProvider.InvokingContext(agent, null,
                    new AIContext { Messages = [new ChatMessage(ChatRole.User, "orders")] });
#pragma warning restore MAAI001
                var context = await provider.ProvideForTest(invocation, CancellationToken.None);
                output = string.Join("\n", context.Messages!.Select(m => m.Text));
                Assert.Contains("orders reference.", output, StringComparison.Ordinal);
                break;
            case "catalog":
                var result = await new OkfBundleKnowledgeSource("knowledge", tools.Handle).SearchAsync(new KnowledgeQuery("orders"));
                Assert.Equal("orders", Assert.Single(result.Passages).ConceptId);
                output = string.Join("\n", result.Passages);
                break;
            case "memory":
                var scope = new KnowledgeAccessScope(tenantId: "tenant", userId: "user");
                var store = new FileMemoryStore(new Dictionary<MemoryTier, string> { [MemoryTier.User] = root.Path });
                var prefix = MemoryPath.For(MemoryTier.User, scope);
                root.Write(prefix + "/README.md", NonConcept);
                Assert.True((await store.WriteAsync(scope, new MemoryEntry("orders", Frontmatter, "orders reference."), MemoryTier.User)).Written);
                var recalled = await store.ReadAsync(scope, new KnowledgeQuery("orders"));
                Assert.EndsWith("/orders", Assert.Single(recalled.Passages).ConceptId, StringComparison.Ordinal);
                Assert.Single(await store.EnumerateAsync(scope));
                output = string.Join("\n", recalled.Passages);
                break;
            case "audit":
            case "graph":
                using (var stdout = new StringWriter())
                using (var stderr = new StringWriter())
                {
                    string[] args = surface == "audit" ? [surface, root.Path, "--trust", "unverified"] : [surface, root.Path];
                    Assert.Equal(0, OkfCli.Run(args, TextReader.Null, stdout, stderr));
                    Assert.Equal("", stderr.ToString());
                    output = stdout.ToString();
                    Assert.Contains("orders", output, StringComparison.OrdinalIgnoreCase);
                }

                output += surface == "audit" ? await tools.AuditAsync() : await tools.GraphAsync();
                break;
            case "viewer":
                using (var destination = new TempDir())
                {
                    HtmlWriter.Write(SiteModel.Build(Bundle.Load(root.Path)), destination.Path);
                    Assert.True(File.Exists(Path.Combine(destination.Path, "orders.html")));
                    Assert.False(File.Exists(Path.Combine(destination.Path, "README.html")));
                    output = string.Join("\n", Directory.EnumerateFiles(destination.Path, "*", SearchOption.AllDirectories)
                        .Where(p => Path.GetExtension(p) is ".html" or ".js").Select(File.ReadAllText));
                }

                break;
            default:
                throw new InvalidOperationException();
        }

        Assert.DoesNotContain(Marker, output, StringComparison.Ordinal);
        Assert.DoesNotContain("README", output, StringComparison.Ordinal);
    }
}
