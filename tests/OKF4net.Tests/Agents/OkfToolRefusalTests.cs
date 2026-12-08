// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Agents;
using OKF4net.Attestation;
using OKF4net.Tests.Attestation;

namespace OKF4net.Tests.Agents;

/// <summary>#173: tool refusals and receipt rendering no other test ran.</summary>
public class OkfToolRefusalTests
{
    private const string Computation =
        "---\ntype: Attested Computation\nruntime: bigquery\nexecutor: { resource: r.md, receipt: [ok, missing, rows, name] }\n"
        + "attester: { resource: att.py }\n---\n# Computation\n\n```\nX\n```\n";

    private static readonly IReadOnlyDictionary<string, object?> NoValues = new Dictionary<string, object?>();

    [Fact]
    public async Task A_concept_id_holding_a_null_character_is_refused_by_name()
    {
        using var tmp = new TempDir();
        var tools = new OkfBundleTools(tmp.Path);
        var id = "notes/a" + (char)0 + "b";

        foreach (var result in new[]
        {
            await tools.ReadConceptAsync(id, CancellationToken.None),
            await tools.GraphAsync(id, CancellationToken.None), // a guard of its own
            await tools.GetComputationAsync(id, CancellationToken.None),
            await tools.RunComputationAsync(id, NoValues),
        })
        {
            Assert.Equal("Error: invalid concept id — it must not contain a null character.", result);
        }
    }

    [Fact]
    public async Task Running_a_computation_without_a_runtime_says_so()
    {
        using var tmp = new TempDir();
        tmp.Write("c/rev.md", Computation);
        var tools = new OkfBundleTools(tmp.Path);

        var result = await tools.RunComputationAsync("c/rev", NoValues);

        Assert.Equal("Error: no attestation runtime configured.", result);
    }

    [Theory]
    [InlineData("c/absent")]
    [InlineData("notes/plain")]
    public async Task Running_something_that_is_not_a_computation_reaches_no_runtime_stage(string id)
    {
        using var tmp = new TempDir();
        tmp.Write("notes/plain.md", "---\ntype: Note\n---\nNot a computation.\n");
        var stages = 0;
        var runtime = new FakeRuntime
        {
            ExecuteFunc = (_, _, _) =>
            {
                stages++;
                return ValueTask.FromResult(new Receipt(new Dictionary<string, object?>()));
            },
        };
        var tools = Wired(tmp, runtime);

        var result = await tools.RunComputationAsync(id, NoValues);

        Assert.Equal(0, stages);
        Assert.DoesNotContain("displayable: yes", result, StringComparison.Ordinal);
        Assert.Contains(id, result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_receipt_prints_booleans_nulls_and_structured_values_readably()
    {
        using var tmp = new TempDir();
        tmp.Write("c/rev.md", Computation);
        tmp.Write("att.py", "def attest(**_):\n    return {}\n");
        var tools = Wired(tmp, FakeRuntime.Passing(receipt: new Receipt(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["missing"] = null,
            ["rows"] = new[] { 1, 2 },
            ["name"] = "job-1",
        })));

        var result = await tools.RunComputationAsync("c/rev", NoValues);

        Assert.Contains("- ok: true", result, StringComparison.Ordinal);
        Assert.Contains("- missing: ", result, StringComparison.Ordinal);
        Assert.DoesNotContain("- missing: \n", result, StringComparison.Ordinal);
        Assert.Contains("- rows: [1,2]", result, StringComparison.Ordinal);
        Assert.Contains("- name: job-1", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Regenerating_the_indexes_of_an_empty_bundle_says_nothing_was_written()
    {
        using var tmp = new TempDir();
        var tools = new OkfBundleTools(tmp.Path);

        var result = await tools.RegenerateIndexesAsync(CancellationToken.None);

        Assert.Equal("No index.md files were regenerated (empty bundle?).", result);
    }

    /// <summary>
    /// Final review (item 2): when the only index is a root <c>index.md</c> left as it is because
    /// its line 1 only looks like a fence, the tool says so and names the cause on one line, never
    /// the file's content, rather than suggesting an empty bundle.
    /// </summary>
    [Theory]
    [InlineData("--- \n", "has spaces or tabs after `---`")]
    [InlineData("  ---\n", "is not at column 0")]
    [InlineData("﻿---\n", "starts with a byte-order mark")]
    public async Task Regenerating_the_indexes_says_why_a_root_whose_line_1_only_looks_like_a_fence_was_left(string firstLine, string cause)
    {
        using var tmp = new TempDir();
        var root = firstLine + "okf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var rootPath = tmp.Write("index.md", root);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = await tools.RegenerateIndexesAsync(CancellationToken.None);

        Assert.Equal(
            $"No index.md files were regenerated: the existing index.md was left as it is: line 1 {cause}, so it opens no frontmatter; fix line 1 first.\n",
            result);
        Assert.DoesNotContain("okf_version", result, StringComparison.Ordinal);
        Assert.Equal(new System.Text.UTF8Encoding(false).GetBytes(root), File.ReadAllBytes(rootPath));
    }

    /// <summary>Ruling R33: a root whose first non-blank line is a <c>---</c> after blank lines is left and reported the same way.</summary>
    [Fact]
    public async Task Regenerating_the_indexes_says_why_a_root_whose_first_non_blank_line_only_looks_like_a_fence_was_left()
    {
        using var tmp = new TempDir();
        const string Root = " \n\n--- # meta\nokf_version: \"0.2\"\n---\n\n# Knowledge\n";
        var rootPath = tmp.Write("index.md", Root);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = await tools.RegenerateIndexesAsync(CancellationToken.None);

        Assert.Equal(
            "No index.md files were regenerated: the existing index.md was left as it is: line 3 has a comment after `---` and comes after blank lines only, so it opens no frontmatter; if it is meant to open one, make the file start with it, as exactly `---`.\n",
            result);
        Assert.Equal(Root, File.ReadAllText(rootPath));
    }

    /// <summary>Final review (M1): a root the frontmatter edit refuses is left as it is, and the tool says why, naming index.md.</summary>
    [Fact]
    public async Task Regenerating_the_indexes_says_why_a_root_the_edit_refuses_was_left()
    {
        using var tmp = new TempDir();
        const string Root = "---\n%TAG !e! foo\n--- !e!bar\n{okf_version: \"0.3\", extra: 1}\n---\n";
        var rootPath = tmp.Write("index.md", Root);
        tmp.Write("a.md", "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n");
        var tools = new OkfBundleTools(tmp.Path);

        var result = await tools.RegenerateIndexesAsync(CancellationToken.None);

        Assert.Equal(
            "No index.md files were regenerated: the existing index.md was left as it is: its frontmatter could not be edited to keep okf_version alone (YamlEmitException).\n",
            result);
        Assert.Equal(Root, File.ReadAllText(rootPath));
    }

    private static OkfBundleTools Wired(TempDir tmp, FakeRuntime runtime) =>
        new(tmp.Path, new AttestationOrchestrator(
            new AttestationRuntimeRegistry(new Dictionary<string, IAttestationRuntime> { ["bigquery"] = runtime })));
}
