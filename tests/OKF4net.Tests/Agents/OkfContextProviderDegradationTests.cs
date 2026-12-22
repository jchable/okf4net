// SPDX-License-Identifier: LGPL-3.0-or-later
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Catalog;

namespace OKF4net.Tests.Agents;

/// <summary>
/// #173: what the scoped <see cref="OkfContextProvider"/> does when a host-plugged part fails. It
/// documents that it throws only for cancellation; these run the arms that make that true.
/// </summary>
public class OkfContextProviderDegradationTests
{
    private sealed class TestAgentSession : AgentSession
    {
    }

    [Theory]
    [InlineData(-0.1, 0.4, null)]
    [InlineData(0.4, -0.1, null)]
    [InlineData(0.7, 0.4, null)]
    [InlineData(0.4, 0.4, 0)]
    [InlineData(0.4, 0.4, -1)]
    public void Options_that_cannot_work_are_refused_at_construction(double knowledge, double memory, int? quota)
    {
        var options = new OkfContextProviderOptions
        {
            KnowledgeBudgetShare = knowledge,
            MemoryBudgetShare = memory,
            KnowledgeQueryFairnessQuota = quota,
        };

        Assert.Throws<ArgumentException>(() => new OkfContextProvider(new Resolver(), new Store(), options));
    }

