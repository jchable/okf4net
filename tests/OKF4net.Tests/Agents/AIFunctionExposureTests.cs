// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // the obsolete synchronous tool methods are the subject (#152): kept one version, bridged over a provider that completes synchronously
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Attestation;
using OKF4net.Tests.Attestation;

namespace OKF4net.Tests.Agents;

/// <summary>
/// Tests <see cref="OkfBundleTools.GetTools"/>: the twelve tool methods
/// exposed as Agent Framework <see cref="AIFunction"/>s (via
/// <see cref="AITool"/>) when no attestation orchestrator is wired (so
/// <c>okf_run_computation</c> is omitted; see
/// <see cref="OkfComputationToolsTests"/> for the wired case), with no LLM
/// involved — everything is verified at the <see cref="AIFunction"/> level,
/// including a real end-to-end invocation that proves argument binding from
/// a plain dictionary works.
/// </summary>
public class AIFunctionExposureTests
{
    private static readonly string BundlePath = Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "appendix_a");

    private static readonly string[] ExpectedNamesInOrder =
    [
        "okf_read_concept",
        "okf_browse",
        "okf_graph",
        "okf_search",
        "okf_audit",
        "okf_write_concept",
        "okf_verify",
        "okf_append_log",
        "okf_regenerate_indexes",
        "okf_validate_bundle",
        "okf_changes_since",
        "okf_get_computation",
    ];

    [Fact]
    public void GetTools_returns_exactly_twelve_tools()
    {
        var tools = new OkfBundleTools(BundlePath);
        Assert.Equal(12, tools.GetTools().Count);
    }

    [Fact]
    public void GetTools_names_are_the_twelve_snake_case_names_in_stable_order()
    {
        var tools = new OkfBundleTools(BundlePath);
        var names = tools.GetTools().Cast<AIFunction>().Select(f => f.Name).ToList();
        Assert.Equal(ExpectedNamesInOrder, names);
    }

    [Fact]
    public void GetTools_every_function_has_a_non_empty_description()
    {
        var tools = new OkfBundleTools(BundlePath);
        foreach (var tool in tools.GetTools())
        {
            var function = Assert.IsAssignableFrom<AIFunction>(tool);
            Assert.False(string.IsNullOrWhiteSpace(function.Description), $"{function.Name} should have a non-empty Description.");
        }
    }

    [Fact]
    public void GetTools_descriptions_come_from_the_underlying_method_DescriptionAttribute()
    {
        var tools = new OkfBundleTools(BundlePath);
        foreach (var tool in tools.GetTools())
        {
            var function = Assert.IsAssignableFrom<AIFunction>(tool);
            var method = function.UnderlyingMethod
                ?? throw new InvalidOperationException($"{function.Name} has no UnderlyingMethod to compare against.");
            var attribute = method.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false)
                .Cast<DescriptionAttribute>()
                .SingleOrDefault()
                ?? throw new InvalidOperationException($"{method.Name} has no [Description] attribute.");

            Assert.Equal(attribute.Description, function.Description);
        }
    }

    [Fact]
    public void okf_read_concept_schema_requires_conceptId()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_read_concept");
        var required = RequiredProperties(function);
        Assert.Contains("conceptId", required);
    }

    /// <summary>
    /// Every parameter of <c>okf_audit</c> is optional, and <c>stale</c>
    /// defaults to true -- calling it with no arguments must therefore mean
    /// "the stale worklist", which is the whole point of the tool's default.
    /// A schema that marked any parameter required, or dropped the default,
    /// would change what a bare call means without any C# signature changing.
    /// </summary>
    [Fact]
    public void okf_audit_schema_is_all_optional_and_leaves_stale_unset()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_audit");
        var properties = function.JsonSchema.GetProperty("properties");

        foreach (var name in new[] { "stale", "trust", "status", "type" })
        {
            Assert.True(properties.TryGetProperty(name, out _), $"schema should declare a '{name}' property.");
        }

        Assert.Empty(RequiredProperties(function));

        // `stale` is nullable and defaults to null, not to true: unset means
        // "follow the CLI's rule" — the stale worklist when nothing else is
        // filtered, no staleness constraint once another filter is given. A
        // schema that pinned it to `true` would resurrect the trap where
        // asking for unverified concepts silently also demanded staleness.
        var stale = properties.GetProperty("stale");
        Assert.Equal(
            ["boolean", "null"],
            stale.GetProperty("type").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(JsonValueKind.Null, stale.GetProperty("default").ValueKind);
    }

    [Fact]
    public void okf_search_schema_has_optional_tag()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_search");
        var schema = function.JsonSchema;
        var properties = schema.GetProperty("properties");
        Assert.True(properties.TryGetProperty("tag", out _), "schema should declare a 'tag' property.");

        var required = RequiredProperties(function);
        Assert.Contains("query", required);
        Assert.DoesNotContain("tag", required);
    }

    [Fact]
    public void okf_write_concept_schema_requires_all_three_params()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_write_concept");
        var required = RequiredProperties(function);
        Assert.Contains("conceptId", required);
        Assert.Contains("frontmatterYaml", required);
        Assert.Contains("body", required);
        Assert.Equal(3, required.Count);
    }

    [Fact]
    public void okf_browse_schema_has_optional_path()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_browse");
        var schema = function.JsonSchema;
        var properties = schema.GetProperty("properties");
        Assert.True(properties.TryGetProperty("path", out _), "schema should declare a 'path' property.");

        var required = RequiredProperties(function);
        Assert.DoesNotContain("path", required);
    }

    [Fact]
    public void okf_graph_schema_has_optional_conceptId()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_graph");
        var schema = function.JsonSchema;
        var properties = schema.GetProperty("properties");
        Assert.True(properties.TryGetProperty("conceptId", out _), "schema should declare a 'conceptId' property.");

        var required = RequiredProperties(function);
        Assert.DoesNotContain("conceptId", required);
    }

    [Fact]
    public void okf_append_log_schema_requires_kind_and_text()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_append_log");
        var required = RequiredProperties(function);
        Assert.Contains("kind", required);
        Assert.Contains("text", required);
        Assert.Equal(2, required.Count);
    }

    [Fact]
    public void okf_regenerate_indexes_schema_has_no_params()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_regenerate_indexes");
        var schema = function.JsonSchema;
        var properties = schema.GetProperty("properties");
        Assert.Empty(properties.EnumerateObject());

        var required = RequiredProperties(function);
        Assert.Empty(required);
    }

    [Fact]
    public void okf_validate_bundle_schema_has_no_params()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_validate_bundle");
        var schema = function.JsonSchema;
        var properties = schema.GetProperty("properties");
        Assert.Empty(properties.EnumerateObject());

        var required = RequiredProperties(function);
        Assert.Empty(required);
    }

    [Fact]
    public void okf_changes_since_schema_requires_sinceDate()
    {
        var function = GetFunction(new OkfBundleTools(BundlePath), "okf_changes_since");
        var required = RequiredProperties(function);
        Assert.Contains("sinceDate", required);
        Assert.Single(required);
    }

    [Fact]
    public async Task okf_read_concept_invocation_matches_direct_call()
    {
        var tools = new OkfBundleTools(BundlePath);
        var function = GetFunction(tools, "okf_read_concept");

        var direct = tools.ReadConcept("tables/orders");

        var arguments = new AIFunctionArguments(new Dictionary<string, object?> { ["conceptId"] = "tables/orders" }!);
        var result = await function.InvokeAsync(arguments);

        Assert.Equal(direct, result?.ToString());
    }

    [Fact]
    public async Task okf_validate_bundle_invocation_with_no_args_succeeds()
    {
        var tools = new OkfBundleTools(BundlePath);
        var function = GetFunction(tools, "okf_validate_bundle");

        var direct = tools.ValidateBundle();

        var result = await function.InvokeAsync(new AIFunctionArguments());

        Assert.Equal(direct, result?.ToString());
    }

    /// <summary>
    /// Binding probe for <c>okf_run_computation</c>'s
    /// <c>IReadOnlyDictionary&lt;string, object?&gt;</c> parameter: no other
    /// tool takes a non-scalar parameter, so this is the first proof that
    /// <see cref="AIFunctionFactory.Create(System.Delegate, string)"/> can
    /// bind it from a JSON object at all -- and, more importantly, that the
    /// *keys and values* survive the trip: the contract declares one required
    /// parameter (<c>threshold</c>), so the orchestrator's own
    /// required-parameter gate
    /// only passes if the bound dictionary actually carries that key; each
    /// value's fidelity is checked directly below rather than assumed.
    /// Arguments are parsed generically from a JSON string via
    /// <see cref="JsonDocument"/> (a <see cref="JsonElement"/> value for
    /// <c>parameterValues</c>) rather than hand-built as the exact CLR
    /// dictionary type, mirroring how a real MCP/agent host would hand the
    /// call over. Confirms the dictionary parameter binds successfully with
    /// keys and values intact: the fallback string-JSON-parameter design
    /// discussed in the task brief was not needed.
    /// </summary>
    [Fact]
    public async Task okf_run_computation_binds_parameterValues_dictionary_from_a_json_object()
    {
        using var tmp = new TempDir();
        tmp.Write(
            "c/rev.md",
            "---\ntype: Attested Computation\nruntime: bigquery\nparameters:\n  - name: threshold\n    type: integer\n    required: true\n" +
            "  - name: label\n    type: string\nexecutor: { resource: r.md, receipt: [job_id] }\nattester: { resource: att.py }\n---\n# Computation\n\n```\nX\n```\n");
        tmp.Write("att.py", "def attest(**_):\n    return {}\n");

        IReadOnlyDictionary<string, object?>? captured = null;
        var runtime = FakeRuntime.Passing(receipt: new Receipt(new Dictionary<string, object?> { ["job_id"] = "j1" }));
        runtime.BindFunc = (contract, computation, values, _) =>
        {
            captured = values;
            return ValueTask.FromResult(new BoundComputation(contract.Runtime ?? "bigquery", computation.InlineCode, null, values));
        };

        var reg = new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime> { ["bigquery"] = runtime });
        var tools = new OkfBundleTools(tmp.Path, new AttestationOrchestrator(reg));
        tools.GetComputationTool("c/rev").Sync(); // shown first (spec §5.4): okf_run_computation runs only what the session was shown
        var function = GetFunction(tools, "okf_run_computation");

        var argsJson = """{"conceptId": "c/rev", "parameterValues": {"threshold": 42, "label": "q3", "extra": true}}""";
        using var argsDoc = JsonDocument.Parse(argsJson);
        var arguments = new AIFunctionArguments(
            new Dictionary<string, object?>
            {
                ["conceptId"] = argsDoc.RootElement.GetProperty("conceptId").GetString(),
                ["parameterValues"] = argsDoc.RootElement.GetProperty("parameterValues").Clone(),
            });

        var result = await function.InvokeAsync(arguments);
        var text = result?.ToString()?.ToLowerInvariant() ?? string.Empty;

        // If the dictionary had bound as empty (or with mangled keys), the
        // orchestrator's required-parameter gate would reject the run and
        // this would read "displayable: no" instead.
        Assert.Contains("displayable: yes", text);
        Assert.NotNull(captured);
        Assert.True(captured!.ContainsKey("threshold"), "the bound parameter values should carry the 'threshold' key supplied via JSON.");

        // Values reach the binder as native CLR values (ParameterValues
        // normalizes the JsonElements AIFunctionFactory binds), so a binder
        // that type-checks against the declared `parameters` sees an integer
        // where the caller sent one.
        Assert.Equal(42L, captured!["threshold"]);
        Assert.Equal("q3", captured!["label"]);
        Assert.False(captured.ContainsKey("extra"));
    }

    /// <summary>
    /// `GetTools()` handed back the three mutation tools as bare AIFunctions,
    /// and the README quick start passed that list straight to `AsAIAgent`, so
    /// the documented happy path gave the model unconfirmed write access to the
    /// corpus. Bundle content is untrusted — an injection carried in a concept
    /// body could reach a persistent write with nothing in between.
    ///
    /// `ReadOnly` drops the write tools outright, for a host that must never
    /// mutate a shared or pinned bundle.
    /// </summary>
    [Fact]
    public void ReadOnly_mode_exposes_no_write_tool()
    {
        var names = new OkfBundleTools(BundlePath).GetTools(OkfToolMode.ReadOnly).Select(t => t.Name).ToList();

        Assert.NotEmpty(names);
        foreach (var write in OkfBundleTools.WriteToolNames)
        {
            Assert.DoesNotContain(write, names);
        }

        // The read tools are all still there -- this filters, it does not gut.
        Assert.Contains("okf_read_concept", names);
        Assert.Contains("okf_search", names);
    }

    /// <summary>
    /// `RequireApprovalForWrites` keeps every tool but wraps the mutating ones
    /// so the Agent Framework must obtain the host's approval before invoking
    /// them. Read tools stay unwrapped: gating them would train a user to
    /// click through prompts, which is how a real approval gets waved past.
    /// </summary>
    [Fact]
    public void Approval_mode_wraps_exactly_the_write_tools()
    {
        var tools = new OkfBundleTools(BundlePath).GetTools(OkfToolMode.RequireApprovalForWrites);

        foreach (var tool in tools.Cast<AIFunction>())
        {
            var gated = tool is ApprovalRequiredAIFunction;
            var shouldBeGated = OkfBundleTools.WriteToolNames.Contains(tool.Name);
            Assert.True(
                gated == shouldBeGated,
                $"{tool.Name}: gated={gated}, expected={shouldBeGated}");
        }

        // Wrapping must not lose the name the model calls, nor the tool itself.
        Assert.Equal(
            new OkfBundleTools(BundlePath).GetTools().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal),
            tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>
    /// The parameterless overload keeps its historical meaning — every tool,
    /// nothing gated. Changing that default would silently break every host
    /// already calling it, so the fix is opt-in and this pins it.
    /// </summary>
    [Fact]
    public void The_default_overload_stays_ungated()
    {
        var tools = new OkfBundleTools(BundlePath).GetTools();

        Assert.Contains("okf_write_concept", tools.Select(t => t.Name));
        Assert.DoesNotContain(tools.Cast<AIFunction>(), t => t is ApprovalRequiredAIFunction);
    }


    /// <summary>
    /// A characterization test for an upstream behaviour this design leans on:
    /// <c>AIFunctionFactory</c> binds a <c>CancellationToken</c> parameter from
    /// the invocation and leaves it OUT of the generated JSON schema.
    ///
    /// <c>okf_run_computation</c> became async and took a token precisely
    /// because it hands control to host-plugged code that may run unbounded. If
    /// a future Microsoft.Agents.AI ever surfaced that parameter instead, the
    /// model would be shown a knob it must not touch and could be coaxed into
    /// filling it. Normally the framework's own mechanics are its maintainers'
    /// tests to write; this one is pinned because our signature choice depends
    /// on it and the failure would be silent.
    /// </summary>
    [Fact]
    public void okf_run_computation_does_not_expose_its_cancellation_token_to_the_model()
    {
        using var tmp = new TempDir();
        tmp.Write("c/rev.md", "---\ntype: Attested Computation\nruntime: fake\nattester: { resource: att.py }\n---\n# Computation\n\n```\nX\n```\n");
        tmp.Write("att.py", "def attest(**_):\n    return {}\n");
        var reg = new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime> { ["fake"] = new FakeRuntime() });
        var tools = new OkfBundleTools(tmp.Path, new AttestationOrchestrator(reg));

        var properties = GetFunction(tools, "okf_run_computation").JsonSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("conceptId", out _), "schema should declare 'conceptId'.");
        Assert.True(properties.TryGetProperty("parameterValues", out _), "schema should declare 'parameterValues'.");
        Assert.False(properties.TryGetProperty("cancellationToken", out _), "the cancellation token must stay invisible to the model.");
    }

    /// <summary>Records what the fake runtime's binder and executor were handed, and how often.</summary>
    private sealed class RunCapture
    {
        public IReadOnlyDictionary<string, object?>? Bound { get; set; }

        public int StageCalls { get; set; }
    }

    private static OkfBundleTools WiredTools(TempDir tmp, RunCapture capture)
    {
        tmp.Write(
            "c/rev.md",
            "---\ntype: Attested Computation\nruntime: bigquery\nparameters:\n  - name: n\n    type: integer\n    required: true\n" +
            "  - name: m\n    type: integer\nexecutor: { resource: r.md, receipt: [job_id] }\nattester: { resource: att.py }\n---\n# Computation\n\n```\nX\n```\n");
        tmp.Write("att.py", "def attest(**_):\n    return {}\n");
        var runtime = FakeRuntime.Passing(receipt: new Receipt(new Dictionary<string, object?> { ["job_id"] = "j1" }));
        runtime.BindFunc = (contract, computation, values, _) =>
        {
            capture.Bound = values;
            capture.StageCalls++;
            return ValueTask.FromResult(new BoundComputation(contract.Runtime ?? "bigquery", computation.InlineCode, null, values));
        };
        runtime.ExecuteFunc = (_, _, _) =>
        {
            capture.StageCalls++;
            return ValueTask.FromResult(new Receipt(new Dictionary<string, object?> { ["job_id"] = "j1" }));
        };
        var reg = new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime> { ["bigquery"] = runtime });
        return new OkfBundleTools(tmp.Path, new AttestationOrchestrator(reg));
    }

    /// <summary>The call a chat client hands over: <c>parameterValues</c> as a <see cref="JsonElement"/> of the model's raw JSON.</summary>
    private static AIFunctionArguments JsonArguments(string parameterValuesJson)
    {
        // Default options keep a duplicate, as a client's own deserializer does.
        using var doc = JsonDocument.Parse(parameterValuesJson);
        return new AIFunctionArguments(new Dictionary<string, object?>
        {
            ["conceptId"] = "c/rev",
            ["parameterValues"] = doc.RootElement.Clone(),
        });
    }

    /// <summary>
    /// A duplicate top-level parameter name is rejected by the tool the model calls.
    /// <c>AIFunctionFactory</c> deserializes <c>parameterValues</c> into a dictionary on
    /// default options before <c>RunComputationAsync</c> runs, so <c>{"n":1,"n":2}</c>
    /// used to reach the binder as <c>n = 2</c>: one reader of the model's call saw 1,
    /// the binder saw 2. The error is fixed text (never the name), the same shape and
    /// result type as the tool's other parameter-value errors, and no stage runs.
    /// </summary>
    [Theory]
    [InlineData("JsonElement")]
    [InlineData("string")]
    [InlineData("JsonNode")]
    public async Task okf_run_computation_rejects_a_duplicate_top_level_parameter_name(string form)
    {
        using var tmp = new TempDir();
        var capture = new RunCapture();
        var function = GetFunction(WiredTools(tmp, capture), "okf_run_computation");

        // The escaped spelling of "n" is the same name; built from (char)92 so no tool unescapes it.
        var escapedN = (char)92 + "u006e";
        var otherError = await function.InvokeAsync(JsonArguments("""{"n": 1e400}"""));
        Assert.StartsWith("Error:", otherError?.ToString(), StringComparison.Ordinal);

        foreach (var json in new[] { """{"n": 1, "n": 2}""", """{"n": 1, "m": 2, "n": 3}""", "{\"n\": 1, \"" + escapedN + "\": 2}" })
        {
            // Each raw form a client can hand over; the factory deserializes all three last-wins.
            object? raw = form switch
            {
                "JsonElement" => JsonDocument.Parse(json).RootElement.Clone(),
                "string" => json,
                _ => JsonNode.Parse(json),
            };
            var result = await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>
            {
                ["conceptId"] = "c/rev",
                ["parameterValues"] = raw,
            }));

            Assert.Equal("Error: parameterValues had a duplicate JSON property.", result?.ToString());
            Assert.Equal(otherError?.GetType(), result?.GetType());
            Assert.Equal(0, capture.StageCalls);
        }
    }

    [Fact]
    public async Task okf_run_computation_still_binds_distinct_top_level_parameter_names()
    {
        using var tmp = new TempDir();
        var capture = new RunCapture();
        var tools = WiredTools(tmp, capture);
        tools.GetComputationTool("c/rev").Sync(); // shown first (spec §5.4)
        var function = GetFunction(tools, "okf_run_computation");

        var result = await function.InvokeAsync(JsonArguments("""{"n": 1, "m": 2}"""));

        Assert.Contains("displayable: yes", result?.ToString(), StringComparison.Ordinal);
        Assert.Equal(1L, capture.Bound!["n"]);
        Assert.Equal(2L, capture.Bound!["m"]);
    }

    /// <summary>
    /// A C# caller is untouched by the duplicate check, which only reads raw JSON: a
    /// dictionary handed to the <see cref="AIFunction"/> or straight to
    /// <see cref="OkfBundleTools.RunComputationAsync"/> binds as it did.
    /// </summary>
    [Fact]
    public async Task okf_run_computation_passes_a_dictionary_argument_through_unchanged()
    {
        using var tmp = new TempDir();
        var capture = new RunCapture();
        var tools = WiredTools(tmp, capture);
        tools.GetComputationTool("c/rev").Sync(); // shown first (spec §5.4); the direct call below needs no observation

        var viaFunction = await GetFunction(tools, "okf_run_computation").InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>
        {
            ["conceptId"] = "c/rev",
            ["parameterValues"] = new Dictionary<string, object?> { ["n"] = 42 },
        }));
        Assert.Contains("displayable: yes", viaFunction?.ToString(), StringComparison.Ordinal);
        Assert.Equal(42, capture.Bound!["n"]);

        var direct = await tools.RunComputationAsync("c/rev", new Dictionary<string, object?> { ["n"] = 7L });
        Assert.Contains("displayable: yes", direct, StringComparison.Ordinal);
        Assert.Equal(7L, capture.Bound!["n"]);
    }

    /// <summary>
    /// The duplicate check must not change what the model is shown: the exposed
    /// function's name, description and schemas are exactly what
    /// <see cref="AIFunctionFactory"/> generates for <see cref="OkfBundleTools.RunComputationAsync"/>.
    /// </summary>
    [Fact]
    public void okf_run_computation_shows_the_model_the_factory_generated_schema()
    {
        using var tmp = new TempDir();
        var tools = WiredTools(tmp, new RunCapture());

        var exposed = GetFunction(tools, "okf_run_computation");
        var generated = AIFunctionFactory.Create(tools.RunComputationAsync, "okf_run_computation");

        Assert.Equal(generated.Name, exposed.Name);
        Assert.Equal(generated.Description, exposed.Description);
        Assert.Equal(generated.JsonSchema.GetRawText(), exposed.JsonSchema.GetRawText());
        Assert.Equal(generated.ReturnJsonSchema?.GetRawText(), exposed.ReturnJsonSchema?.GetRawText());
    }


    private static AIFunction GetFunction(OkfBundleTools tools, string name) =>
        tools.GetTools().Cast<AIFunction>().Single(f => f.Name == name);

    private static List<string> RequiredProperties(AIFunction function)
    {
        var schema = function.JsonSchema;
        if (!schema.TryGetProperty("required", out var required))
        {
            return [];
        }

        return required.EnumerateArray().Select(e => e.GetString()!).ToList();
    }
}
