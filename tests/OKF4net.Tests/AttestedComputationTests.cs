// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net;
using OKF4net.Yaml;
using Xunit;

namespace OKF4net.Tests;

public class AttestedComputationTests
{
    private static Frontmatter Parse(string yaml) =>
        Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(yaml));

    [Theory]
    [InlineData("[/refs/query.sql]")]
    [InlineData("{path: /refs/query.sql}")]
    [InlineData("{}")]
    public void A_non_text_computation_value_never_falls_back_to_the_inline_block(string value)
    {
        var doc = OkfDocument.Parse($"---\ntype: Attested Computation\ncomputation: {value}\n---\n# Computation\n\n```sql\nSELECT 1\n```\n");

        Assert.Null(doc.Computation().InlineCode);
        Assert.Null(doc.Computation().Path);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("''")]
    [InlineData("[]")]
    public void An_absent_computation_value_still_allows_the_inline_block(string value)
    {
        var doc = OkfDocument.Parse($"---\ntype: Attested Computation\ncomputation: {value}\n---\n# Computation\n\n```sql\nSELECT 1\n```\n");

        Assert.Equal("SELECT 1", doc.Computation().InlineCode);
    }

    [Fact]
    public void Projects_full_contract_from_frontmatter()
    {
        var fm = Parse(
            "type: Attested Computation\n" +
            "runtime: bigquery\n" +
            "parameters:\n  - { name: year, type: integer, required: true }\n" +
            "computation: references/computations/revenue.sql\n" +
            "executor:\n  resource: references/skills/run-on-bq.md\n  receipt: [job_id, executed_sql, result]\n" +
            "attester:\n  resource: references/attesters/revenue.py\n");

        Assert.True(fm.IsAttestedComputation);
        var c = fm.ComputationContract;
        Assert.Equal("bigquery", c.Runtime);
        var p = Assert.Single(c.Parameters);
        Assert.Equal("year", p.Name);
        Assert.Equal("integer", p.Type);
        Assert.True(p.Required);
        Assert.Equal("references/computations/revenue.sql", c.ComputationPath);
        Assert.Equal("references/skills/run-on-bq.md", c.Executor!.Value.Resource);
        Assert.Equal(new[] { "job_id", "executed_sql", "result" }, c.Executor!.Value.Receipt);
        Assert.Equal("references/attesters/revenue.py", c.Attester!.Value.Resource);
    }

    [Fact]
    public void Non_computation_type_is_not_attested_and_projects_empty()
    {
        var fm = Parse("type: Metric\ntitle: Revenue\n");
        Assert.False(fm.IsAttestedComputation);
        Assert.Null(fm.ComputationContract.Runtime);
        Assert.Empty(fm.ComputationContract.Parameters);
    }

    [Fact]
    public void Malformed_fields_never_throw_and_degrade()
    {
        // runtime absent ; parameters entrée sans name ; executor.receipt scalaire
        var fm = Parse(
            "type: Attested Computation\n" +
            "parameters:\n  - { type: integer }\n" +
            "executor:\n  receipt: nope\n");
        var c = fm.ComputationContract;              // ne throw pas
        Assert.Null(c.Runtime);
        Assert.Empty(c.Parameters); // v0.3 §11.2: name absent → ignored.
        Assert.True(c.HasIgnoredParameters);
        Assert.Equal(new[] { "nope" }, c.Executor!.Value.Receipt); // v0.3 §11.2: un élément vaut une liste
    }

    [Fact]
    public void Parameters_entry_that_is_not_a_mapping_is_silently_skipped()
    {
        // A `parameters` sequence entry that is not a YAML mapping (here a
        // bare scalar) is dropped outright rather than throwing or surfacing
        // as some degraded placeholder entry (§3 permissive loading) -- only
        // the well-formed entry that follows it survives the projection.
        var fm = Parse(
            "type: Attested Computation\n" +
            "parameters:\n  - 5\n  - { name: year, type: integer, required: true }\n");

        var p = Assert.Single(fm.ComputationContract.Parameters);
        Assert.Equal("year", p.Name);
    }
}