    [Fact]
    public async Task A_resolver_that_throws_leaves_memory_injected_and_tells_the_host_only()
    {
        var reported = new List<Exception>();
        var provider = Provider(
            new Resolver { Failure = new InvalidOperationException("secret-resolver-detail") },
            new Store { Passages = [Passage("memory-excerpt")] },
            reported.Add);

        var context = await provider.ProvideForTest(Invoking(null, "question"), CancellationToken.None);

        var text = Assert.Single(context.Messages!).Text;
        Assert.Contains("memory-excerpt", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-resolver-detail", text, StringComparison.Ordinal);
        Assert.Equal("secret-resolver-detail", Assert.Single(reported).Message);
    }

    [Fact]
    public async Task A_memory_store_that_throws_on_read_leaves_knowledge_injected()
    {
        var reported = new List<Exception>();
        var provider = Provider(
            new Resolver { Passages = [Passage("knowledge-excerpt")] },
            new Store { ReadFailure = new IOException("secret-store-detail") },
            reported.Add);

        var context = await provider.ProvideForTest(Invoking(null, "question"), CancellationToken.None);

        var text = Assert.Single(context.Messages!).Text;
        Assert.Contains("knowledge-excerpt", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-store-detail", text, StringComparison.Ordinal);
        Assert.IsType<IOException>(Assert.Single(reported));
    }

    [Fact]
    public async Task A_telemetry_callback_that_throws_does_not_take_the_agent_down()
    {
        var provider = Provider(
            new Resolver { Failure = new InvalidOperationException("resolver") },
            new Store { Passages = [Passage("memory-excerpt")] },
            _ => throw new InvalidOperationException("broken telemetry"));

        var context = await provider.ProvideForTest(Invoking(null, "question"), CancellationToken.None);

        Assert.Contains("memory-excerpt", Assert.Single(context.Messages!).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancellation_is_the_one_failure_that_propagates(bool fromResolver)
    {
        var cancelled = new OperationCanceledException();
        var provider = Provider(
            new Resolver { Failure = fromResolver ? cancelled : null },
            new Store { ReadFailure = fromResolver ? null : cancelled },
            _ => { });

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await provider.ProvideForTest(Invoking(null, "question"), CancellationToken.None));
    }

    [Fact]
    public async Task With_no_user_message_nothing_is_searched_or_injected()
    {
        var resolver = new Resolver { Passages = [Passage("knowledge-excerpt")] };
        var provider = Provider(resolver, new Store(), _ => { });

        var context = await provider.ProvideForTest(Invoking(null, null), CancellationToken.None);

        Assert.Null(context.Messages);
        Assert.Equal(0, resolver.Searches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_capture_that_fails_is_recorded_and_never_thrown(bool throws)
    {
        var store = throws
            ? new Store { WriteFailure = new IOException("disk gone") }
            : new Store { WriteResult = new MemoryWriteResult(false, "disk gone") };
        var provider = Provider(new Resolver(), store, _ => { });
        var session = new TestAgentSession();
        await provider.ProvideForTest(Invoking(session, "hello"), CancellationToken.None);

        await provider.StoreForTest(Invoked(session, "user text", "agent text"));

        Assert.Equal(1, store.Writes);
        Assert.Equal("disk gone", provider.LastMemoryError);
    }

    [Fact]
    public async Task A_capture_for_a_session_that_was_never_provided_is_skipped_not_misfiled()
    {
        // With a scope accessor, the scope of a capture is the one the session was provided under.
        // None known: nothing may be written, under any scope.
        var store = new Store();
        var provider = Provider(new Resolver(), store, _ => { });

        await provider.StoreForTest(Invoked(new TestAgentSession(), "user text", "agent text"));

        Assert.Equal(0, store.Writes);
        Assert.Contains("scope could not be determined", provider.LastMemoryError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_that_failed_is_not_captured()
    {
        var store = new Store();
        var provider = Provider(new Resolver(), store, _ => { });
        var session = new TestAgentSession();
        await provider.ProvideForTest(Invoking(session, "hello"), CancellationToken.None);
        var agent = new ScriptedChatClient([]).AsAIAgent();
#pragma warning disable MAAI001
        var failed = new AIContextProvider.InvokedContext(
            agent, session, [new ChatMessage(ChatRole.User, "user text")], new InvalidOperationException("model failed"));
#pragma warning restore MAAI001

        await provider.StoreForTest(failed);

        Assert.Equal(0, store.Writes);
        Assert.Null(provider.LastMemoryError);
    }

    private static OkfContextProvider Provider(IKnowledgeResolver resolver, IMemoryStore store, Action<Exception> onError) =>
        new(resolver, store, new OkfContextProviderOptions
        {
            MemoryCapture = MemoryCaptureMode.Enabled,
            CaptureTier = MemoryTier.User,
            ScopeAccessor = _ => new KnowledgeAccessScope(userId: "alice"),
            OnInternalError = onError,
        });

    private static KnowledgePassage Passage(string excerpt) => new("src", "notes/one", "One", excerpt, 1, "notes/one.md");

    private static AIContextProvider.InvokingContext Invoking(AgentSession? session, string? userText)
    {
        var agent = new ScriptedChatClient([]).AsAIAgent();
        var ai = new AIContext { Messages = userText is null ? null : [new ChatMessage(ChatRole.User, userText)] };
#pragma warning disable MAAI001
        return new AIContextProvider.InvokingContext(agent, session, ai);
#pragma warning restore MAAI001
    }

    private static AIContextProvider.InvokedContext Invoked(AgentSession? session, string userText, string agentText)
    {
        var agent = new ScriptedChatClient([]).AsAIAgent();
#pragma warning disable MAAI001
        return new AIContextProvider.InvokedContext(agent, session, [new ChatMessage(ChatRole.User, userText)], [new ChatMessage(ChatRole.Assistant, agentText)]);
#pragma warning restore MAAI001
    }

    private sealed class Resolver : IKnowledgeResolver
    {
        public IReadOnlyList<KnowledgePassage> Passages { get; init; } = [];

        public Exception? Failure { get; init; }

        public int Searches { get; private set; }

        public ValueTask<KnowledgeContext> SearchAsync(KnowledgeQuery query, CancellationToken ct = default)
        {
            Searches++;
            return Failure is null
                ? ValueTask.FromResult(new KnowledgeContext(query, 1, Passages, []))
                : throw Failure;
        }
    }

    private sealed class Store : IMemoryStore
    {
        public IReadOnlyList<KnowledgePassage> Passages { get; init; } = [];

        public Exception? ReadFailure { get; init; }

        public Exception? WriteFailure { get; init; }

        public MemoryWriteResult WriteResult { get; init; } = new(true, null);

        public int Writes { get; private set; }

        public ValueTask<MemoryReadResult> ReadAsync(KnowledgeAccessScope scope, KnowledgeQuery query, CancellationToken ct = default) =>
            ReadFailure is null ? ValueTask.FromResult(new MemoryReadResult(Passages, [])) : throw ReadFailure;

        public ValueTask<MemoryWriteResult> WriteAsync(KnowledgeAccessScope scope, MemoryEntry entry, MemoryTier tier, CancellationToken ct = default)
        {
            Writes++;
            return WriteFailure is null ? ValueTask.FromResult(WriteResult) : throw WriteFailure;
        }

        public ValueTask<MemoryDeleteResult> DeleteScopeAsync(KnowledgeAccessScope scope, MemoryTier? tier = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public ValueTask<IReadOnlyList<MemoryConcept>> EnumerateAsync(KnowledgeAccessScope scope, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
