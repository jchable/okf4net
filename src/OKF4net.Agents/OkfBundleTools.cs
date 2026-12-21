// SPDX-License-Identifier: LGPL-3.0-or-later
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OKF4net.Agents.Internal;
using OKF4net.Attestation;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net.Agents;

/// <summary>
/// OKF bundle operations exposed as Microsoft Agent Framework function tools.
/// <para>Build <b>one instance per conversation</b> (spec §5.4): the functions exposed to the
/// model record what the session was shown, per instance, and <c>okf_write_concept</c> writes
/// only what that record holds. A second tool set over the same handle shares the image and
/// each other's writes, but not the observations: what one was shown authorises nothing for
/// the other.</para>
/// </summary>
public sealed class OkfBundleTools
{
    private const string IndexFilename = "index.md";
    private const string NoneLine = "(none)";

    private const string SearchUsageMessage =
        "Usage: okf_search requires a non-empty query — one or more terms to match "
        + "(case-insensitive substring) against concept titles, descriptions, tags and "
        + "bodies. Example: okf_search(\"orders\").";

    private const string ChangesSinceUsageMessage =
        "Usage: okf_changes_since requires a valid ISO date (yyyy-MM-dd), inclusive. "
        + "Example: okf_changes_since(\"2026-01-01\").";

    private const string AuditUsageMessage =
        "Usage: okf_audit takes optional filters — stale (bool), trust (comma-separated: "
        + "unverified, machine-confirmed, human-reviewed), status (draft, stable, deprecated or unknown) "
        + "and type (exact frontmatter type). Example: okf_audit(stale: true, trust: \"unverified\").";

    private const string VerifyUsageMessage =
        "Usage: okf_verify records a review — one existing concept id or a list separated by commas and newlines, plus a well-formed "
        + "§7 actor — <scheme>:<id> (human:, team:, process:, or any other scheme) or "
        + "<producer>/<version>. Only human: gives human-reviewed trust. Example: "
        + "okf_verify(\"metrics/dau, metrics/revenue\", \"human:ada\").";

    /// <summary>
    /// Refusal message for an actor carrying a character that would break the
    /// rendered line. The predicate is shared
    /// (<c>LineSafeText.ContainsControlCharacter</c>); only the phrasing is local, so
    /// it reads like this class's other <c>Error: …</c> results rather than
    /// like the CLI's. Deliberately does NOT echo the offending value: doing so
    /// would put the newline it is refusing into this very message.
    /// </summary>
    private const string VerifyControlCharacterMessage =
        "Error: a §7 actor must not contain control, bidirectional or invisible format characters.";

    /// <summary>
    /// The core write primitive this tool set delegates every write to:
    /// producer-validated create/update (<see cref="BundleConceptWriter.WriteConcept(string, string, string, ContentChange)"/>) and
    /// atomic read-modify-write append (<see cref="BundleConceptWriter.AppendToConceptAtomic"/>),
    /// plus the bundle's write lock, which this class takes through
    /// <see cref="BundleConceptWriter.EnterWriteLockAsync"/> at each site rather
    /// than caching a lock object. Built over <see cref="_handle"/>: a committed write invalidates
    /// the handle's image, after the write lease is released (#152).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The write lease guards the image load (<see cref="GetBundleAsync"/> holds it while the handle loads, so a read never
    /// interleaves with this tool set's own writes, decision Q6 of the async design) and the
    /// read-modify-write sequences of <see cref="RegenerateIndexesAsync"/> and the writer's own methods, so two
    /// concurrent calls into the same tool set cannot interleave and lose one side's update. The
    /// invalidation of the handle (<see cref="InvalidateBundleAsync"/>) is a lock-free increment and takes no lease.
    /// </para>
    /// <para>
    /// The guarantee is <see cref="BundleConceptWriter.EnterWriteLock"/>'s: tool sets and writers in one process serialize when, at the
    /// moment they take the lease, their roots resolve to the same directory, so a junction or symlink to the bundle
    /// shares the lock; resolution failure falls back to the lexical root; a topology change during an operation
    /// is not followed. The lease is NOT re-entrant (it is not tied to a thread, so it can be held across an
    /// <see langword="await"/>): code that already holds it receives it instead of acquiring again, and a contended
    /// resolved lock is waited for without the lexical gate, so no wait cycle passes through a gate. It does NOT
    /// serialize writes across separate processes (e.g. two CLI invocations, or two server processes sharing a
    /// network path), and a C# lock cannot defend against a concurrent external actor mutating the bundle's files
    /// directly on disk. The image (<see cref="_handle"/>) is per handle, shared only with the consumers the host
    /// gives the same handle to: <see cref="AppendToConceptAtomicAsync"/> always re-reads the concept's stored body
    /// under the lease rather than trusting any image, so two instances having independent images does not affect
    /// write correctness, only how eagerly each one's read-only calls see another instance's writes before their own
    /// next reload.
    /// </para>
    /// </remarks>
    private readonly BundleConceptWriter _writer;

    /// <summary>
    /// The image holder (spec §5.2): the one cache of this tool set, shared with any
    /// <c>OkfContextProvider</c> built over it and with whatever else the host hands the same
    /// handle to. Every read tool takes its <see cref="Bundle"/> from it through
    /// <see cref="GetBundle"/>; every write invalidates it (<see cref="BundleConceptWriter(BundleHandle, Action?)"/>).
    /// </summary>
    private readonly BundleHandle _handle;

    /// <summary>The root directory when the handle is over a <see cref="FileSystemBundleProvider"/> (the string the constructor was given, or that provider's <see cref="FileSystemBundleProvider.Root"/>); <see langword="null"/> otherwise.</summary>
    private readonly string? _root;

    /// <summary>
    /// The §10.5 attestation orchestrator, if one has been wired for this tool
    /// set. <see langword="null"/> unless the <see cref="OkfBundleTools(string, AttestationOrchestrator?)"/>
    /// overload was used with a non-null orchestrator — in that case,
    /// <see cref="RunComputationAsync"/> is a no-op error and <see cref="GetTools()"/>
    /// omits <c>okf_run_computation</c> entirely (§10.5 requires a host-supplied
    /// runtime; there is nothing sane to expose without one). <see cref="GetComputation"/>
    /// never depends on this field: reading a computation's contract and
    /// source needs no runtime.
    /// </summary>
    private readonly AttestationOrchestrator? _orchestrator;

    /// <summary>
    /// What this tool set's session was shown, and to what end (spec §5.4, D1): recorded only
    /// by the functions exposed to the model (<c>okf_read_concept</c>, <c>okf_get_computation</c>),
    /// once they have produced their complete result — never by the public
    /// <see cref="ReadConcept"/> and <see cref="GetComputation"/> a host or an
    /// <c>OkfContextProvider</c> calls (D5: an injection is not an observation). Consulted by
    /// <c>okf_write_concept</c> and <c>okf_run_computation</c>. Per instance: not shared
    /// through the handle, and it survives every refresh of the image.
    /// </summary>
    private readonly ObservationRegistry _observations = new();

    /// <summary>The session's observation registry; a test seam.</summary>
    internal ObservationRegistry Observations => _observations;

    private const string ReadConceptDescription = "Read one concept from the OKF bundle: its frontmatter (a yaml block accepted by okf_write_concept), body, outgoing links and backlinks. For an existing non-concept, show why and its stored text; only a complete read permits rewriting it. Non-UTF-8 files cannot be rewritten through this tool.";
    private const string ConceptIdDescription = "The concept id, e.g. 'tables/orders'.";
    private const string WriteConceptDescription = "Create or update a concept document. First read the target with okf_read_concept, including an existing non-concept; a file whose text cannot be shown cannot be rewritten through this tool. Resend every frontmatter key shown by okf_read_concept, including extension keys (x-...), because omitted keys are removed. The frontmatter must contain non-empty type, title and description (producer-grade validation is enforced before writing). When the document changes, the writer refreshes generated.at, keeps an existing generated.by and can make earlier reviews no longer current. An identical write preserves the generation stamp.";
    private const string WriteConceptIdDescription = "The concept id (path without .md), e.g. 'tables/refunds'.";
    private const string FrontmatterYamlDescription = "Frontmatter as YAML 1.2, without the '---' delimiters; nested maps and lists keep their structure (e.g. the frontmatter block okf_read_concept shows). A changed document refreshes generated.at even if the old stamp is resent.";
    private const string BodyDescription = "The markdown body.";
    private const string GetComputationDescription = "Read an Attested Computation's §10 contract (runtime, parameters, executor, attester) and its sanctioned computation source (inline code, or the text of a referenced file). An existing non-concept is reported with its reason; use okf_read_concept to read its stored text.";
    private const string ComputationIdDescription = "The concept id, e.g. 'computations/monthly-revenue'.";
    private const string RunComputationDescription = "Run an Attested Computation (§10.5: bind, execute, attest, gate on staleness) via the configured attestation runtime, and return the resulting outcome (displayable, verdict, receipt, reasons). An existing non-concept is refused with its reason.";
    private const string ParameterValuesDescription = "Parameter values for this run, by name (§10.3: values only, never computation code).";

    /// <summary>
    /// Creates the tool set rooted at <paramref name="bundleRoot"/>, without an
    /// attestation orchestrator (so <c>okf_run_computation</c> is not exposed;
    /// see <see cref="OkfBundleTools(string, AttestationOrchestrator?)"/>).
    /// </summary>
    /// <param name="bundleRoot">Path to the bundle's root directory.</param>
    /// <exception cref="ArgumentException"><paramref name="bundleRoot"/> does not exist.</exception>
    public OkfBundleTools(string bundleRoot)
        : this(bundleRoot, orchestrator: null)
    {
    }

    /// <summary>
    /// Creates the tool set rooted at <paramref name="bundleRoot"/>, wiring
    /// <paramref name="orchestrator"/> for §10.5 attested-computation runs. When
    /// <paramref name="orchestrator"/> is <see langword="null"/>, this is
    /// equivalent to <see cref="OkfBundleTools(string)"/>: <c>okf_get_computation</c>
    /// is still exposed (it is read-only and needs no runtime), but
    /// <c>okf_run_computation</c> is omitted from <see cref="GetTools()"/> and
    /// <see cref="RunComputationAsync"/> reports a plain-text error instead of
    /// running anything.
    /// </summary>
    /// <param name="bundleRoot">Path to the bundle's root directory.</param>
    /// <param name="orchestrator">The attestation orchestrator to run §10.5 computations through, or <see langword="null"/> to leave attested-computation execution unwired.</param>
    /// <exception cref="ArgumentException"><paramref name="bundleRoot"/> does not exist.</exception>
    public OkfBundleTools(string bundleRoot, AttestationOrchestrator? orchestrator)
        : this(bundleRoot, orchestrator, writeProvider: null)
    {
    }

    /// <summary>
    /// As <see cref="OkfBundleTools(string, AttestationOrchestrator?)"/>, with the provider the
    /// writer writes through when it is not the filesystem one built over
    /// <paramref name="bundleRoot"/> — a test seam (a provider that commits and then fails with
    /// an unknown outcome); reads still go through <paramref name="bundleRoot"/>.
    /// </summary>
    internal OkfBundleTools(string bundleRoot, AttestationOrchestrator? orchestrator, IBundleProvider? writeProvider)
        : this(
            Directory.Exists(bundleRoot)
                ? new BundleHandle(new FileSystemBundleProvider(bundleRoot))
                : throw new ArgumentException($"bundle root does not exist: {bundleRoot}", nameof(bundleRoot)),
            orchestrator,
            writeProvider)
    {
        _root = bundleRoot;
    }

    /// <summary>
    /// Creates the tool set over <paramref name="handle"/> (spec §5.2, §9): its image is the
    /// handle's, reloaded under the handle's refresh policy and after this tool set's own
    /// writes, and shared with every other consumer the host gives the same handle to — an
    /// <c>OkfContextProvider</c> built over this tool set uses it too. The write tools are
    /// offered only when the handle's provider can write (<see cref="GetTools(OkfToolMode)"/>).
    /// </summary>
    /// <param name="handle">The handle over the bundle's provider.</param>
    /// <param name="orchestrator">The attestation orchestrator to run §10.5 computations through, or <see langword="null"/> to leave attested-computation execution unwired.</param>
    public OkfBundleTools(BundleHandle handle, AttestationOrchestrator? orchestrator = null)
        : this(handle, orchestrator, writeProvider: null)
    {
    }

    private OkfBundleTools(BundleHandle handle, AttestationOrchestrator? orchestrator, IBundleProvider? writeProvider)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _handle = handle;
        _root = (handle.Provider as FileSystemBundleProvider)?.Root;
        _orchestrator = orchestrator;

        _writer = writeProvider is null
            ? new BundleConceptWriter(handle)
            : new BundleConceptWriter(writeProvider, onWriteCommitted: handle.Invalidate, handle.Options);
        _writer.AutoStampGenerated = true;
        _writer.UtcNow = () => UtcNow();
    }

    /// <summary>The handle this tool set serves its image from (spec §5.2); give it to an <c>OkfContextProvider</c> or another tool set to share one image.</summary>
    public BundleHandle Handle => _handle;

    /// <summary>The bundle's displayable location (the root directory for the filesystem provider).</summary>
    public string Location => _handle.Location;

    /// <summary>The bundle's root directory: the string a root-based constructor was given, or the filesystem provider's root. Obsolete (spec §9, §10): a tool set over another provider has no root.</summary>
    /// <exception cref="NotSupportedException">The tool set is over another provider: a path has no meaning for it (spec §9).</exception>
    [Obsolete("OkfBundleTools.BundleRoot has no meaning for a tool set over a provider other than the filesystem: use Location (the provider's displayable location), or Handle.Provider as a FileSystemBundleProvider for its Root. Removed with the asynchronous provider contract (#152).")]
    public string BundleRoot => _root
        ?? throw new NotSupportedException("this tool set is not over a filesystem provider, so it has no bundle root");

    /// <summary>
    /// Wall-clock ceiling on one <see cref="RunComputationAsync"/> run, default
    /// two minutes. §10 says nothing about time limits; this is a host guard,
    /// because the bind/execute/attest stages are host-plugged code that may do
    /// unbounded I/O and an agent invocation cannot wait forever.
    ///
    /// Elapsing is reported to the model as a normal non-displayable outcome,
    /// never thrown at the caller — see <see cref="RunComputationAsync"/>.
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables it for a host that does
    /// its own bounding. A value the runtime will not accept as a delay —
    /// negative, or past its ~49.7-day ceiling — is likewise reported as an
    /// error, not thrown.
    /// </summary>
    public TimeSpan ComputationTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Allows the bound write, index regeneration and log tools to write attested
    /// computations and their declared resources. Defaults to <see langword="false"/> (OKF v0.3 §10.2–§10.3).
    /// </summary>
    public bool AllowComputationWrites { get; set; }

    /// <summary>
    /// The current UTC time, consulted by <see cref="AppendLog"/> to compute
    /// "today"'s ISO date heading. Defaults to <see cref="DateTime.UtcNow"/>;
    /// overridable so tests can pin the date deterministically. Internal: an
    /// implementation seam, not part of the tool's public surface.
    /// </summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// The current instant, derived from <see cref="UtcNow"/> — the shared seam
    /// behind <see cref="ReadConcept"/>'s and <see cref="Search"/>'s staleness
    /// checks. §5 makes <c>stale_after</c> an instant, so these compare instants.
    /// </summary>
    private DateTimeOffset Now => new(DateTime.SpecifyKind(UtcNow(), DateTimeKind.Utc), TimeSpan.Zero);

    /// <summary>
    /// Returns the handle's image (<see cref="BundleHandle.GetCurrentAsync"/>, taken synchronously here): loaded on first
    /// access, reloaded under the handle's refresh policy and after <see cref="InvalidateBundle"/>.
    /// Taken under the write lock, as before the handle, so that a read never interleaves
    /// with this tool set's own writes.
    /// </summary>
    internal Bundle GetBundle()
    {
        using (_writer.EnterWriteLock())
        {
            return _handle.Current;
        }
    }

    /// <summary>
    /// Obliges the handle to reload at the next <see cref="GetBundle"/>
    /// (<see cref="BundleHandle.Invalidate"/>). Call after any write to the bundle.
    /// </summary>
    internal void InvalidateBundle() => _handle.Invalidate();

    /// <summary>
    /// The result of an asynchronous tool for a synchronous caller (the obsolete <c>string</c> methods,
    /// #152): only over a provider that completes synchronously — refused before anything starts
    /// otherwise — and waiting, if need be, for what that provider makes finite: this tool set's own lease,
    /// a load another consumer of the same handle has in progress, and a write's retry delay; never for a
    /// provider that answers later.
    /// </summary>
    private string RunSync(Func<Task<string>> tool)
    {
        // Refused BEFORE the tool starts: an asynchronous tool begins its I/O as soon as it is called.
        SyncBridge.RequireSynchronousProvider(_handle.Provider);
        return tool().GetAwaiter().GetResult();
    }

    /// <summary>
    /// <see cref="GetBundle"/> without the blocking (#152): the handle's image, loaded asynchronously
    /// (<see cref="BundleHandle.GetCurrentAsync"/>) while the tool set's write lock is held, so that a
    /// read still never interleaves with this tool set's own writes (decision Q6 of the design).
    /// </summary>
    internal async Task<Bundle> GetBundleAsync(CancellationToken ct)
    {
        var lease = await _writer.EnterWriteLockAsync(ct).ConfigureAwait(false);
        try
        {
            return await _handle.GetCurrentAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary><see cref="InvalidateBundle"/> without the blocking (#152).</summary>
    internal Task InvalidateBundleAsync(CancellationToken ct)
    {
        // Never waits and never honours the token: the invalidation of a write that came back
        // with an error (or was cancelled after a commit) is what keeps the handle from serving
        // what the storage no longer holds, and BundleHandle.Invalidate is a lock-free increment.
        _handle.Invalidate();
        return Task.CompletedTask;
    }

    /// <summary>
    /// A write tool's result, passed on: an <c>Error:</c> text invalidates the handle's image. The
    /// writer updates the snapshot after a confirmed commit. A write with an unknown outcome
    /// may have changed storage, so this path requires a reload at the next read.
    /// </summary>
    private string DropBundleOnError(string result)
    {
        if (result.StartsWith("Error:", StringComparison.Ordinal))
        {
            InvalidateBundle();
        }

        return result;
    }

    /// <summary><see cref="DropBundleOnError"/> without the blocking (#152).</summary>
    private async Task<string> DropBundleOnErrorAsync(string result, CancellationToken ct)
    {
        if (result.StartsWith("Error:", StringComparison.Ordinal))
        {
            await InvalidateBundleAsync(ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// The tool names among <see cref="GetTools()"/>'s output that write to the
    /// bundle: <c>okf_write_concept</c>, <c>okf_verify</c>, <c>okf_append_log</c>,
    /// and <c>okf_regenerate_indexes</c>. A host that wants a read-only tool set
    /// (e.g. a read-only MCP server, or a demo that must never mutate a
    /// pinned/shared bundle) can filter <see cref="GetTools()"/>'s result
    /// against this set instead of hand-maintaining its own list of tool
    /// names — the single source of truth for "which tools write," so a
    /// future write tool added here can't silently slip past a consumer's
    /// stale private copy of the list.
    /// </summary>
    public static IReadOnlySet<string> WriteToolNames { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "okf_write_concept",
        "okf_append_log",
        "okf_regenerate_indexes",
        "okf_verify",
    };

    /// <summary>
    /// All OKF tools as Agent Framework <see cref="AIFunction"/>s (via
    /// <see cref="AITool"/>), ready for <c>AsAIAgent(tools: ...)</c>. Each
    /// call returns a fresh list of freshly-created <see cref="AIFunction"/>
    /// instances bound to this <see cref="OkfBundleTools"/> — invoking one
    /// invokes the corresponding public method above, including its
    /// never-throw behavior, with four exceptions: <c>okf_read_concept</c>,
    /// <c>okf_get_computation</c>, <c>okf_write_concept</c> and
    /// <c>okf_run_computation</c> invoke internal wrappers that record what the
    /// session was shown (spec §5.4), <c>okf_write_concept</c> refuses a concept
    /// this session has not read (or seen absent) with no write, and
    /// <c>okf_run_computation</c> refuses a computation this session was not
    /// shown (the concept in full or as code, a file computation's file as code,
    /// at the versions the image holds) with no runtime called. The public
    /// methods record and require nothing. Observations are per instance: use
    /// one tool set per conversation.
    ///
    /// Read tool results start with a fixed notice and a blank line while
    /// <see cref="BundleHandle.IsStale"/> is true at return time.
    /// The notice carries no reload details. A concurrent successful refresh can leave a
    /// result from the previous copy unmarked, and a concurrent failed reload can mark a fresh result.
    ///
    /// Names are explicit snake_case (the default would be the C# method
    /// name); descriptions are omitted here and instead derived by
    /// <see cref="AIFunctionFactory"/> from each method's own
    /// <see cref="DescriptionAttribute"/> — the single source of truth, so
    /// the two can never drift apart. The order is stable: read → browse →
    /// graph → search → audit → write → verify → append → regenerate →
    /// validate → changes-since → get-computation → (conditionally)
    /// run-computation.
    ///
    /// <c>okf_get_computation</c> is always included — it is read-only and
    /// needs no attestation runtime. <c>okf_run_computation</c> is included
    /// only when this instance was constructed with a non-null
    /// <see cref="AttestationOrchestrator"/> (see
    /// <see cref="OkfBundleTools(string, AttestationOrchestrator?)"/>):
    /// without one, there is nothing for it to run, so it is omitted from the
    /// tool set entirely rather than exposed as an always-erroring tool.
    /// </summary>
    public IList<AITool> GetTools() => GetTools(OkfToolMode.ReadWrite);

    /// <summary>
    /// All OKF tools, with the four write-capable ones exposed according to
    /// <paramref name="mode"/> — see <see cref="OkfToolMode"/> for what each
    /// means and why.
    ///
    /// <para>Read tool results carry the stale bundle notice described by <see cref="GetTools()"/>.</para>
    ///
    /// <para>
    /// The parameterless <see cref="GetTools()"/> is
    /// <see cref="OkfToolMode.ReadWrite"/> and stays that way: flipping the
    /// default would silently change every host already calling it. This
    /// overload is how a host opts into something safer, and
    /// <see cref="WriteToolNames"/> remains the single source of truth for
    /// which tools count as writes, so a write tool added later cannot slip
    /// past either path.
    /// </para>
    /// </summary>
    /// <param name="mode">How to expose the write-capable tools.</param>
    public IList<AITool> GetTools(OkfToolMode mode)
    {
        var tools = new List<AITool>
        {
            CreateReadTool(ReadConceptTool, "okf_read_concept"),
            CreateReadTool(BrowseAsync, "okf_browse"),
            CreateReadTool(GraphAsync, "okf_graph"),
            CreateReadTool(SearchAsync, "okf_search"),
            CreateReadTool(AuditAsync, "okf_audit"),
            AIFunctionFactory.Create(WriteConceptTool, "okf_write_concept"),
            AIFunctionFactory.Create(VerifyAsync, "okf_verify"),
            AIFunctionFactory.Create(AppendLogTool, "okf_append_log"),
            AIFunctionFactory.Create(RegenerateIndexesTool, "okf_regenerate_indexes"),
            CreateReadTool(ValidateBundleAsync, "okf_validate_bundle"),
            CreateReadTool(ChangesSinceAsync, "okf_changes_since"),
            CreateReadTool(GetComputationTool, "okf_get_computation"),
        };

        if (_orchestrator is not null)
        {
            // The async form: AIFunctionFactory binds its CancellationToken from the
            // invocation and leaves it out of the JSON schema, so the model sees the
            // same two parameters while the host gains a way to stop a wedged run.
            // Wrapped so a duplicate top-level parameter name in the model's JSON is an
            // error rather than last-wins; the schema the model sees is unchanged.
            tools.Add(new TopLevelDuplicateParameterGuard(AIFunctionFactory.Create(RunComputationToolAsync, "okf_run_computation")));
        }

        // The effective permission to write is `provider.CanWrite && mode != ReadOnly`
        // (spec §3): over a provider that cannot write, the write tools are not offered,
        // by the same filtering as ReadOnly; the library's BundleReadOnlyException stays
        // the last rampart for a direct caller.
        if (!_handle.Provider.Capabilities.CanWrite)
        {
            mode = OkfToolMode.ReadOnly;
        }

        return mode switch
        {
            OkfToolMode.ReadOnly =>
                tools.Where(t => !WriteToolNames.Contains(((AIFunction)t).Name)).ToList(),
            OkfToolMode.RequireApprovalForWrites =>
                tools.Select(t => WriteToolNames.Contains(((AIFunction)t).Name)
                    ? new ApprovalRequiredAIFunction((AIFunction)t)
                    : t).ToList(),
            _ => tools,
        };
    }

    private AIFunction CreateReadTool(Delegate method, string name) =>
        new StaleNoticeFunction(AIFunctionFactory.Create(method, name), _handle);

    private sealed class StaleNoticeFunction(AIFunction inner, BundleHandle handle) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            // The read itself may refresh the handle. Preserve the factory's JSON string result
            // and the already-rendered Markdown, including all of its fenced blocks.
            var value = await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
            if (handle.IsStale && value is JsonElement { ValueKind: JsonValueKind.String } text)
            {
                var result = new ModelTextBuilder().StaleBundleNotice().Line().ToString() + text.GetString();
                return JsonSerializer.SerializeToElement(result, JsonSerializerOptions.GetTypeInfo(typeof(string)));
            }

            return value;
        }
    }

    /// <summary>
    /// Reads one concept: its frontmatter, body, outgoing links, and
    /// backlinks, rendered as agent-friendly markdown. Never throws for
    /// expected errors (a null/blank, malformed, or unknown concept id, or a
    /// bundle whose first load fails) — those are reported as a plain-text
    /// message instead. A reload that fails keeps the previous image served
    /// (<see cref="BundleHandle.IsStale"/>, <see cref="BundleHandle.LastLoadError"/>).
    /// An existing non-concept is reported with its reason (OKF v0.3 §3.2); the exposed
    /// <c>okf_read_concept</c> tool also shows its stored text before permitting a rewrite.
    /// </summary>
    /// <param name="conceptId">The concept id, e.g. <c>tables/orders</c>.</param>
    [Description(ReadConceptDescription)]
    [Obsolete("Use ReadConceptAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string ReadConcept([Description(ConceptIdDescription)] string conceptId) => RunSync(() => ReadConceptAsync(conceptId));

    /// <summary>
    /// The asynchronous <see cref="ReadConcept"/> (#152): the same text, the image loaded asynchronously.
    /// A host method: it records no observation (an injection of context is not one).
    /// </summary>
    /// <param name="conceptId">The concept id.</param>
    /// <param name="ct">Stops the wait for the image.</param>
    [Description(ReadConceptDescription)]
    public async Task<string> ReadConceptAsync([Description(ConceptIdDescription)] string conceptId, CancellationToken ct = default) =>
        (await ReadConceptCoreAsync(conceptId, describeUnreadable: false, ct).ConfigureAwait(false)).Result;

    /// <summary>
    /// <c>okf_read_concept</c>: <see cref="ReadConcept"/>, then the observation (spec §5.4):
    /// the whole concept or non-concept's stored text shown at its version, or the key shown absent.
    /// Recorded here, at the presentation boundary, never in the public method a host or an <c>OkfContextProvider</c>
    /// calls (D5). A rendering whose frontmatter could not be shown (<see cref="AppendFrontmatterBlock"/>)
    /// is partial and records nothing (ruling R35). Internal so that tests reach the exposed function
    /// without the AI plumbing.
    /// </summary>
    [Description(ReadConceptDescription)]
    internal async Task<string> ReadConceptTool([Description(ConceptIdDescription)] string conceptId, CancellationToken ct = default)
    {
        var (result, key, version) = await ReadConceptCoreAsync(conceptId, describeUnreadable: true, ct).ConfigureAwait(false);
        if (key is not null)
        {
            if (version is { } shown)
            {
                _observations.RecordFullConcept(key, shown);
            }
            else
            {
                _observations.RecordAbsent(key);
            }
        }

        return result;
    }

    /// <summary>
    /// <see cref="ReadConcept"/>, reporting what the rendering showed: the key
    /// with its version when the whole concept or stored text was rendered,
    /// the key alone when the id parsed and nothing exists under it (shown
    /// absent), neither otherwise (an invalid id, a bundle that failed to load, an object that
    /// exists without a known version). An object that exists but is no concept (a parse
    /// failure or a §3.2 non-concept) is never reported absent to the observation: with <paramref name="describeUnreadable"/>
    /// (the model-facing <c>okf_read_concept</c>) it is described in the message and shown with
    /// its version; without it (the public method), a §3.2 non-concept is described without
    /// its stored text, a parse failure keeps the not-found message, and neither records an observation.
    /// </summary>
    private async Task<(string Result, BundleKey? Key, BundleObjectVersion? Version)> ReadConceptCoreAsync(string conceptId, bool describeUnreadable, CancellationToken ct)
    {
        if (GuardConceptId(conceptId) is { } err)
        {
            return (err, null, null);
        }

        BundleKey? shownKey = null;
        BundleObjectVersion? shownVersion = null;
        var result = await RunToolAsync(async () =>
        {
            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);
            if (!ConceptId.TryParse(conceptId, out var id))
            {
                return ConceptNotFoundMessage(conceptId);
            }

            if (bundle.Get(id) is not { } concept)
            {
                var missingKey = id.ToKey();
                if (!describeUnreadable)
                {
                    return NonConceptMessage(bundle, missingKey) ?? ConceptNotFoundMessage(conceptId);
                }

                // An object that exists but did not become a concept (an unterminated
                // frontmatter fence, invalid YAML, a §3.2 non-concept, an oversized file, a bundle index or log)
                // is NOT absent: recording it absent would make the write a MustNotExist
                // that the storage refuses ("already exists"), and the re-read would say
                // "not found" again, for ever. Where the image holds a version of the
                // object, show its text as stored, at that version, and only then record it as
                // read in full, so that the repair is a rewrite conditioned on it (IfMatch), as the
                // writer allows it, of a text the model saw (ruling R37). A text that cannot be
                // shown whole (past the display limit, not UTF-8, unreadable, changed since the
                // load) records nothing.
                if (bundle.ObjectVersions.TryGetValue(missingKey, out var existingVersion))
                {
                    var reason = UnreadableReason(bundle, missingKey);
                    var tooLong = ModelTextBuilder.Message($"Concept '{id}' exists but could not be read as a concept: {reason}Its text cannot be shown: it is longer than {YamlEmitter.MaxDisplayChars} characters. It cannot be rewritten through this tool.");
                    string stored;
                    try
                    {
                        // A shown character takes at most three UTF-8 bytes (a CRLF two, for its one line feed), so
                        // an object over three times the limit can never fit: the core stops copying and decoding
                        // there (the provider may still have read the whole object; the filesystem one does).
                        stored = (await bundle.ReadResourceTextBoundedAsync(missingKey, existingVersion, 3L * YamlEmitter.MaxDisplayChars, ct).ConfigureAwait(false)).Text;
                    }
                    catch (BundleObjectTooLargeException)
                    {
                        return tooLong;
                    }
                    catch (BundleVersionMismatchException)
                    {
                        _handle.Invalidate(); // the image is behind: the next read shows the new text
                        return ModelTextBuilder.Message($"Concept '{id}' exists but could not be read as a concept: {reason}It changed since the bundle was loaded; read it again.");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
                    {
                        var why = e is DecoderFallbackException ? "it is not valid UTF-8" : "it could not be read";
                        return ModelTextBuilder.Message($"Concept '{id}' exists but could not be read as a concept: {reason}Its text cannot be shown: {why}. It cannot be rewritten through this tool.");
                    }

                    // Counted, not built: building the escaped text of a control-filled file before comparing
                    // allocated about 67 bytes per stored byte (8 MiB of NUL bytes: 563 MB).
                    if (ModelTextBuilder.ShownStoredTextLength(stored, YamlEmitter.MaxDisplayChars) > YamlEmitter.MaxDisplayChars)
                    {
                        return tooLong;
                    }

                    var shown = new ModelTextBuilder();
                    shown.Line($"Concept '{id}' exists but could not be read as a concept: {reason}It can be rewritten with okf_write_concept.");
                    shown.Line($"Its text as stored follows; a CRLF is shown as a line feed, and an invisible, bidi or control character other than a tab as \\u{{XXXX}}.").Line();
                    shown.Block(BlockKind.StoredText, stored);
                    shownKey = missingKey;
                    shownVersion = existingVersion;
                    return shown.ToString();
                }

                if (bundle.ParseProblems.Any(p => missingKey.Equals(p.Key)))
                {
                    // Existing, with no version in the image (an oversized object): nothing
                    // was shown that a write could be conditioned on, so nothing is recorded.
                    return ModelTextBuilder.Message($"Concept '{id}' exists but could not be read as a concept: {UnreadableReason(bundle, missingKey)} It cannot be rewritten through this tool.");
                }

                if (bundle.IndexKeys.Contains(missingKey) || bundle.LogKeys.Contains(missingKey))
                {
                    return ModelTextBuilder.Message($"'{id}' is not a concept: that name is a bundle index or log file.");
                }

                if (NonConceptMessage(bundle, missingKey) is { } nonConcept)
                {
                    // No version to condition a rewrite on: never record a known non-concept absent.
                    return nonConcept;
                }

                shownKey = missingKey;
                return ConceptNotFoundMessage(conceptId);
            }

            var conceptKey = concept.Key ?? id.ToKey();
            string text;
            bool frontmatterShown;
            try
            {
                (text, frontmatterShown) = await RenderConceptAsync(bundle, concept, describeUnreadable, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (bundle.UsesEvictableBodies && BodySearchText.IsReadFailure(e, ct))
            {
                ct.ThrowIfCancellationRequested();
                return BodySearchText.ReadFailure(e);
            }

            // Recorded only now, after a complete rendering (an exception above shows nothing).
            if (frontmatterShown && bundle.ObjectVersions.TryGetValue(conceptKey, out var objectVersion))
            {
                shownKey = conceptKey;
                shownVersion = objectVersion;
            }

            return text;
        }).ConfigureAwait(false);
        return (result, shownKey, shownVersion);
    }

    internal async Task<string> ReadPinnedConceptAsync(Bundle bundle, Concept concept, CancellationToken ct) =>
        (await RenderConceptAsync(bundle, concept, describeUnreadable: false, ct).ConfigureAwait(false)).Text;

    private async ValueTask<(string Text, bool FrontmatterShown)> RenderConceptAsync(
        Bundle bundle, Concept concept, bool describeUnreadable, CancellationToken ct)
    {
        var body = await concept.Document.GetBodyAsync(ct).ConfigureAwait(false);
        var id = concept.Id;
        var text = new ModelTextBuilder();
        text.Line($"# {DisplayTitle(concept, concept.Id.ToString())}").Line();

        var fm = concept.Document.StoredFrontmatter;
        var header = new ModelTextBuilder().LifecycleHeader(fm.Lifecycle, fm.TrustTier, Now);
        if (!header.IsEmpty)
        {
            text.Include(header).Line();
        }

        if (bundle.ReplacementOf(id).Replacement is { } replacement)
        {
            text.Line($"superseded by {replacement}").Line();
        }

        // A frontmatter not shown (past the display limit, or a tag only %TAG can write) leaves
        // the rendering partial: nothing is recorded, so no rewrite can drop what the model
        // never saw (ruling R35), and the tool says so, as for an oversized object.
        var frontmatterShown = AppendFrontmatterBlock(text, fm);
        if (!frontmatterShown && describeUnreadable)
        {
            text.Line($"It cannot be rewritten through this tool: its frontmatter was not shown.").Line();
        }

        // The body is the one multi-line value here: fenced, so that a body line reading
        // "## Backlinks" cannot pass for the real section below (#122).
        text.Block(BlockKind.ConceptBody, body).Line();
        AppendSection(text, "Outgoing links", FormatOutgoingLinks(bundle.LinksFrom(id)));
        text.Line();
        AppendSection(text, "Backlinks", FormatBacklinks(bundle.Backlinks(id)));

        if (fm.IsAttestedComputation)
        {
            text.Line();
            AppendContractSummary(text, fm.ComputationContract);
            if (_orchestrator is not null)
            {
                text.Line($"(Use okf_get_computation for the full computation source; okf_run_computation to run it.)");
            }
            else
            {
                text.Line($"(Use okf_get_computation for the full computation source.)");
            }
        }

        return (text.ToString(), frontmatterShown);
    }

    /// <summary>
    /// The library-authored reason the loader gave for an object that exists but is no concept,
    /// as one sentence ending in a period and followed by a space; a generic sentence when the
    /// loader recorded none. Names keys and parser messages, never a host path.
    /// </summary>
    private static string UnreadableReason(Bundle bundle, BundleKey key)
    {
        if (bundle.NonConceptFiles.FirstOrDefault(file => key.Equals(file.Key)) is { } nonConcept)
        {
            return NonConceptReasonText(nonConcept.Reason) + ". ";
        }

        var problem = bundle.ParseProblems.FirstOrDefault(p => key.Equals(p.Key));
        var reason = problem is null ? "its content is not a valid OKF document" : ModelText.Fold(problem.Error).TrimEnd();
        return reason.EndsWith('.') ? reason + " " : reason + ". ";
    }

    /// <summary>OKF v0.3 §3.2: an existing non-concept is never described as absent (lot 3 design §4.4).</summary>
    private static string? NonConceptMessage(Bundle bundle, BundleKey key) =>
        bundle.NonConceptFiles.FirstOrDefault(file => key.Equals(file.Key)) is { } nonConcept
            ? ModelTextBuilder.Message($"File '{key}' exists but is not a concept: {NonConceptReasonText(nonConcept.Reason)}. Use okf_read_concept to inspect it.")
            : null;

    private static string NonConceptReasonText(NonConceptReason reason) => reason switch
    {
        NonConceptReason.NoFrontmatter => "it has no frontmatter",
        NonConceptReason.NoType => "its frontmatter has no non-empty type",
        NonConceptReason.NotUtf8 => "it is not valid UTF-8",
        _ => "its content is not a valid OKF document",
    };

    /// <summary>
    /// Browses the bundle via its <c>index.md</c> files (progressive
    /// disclosure): returns the content of the requested directory's index if
    /// one exists (after a line naming whose index it is, inside a fence it
    /// cannot close: <see cref="BlockKind.IndexText"/>), otherwise a generated listing of the concepts
    /// and subdirectories at that level. Never throws for expected errors
    /// (an invalid, traversing, or out-of-bundle path, or a bundle whose
    /// first load fails) — those are reported as a plain-text message
    /// instead.
    /// </summary>
    /// <param name="path">Optional directory path within the bundle, e.g. <c>tables</c>. Omit to list the bundle root.</param>
    [Obsolete("Use BrowseAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string Browse(string? path = null) => RunSync(() => BrowseAsync(path));

    /// <summary>The asynchronous <see cref="Browse"/> (#152): the same text, the image and the index read asynchronously.</summary>
    /// <param name="path">Optional directory path within the bundle, e.g. <c>tables</c>. Omit to list the bundle root.</param>
    /// <param name="ct">Stops the wait for the image and the reads.</param>
    [Description("Browse the bundle via its index files (progressive disclosure). Without a path, lists the bundle root.")]
    public async Task<string> BrowseAsync([Description("Optional directory path within the bundle, e.g. 'tables'.")] string? path = null, CancellationToken ct = default)
    {
        if (path is not null && path.Contains('\0'))
        {
            return "Error: invalid path — it must not contain a null character.";
        }

        return await RunToolAsync(async () =>
        {
            var relPath = path?.Trim() ?? string.Empty;
            var segments = relPath.Length == 0
                ? []
                : relPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

            if (segments.Any(s => s == "..") || Path.IsPathRooted(relPath))
            {
                // `path` is the tool's own argument, which the guard above rejects
                // for shape, not for line terminators: folded like every hole.
                return ModelTextBuilder.Message($"Error: invalid path '{path}' — '..' segments and absolute paths are not allowed.");
            }

            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);

            // A directory is a prefix of the key space (spec §2): it exists while an object
            // lies under it, and its key must pass the load's policy. The provider answers
            // through its own guards -- a prefix through a junction, or one whose entry cannot
            // be inspected, is refused, never listed -- so every path that does not resolve
            // lands on the one not-found line below.
            BundleKey? prefix = null;
            if (segments.Length > 0
                && (!BundleKey.TryParse(string.Join('/', segments), out prefix, out _)
                    || BundleNames.HasDotSegment(prefix.ToString())
                    || !bundle.IsKeyAllowed(prefix, out _)
                    || !await PrefixExistsAsync(bundle, prefix, ct).ConfigureAwait(false)))
            {
                // Same as the invalid-path line above: this is the one Browse
                // message an arbitrary string reaches, since any path that does
                // not resolve lands here.
                return ModelTextBuilder.Message($"Error: path '{path}' not found in the bundle. Use okf_browse to list available directories.");
            }

            // The directory's index.md as it is now, read through the provider as strict
            // UTF-8 (spec §9; a non-UTF-8 index is an Error: like any unreadable object);
            // without one, a listing generated from the image.
            var indexKey = prefix is null ? BundleKey.Parse(IndexFilename) : prefix.Append(IndexFilename);
            try
            {
                // One leading U+FEFF is the file's byte-order mark, which the direct read
                // used to drop; the strict reader keeps it as a character. Browse is the
                // one producer of an index text, for the tool and for the context provider
                // (its root block is Browse(null)).
                // The file's text is the bundle's, not the tool's (#122): a literal line says
                // whose index it is, and the text sits in a fence it cannot close, so it can
                // neither pass for a generated listing or an error message nor leave a fence
                // open behind it (in the context provider's root element above all).
                var index = (await bundle.ReadResourceTextAsync(indexKey, null, ct).ConfigureAwait(false)).Text;
                return FormatBrowseIndex(index, relPath);
            }
            catch (FileNotFoundException)
            {
                return BuildLevelListing(bundle, segments, relPath);
            }
        }).ConfigureAwait(false);
    }

    internal async Task<(string Text, bool IndexUnavailable)> ReadRootBlockAsync(Bundle bundle, CancellationToken ct)
    {
        var key = BundleKey.Parse(IndexFilename);
        if (!bundle.UsesEvictableBodies)
        {
            var text = await RunToolAsync(async () =>
            {
                try
                {
                    var (index, _) = await bundle.ReadResourceTextAsync(key, null, ct).ConfigureAwait(false);
                    return FormatBrowseIndex(index, string.Empty);
                }
                catch (FileNotFoundException)
                {
                    return BuildLevelListing(bundle, [], string.Empty);
                }
            }).ConfigureAwait(false);
            return (text, false);
        }

        if (bundle.RootIndexVersion is { Token: not null } version)
        {
            try
            {
                var index = await bundle.ReadAtLoadedVersionAsync(key, version, ct).ConfigureAwait(false);
                return (FormatBrowseIndex(index, string.Empty), false);
            }
            catch (Exception e) when (BodySearchText.IsReadFailure(e, ct))
            {
                ct.ThrowIfCancellationRequested();
                return (BuildLevelListing(bundle, [], string.Empty), true);
            }
        }

        return (BuildLevelListing(bundle, [], string.Empty), bundle.IndexKeys.Contains(key));
    }

    private static string FormatBrowseIndex(string index, string relPath)
    {
        if (index.Length > 0 && index[0] == (char)0xFEFF)
        {
            index = index[1..];
        }

        // Shown as okf_read_concept shows stored text (BlockKind.IndexText): an invisible,
        // bidi or control character, a tag character included, is a visible escape of up to
        // nine characters. Counted, not built, first: the escaped form may not outgrow the
        // larger of twice the file and the display limit, so a control-filled index is not
        // shown eight times its size, while an index past the limit is not hidden over a few
        // escapes (bounded by the file's length alone, one escape would leave it no room).
        var bound = Math.Max(2L * index.Length, YamlEmitter.MaxDisplayChars);
        var shownLength = ModelTextBuilder.ShownStoredTextLength(index, bound);
        var text = new ModelTextBuilder();
        if (shownLength > bound)
        {
            return relPath.Length == 0
                ? text.Line($"index.md of the bundle root cannot be shown: with its invisible, bidi or control characters written as \\u{{XXXX}}, it would be too long.").ToString()
                : text.Line($"index.md of '{relPath}' cannot be shown: with its invisible, bidi or control characters written as \\u{{XXXX}}, it would be too long.").ToString();
        }

        if (relPath.Length == 0)
        {
            text.Line($"index.md of the bundle root:");
        }
        else
        {
            text.Line($"index.md of '{relPath}':");
        }

        // Every escape is longer than its character, and only a CRLF's CR is dropped: the
        // text holds a character to escape exactly when it is shown longer than that.
        if (shownLength > index.Length - CountCrLf(index))
        {
            text.Line($"An invisible, bidi or control character other than a tab is shown as \\u{{XXXX}}, and a CRLF as a line feed.");
        }

        return text.Block(BlockKind.IndexText, index).ToString();
    }

    /// <summary>
    /// Inspects the cross-link graph: bundle-wide stats, or (with a concept
    /// id) that concept's outgoing links, backlinks, and broken links.
    /// Never throws for expected errors (an unknown concept id, or a bundle
    /// whose first load fails) — reported as a plain-text message instead.
    /// </summary>
    /// <param name="conceptId">Optional concept id to focus on.</param>
    [Obsolete("Use GraphAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string Graph(string? conceptId = null) => RunSync(() => GraphAsync(conceptId));

    /// <summary>The asynchronous <see cref="Graph"/> (#152).</summary>
    /// <param name="conceptId">Optional concept id to focus on.</param>
    /// <param name="ct">Stops the wait for the image.</param>
    [Description("Inspect the cross-link graph. With a concept id: its outgoing links, backlinks and broken links. Without: bundle-wide stats.")]
    public async Task<string> GraphAsync([Description("Optional concept id to focus on.")] string? conceptId = null, CancellationToken ct = default)
    {
        if (conceptId is not null && conceptId.Contains('\0'))
        {
            return "Error: invalid concept id — it must not contain a null character.";
        }

        return await RunToolAsync(async () =>
        {
            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(conceptId))
            {
                return BuildBundleGraphSummary(bundle);
            }

            if (!ConceptId.TryParse(conceptId, out var id))
            {
                return ConceptNotFoundMessage(conceptId);
            }

            if (bundle.Get(id) is null)
            {
                return NonConceptMessage(bundle, id.ToKey()) ?? ConceptNotFoundMessage(conceptId);
            }

            return BuildConceptGraphDetail(bundle, id);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Full-text search across concept titles, descriptions, tags and
    /// bodies. Never throws for expected errors (a null/blank query, a
    /// query or tag containing a null character, or a bundle whose first
    /// load fails) — those are reported as a plain-text message instead.
    ///
    /// The query is split into terms on whitespace; each term is matched as
    /// an <see cref="StringComparison.OrdinalIgnoreCase"/> substring. A
    /// concept's score is the sum, over all terms, of the weights of every
    /// field the term is found in: title ×3, tags/description ×2, body ×1.
    /// Concepts scoring zero are dropped. Matches are ranked by descending
    /// score, then ascending concept id (ordinal); the 20 that are SHOWN are
    /// then picked by <see cref="ConceptSearch.TopDiversified"/> rather than
    /// taken off the front of that ranking, so the best match is first but the
    /// rest is spread across top-level id families and the printed scores are
    /// not monotonically descending. The total match count is reported
    /// alongside.
    /// </summary>
    /// <param name="query">The search query (case-insensitive substring terms).</param>
    /// <param name="tag">Optional tag filter: only concepts carrying this tag.</param>
    [Obsolete("Use SearchAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string Search(string query, string? tag = null) => RunSync(() => SearchAsync(query, tag));

    /// <summary>The asynchronous <see cref="Search"/> (#152).</summary>
    /// <param name="query">The search query (case-insensitive substring terms).</param>
    /// <param name="tag">Optional tag filter: only concepts carrying this tag.</param>
    /// <param name="ct">Stops the wait for the image.</param>
    [Description("Full-text search across concept titles, descriptions, tags and bodies. Returns the best-matching concept id first, then spreads the remaining results across top-level id families, so the list is not in descending score order.")]
    public async Task<string> SearchAsync(
        [Description("The search query (case-insensitive substring terms).")] string query,
        [Description("Optional tag filter: only concepts carrying this tag.")] string? tag = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return SearchUsageMessage;
        }

        if (query.Contains('\0'))
        {
            return "Error: invalid query — it must not contain a null character.";
        }

        if (tag is not null && tag.Contains('\0'))
        {
            return "Error: invalid tag — it must not contain a null character.";
        }

        return await RunToolAsync(async () =>
        {
            var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0)
            {
                return SearchUsageMessage;
            }

            var effectiveTag = string.IsNullOrWhiteSpace(tag) ? null : tag;
            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);
            var search = await ConceptSearch.SearchAsync(bundle, query, tag, bundle.UsesEvictableBodies, ct).ConfigureAwait(false);
            var text = BodySearchText.Append(new ModelTextBuilder(), [search.Coverage]);

            // Exact search aborts on a required read. A changed FAST miss still has a metadata score.
            if (search.Coverage.Issues.Count > 0 && search.Coverage.ScoredWithoutBody == 0)
            {
                return text.ToString();
            }

            if (search.Hits.Count == 0)
            {
                // Folded, like the results header: this line is a tool result
                // of its own, and `query`/`tag` being the caller's arguments
                // says nothing about what they carry.
                if (!text.IsEmpty)
                {
                    return (effectiveTag is null
                        ? text.Line($"No results for query '{query}'.")
                        : text.Line($"No results for query '{query}' with tag '{effectiveTag}'.")).ToString();
                }

                return effectiveTag is null
                    ? ModelTextBuilder.Message($"No results for query '{query}'.")
                    : ModelTextBuilder.Message($"No results for query '{query}' with tag '{effectiveTag}'.");
            }

            return FormatSearchResults(text, bundle, query, effectiveTag, search.Hits, Now);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Audits the bundle's trust, freshness and lifecycle signals (§5.3–§5.5):
    /// counts over the whole bundle, then the concepts the filters select,
    /// bounded to 20 entries. The worklist heading tracks <paramref name="stale"/>:
    /// with it true (the default) the selection is the stale worklist, so the
    /// heading reads "needs attention"; with it false the selection can include
    /// perfectly fresh concepts, so the heading reads the neutral "selected"
    /// instead.
    /// </summary>
    /// <param name="stale">
    /// Keep concepts past their <c>stale_after</c> instant or with an unreadable deadline. Left unset it
    /// follows the CLI's rule: the stale worklist when nothing else is
    /// filtered, no staleness constraint as soon as another filter is given.
    /// Without that, "which concepts were never verified by a human?" would
    /// silently mean "…and are also stale", and answer "none" on a bundle whose
    /// unverified concept simply has no <c>stale_after</c>.
    /// </param>
    /// <param name="trust">Comma-separated trust tiers to keep.</param>
    /// <param name="status">Keep only concepts with this lifecycle status.</param>
    /// <param name="type">Keep only concepts with this frontmatter type (exact match).</param>
    [Obsolete("Use AuditAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string Audit(bool? stale = null, string? trust = null, string? status = null, string? type = null) =>
        RunSync(() => AuditAsync(stale, trust, status, type));

    /// <summary>The asynchronous <see cref="Audit"/> (#152).</summary>
    /// <param name="stale">Only concepts past their stale_after instant or with an unreadable deadline (OKF v0.3 §5.5).</param>
    /// <param name="trust">Comma-separated trust tiers to include.</param>
    /// <param name="status">Only concepts with this lifecycle status.</param>
    /// <param name="type">Only concepts with this frontmatter type (exact match).</param>
    /// <param name="reviewOutdated">Only concepts with verification events but none current (OKF v0.3 §5.3).</param>
    /// <param name="ct">Stops the wait for the image.</param>
    [Description("Audit the bundle's trust, freshness and lifecycle signals: counts by trust tier and status over the whole bundle, plus the concepts the filters select. Called bare it returns the stale worklist; combined with trust/status/type it stops constraining staleness unless you pass stale explicitly.")]
    public async Task<string> AuditAsync(
        [Description("Only concepts past their stale_after instant or with an unreadable deadline. Leave unset for the default: the stale worklist when no other filter is given, no staleness constraint when one is.")] bool? stale = null,
        [Description("Comma-separated trust tiers to include: unverified, machine-confirmed, human-reviewed.")] string? trust = null,
        [Description("Only concepts with this lifecycle status: draft, stable, deprecated or unknown.")] string? status = null,
        [Description("Only concepts with this frontmatter type (exact match).")] string? type = null,
        [Description("Only concepts with verification events but none current. Trust tiers use current events only, so these concepts are unverified (OKF v0.3 §5.3).")] bool? reviewOutdated = null,
        CancellationToken ct = default)
    {
        HashSet<TrustTier>? tiers = null;
        if (trust is not null)
        {
            if (!AuditVocabulary.TryParseTrustTiers(trust, out var parsed, out _))
            {
                return AuditUsageMessage;
            }

            tiers = parsed;
        }

        ConceptStatus? parsedStatus = null;
        if (status is not null)
        {
            if (!AuditVocabulary.TryParseStatus(status.Trim(), out var value))
            {
                return AuditUsageMessage;
            }

            parsedStatus = value;
        }

        // Same treatment as status/trust: a model copying a label from prose
        // brings whitespace, and AuditQuery's match is
        // string.Equals(..., Ordinal), so an untrimmed value would silently
        // select nothing.
        var trimmedType = string.IsNullOrWhiteSpace(type) ? null : type.Trim();

        // The CLI's rule, restated: with no filter flag it reports the stale
        // worklist; the moment one is given, staleness stops being implied.
        // An explicit `stale` always wins over that default.
        var reviewOutdatedOnly = reviewOutdated ?? false;
        var otherFilterGiven = tiers is not null || parsedStatus is not null || trimmedType is not null || reviewOutdatedOnly;
        var staleOnly = stale ?? !otherFilterGiven;

        // Everything that can touch the filesystem goes through RunTool, the
        // guard every bundle-loading tool uses: it turns OkfException (hence
        // BundleLoadException), ArgumentException, IOException,
        // UnauthorizedAccessException and DecoderFallbackException into an
        // "Error: ..." string. A function tool must return an error, not throw
        // one -- a directory deleted after construction would otherwise escape
        // as an exception into the agent runtime.
        return await RunToolAsync(async () =>
        {
            var report = ConceptAudit.Run(
                await GetBundleAsync(ct).ConfigureAwait(false),
                new AuditQuery(staleOnly, tiers, parsedStatus, trimmedType, reviewOutdatedOnly),

                // Pinned to Now -- the same UtcNow seam ReadConcept and
                // Search use -- so the tool's output never depends on the day
                // it runs.
                new FixedClock(Now));

            return RenderAudit(report, staleOnly);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates or updates one concept document. Producer-grade validation
    /// (<see cref="OkfDocument.Validate"/>: non-empty <c>type</c>,
    /// <c>title</c> and <c>description</c>) runs BEFORE
    /// anything is written — on failure, the file on disk (if any) is left
    /// untouched. Never throws for expected errors (a null/blank/malformed
    /// concept id, a reserved id, invalid frontmatter YAML, or a failed
    /// validation) — those are reported as a plain-text message instead. A
    /// thin delegate onto <see cref="BundleConceptWriter.WriteConcept(string, string, string, ContentChange)"/>.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>tables/refunds</c>.</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2 (as inside a document's frontmatter block, without the <c>---</c> delimiters; nested maps and lists keep their structure, as in the block <c>okf_read_concept</c> shows).</param>
    /// <param name="body">The markdown body.</param>
    [Obsolete("Use WriteConceptAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string WriteConcept(string conceptId, string frontmatterYaml, string body) =>
        ModelTextBuilder.Message(DropBundleOnError(_writer.WriteConcept(conceptId, frontmatterYaml, body, change: ContentChange.Meaningful)));

    /// <summary>
    /// The asynchronous <see cref="WriteConcept"/> (#152): the same write, the provider asked
    /// asynchronously. A host method: it requires and records no observation.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>).</param>
    /// <param name="frontmatterYaml">Frontmatter as YAML 1.2, without the <c>---</c> delimiters.</param>
    /// <param name="body">The markdown body.</param>
    /// <param name="ct">Cancels the write before its commit.</param>
    [Description(WriteConceptDescription)]
    public async Task<string> WriteConceptAsync(
        [Description(WriteConceptIdDescription)] string conceptId,
        [Description(FrontmatterYamlDescription)] string frontmatterYaml,
        [Description(BodyDescription)] string body,
        CancellationToken ct = default) =>
        // The writer's text, folded whole: an exception's own message can reach it (#122).
        ModelTextBuilder.Message(await DropBundleOnErrorAsync(await _writer.WriteConceptAsync(conceptId, frontmatterYaml, body, ct, change: ContentChange.Meaningful).ConfigureAwait(false), ct).ConfigureAwait(false));

    /// <summary>
    /// <c>okf_write_concept</c>: <see cref="WriteConcept"/> conditioned on what this session
    /// observed (spec §4, §5.4, D1). A whole-concept or complete stored-text observation at version v writes with
    /// <see cref="BundleWriteCondition.IfMatch"/>; an absent observation creates with
    /// <see cref="BundleWriteCondition.MustNotExist"/>; anything else — never read in full,
    /// only shown by <c>okf_get_computation</c>, injected by a context provider (D5), or
    /// evicted from the registry — is refused with no write, whether the concept exists or
    /// not. A condition that does not hold is the writer's refusal (the concept changed, or no
    /// longer exists, since it was read; read it again), and the image is refreshed. A
    /// committed write drops the observation: what the session saw is no longer what the
    /// bundle holds, so the next rewrite reads first. A write that answers <c>Error:</c> keeps
    /// the observation (the writer's own refusals, a failed commit): nothing was written, and
    /// <c>IfMatch</c>/<c>MustNotExist</c> already refuse a later write over a changed object,
    /// so a retry needs no new read. An id that does not parse goes to the
    /// writer, whose refusal is unchanged.
    /// </summary>
    [Description(WriteConceptDescription)]
    internal async Task<string> WriteConceptTool(
        [Description(WriteConceptIdDescription)] string conceptId,
        [Description(FrontmatterYamlDescription)] string frontmatterYaml,
        [Description(BodyDescription)] string body,
        CancellationToken ct = default)
    {
        if (!ConceptId.TryParse(conceptId, out var id))
        {
            return await WriteConceptAsync(conceptId, frontmatterYaml, body, ct).ConfigureAwait(false);
        }

        var key = id.ToKey();
        BundleWriteCondition condition;
        if (_observations.TryGetFullConcept(key, out var observed))
        {
            condition = BundleWriteCondition.IfMatch(observed);
        }
        else if (_observations.IsAbsent(key))
        {
            condition = BundleWriteCondition.MustNotExist;
        }
        else
        {
            return ModelTextBuilder.Message($"Error: '{id}' has not been read by this session; read it first with okf_read_concept (a context block injected for you, or okf_get_computation, does not count), then write it.");
        }

        Func<Frontmatter, CancellationToken, ValueTask<string?>>? refuseWrite = AllowComputationWrites
            ? null
            : (wanted, token) => RefuseComputationWriteAsync(id, key, condition, wanted, token);

        // The writer's text, folded whole: a refusal or failure can carry an exception's own
        // message, and that can name a path carrying a line terminator (#122, defect 4).
        var result = ModelTextBuilder.Message(await DropBundleOnErrorAsync(await _writer.WriteConceptAsync(conceptId, frontmatterYaml, body, condition, refuseWrite, ct, change: ContentChange.Meaningful).ConfigureAwait(false), ct).ConfigureAwait(false));
        if (!result.StartsWith("Error:", StringComparison.Ordinal))
        {
            _observations.Forget(key);
        }

        return result;
    }

    private const string ComputationWriteRefusal = "computation writes are disabled for attested computations and their executable resources.";

    // Called with the writer's lease already held (OKF v0.3 §10.3).
    private async ValueTask<string?> RefuseComputationWriteAsync(ConceptId id, BundleKey key, BundleWriteCondition condition, Frontmatter wanted, CancellationToken ct)
    {
        var bundle = await _handle.RefreshAsync(ct).ConfigureAwait(false);
        if (wanted.IsAttestedComputation
            || bundle.Get(id)?.Document.StoredFrontmatter.IsAttestedComputation == true
            || bundle.IsDeclaredComputationResource(key))
        {
            return ModelTextBuilder.Message($"Error: {ComputationWriteRefusal}");
        }

        // Check the type of the same version the atomic write can replace, even if a refresh
        // occurred between the model's read and this write.
        if (condition.Kind == BundleWriteConditionKind.IfMatch
            && (!bundle.ObjectVersions.TryGetValue(key, out var current) || current != condition.Expected))
        {
            return BundleConceptWriter.WriteObservationConflict(id);
        }

        return null;
    }

    /// <summary>
    /// Records a review of one or more concepts: appends the
    /// caller's <c>{ by, at }</c> entry in each concept's <c>verified</c> list.
    /// A stamp is a dated declaration, not a proof: this tool cannot check that
    /// the caller is who <paramref name="by"/> names, exactly like the CLI verb.
    /// </summary>
    /// <param name="conceptIds">One existing concept id, or a list of existing ids separated by commas and newlines. The whole trimmed input takes precedence.</param>
    /// <param name="by">The §7 actor recording the review.</param>
    /// <param name="at">
    /// UTC timestamp in the exact form <c>yyyy-MM-ddTHH:mm:ssZ</c> (the writer's
    /// <see cref="BundleConceptWriter.RecordVerifications"/> rejects fractional
    /// seconds, a numeric offset, and a bare date); omit for now.
    /// </param>
    [Obsolete("Use VerifyAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string Verify(string conceptIds, string by, string? at = null) => RunSync(() => VerifyAsync(conceptIds, by, at));

    /// <summary>The asynchronous <see cref="Verify"/> (#152).</summary>
    /// <param name="conceptIds">One existing concept id, or a list of existing ids separated by commas and newlines. The whole trimmed input takes precedence.</param>
    /// <param name="by">The §7 actor recording the review.</param>
    /// <param name="at">UTC timestamp in the exact form yyyy-MM-ddTHH:mm:ssZ; omit for now.</param>
    /// <param name="ct">Cancels the batch before its first commit; after it, the batch stops between two objects and says what landed.</param>
    [Description("Record a review of one or more concepts: appends the caller's { by, at } entry in each concept's `verified` list. The stamp is a dated declaration, not a proof — the same rules as the okf verify CLI verb.")]
    public async Task<string> VerifyAsync(
        [Description("Concept ids are paths without .md. If the whole trimmed input is an existing concept id, verify only that concept. Otherwise split on commas and newlines and trim each id. Pass an id containing a comma by itself. Explicit ids only.")] string conceptIds,
        [Description("The §7 actor recording the review: <scheme>:<id> (e.g. human:ada, team:finance-fpa, process:nightly; other schemes accepted) or <producer>/<version> (e.g. assistant/1.0). A colon before any slash selects the scheme form; the id is opaque. Only the exact human: scheme gives human-reviewed trust. Must not contain control, bidirectional or invisible format characters.")] string by,
        [Description("UTC timestamp in the exact form yyyy-MM-ddTHH:mm:ssZ, e.g. 2026-08-28T09:14:00Z — no fractional seconds, no offset, no bare date. Omit for now.")] string? at = null,
        CancellationToken ct = default)
    {
        // The capability guard of every write entry point (spec §3, #218), ahead of any
        // argument check and outside RunTool like the other write tools: a read-only
        // provider is a host mistake, not a content error to hand the model as text.
        if (!_handle.Provider.Capabilities.CanWrite)
        {
            throw new BundleReadOnlyException(_handle.Provider.Id);
        }

        var input = (conceptIds ?? string.Empty).Trim();
        var ids = input.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Refused ahead of the usage message so a control-bearing actor gets a
        // message that names the actual problem — an agent handed the generic
        // usage text would most likely retry the same value. The write gate
        // (BundleConceptWriter.RecordVerifications) is what stops the value
        // being stored; this shares its one predicate rather than testing
        // characters itself. See LineSafeText.ContainsControlCharacter.
        if (by is not null && LineSafeText.ContainsControlCharacter(by))
        {
            return VerifyControlCharacterMessage;
        }

        if (input.Length == 0 || by is null || !VerificationActor.IsValid(by))
        {
            return VerifyUsageMessage;
        }

        return await DropBundleOnErrorAsync(await RunToolAsync(async () =>
        {
            // The shared concept eligibility check (§3.2) (BundleConceptWriter.CheckVerificationTargets,
            // also called first thing inside RecordVerifications itself, same
            // as the CLI's CmdVerify) — this call is not what stops a
            // half-stamped batch (the real write below refuses the whole
            // batch atomically on its own). What it buys is message quality:
            // naming the offender directly ("concept \"x\" does not exist" /
            // "concept \"x\" has no `type`...") instead of the writer's own
            // message shape, and it reads the k named files directly rather
            // than going through the tool's cached bundle (unaffected by
            // whether that cache is stale).
            VerificationTargetProblem? targetProblem = null;
            if ((ids.Length == 0 || ids[0] != input)
                && await _writer.CheckVerificationTargetsAsync([input], ct).ConfigureAwait(false) is null)
            {
                ids = [input];
            }
            else if (ids.Length == 0)
            {
                return VerifyUsageMessage;
            }
            else
            {
                targetProblem = await _writer.CheckVerificationTargetsAsync(ids, ct).ConfigureAwait(false);
            }
            if (targetProblem is { } problem)
            {
                return problem.Kind switch
                {
                    VerificationTargetProblemKind.NotConformant =>
                        ModelTextBuilder.Message($"Error: concept {DebugQuote.Quote(problem.ConceptId)} has no `type` and does not qualify as a concept (§3.2)."),
                    VerificationTargetProblemKind.DuplicateName =>
                        ModelTextBuilder.Message($"Error: concept {DebugQuote.Quote(problem.ConceptId)} is named more than once."),
                    // The file exists and names its own parse error: falling
                    // through to "does not exist" (which this did until now)
                    // told the model to go and create a concept that is
                    // already there. Rendered through DetailAsSentence, not
                    // "{Detail}.", which doubled the period on every
                    // unreadable-concept refusal. The detail is an exception's
                    // own message (a parser's, or an I/O failure naming a path),
                    // so it is folded like every hole (#122, defect 5).
                    VerificationTargetProblemKind.ParseFailure =>
                        ModelTextBuilder.Message($"Error: concept {DebugQuote.Quote(problem.ConceptId)} could not be parsed as a valid OKF document: {problem.DetailAsSentence()}"),
                    VerificationTargetProblemKind.Unreadable =>
                        ModelTextBuilder.Message($"Error: concept {DebugQuote.Quote(problem.ConceptId)} could not be read: {problem.DetailAsSentence()}"),
                    // Already a complete "Error: "-prefixed sentence naming the
                    // id (ValidateConceptTarget's own return value, captured
                    // once by CheckVerificationTargets), so it is returned
                    // as-is -- the same arm FormatVerificationTargetProblem has.
                    //
                    // This is the ONE arm whose message embeds an id that
                    // ConceptId's ASCII-only grammar has NOT vetted (it is the
                    // arm for an id that failed to PARSE), and it briefly
                    // carried a local fold because DebugQuote.Quote escaped
                    // Cc controls but not U+2028/U+2029 (Zl/Zp), so a soft
                    // terminator in a caller's id forged a line here. The fold
                    // is gone because the hole is: DebugQuote now escapes those
                    // two as well, which fixes the same message reached through
                    // okf_write_concept and through the CLI, not just this arm.
                    // Everything in this Detail is DebugQuote output plus fixed
                    // literals, so nothing here can start a line. Pinned by
                    // Verify_refuses_an_unparseable_id_without_forging_a_line,
                    // which now guards the shared helper through this tool.
                    // Folded all the same, like every value this tool prints.
                    VerificationTargetProblemKind.InvalidId => ModelTextBuilder.Message(problem.Detail!),
                    VerificationTargetProblemKind.NotFound =>
                        ModelTextBuilder.Message($"Error: concept {DebugQuote.Quote(problem.ConceptId)} does not exist."),
                    // Deliberately NOT "does not exist": a kind added to the
                    // enum later must not be misdiagnosed as a missing file,
                    // which is exactly what happened to ParseFailure and
                    // InvalidId while this switch ended at a catch-all arm.
                    _ => ModelTextBuilder.Message($"Error: concept {DebugQuote.Quote(problem.ConceptId)} cannot be verified."),
                };
            }

            // One batch call — the validation guarantee comes from the writer, so the
            // pre-check above is only there to give a nicer message.
            // `at` is passed through untouched, null included: the writer owns
            // the clock seam and reports the timestamp it used, so the tool
            // never dates anything itself.
            var outcome = await _writer.RecordVerificationsAsync(ids, by, at, ct).ConfigureAwait(false);

            // A batch that failed part-way (an unknown outcome included) may have written
            // concepts the writer's notification did not report: drop the cache.
            if (!outcome.Recorded)
            {
                await InvalidateBundleAsync(ct).ConfigureAwait(false);
            }

            // AuditText's record line (Rendered): it makes every value it
            // interpolates line-safe itself (#123), quoting one that carries a
            // control, a separator or a bidi control and leaving every other
            // value byte-identical. Historical timestamps are no longer echoed.
            // The guards upstream still stand and
            // are not redundant: `by` was REFUSED above by
            // LineSafeText.ContainsControlCharacter (refusing beats rendering
            // a hostile actor quoted), and `record.ConceptId` exists only for
            // ids CheckVerificationTargets accepted.
            //
            // The same line shape as the CLI verb, via the shared AuditText:
            // the CLI's bytes are golden-locked, so the wording must not move
            // because an agent-facing string was tuned. The tool's tests
            // still assert this exact shape so a change here cannot drift
            // unnoticed.
            var text = new ModelTextBuilder();
            foreach (var record in outcome.Records)
            {
                text.Rendered(AuditText.AuditLine.Record(record, by));
                foreach (var warning in AuditText.VerificationWarnings(record))
                {
                    text.Line($"warning: {DebugQuote.Quote(record.ConceptId)}: {warning}");
                }
            }

            // A rejected batch has no records and yields the message alone; a
            // batch that failed part-way through writing has both, and the
            // agent must see both — the lines for what landed, then why it
            // stopped. The message can carry an exception's own text (#122,
            // defect 5): folded, like every value.
            if (!outcome.Recorded)
            {
                text.Line($"{outcome.Message}");
            }

            return text.ToString();
        }).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Atomically reads, transforms, and rewrites one concept's body — the
    /// seam <see cref="OKF4net.Agents.OkfContextProvider.CaptureMemoryAsync"/> uses
    /// to close the same-day memory-capture race (E2). A thin delegate onto
    /// <see cref="BundleConceptWriter.AppendToConceptAtomic"/>, whose remarks
    /// describe the full atomicity guarantee (and its residual TOCTOU
    /// limitation). <see langword="internal"/>: a narrow seam for
    /// same-process callers that need atomicity, not part of the tool's
    /// public agent-facing surface.
    /// </summary>
    /// <param name="conceptId">The concept id (path without <c>.md</c>), e.g. <c>memory/2026-07-24</c>.</param>
    /// <param name="frontmatterYamlIfCreating">
    /// Frontmatter used only when the concept does not yet exist. When it
    /// already exists, its own frontmatter is used and generated.at advances;
    /// this parameter is ignored.
    /// </param>
    /// <param name="buildBody">
    /// Given the concept's current body (<see langword="null"/> if it does
    /// not yet exist), returns the full new body to write. Invoked once per
    /// attempt (at most <see cref="BundleConceptWriter.MaxAttempts"/>), inside
    /// the lock, each time against the freshly re-read current body — never a
    /// caller's own stale, pre-lock snapshot — so it must be a pure function
    /// of the body it receives.
    /// </param>
    /// <returns>
    /// The same style of result text as <see cref="WriteConcept"/> (a
    /// <c>Written ...</c> confirmation) or an <c>Error: ...</c> message;
    /// never throws (except as below, or what <paramref name="buildBody"/> itself throws).
    /// </returns>
    /// <exception cref="OKF4net.Providers.BundleReadOnlyException">The bundle's provider cannot write; nothing was attempted.</exception>
    internal string AppendToConceptAtomic(
        string conceptId,
        string frontmatterYamlIfCreating,
        Func<string?, string> buildBody) =>
        DropBundleOnError(_writer.AppendToConceptAtomic(conceptId, frontmatterYamlIfCreating, buildBody, change: ContentChange.Meaningful));

    /// <summary><see cref="AppendToConceptAtomic"/> without the blocking (#152), for the context provider's memory capture.</summary>
    internal async Task<string> AppendToConceptAtomicAsync(
        string conceptId,
        string frontmatterYamlIfCreating,
        Func<string?, string> buildBody,
        CancellationToken ct) =>
        await DropBundleOnErrorAsync(await _writer.AppendToConceptAtomicAsync(conceptId, frontmatterYamlIfCreating, buildBody, ct, change: ContentChange.Meaningful).ConfigureAwait(false), ct).ConfigureAwait(false);

    /// <summary>
    /// Test-only hook, forwarded to <see cref="BundleConceptWriter.BeforeLateReparseCheckForTest"/>
    /// so it fires immediately before the late reparse-point re-check inside
    /// <see cref="_writer"/>'s own write methods, <see cref="AppendLog"/>'s
    /// included (it delegates to <see cref="BundleConceptWriter.AppendLog"/>,
    /// so the hook has no field of its own here). Lets a test
    /// deterministically simulate a filesystem substitution racing the final
    /// write -- e.g. deleting the just-created parent directory and replacing
    /// it with a junction to an external directory, or swapping <c>log.md</c>
    /// itself for a symlink -- at exactly the point such a race would need to
    /// land, instead of relying on real (flaky, unreliable) thread timing.
    /// <see langword="internal"/>, always <see langword="null"/> outside
    /// tests, so it has zero effect on production behavior.
    /// </summary>
    internal Action? BeforeLateReparseCheckForTest
    {
        get => _writer.BeforeLateReparseCheckForTest;
        set => _writer.BeforeLateReparseCheckForTest = value;
    }

    /// <summary>
    /// Appends one entry to the bundle root's <c>log.md</c> under today's
    /// (UTC) ISO date, creating the file if it does not yet exist. If a
    /// heading for today's date already exists, the entry is appended to the
    /// end of that day's entries (days are newest-first by convention (§9),
    /// but entries within a day stay chronological). A thin delegate onto
    /// <see cref="BundleConceptWriter.AppendLog"/>, the single write path of
    /// <c>log.md</c>: the read-modify-write is serialized under the bundle
    /// write lock (shared with <see cref="WriteConcept"/> and
    /// <see cref="RegenerateIndexes"/>) so concurrent calls can't lose an
    /// update to each other, and is written through the provider conditioned
    /// on the version read, retried on a conflict. The existing file,
    /// if any, is read with the same strict-UTF-8 decoding <see cref="ChangesSince"/>
    /// uses, then re-rendered through <see cref="ChangeLog.ToMarkdown"/> — the
    /// strict §9 model — so any non-conforming prose or comments in a
    /// hand-authored <c>log.md</c> are not preserved, except a frontmatter block
    /// the file opens with, written back byte for byte (#258). Never throws for
    /// expected errors (a <paramref name="kind"/> or <paramref name="text"/>
    /// that <see cref="BundleConceptWriter.GuardLogField"/> refuses — empty, or carrying a line
    /// break, a control character or a bidirectional control character — or a
    /// <c>log.md</c> that fails strict UTF-8 decoding) — those are reported as
    /// a plain-text message instead, folded onto one line (<see cref="ModelText.Fold"/>):
    /// an I/O failure's own text can name a path carrying a line terminator.
    /// </summary>
    /// <param name="kind">Entry kind, e.g. <c>Update</c> or <c>Creation</c>.</param>
    /// <param name="text">The entry text.</param>
    [Obsolete("Use AppendLogAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string AppendLog(string kind, string text) => ModelTextBuilder.Message(DropBundleOnError(_writer.AppendLog(kind, text)));

    private const string AppendLogDescription = "Append an entry to the bundle root log.md under today's date (ISO), preserving the existing text.";

    /// <summary>The asynchronous <see cref="AppendLog"/> (#152).</summary>
    /// <param name="kind">Entry kind, e.g. 'Update' or 'Creation'.</param>
    /// <param name="text">The entry text.</param>
    /// <param name="ct">Cancels the append before its commit.</param>
    [Description(AppendLogDescription)]
    public async Task<string> AppendLogAsync(
        [Description("Entry kind, e.g. 'Update' or 'Creation'.")] string kind,
        [Description("The entry text.")] string text,
        CancellationToken ct = default) =>
        ModelTextBuilder.Message(await DropBundleOnErrorAsync(await _writer.AppendLogAsync(kind, text, null, ct).ConfigureAwait(false), ct).ConfigureAwait(false));

    [Description(AppendLogDescription)]
    internal async Task<string> AppendLogTool(
        [Description("Entry kind, e.g. 'Update' or 'Creation'.")] string kind,
        [Description("The entry text.")] string text,
        CancellationToken ct = default)
    {
        if (AllowComputationWrites)
        {
            return await AppendLogAsync(kind, text, ct).ConfigureAwait(false);
        }

        var result = await _writer.AppendLogGuardedAsync(kind, text, async (key, token) =>
        {
            var bundle = await _handle.RefreshAsync(token).ConfigureAwait(false);
            return bundle.IsDeclaredComputationResource(key)
                ? ModelTextBuilder.Message($"Error: {ComputationWriteRefusal}")
                : null;
        }, ct).ConfigureAwait(false);
        return ModelTextBuilder.Message(await DropBundleOnErrorAsync(result, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Regenerates every <c>index.md</c> in the bundle (progressive
    /// disclosure listings). The regeneration and cache invalidation are
    /// serialized under the bundle write lock (shared with
    /// <see cref="WriteConcept"/> and <see cref="AppendLog"/>) so a
    /// concurrent write can't be missed by (or interleave with) this pass.
    /// Never throws for expected errors (a bundle root that disappeared out
    /// from under it) — reported as a plain-text message instead.
    /// </summary>
    [Obsolete("Use RegenerateIndexesAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string RegenerateIndexes() => RunSync(() => RegenerateIndexesAsync());

    private const string RegenerateIndexesDescription = "Regenerate every index.md in the bundle (progressive-disclosure listings). Run after adding or changing concepts.";

    /// <summary>The asynchronous <see cref="RegenerateIndexes"/> (#152).</summary>
    /// <param name="ct">Cancels the run: before the first index it is an <see cref="OperationCanceledException"/>; after, the run stops between two indexes.</param>
    [Description(RegenerateIndexesDescription)]
    public Task<string> RegenerateIndexesAsync(CancellationToken ct = default) =>
        RegenerateIndexesCoreAsync(guardComputationWrites: false, ct);

    [Description(RegenerateIndexesDescription)]
    internal Task<string> RegenerateIndexesTool(CancellationToken ct = default) =>
        RegenerateIndexesCoreAsync(guardComputationWrites: !AllowComputationWrites, ct);

    private sealed class ComputationWriteRefusedException() : OkfException(ComputationWriteRefusal);

    private async Task<string> RegenerateIndexesCoreAsync(bool guardComputationWrites, CancellationToken ct)
    {
        // The capability guard of every write entry point (spec §3), outside RunTool like
        // the writer's own: a read-only provider is a host mistake, not a content error.
        if (!_handle.Provider.Capabilities.CanWrite)
        {
            throw new BundleReadOnlyException(_handle.Provider.Id);
        }

        return await RunToolAsync(async () =>
        {
            IReadOnlyList<BundleKey> written;
            string? rootLeft = null;
            var lease = await _writer.EnterWriteLockAsync(ct).ConfigureAwait(false);
            try
            {
                try
                {
                    Action<BundleKey>? guardWrite = null;
                    if (guardComputationWrites)
                    {
                        var bundle = await _handle.RefreshAsync(ct).ConfigureAwait(false);
                        guardWrite = key =>
                        {
                            if (bundle.IsDeclaredComputationResource(key))
                            {
                                throw new ComputationWriteRefusedException();
                            }
                        };
                    }

                    // The string overload's contract (what it skips silently, what it
                    // throws), through the handle's provider and options rather than a
                    // second provider built from the root: the output of this tool does
                    // not change, and a confinement boundary the host gave the provider
                    // still applies.
                    written = (await IndexGenerator.RegenerateAsync(_handle.Provider, IndexGenerator.DefaultSynthesize, _handle.Options, legacy: true, synchronous: false, ct,
                        onRootLeft: reason => rootLeft = reason, guardWrite: guardWrite).ConfigureAwait(false)).Written;
                }
                finally
                {
                    // Also when the pass fails part-way (an unknown outcome among others): the
                    // indexes it did write are on disk and no notification reports them.
                    _handle.Invalidate();
                }
            }
            finally
            {
                lease.Dispose();
            }

            if (written.Count == 0 && rootLeft is not null)
            {
                // The only index left as it is, not an empty bundle: the reason names index.md
                // and its cause (the line that looks like a fence, or the edit refused), never
                // the file's content, and is a folded value on one line.
                var left = new ModelTextBuilder();
                left.Line($"No index.md files were regenerated: {rootLeft}.");
                return left.ToString();
            }

            if (written.Count == 0)
            {
                return "No index.md files were regenerated (empty bundle?).";
            }

            var text = new ModelTextBuilder();
            text.Line($"Regenerated {written.Count} index file(s):");
            foreach (var key in written)
            {
                // A key is the '/'-joined path under the root, and a directory
                // name may carry a line terminator or a bidi control: folded, one
                // index file, one "- " line.
                text.Line($"- {key}");
            }

            return text.ToString();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates the bundle against OKF conformance (§11) and renders the
    /// report the same way the CLI's <c>validate</c> command does: one line
    /// per <see cref="Diagnostic"/> (via its own <see cref="Diagnostic.ToString"/>),
    /// then a summary line with the concept/error/warning/info counts and a
    /// conformant ✓/✗ verdict. Never throws for expected errors (a bundle
    /// whose first load fails) — reported as a plain-text message instead.
    /// </summary>
    [Obsolete("Use ValidateBundleAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string ValidateBundle() => RunSync(() => ValidateBundleAsync());

    /// <summary>The asynchronous <see cref="ValidateBundle"/> (#152): the validator asks the provider asynchronously.</summary>
    /// <param name="ct">Stops the wait for the image and the validation.</param>
    [Description($"Validate the bundle against OKF v{OkfSpec.Version} conformance (§11). Returns the diagnostics report.")]
    public async Task<string> ValidateBundleAsync(CancellationToken ct = default)
    {
        return await RunToolAsync(async () =>
        {
            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);
            var report = await BundleValidator.ValidateAsync(bundle, null, ct).ConfigureAwait(false);

            var text = new ModelTextBuilder();
            foreach (var diagnostic in report.Diagnostics)
            {
                // One diagnostic, one line -- and a diagnostic message can
                // embed frontmatter (a resource path, a `type`), so the fold
                // is what makes that true. The CLI's own validate output is
                // golden-locked and is rendered elsewhere; this is the tool's
                // renderer only.
                text.Line($"{diagnostic}");
            }

            var errors = report.ErrorCount;
            var warnings = report.WarningCount;
            var infos = report.Of(Severity.Info).Count();
            text.Line();
            text.Line($"{bundle.Count} concept(s); {errors} error(s), {warnings} warning(s), {infos} info.");
            if (report.IsConformant)
            {
                text.Line($"✓ conformant with OKF v{OkfSpec.Version}");
            }
            else
            {
                text.Line($"✗ not conformant with OKF v{OkfSpec.Version}");
            }

            return text.ToString();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Summarizes bundle changes since a given ISO date (inclusive),
    /// aggregated across every <c>log.md</c> in the bundle (<see cref="Bundle.LogKeys"/>).
    /// Each log is parsed with <see cref="ChangeLog.Parse"/>, filtered to the
    /// <see cref="LogDay"/>s whose <see cref="LogDay.Date"/> is a valid ISO
    /// date (<see cref="ChangeLog.IsIsoDate"/>) greater than or equal to
    /// <paramref name="sinceDate"/> (ordinal string comparison — sufficient
    /// for well-formed ISO dates; non-ISO headings, e.g. a stray
    /// <c>## Notes</c> section, are excluded rather than risk a bogus
    /// ordinal comparison — <see cref="BundleValidator"/> is what reports
    /// those as diagnostics), and rendered newest-first, grouped by the log
    /// file's path relative to the bundle root ('/' separators). A log file
    /// that fails strict UTF-8 decoding is skipped with a note line rather
    /// than aborting the whole report (mirroring <see cref="BundleValidator"/>'s
    /// permissive handling of reserved files); that note is preserved even
    /// when no other log contributes matching days. Never throws for
    /// expected errors (a null/blank/invalid date, or a bundle whose first
    /// load fails) — those are reported as a plain-text message instead.
    /// </summary>
    /// <param name="sinceDate">ISO date (<c>yyyy-MM-dd</c>), inclusive.</param>
    [Obsolete("Use ChangesSinceAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string ChangesSince(string sinceDate) => RunSync(() => ChangesSinceAsync(sinceDate));

    /// <summary>The asynchronous <see cref="ChangesSince"/> (#152).</summary>
    /// <param name="sinceDate">ISO date (yyyy-MM-dd), inclusive.</param>
    /// <param name="ct">Stops the wait for the image and the reads of the logs.</param>
    [Description("Summarize bundle changes since a given ISO date, aggregated from every log.md in the bundle.")]
    public async Task<string> ChangesSinceAsync([Description("ISO date (yyyy-MM-dd), inclusive.")] string sinceDate, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sinceDate))
        {
            return ChangesSinceUsageMessage;
        }

        if (sinceDate.Contains('\0'))
        {
            return "Error: invalid date — it must not contain a null character.";
        }

        // ChangeLog.IsIsoDate accepts exactly ten characters, all of them ASCII
        // digits but for the two '-' it requires at index 4 and 7: the date the
        // lines below print carries no terminator (and is folded anyway, like
        // every hole, should that predicate ever be loosened).
        var date = sinceDate.Trim();
        if (!ChangeLog.IsIsoDate(date))
        {
            return ChangesSinceUsageMessage;
        }

        return await RunToolAsync(async () =>
        {
            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);
            var notes = new ModelTextBuilder();
            var changes = new ModelTextBuilder();
            var any = false;

            foreach (var logKey in bundle.LogKeys)
            {
                any |= await AppendLogFileChangesAsync(bundle, logKey, date, notes, changes, ct).ConfigureAwait(false);
            }

            if (!any)
            {
                // Preserve any skip notes even when nothing matched — a
                // silently-discarded note would hide a real read failure
                // behind an otherwise-correct "no changes" report.
                return notes.Write($"No changes since {date}.").ToString();
            }

            var text = new ModelTextBuilder();
            text.Line($"# Changes since {date}").Line();
            text.Include(notes).Include(changes);
            return text.ToString();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one §10 Attested Computation's contract and sanctioned
    /// computation source (§10.3: an inline <c>Computation</c> section, or the
    /// text of a file resolved through <see cref="Bundle.TryResolveResourceKey"/>
    /// and read with <see cref="Bundle.ReadResourceText(BundleKey)"/>),
    /// rendered as agent-friendly markdown. Always available — it is
    /// read-only and needs no attestation runtime (unlike
    /// <see cref="RunComputationAsync"/>). Never throws for expected errors (a
    /// null/blank/malformed/unknown concept id, a concept that is not an
    /// Attested Computation, an unresolved or unreadable computation file, or
    /// a bundle whose first load fails) — those are reported as a plain-text
    /// message instead. An existing §3.2 non-concept is reported with its reason and records no observation.
    /// </summary>
    /// <param name="conceptId">The concept id, e.g. <c>computations/monthly-revenue</c>.</param>
    [Description(GetComputationDescription)]
    [Obsolete("Use GetComputationAsync: the synchronous tool methods work over a provider that completes synchronously only, and are removed in the release after 0.8.0 (#152).")]
    public string GetComputation(string conceptId) => RunSync(() => GetComputationAsync(conceptId));

    /// <summary>
    /// The asynchronous <see cref="GetComputation"/> (#152). A host method: it records no observation.
    /// </summary>
    /// <param name="conceptId">The attested computation's concept id.</param>
    /// <param name="ct">Stops the wait for the image and the read of the computation file.</param>
    [Description(GetComputationDescription)]
    public async Task<string> GetComputationAsync([Description(ComputationIdDescription)] string conceptId, CancellationToken ct = default) =>
        (await GetComputationCoreAsync(conceptId, ct).ConfigureAwait(false)).Result;

    /// <summary>
    /// <c>okf_get_computation</c>: <see cref="GetComputation"/>, then the code observation
    /// (spec §5.4) — the concept (contract and code) at its version — and, for a file
    /// computation, a separate file observation of the file at the version read — recorded only
    /// when the rendering showed the code. A file that could not be resolved or read (a URL
    /// excepted) records nothing and invalidates the handle: the image may be behind, and the
    /// reload lets the run's capture name the state instead of telling the model for ever to
    /// read first. Never by the public method (D5). Internal so that tests reach the exposed
    /// function without the AI plumbing.
    /// </summary>
    [Description(GetComputationDescription)]
    internal async Task<string> GetComputationTool([Description(ComputationIdDescription)] string conceptId, CancellationToken ct = default)
    {
        var (result, conceptKey, conceptVersion, fileKey, fileVersion, fileFailed) = await GetComputationCoreAsync(conceptId, ct).ConfigureAwait(false);
        if (fileFailed)
        {
            // The image says the file is there (or does not say), the provider now says it is not
            // or cannot be read: the image may be behind (spec §5.1). Nothing is recorded, and the
            // handle must reload, or a Manual host would see the model told to "read it first" with
            // a tool that cannot show it, for ever; after the reload the capture's own refusal
            // names the state.
            await InvalidateBundleAsync(ct).ConfigureAwait(false);
        }

        if (conceptKey is not null && conceptVersion is { } shown)
        {
            _observations.RecordCode(conceptKey, shown);
            if (fileKey is not null && fileVersion is { } shownFile)
            {
                _observations.RecordFile(fileKey, shownFile);
            }
        }

        return result;
    }

    /// <summary>
    /// <see cref="GetComputation"/>, reporting what the rendering showed when it showed the
    /// code: the concept's key and version, and the computation file's when the code came
    /// from one; all <see langword="null"/> otherwise.
    /// </summary>
    private async Task<(string Result, BundleKey? ConceptKey, BundleObjectVersion? ConceptVersion, BundleKey? FileKey, BundleObjectVersion? FileVersion, bool FileFailed)> GetComputationCoreAsync(string conceptId, CancellationToken ct)
    {
        if (GuardConceptId(conceptId) is { } err)
        {
            return (err, null, null, null, null, false);
        }

        BundleKey? shownConcept = null;
        BundleObjectVersion? shownConceptVersion = null;
        BundleKey? shownFile = null;
        BundleObjectVersion? shownFileVersion = null;
        var failedFile = false;
        var result = await RunToolAsync(async () =>
        {
            var bundle = await GetBundleAsync(ct).ConfigureAwait(false);
            if (!ConceptId.TryParse(conceptId, out var id))
            {
                return ConceptNotFoundMessage(conceptId);
            }

            if (bundle.Get(id) is not { } concept)
            {
                return NonConceptMessage(bundle, id.ToKey()) ?? ConceptNotFoundMessage(conceptId);
            }

            var fm = concept.Document.StoredFrontmatter;
            if (!fm.IsAttestedComputation)
            {
                // Both holes are folded. `type` is frontmatter, so it can be a
                // block scalar. `conceptId` has parsed (ConceptId's segment
                // charset is ASCII letters/digits/_/./- only), so no terminator
                // can be here today; folded all the same, because ConceptId's
                // own remarks point at an open upstream question about relaxing
                // that ASCII-only rule, and this line must not depend on the
                // answer.
                return ModelTextBuilder.Message($"Concept '{conceptId}' is not an Attested Computation (type: {fm.Type ?? "(none)"}).");
            }

            var text = new ModelTextBuilder();
            text.Line($"# Computation: {id}").Line();
            AppendContractSummary(text, fm.ComputationContract);
            text.Line().Line($"## Source");

            SanctionedComputation computation;
            try
            {
                computation = await concept.Document.ComputationAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (bundle.UsesEvictableBodies && BodySearchText.IsReadFailure(e, ct))
            {
                ct.ThrowIfCancellationRequested();
                return BodySearchText.ReadFailure(e);
            }

            switch (computation)
            {
                case { Source: ComputationSource.File, Path.Length: > 0 } file when bundle.UsesEvictableBodies:
                    if (!bundle.ExecutableResources.TryGetValue(id, out var survey)
                        || survey.Computation is not { IsPinned: true, Key: { } key, Version: { } version })
                    {
                        failedFile = true;
                        return ModelTextBuilder.Message($"The computation file was unavailable when the bundle was loaded.");
                    }

                    try
                    {
                        var pinnedSource = await bundle.ReadAtLoadedVersionAsync(key, version, ct).ConfigureAwait(false);
                        ShowFile(file.Path!, pinnedSource, key, version);
                    }
                    catch (BundleVersionMismatchException)
                    {
                        return ModelTextBuilder.Message($"The computation file changed since the bundle was loaded. Refresh required.");
                    }
                    catch (Exception e) when (BodySearchText.IsReadFailure(e, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        failedFile = true;
                        return ModelTextBuilder.Message($"The computation file could not be read.");
                    }

                    break;

                case { Source: ComputationSource.File, Path.Length: > 0 } file:
                    var (resolvedKey, status) = await bundle.ResolveResourceKeyAsync(concept, file.Path!, ct).ConfigureAwait(false);
                    if (status != ResourceResolutionStatus.Resolved)
                    {
                        // file.Path is the frontmatter `computation` field, so a
                        // block scalar can put a line break in the middle of an
                        // "Error: "/"File: " line: folded, here and below.
                        failedFile = status != ResourceResolutionStatus.Url; // a URL is never read: no reload can change that
                        text.Line($"Error: computation file '{file.Path}' could not be resolved ({status}).");
                        break;
                    }

                    string source;
                    BundleObjectVersion readVersion;
                    try
                    {
                        // Guarded: TryResolveResourceKey only establishes that
                        // the key is allowed and exists, not readability -- the
                        // object may still fail to read (I/O error, refused path,
                        // non-UTF-8 content), same lesson as the orchestrator's
                        // own file-computation capture.
                        var read = await bundle.ReadResourceTextAsync(resolvedKey!, null, ct).ConfigureAwait(false);
                        source = read.Text;
                        readVersion = read.Version;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
                    {
                        // The file's own failure, which a reload may fix. A provider failure
                        // (BundleLoadException, #247) is not caught: RunTool reports it as the
                        // tool's error, and no reload obligation is created for it.
                        failedFile = true;
                        text.Line($"Error: computation file '{file.Path}' could not be read: {e.Message}");
                        break;
                    }

                    ShowFile(file.Path!, source, resolvedKey!, readVersion);
                    break;

                case { Source: ComputationSource.Inline, InlineCode.Length: > 0 } inline:
                    text.Block(BlockKind.ComputationSource, inline.InlineCode!);
                    Shown();
                    break;

                default:
                    text.Line($"{NoneLine}");
                    break;
            }

            return text.ToString();

            void ShowFile(string path, string source, BundleKey key, BundleObjectVersion version)
            {
                text.Line($"File: {path}").Line().Block(BlockKind.ComputationSource, source);
                shownFile = key;
                shownFileVersion = version;
                Shown();
            }

            // The code was shown: the concept (contract and code) at the version of this image.
            void Shown()
            {
                var conceptKeyShown = concept.Key ?? id.ToKey();
                if (bundle.ObjectVersions.TryGetValue(conceptKeyShown, out var objectVersion))
                {
                    shownConcept = conceptKeyShown;
                    shownConceptVersion = objectVersion;
                }
            }
        }).ConfigureAwait(false);
        return (result, shownConcept, shownConceptVersion, shownFile, shownFileVersion, failedFile);
    }

    /// <summary>
    /// The §10.5 attested-computation workflow, asynchronous and cancellable.
    /// <c>okf_run_computation</c> binds the gated wrapper <see cref="RunComputationToolAsync"/>
    /// instead; this public method, which a host calls directly, needs no
    /// observation, but captures the sanctioned code and the pinned attester
    /// the same way and invalidates the handle after a refusal the image may
    /// be behind on, so that its next call starts from a fresh survey.
    /// An existing §3.2 non-concept is refused with its reason before the runtime is called.
    ///
    /// This is the only tool here that hands control to host-plugged code
    /// (<c>IParameterBinder</c>/<c>IComputationExecutor</c>/<c>IAttester</c>),
    /// which may do real I/O of unbounded duration. The synchronous
    /// <see cref="RunComputationAsync"/> blocked its thread and passed no token at
    /// all, so a slow or wedged executor pinned an Agent Framework worker with
    /// no way out.
    ///
    /// <paramref name="cancellationToken"/> is bound automatically by
    /// <c>AIFunctionFactory</c> and excluded from the generated JSON schema, so
    /// taking it changes nothing the model sees. It is combined with
    /// <see cref="ComputationTimeout"/>, so a host that never cancels still has
    /// a floor.
    ///
    /// Never throws for expected errors, like every tool here — with one
    /// deliberate exception: a cancellation the CALLER requested propagates as
    /// an <see cref="OperationCanceledException"/>, because a caller that
    /// withdrew is not waiting for a rendered answer. A timeout is not that: it
    /// is this tool's own decision, so it is reported as a normal
    /// non-displayable outcome rather than raised at a caller who asked for
    /// nothing of the sort.
    /// </summary>
    /// <param name="conceptId">The Attested Computation concept id to run.</param>
    /// <param name="parameterValues">The parameter values for this run (§10.3: values only, never computation code).</param>
    /// <param name="cancellationToken">The host's token; combined with <see cref="ComputationTimeout"/>.</param>
    [Description(RunComputationDescription)]
    public Task<string> RunComputationAsync(
        [Description(ComputationIdDescription)] string conceptId,
        [Description(ParameterValuesDescription)] IReadOnlyDictionary<string, object?> parameterValues,
        CancellationToken cancellationToken = default) =>
        RunComputationCoreAsync(conceptId, parameterValues, gated: false, cancellationToken);

    /// <summary>
    /// <c>okf_run_computation</c>: <see cref="RunComputationAsync"/>, gated on what this session
    /// observed (spec §5.4, D1). The concept must have been shown — in full by
    /// <c>okf_read_concept</c>, or as code by <c>okf_get_computation</c> — at the version the
    /// current image holds, so that the contract and the runtime run are the ones shown; a
    /// file computation must also have been shown by <c>okf_get_computation</c>, and the file is
    /// read pinned to that version. Otherwise the run is refused with no runtime called:
    /// <c>Error: … has not been shown to this session; read it first with okf_get_computation</c>,
    /// or <c>… changed since it was shown …</c>, in which case the image is refreshed. A run the
    /// image's survey says cannot be captured (an undeclared, URL, missing or unreadable file or
    /// attester, no computation) is not judged by the observations: the gate defers to
    /// <see cref="AttestationOrchestrator.Capture"/>, whose own refusal comes first, and refuses
    /// the run itself (<c>… was not gated …</c>) should Capture accept what the gate deferred.
    /// The attester is pinned to the image whatever the path (<see cref="AttestationOrchestrator.Capture"/>).
    /// Internal so that tests reach the exposed function without the AI plumbing.
    /// </summary>
    [Description(RunComputationDescription)]
    internal Task<string> RunComputationToolAsync(
        [Description(ComputationIdDescription)] string conceptId,
        [Description(ParameterValuesDescription)] IReadOnlyDictionary<string, object?> parameterValues,
        CancellationToken cancellationToken = default) =>
        RunComputationCoreAsync(conceptId, parameterValues, gated: true, cancellationToken);

    private async Task<string> RunComputationCoreAsync(string conceptId, IReadOnlyDictionary<string, object?> parameterValues, bool gated, CancellationToken cancellationToken)
    {
        if (GuardConceptId(conceptId) is { } err)
        {
            return err;
        }

        if (_orchestrator is null)
        {
            return "Error: no attestation runtime configured.";
        }

        // See RunComputation's remarks: an AIFunction-bound call can pass null
        // despite the non-nullable static type. And what it does pass is a
        // dictionary of JsonElements, never native values -- normalized here,
        // once, for every binder (see ParameterValues). A value that breaks the
        // strict JSON contract (an inexact number, a nested duplicate property)
        // is the tool's error text, never a throw toward the model.
        if (!ParameterValues.TryNormalize(parameterValues ?? new Dictionary<string, object?>(), out var normalizedValues, out var valuesError))
        {
            // `valuesError` is one
            // of three FIXED string literals in ParameterValues.TryNormalize,
            // with nothing interpolated into any of them -- not the offending
            // key, not the value; folded all the same, as a hole, so that it
            // stays one line should that method ever start naming the property
            // it rejected.
            return ModelTextBuilder.Message($"Error: {valuesError}");
        }

        parameterValues = normalizedValues;

        // Arming the timeout is validated rather than left to
        // CancellationTokenSource's own throw: it happens outside the try
        // below, so a host that misconfigured the timeout got a raw exception
        // out of a tool that promises never to throw at the LLM — on a
        // misconfiguration, which is exactly when a legible message is worth
        // most. Caught in review of #65.
        //
        // Two guards, for two different reasons. This one is not about the
        // throw at all, but about two settings the runtime silently ACCEPTS and
        // turns into nonsense: a negative delay between -1ms and 0 is treated
        // as no timeout, so a fat-fingered negative ceiling silently produces
        // an unbounded run — the opposite of what it asked for — while zero
        // fires the token immediately, so every single computation reports
        // "timed out after 0s". The bound is `<=` for that second case; it was
        // `<`, which let zero through even though this message already said
        // "must be positive" (caught in review).
        if (ComputationTimeout <= TimeSpan.Zero && ComputationTimeout != Timeout.InfiniteTimeSpan)
        {
            return ModelTextBuilder.Message($"Error: ComputationTimeout must be positive or Timeout.InfiniteTimeSpan, but is {ComputationTimeout}.");
        }

        // And this one is about the throw, on every bound the runtime enforces
        // rather than only the negative one the guard above was written for: a
        // delay past uint.MaxValue - 1 milliseconds (~49.71 days) is rejected
        // too, so `ComputationTimeout = TimeSpan.FromDays(60)` blew exactly the
        // ArgumentOutOfRangeException the negative case used to. Caught by
        // catching what the runtime actually rejects rather than mirroring its
        // limits in a constant here, which would go stale the moment they move.
        using var timeoutSource = new CancellationTokenSource();
        try
        {
            timeoutSource.CancelAfter(ComputationTimeout);
        }
        catch (ArgumentOutOfRangeException)
        {
            return ModelTextBuilder.Message($"Error: ComputationTimeout is out of the range the runtime accepts (at most about 49.7 days, or Timeout.InfiniteTimeSpan), but is {ComputationTimeout}.");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

        try
        {
            var bundle = await GetBundleAsync(cancellationToken).ConfigureAwait(false);
            var id = ConceptId.Parse(conceptId);
            if (NonConceptMessage(bundle, id.ToKey()) is { } nonConcept)
            {
                return nonConcept;
            }

            AttestationOutcome outcome;
            if (bundle.Get(id) is not { } concept || !concept.Document.StoredFrontmatter.IsAttestedComputation)
            {
                // Not found, or not a computation: the orchestrator's own refusal, as before.
                outcome = await _orchestrator.RunAsync(bundle, id, parameterValues, cancellationToken: linked.Token).ConfigureAwait(false);
            }
            else
            {
                BundleObjectVersion? fileVersion = null;
                var deferred = false;
                if (gated && GuardObserved(bundle, concept, out fileVersion, out deferred) is { } refused)
                {
                    return refused;
                }

                // Captured once, before any runtime is called (spec §5.4): the computation
                // (pinned to the file version the session observed, when gated) and the
                // attester at the version the image was loaded with. A refusal the image may
                // be behind on invalidates it, so that the next attempt starts from a fresh
                // survey (spec §5.1) -- whatever the handle's policy, and for a direct caller
                // of RunComputationAsync too.
                var captured = await AttestationOrchestrator.CaptureAsync(bundle, concept, fileVersion, cancellationToken).ConfigureAwait(false);
                if (captured.Capture is null)
                {
                    if (captured.ImageOutdated && !bundle.LoadedVersionInvalidated)
                    {
                        InvalidateBundle();
                    }

                    return FormatOutcome(captured.Failure!);
                }

                if (deferred)
                {
                    // The gate judged this run not capturable and left the refusal to Capture, which
                    // accepted it: the gate's predicate and Capture's preconditions have drifted
                    // apart, and nothing has been observed that covers what would run. A defect, not
                    // a runnable computation: fail closed.
                    return ModelTextBuilder.Message($"Error: '{concept.Id}' was not gated by this session's observations (a defect in the run gate); it is not run.");
                }

                outcome = await _orchestrator
                    .RunCapturedAsync(bundle, id, parameterValues, captured.Capture, cancellationToken: linked.Token)
                    .ConfigureAwait(false);
            }

            return FormatOutcome(outcome);
        }
        // Ours, not the caller's: the token fired because ComputationTimeout
        // elapsed while the caller's own token is still fine. Tell the model,
        // rather than throwing at a caller who never asked to stop.
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // The seconds under the invariant culture, as every number a tool prints.
            return new ModelTextBuilder()
                .Line($"displayable: no")
                .Line()
                .Line($"Reasons:")
                .Line($"- the computation timed out after {ComputationTimeout.TotalSeconds:0.###}s")
                .ToString();
        }
        // This method does not go through RunTool (it is async and owns its own
        // cancellation arms), so it carries RunTool's catch-all verbatim --
        // the fold included. See RunTool for why an exception message is not
        // library-authored text: `GetBundle()` is called inside this very try.
        catch (Exception ex) when (ex is OkfException or ArgumentException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return ModelTextBuilder.Message($"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Whether <see cref="AttestationOrchestrator.Capture"/> can be expected to accept this
    /// concept from the image's survey: a computation (inline code, or a file surveyed
    /// <see cref="ExecutableResourceState.Pinned"/> with its key and version) and a pinned
    /// attester. An exact copy of Capture's preconditions, which is why a run the gate
    /// judged otherwise is refused even if Capture then accepts it.
    /// </summary>
    private static bool IsCapturable(Bundle bundle, Concept concept)
    {
        var computation = bundle.UsesEvictableBodies
            ? concept.Document.ComputationFromFrontmatter() ?? new(ComputationSource.Inline, null, null)
            : concept.Document.Computation();
        var survey = bundle.ExecutableResources.TryGetValue(concept.Id, out var found) ? found : null;
        return survey is { Attester: { State: ExecutableResourceState.Pinned, Key: not null, Version: not null } }
            && computation.Source switch
            {
                ComputationSource.Inline => bundle.UsesEvictableBodies ? concept.Document.HadInlineComputation : !string.IsNullOrEmpty(computation.InlineCode),
                ComputationSource.File => !string.IsNullOrEmpty(computation.Path)
                    && survey.Computation is { State: ExecutableResourceState.Pinned, Key: not null, Version: not null },
                _ => false,
            };
    }

    /// <summary>
    /// The predicate <see cref="GuardObserved"/> asks whether the run is capturable; the real one by
    /// default. A seam for the tests of the defence that refuses a run the gate deferred and Capture
    /// accepted anyway.
    /// </summary>
    internal Func<Bundle, Concept, bool> GateCapturable { get; set; } = IsCapturable;

    /// <summary>
    /// The gate of <c>okf_run_computation</c> (spec §5.4, points 1 and 2): the refusal text, or
    /// <see langword="null"/> when the session observed <paramref name="concept"/> at the version
    /// this image holds — in full (<c>okf_read_concept</c>) <b>or</b> as code
    /// (<c>okf_get_computation</c>), either at that version being enough — and, for a file
    /// computation, that file too (<paramref name="fileVersion"/> is then the version the read
    /// is pinned to). The file is decided from the <b>image's survey</b>, never from live I/O:
    /// a guard that decides which code runs must not depend on a lookup that can fail
    /// transiently. A concept shown only at another version refreshes the image: a changed
    /// contract or runtime is run only after it is shown again.
    /// <para>When the survey says the run cannot be captured at all — a computation file or an
    /// attester that is not <see cref="ExecutableResourceState.Pinned"/>, no computation to run —
    /// the gate answers <see langword="null"/> and leaves the refusal to
    /// <see cref="AttestationOrchestrator.Capture"/>, whose text is the honest one: telling the
    /// model to "read it first with okf_get_computation" is no use where that tool can never
    /// record. Capture refuses every such state, so nothing runs: and if it accepts one (the
    /// predicate and Capture drifted apart), <paramref name="deferred"/> is <see langword="true"/>
    /// and the caller refuses the run all the same.</para>
    /// </summary>
    private string? GuardObserved(Bundle bundle, Concept concept, out BundleObjectVersion? fileVersion, out bool deferred)
    {
        fileVersion = null;
        deferred = false;
        var computation = bundle.UsesEvictableBodies
            ? concept.Document.ComputationFromFrontmatter() ?? new(ComputationSource.Inline, null, null)
            : concept.Document.Computation();
        if (!GateCapturable(bundle, concept)
            || !bundle.ExecutableResources.TryGetValue(concept.Id, out var survey))
        {
            // Capture refuses it, with the reason; if it does not, the caller refuses the run.
            deferred = true;
            return null;
        }

        var key = concept.Key ?? concept.Id.ToKey();
        var shownFull = _observations.TryGetFullConcept(key, out var full);
        var shownCode = _observations.TryGetCode(key, out var code);
        if (!shownFull && !shownCode)
        {
            return ModelTextBuilder.Message($"Error: '{concept.Id}' has not been shown to this session; read it first with okf_get_computation, then run it.");
        }

        if (!bundle.ObjectVersions.TryGetValue(key, out var current)
            || !((shownFull && full == current) || (shownCode && code == current)))
        {
            InvalidateBundle();
            return ModelTextBuilder.Message($"Error: '{concept.Id}' changed since it was shown to this session; read it again with okf_get_computation before running it.");
        }

        if (computation.Source == ComputationSource.File)
        {
            if (survey.Computation.Key is not { } fileKey)
            {
                deferred = true; // the predicate said Pinned and keyed: a drift, left to the caller's refusal
                return null;
            }

            if (!_observations.TryGetFile(fileKey, out var shownFile))
            {
                return ModelTextBuilder.Message($"Error: the computation file '{computation.Path}' of '{concept.Id}' has not been shown to this session; read it first with okf_get_computation, then run it.");
            }

            fileVersion = shownFile;
        }

        return null;
    }

    /// <summary>
    /// Processes one <c>log.md</c> for <see cref="ChangesSince"/>: on a
    /// strict-UTF-8 read failure, appends a skip note to <paramref name="notes"/>
    /// and returns <c>false</c>; otherwise parses the log, filters to valid-ISO
    /// days at or after <paramref name="date"/> (descending), and — if any
    /// matched — appends a <c>## {relative path}</c> section to <paramref name="changes"/>
    /// and returns <c>true</c>.
    /// </summary>
    private static async Task<bool> AppendLogFileChangesAsync(Bundle bundle, BundleKey logKey, string date, ModelTextBuilder notes, ModelTextBuilder changes, CancellationToken ct)
    {
        string text;
        try
        {
            // Through the provider, strict UTF-8, bounded (spec §6, §9): a missing, refused,
            // oversized or non-UTF-8 log is the skip note below, as the direct read's was. A
            // failure of the provider (BundleLoadException, #247) is not the log's: it is not
            // caught here and RunTool reports the whole tool call as an error.
            text = (await bundle.ReadResourceTextAsync(logKey, null, ct).ConfigureAwait(false)).Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            // The key is one the storage listed, not text this process wrote: a POSIX
            // filename may hold a line terminator, and every filesystem here accepts a
            // bidi control in a directory name, with no privilege needed. Folded like
            // every hole (ModelText.Fold). `SkipReason` is a fixed library word.
            notes.Line($"> Skipped {logKey} (could not be read: {SkipReason(ex)}).").Line();
            return false;
        }

        var matchingDays = ChangeLog.Parse(text).Days
            .Where(d => ChangeLog.IsIsoDate(d.Date) && string.CompareOrdinal(d.Date, date) >= 0)
            .OrderByDescending(d => d.Date, StringComparer.Ordinal)
            .ToList();

        if (matchingDays.Count == 0)
        {
            return false;
        }

        changes.Line($"## {logKey}");
        foreach (var day in matchingDays)
        {
            AppendLogDay(changes, day);
        }

        changes.Line();
        return true;
    }

    /// <summary>
    /// Appends one <c>### {date}</c> section and its bulleted entries (bold
    /// <c>Kind</c> when present) to <paramref name="text"/>.
    ///
    /// <para><see cref="ChangeLog.Parse"/> retains line breaks inside a multiline
    /// entry. U+2028, U+2029, U+0085 and U+000C also survive as ordinary characters
    /// in CommonMark and can split a line in downstream renderers.
    /// <see cref="ModelText.Fold"/> keeps the rendered entry on one line.</para>
    ///
    /// <para>And a <c>log.md</c> written by an older build, by another
    /// producer or by hand may carry ESC, backspace or a bidi control, which
    /// forge what a reader is shown: <see cref="ModelText.Fold"/> replaces a
    /// control with U+FFFD and removes a bidi control (#122; this used to name
    /// each as <c>&lt;U+XXXX&gt;</c>, a second rule the shared fold replaced).
    /// A tab, which the write accepts, is kept.</para>
    /// </summary>
    private static void AppendLogDay(ModelTextBuilder text, LogDay day)
    {
        text.Line($"### {day.Date}");
        foreach (var entry in day.Entries)
        {
            if (entry.Kind is not null)
            {
                text.Line($"- **{entry.Kind}**: {entry.Text}");
            }
            else
            {
                text.Line($"- {entry.Text}");
            }
        }
    }

    /// <summary>Brief, non-sensitive reason category for a log-file read failure, used by <see cref="ChangesSince"/>'s skip note.</summary>
    private static string SkipReason(Exception ex) => ex switch
    {
        DecoderFallbackException => "not valid UTF-8",
        UnauthorizedAccessException => "access denied",
        IOException => "I/O error",
        _ => "unreadable",
    };

    /// <summary>
    /// Renders the 20 shown search results as markdown, with the total match count. The 20 are
    /// picked from <paramref name="hits"/> by <see cref="ConceptSearch.TopDiversifiedBy"/>, not off
    /// the front of it: the best-scoring hit is first, the rest are spread across top-level id
    /// families, and the printed scores therefore do not descend monotonically.
    /// Each hit is annotated with a trailing <c>[deprecated]</c> marker when its lifecycle status is
    /// <see cref="ConceptStatus.Deprecated"/> and/or a <c>[stale]</c> marker when it is stale as of
    /// <paramref name="now"/>. Unknown statuses retain their raw scalar and unreadable deadlines
    /// carry the shared malformed marker (OKF v0.3 §5.4–§5.5).
    /// </summary>
    private static string FormatSearchResults(ModelTextBuilder text, Bundle bundle, string query, string? tag, IReadOnlyList<ConceptSearchHit> hits, DateTimeOffset now)
    {
        const int MaxResults = 20;

        // Diversified rather than a plain Take: on a bundle carrying a generated
        // `code/` subtree, the members otherwise fill all 20 slots before any
        // curated concept is reached — measured at 0 curated results in the top
        // 20 for broad queries (design §8.7).
        var shown = ConceptSearch.TopDiversifiedBy(hits, hit => hit.Match.Concept.Id.Segments[0], MaxResults);
        if (!text.IsEmpty)
        {
            text.Line();
        }

        // `query` and `tag` are the tool's own arguments and are folded anyway:
        // an external audit of PR #108 called okf_search with a query carrying
        // an LF and got a forged `## FORGED` heading out of this very line.
        // Provenance is not the boundary.
        text.Write($"# Search: \"{query}\"");
        if (tag is not null)
        {
            text.Write($" (tag: {tag})");
        }

        text.Line().Line();
        text.Line($"Showing {shown.Count} of {hits.Count} result(s).").Line();

        foreach (var hit in shown)
        {
            var (concept, score) = hit.Match;
            // `title` comes from frontmatter, where a `|` block scalar carries
            // line breaks perfectly legally, and one result is one "* " line.
            var title = DisplayTitle(concept, concept.Id.ToString());
            var lc = concept.Document.StoredFrontmatter.Lifecycle;
            text.Write($"* {concept.Id} — {title} ({score})");
            if (lc.Status == ConceptStatus.Deprecated)
            {
                text.Write($" [deprecated]");
                if (bundle.ReplacementOf(concept.Id).Replacement is { } replacement)
                {
                    text.Write($" (superseded by {replacement})");
                }
            }
            else if (lc.Status == ConceptStatus.Unknown)
            {
                text.Write($" [status ").Status(lc).Write($"]");
            }

            var freshness = lc.FreshnessAt(now);
            if (freshness == Freshness.Unreadable)
            {
                text.Write($" [{AuditVocabulary.Freshness(lc, false)}]");
            }
            else if (freshness == Freshness.Stale)
            {
                text.Write($" [stale]");
            }

            text.Line();

            // ConceptSearch.Excerpt returns one folded line (#122: it used to split on LF
            // only, so a CR, NEL or U+2028 inside a body line forged a line here), and the
            // hole folds it once more.
            var excerpt = bundle.UsesEvictableBodies ? hit.Excerpt : ConceptSearch.Excerpt(concept.Document.Body, query);
            if (excerpt is not null)
            {
                text.Line($"  {excerpt}");
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Renders an audit for an agent: the same shape as the CLI's report form,
    /// minus the bundle line (the tool is bound to one bundle) and bounded to
    /// 20 findings. Deliberately not shared with the CLI renderer, whose bytes
    /// are golden-locked and must not move when this string is tuned.
    /// </summary>
    /// <param name="report">The audit report to render.</param>
    /// <param name="staleOnly">
    /// Whether the selection IS the stale worklist (the tool's <c>stale</c>
    /// parameter). When true, the worklist heading reads <c>needs attention</c>
    /// -- otherwise, the selection was narrowed or widened by other filters, so
    /// the neutral <c>selected</c> heading is used instead: calling every
    /// selected concept a concept that "needs attention" would misstate a
    /// selection like <c>stale: false</c>, which can include perfectly fresh
    /// concepts.
    /// </param>
    private static string RenderAudit(AuditReport report, bool staleOnly)
    {
        const int MaxResults = 20;
        var text = new ModelTextBuilder();

        // Same summary bytes as the CLI renderer, via the shared AuditText --
        // the two renderers stay separate on purpose (the CLI's bytes are
        // golden-locked), but the vocabulary/summary text is not spelled
        // twice. Each line enters as a rendered AuditLine.
        foreach (var line in AuditText.AuditLine.Summary(report))
        {
            text.Rendered(line);
        }

        var heading = staleOnly ? "needs attention" : "selected";

        if (report.Findings.Count == 0)
        {
            text.Line().Line($"{heading}: none");
            return text.ToString();
        }

        text.Line().Line($"{heading} ({report.Findings.Count}):");
        foreach (var finding in report.Findings.Take(MaxResults))
        {
            text.Write($"  ").Rendered(AuditText.AuditLine.Finding(finding));
        }

        if (report.Findings.Count > MaxResults)
        {
            text.Line($"… and {report.Findings.Count - MaxResults} more (narrow with stale/trust/status/type)");
        }

        return text.ToString();
    }

    /// <summary>The number of CRLF pairs in <paramref name="text"/>, each shown as one line feed (<see cref="ModelTextBuilder.ShownStoredText"/>).</summary>
    private static int CountCrLf(string text)
    {
        var count = 0;
        for (var i = text.IndexOf("\r\n", StringComparison.Ordinal); i >= 0; i = text.IndexOf("\r\n", i + 2, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// Whether an object lies under <paramref name="prefix"/> at the provider now (spec §2: a
    /// prefix exists while an object lives under it; an empty directory does not, D2). A
    /// listing the provider refuses — a junction or an entry that cannot be inspected on the
    /// prefix's path, the confinement boundary — or that fails is "not found": nothing is
    /// read through it, which is what the old strict ancestor walk refused too.
    /// </summary>
    private static async Task<bool> PrefixExistsAsync(Bundle bundle, BundleKey prefix, CancellationToken ct)
    {
        // Strictly under the prefix: an object stored under the prefix's own key (a
        // provider may list it) is not a directory, and the old Directory.Exists said so.
        var under = prefix + "/";

        // The image first, with no I/O: any concept, index or log the load saw under the
        // prefix proves it. The read that follows still goes through the provider's guards
        // (a prefix that has become a link is refused there, never listed); only a prefix
        // the image knows nothing of costs a listing.
        if (bundle.Concepts.Any(c => c.Key?.ToString().StartsWith(under, StringComparison.Ordinal) == true)
            || bundle.IndexKeys.Any(k => k.ToString().StartsWith(under, StringComparison.Ordinal))
            || bundle.LogKeys.Any(k => k.ToString().StartsWith(under, StringComparison.Ordinal)))
        {
            return true;
        }

        try
        {
            await foreach (var listing in Bundle.EnumerateForBundle(bundle.Provider, prefix, bundle.Options.Limits, ct).WithCancellation(ct).ConfigureAwait(false))
            {
                if (listing.RawName.StartsWith(under, StringComparison.Ordinal) && !BundleNames.HasDotSegment(listing.RawName))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception e) when (e is BundleProviderException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds the fallback listing for a bundle level with no <c>index.md</c>:
    /// the subdirectories and concepts found directly under
    /// <paramref name="segments"/>, derived from <see cref="Bundle.Concepts"/>.
    /// </summary>
    private static string BuildLevelListing(Bundle bundle, IReadOnlyList<string> segments, string relPath)
    {
        var subdirectories = new SortedSet<string>(StringComparer.Ordinal);
        var concepts = new List<Concept>();
        foreach (var concept in bundle.Concepts)
        {
            var conceptSegments = concept.Id.Segments;
            if (conceptSegments.Count <= segments.Count || !conceptSegments.Take(segments.Count).SequenceEqual(segments))
            {
                continue;
            }

            if (conceptSegments.Count == segments.Count + 1)
            {
                concepts.Add(concept);
            }
            else
            {
                subdirectories.Add(conceptSegments[segments.Count]);
            }
        }

        var text = new ModelTextBuilder();

        // `relPath` is Browse's own `path` argument, trimmed. Reaching here
        // means the directory exists, and a POSIX directory name may hold a
        // line terminator -- so the H1 this method promises is folded like
        // every other hole.
        if (segments.Count == 0)
        {
            text.Line($"# (bundle root)");
        }
        else
        {
            text.Line($"# {relPath}");
        }

        text.Line();

        if (subdirectories.Count == 0 && concepts.Count == 0)
        {
            text.Line($"(empty)");
            return text.ToString();
        }

        if (subdirectories.Count > 0)
        {
            AppendSection(text, "Subdirectories", subdirectories);
            text.Line();
        }

        if (concepts.Count > 0)
        {
            var lines = concepts
                .OrderBy(c => c.Id)
                // The id is already printed beside it here, so the fallback is
                // the last segment rather than the whole id. AppendSection
                // folds its bullets too; going through DisplayTitle keeps the
                // derivation itself in one place.
                .Select(c => $"{c.Id} — {DisplayTitle(c, c.Id.Name)}");
            AppendSection(text, "Concepts", lines);
        }

        return text.ToString();
    }

    /// <summary>Bundle-wide stats: concept, link, and broken-link counts, plus the broken links themselves.</summary>
    private static string BuildBundleGraphSummary(Bundle bundle)
    {
        var totalLinks = bundle.Concepts.Sum(c => bundle.LinksFrom(c.Id).Count);
        var broken = bundle.BrokenLinks();

        var text = new ModelTextBuilder();
        text.Line($"# Bundle graph").Line();
        text.Line($"- {bundle.Count} concepts");
        text.Line($"- {totalLinks} links");
        text.Line($"- {broken.Count} broken links");

        if (broken.Count > 0)
        {
            text.Line();
            AppendSection(text, "Broken links", broken.Select(b => $"{b.Source} -> {b.RawTarget}"));
        }

        return text.ToString();
    }

    /// <summary>A single concept's outgoing links, backlinks, and broken outgoing links.</summary>
    private static string BuildConceptGraphDetail(Bundle bundle, ConceptId id)
    {
        var outgoing = bundle.LinksFrom(id);
        var backlinks = bundle.Backlinks(id);
        var brokenOutgoing = outgoing.Where(l => l.IsBroken).ToList();

        var text = new ModelTextBuilder();
        text.Line($"# Graph: {id}").Line();
        AppendSection(text, "Outgoing links", FormatOutgoingLinks(outgoing));
        text.Line();
        AppendSection(text, "Backlinks", FormatBacklinks(backlinks));
        text.Line();
        AppendSection(text, "Broken links", brokenOutgoing.Select(l => $"{id} -> {l.Raw}"));

        return text.ToString();
    }

    private static IEnumerable<string> FormatOutgoingLinks(IEnumerable<ResolvedLink> links) =>
        links.Select(link => (link.Target?.ToString() ?? link.Key?.ToString() ?? link.Raw) + (link.TargetKind switch
        {
            LinkTargetKind.Concept => string.Empty,
            LinkTargetKind.NonConceptFile => " (not a concept)",
            LinkTargetKind.Asset => " (asset)",
            LinkTargetKind.Directory => " (directory)",
            _ => link.IsBroken ? " (broken)" : " (missing)",
        }));

    private static IEnumerable<string> FormatBacklinks(IEnumerable<ConceptId> backlinks) =>
        backlinks.Select(source => source.ToString());

    /// <summary>
    /// A concept's display title — its frontmatter <c>title</c>, or
    /// <paramref name="fallback"/> (always derived from the already-validated
    /// <see cref="ConceptId"/>) when it has none — folded by
    /// <see cref="ModelText.Fold"/> (it is printed into a hole as well, which
    /// folds it again to no effect).
    ///
    /// <para><b>One call site for the one frontmatter field three different
    /// renderers print into a line of their own structure</b>: this method's
    /// <c>okf_read_concept</c> H1, <see cref="FormatSearchResults"/>'s
    /// <c>* </c> lines and <see cref="BuildLevelListing"/>'s concept list. Two
    /// of the three folded it and the H1 did not, and a <c>title: |</c> block
    /// scalar there printed a complete, forged <c>## Backlinks</c> section —
    /// with a bullet — ABOVE the real one, in the same result. Three copies of
    /// one derivation is what let that happen, so there is now one.</para>
    /// </summary>
    /// <param name="concept">The concept whose title is being rendered.</param>
    /// <param name="fallback">What to print when the concept declares no <c>title</c>.</param>
    private static string DisplayTitle(Concept concept, string fallback) =>
        ModelText.Fold(concept.Document.StoredFrontmatter.Title ?? fallback);

    /// <summary>
    /// Appends a markdown <c>## </c>-heading section, one bullet per line, or
    /// <see cref="NoneLine"/> if empty. Every bullet is a hole, so folded: the
    /// bullets carry bundle text (a concept title, a raw link target) and
    /// orchestrator <c>Reasons</c> (which embed an attester's verdict detail),
    /// and "one bullet per line" is a promise this method makes.
    /// </summary>
    private static void AppendSection(ModelTextBuilder text, string heading, IEnumerable<string> lines)
    {
        text.Line($"## {heading}");
        var any = false;
        foreach (var line in lines)
        {
            any = true;
            text.Line($"- {line}");
        }

        if (!any)
        {
            text.Line($"{NoneLine}");
        }
    }

    /// <summary>
    /// Appends the concept's frontmatter as one fenced <c>yaml</c> block
    /// (<see cref="BlockKind.Frontmatter"/>) written by <see cref="YamlEmitter"/>,
    /// so that parsing what is shown gives back the stored mapping -- nested
    /// maps and lists of maps included (#256). A read-modify-write through
    /// <c>okf_write_concept</c>, the flow the observation gate requires, then
    /// keeps the §5.2 <c>generated</c> and <c>verified</c> structures instead of
    /// storing their flattened text as strings. The block is fenced like the
    /// body (<see cref="ModelTextBuilder.Fence"/>), so a line break inside a
    /// value -- the emitter writes it as a <c>\n</c> escape in a quoted scalar
    /// anyway -- cannot pass for another entry or for the tool's own text.
    /// It is written by <see cref="YamlEmitter.EmitEscapingInvisible"/>, the
    /// same emitter with one reader-facing option: a key or value holding an
    /// invisible, bidi, line-separator or control character is quoted with
    /// that character as a <c>\uXXXX</c> escape, and a tag character
    /// U+E0000–U+E007F as a <c>\UXXXXXXXX</c> escape (ruling R32), so none is
    /// shown raw. The round trip stays exact. What is written to disk does not
    /// take the option. A mapping the emitter refuses is reported on one line
    /// instead: past its nesting or sharing bounds (only a mapping built in code
    /// can be), holding a tag only a <c>%TAG</c> directive could write, or whose
    /// text would pass <see cref="YamlEmitter.MaxDisplayChars"/> (a mapping read
    /// from a file can be either: a value nested deep is written with twice its
    /// depth in indentation per scalar, ruling R31). Returns whether the block was
    /// shown (an empty frontmatter has nothing to show and counts as shown): a
    /// rendering without it is partial, and records no observation (ruling R35).
    /// Internal as a test seam for that line.
    /// </summary>
    internal static bool AppendFrontmatterBlock(ModelTextBuilder text, Frontmatter frontmatter)
    {
        var map = frontmatter.AsMapping();
        if (map.IsEmpty)
        {
            return true;
        }

        string yaml;
        try
        {
            yaml = YamlEmitter.EmitEscapingInvisible(map);
        }
        catch (YamlEmitException ex)
        {
            text.Line($"(frontmatter not shown: {ex.Message})").Line();
            return false;
        }

        text.Block(BlockKind.Frontmatter, yaml).Line();
        return true;
    }

    /// <summary>
    /// Appends a compact <c>## Contract</c> markdown block for a §10.2
    /// <see cref="AttestedComputationContract"/>: <c>runtime</c>, the
    /// <c>parameters</c> list (name, type, required), the <c>computation</c>
    /// field (a file path, or <c>(inline)</c> when the sanctioned computation
    /// is an inline fence), and the <c>executor</c>/<c>attester</c> resources.
    /// Shared by <see cref="GetComputation"/>'s full rendering and
    /// <see cref="ReadConcept"/>'s compact enrichment, so the two summaries
    /// can never drift apart.
    ///
    /// <para><b>Every value here comes out of frontmatter, and every one of
    /// them is a hole, so folded.</b> Each is a §10.2 field a bundle author
    /// writes, and YAML lets any of them be a <c>|</c> block scalar: a newline
    /// in <c>runtime</c> or <c>attester.resource</c> forged a second <c>- </c>
    /// line in a block whose whole job is to tell a model what will be run and
    /// what will vouch for it. The literals around them (<see cref="NoneLine"/>,
    /// <c>(inline)</c>, <c>(unnamed)</c>, <c>[required]</c>) are this library's
    /// own.</para>
    /// </summary>
    private static void AppendContractSummary(ModelTextBuilder text, AttestedComputationContract contract)
    {
        text.Line($"## Contract");
        text.Line($"- runtime: {contract.Runtime ?? NoneLine}");

        if (contract.Parameters.Count == 0)
        {
            text.Line($"- parameters: {NoneLine}");
        }
        else
        {
            text.Line($"- parameters:");
            foreach (var parameter in contract.Parameters)
            {
                text.Write($"  - {(parameter.Name.Length == 0 ? "(unnamed)" : parameter.Name)}");
                if (parameter.Type is not null)
                {
                    text.Write($" ({parameter.Type})");
                }

                if (parameter.Required)
                {
                    text.Write($" [required]");
                }

                text.Line();
            }
        }

        // v0.3 §11.2, lot 4 design §6: explain the execution gate even for a partial list.
        if (contract.HasIgnoredParameters)
        {
            text.Line($"- ignored parameter entries: execution refused; repair their name and type before running");
        }

        text.Line($"- computation: {(string.IsNullOrEmpty(contract.ComputationPath) ? "(inline)" : contract.ComputationPath)}");

        if (contract.Executor is { } executor)
        {
            // The joined list is one hole: a newline inside ONE receipt field name
            // breaks the line just as a newline between two would.
            text.Line($"- executor: {executor.Resource ?? NoneLine} (receipt: {(executor.Receipt.Count == 0 ? NoneLine : string.Join(", ", executor.Receipt))})");
        }
        else
        {
            text.Line($"- executor: {NoneLine}");
        }

        text.Line($"- attester: {contract.Attester?.Resource ?? NoneLine}");
    }

    /// <summary>
    /// Renders an <see cref="AttestationOutcome"/> (§10.5's gated result) as
    /// agent-friendly markdown for <see cref="RunComputationAsync"/>: whether it is
    /// <c>displayable</c>, the attester's verdict, staleness, whether the
    /// receipt shape matched the contract's declared fields, the receipt's own
    /// fields, and every reason (if any) that kept the run from being
    /// displayable, plus a captured binder/executor/attester exception's
    /// message, if any.
    ///
    /// <para><b>Every value here that this library did not author is a hole,
    /// so folded.</b> §10.5 step 6 makes the <c>displayable</c> and
    /// <c>verdict</c> lines the gate the model reads, and the attester's
    /// verdict detail, the orchestrator's reason lines and the receipt's own
    /// keys and values are all authored outside it — by a bundle's attester
    /// script, by a container, by a warehouse, by a host executor. A single
    /// line break in any of them printed a second, forged
    /// <c>- displayable: yes</c> right under the real <c>- displayable: no</c>.</para>
    /// </summary>
    private static string FormatOutcome(AttestationOutcome outcome)
    {
        var text = new ModelTextBuilder();
        text.Line($"# Attestation outcome").Line();
        text.Line($"- displayable: {(outcome.Displayable ? "yes" : "no")}");

        if (outcome.Verdict is { } verdict)
        {
            text.Write($"- verdict: {(verdict.Passed ? "passed" : "failed")}");
            if (!string.IsNullOrEmpty(verdict.Detail))
            {
                // The attester authored this, and an attester is a script a
                // bundle names: a newline here forged a second "- displayable:
                // yes" line one line below the real "- displayable: no".
                text.Write($" ({verdict.Detail})");
            }

            text.Line();
        }
        else
        {
            text.Line($"- verdict: {NoneLine}");
        }

        text.Line($"- stale: {StaleLabel(outcome.Stale)}");
        text.Line($"- receipt shape ok: {(outcome.ReceiptShapeOk ? "yes" : "no")}");

        if (outcome.Receipt is { } receipt && receipt.Fields.Count > 0)
        {
            text.Line($"- receipt:");
            foreach (var (key, value) in receipt.Fields)
            {
                // Both the field NAME and its value come from whatever the
                // executor returned -- a JSON object key can hold a newline as
                // readily as a string value can.
                text.Line($"  - {key}: {FormatReceiptValue(value)}");
            }
        }
        else
        {
            text.Line($"- receipt: {NoneLine}");
        }

        if (outcome.Reasons.Count > 0)
        {
            text.Line();
            AppendSection(text, "Reasons", outcome.Reasons);
        }

        if (outcome.Error is not null)
        {
            // The TYPE, never the message, for a foreign exception: it comes from
            // a host-plugged runtime -- code this library does not control -- and
            // its message can name a connection string, a query, or the row it
            // choked on. An AttestationDiagnosticException's message, by
            // contrast, was authored by an OKF4net component (see that type's
            // remarks) and is safe to render here, same as the orchestrator
            // already renders it into Reasons. The exception object stays on
            // outcome.Error for the host either way.
            //
            // Folded, matching the orchestrator's own RunStageAsync: a
            // diagnostic message CAN carry an embedded newline -- e.g. a
            // ContainerExecutionException whose message interpolates a
            // downstream JsonException.Message built from bundle-influenced
            // stdout (Internal/ReceiptParsing.cs).
            text.Line();
            if (outcome.Error is AttestationDiagnosticException diagnostic)
            {
                text.Line($"Error: {diagnostic.GetType().Name}: {diagnostic.Message}");
            }
            else
            {
                text.Line($"Error: {outcome.Error.GetType().Name}");
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Renders a receipt value the way JSON renders it, not the way
    /// <see cref="object.ToString()"/> does: a string prints as itself, a
    /// boolean prints lowercase (<c>true</c>/<c>false</c>, not the CLR
    /// <c>True</c>/<c>False</c>), a number prints under the invariant
    /// culture (never the current thread's -- a French decimal comma handed
    /// to a model reading a receipt is a value that gets re-parsed wrong),
    /// and a list or map (what <c>ReceiptParsing</c>/<c>JsonValues.Normalize</c>
    /// produce for a JSON array/object) prints as compact JSON, because
    /// <c>List&lt;object&gt;</c>'s type name tells the model nothing about
    /// the rows the computation returned. This deliberately changes how a
    /// bool- or double-valued field printed before this method existed.
    ///
    /// <para>Not folded here: it is printed into a hole, which folds every arm
    /// — the string arm, and the <see cref="IFormattable"/> arm too, whose text
    /// a host executor's own type decides (#122, defect 6).</para>
    /// </summary>
    private static string FormatReceiptValue(object? value) => value switch
    {
        null => NoneLine,
        string s => s,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => JsonSerializer.Serialize(value),
    };

    private static string StaleLabel(StaleState stale) => stale switch
    {
        StaleState.Fresh => "fresh",
        StaleState.Stale => "stale",
        _ => "unknown",
    };

    /// <summary>
    /// Runs a tool method body, converting any exception that a well-formed
    /// but unlucky input could still trigger — a bundle whose first load
    /// fails (<see cref="OkfException"/>, e.g. <see cref="BundleLoadException"/>
    /// for I/O failures, a missing root, or non-UTF-8 content), a rejected
    /// argument surfaced late by a BCL API (<see cref="ArgumentException"/>),
    /// a filesystem read failure (<see cref="IOException"/>,
    /// <see cref="UnauthorizedAccessException"/>), or a strict-UTF-8 decode
    /// failure reading an existing reserved file directly
    /// (<see cref="DecoderFallbackException"/>, e.g. <see cref="AppendLog"/>
    /// reading a non-UTF-8 <c>log.md</c>) — into a plain-text message. This
    /// is the single enforcement point for the "tools never throw toward the
    /// LLM" rule: callers still perform their own null/whitespace and
    /// null-character guards up front (for a precise, tool-specific message),
    /// but this catch-all is what makes every public tool method structurally
    /// unable to throw for any string input, now and for tools added later.
    ///
    /// <para><b>The message is folded</b> (<see cref="ModelText.Fold"/>, through the message builder), like every
    /// other value a renderer here puts on a line of its own. An exception
    /// message is not library-authored boilerplate: it routinely embeds a PATH
    /// (<c>BundleLoadException</c>'s "bundle root is not a directory: {root}"
    /// interpolates the root verbatim), an id, or a nested message built from
    /// bundle content. A bundle directory whose name carries U+2028 — legal on
    /// NTFS and POSIX alike, no privilege needed — turned this one-line
    /// <c>Error:</c> report into two (executed). This is the last catch-all in
    /// this file that still rendered an outside string raw.</para>
    /// </summary>
    private static async Task<string> RunToolAsync(Func<Task<string>> body)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OkfException or ArgumentException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return ModelTextBuilder.Message($"Error: {ex.Message}");
        }
    }

    /// <summary>
    /// The shared "not found" line for <see cref="ReadConcept"/>,
    /// <see cref="Graph"/>, <see cref="GetComputation"/> and
    /// <see cref="RunComputationAsync"/>.
    ///
    /// <para><paramref name="conceptId"/> is folded. It is the caller's own
    /// argument, and <see cref="GuardConceptId"/> rejects only a NUL — every
    /// other terminator reaches here, on the one path an arbitrary string is
    /// guaranteed to take (an id that does not parse is "not found"). See
    /// <see cref="ModelText.Fold"/>.</para>
    /// </summary>
    /// <param name="conceptId">The id the caller asked for, as given.</param>
    private static string ConceptNotFoundMessage(string conceptId) =>
        ModelTextBuilder.Message($"Concept '{conceptId}' not found. Use okf_browse to list available concepts.");

    /// <summary>
    /// The common conceptId guard shared by <see cref="ReadConcept"/>,
    /// <see cref="GetComputation"/> and <see cref="RunComputationAsync"/>: blank
    /// (or <c>null</c>) is "not found", an embedded null character is
    /// rejected outright. Returns the error message to return verbatim, or
    /// <c>null</c> if <paramref name="conceptId"/> is fit to parse.
    /// </summary>
    private static string? GuardConceptId(string? conceptId)
    {
        if (string.IsNullOrWhiteSpace(conceptId))
        {
            return ConceptNotFoundMessage(conceptId ?? string.Empty);
        }

        if (conceptId.Contains('\0'))
        {
            return "Error: invalid concept id — it must not contain a null character.";
        }

        return null;
    }

}
