// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // the obsolete synchronous tool methods are the subject (#152): kept one version, bridged over a provider that completes synchronously
using Microsoft.Extensions.AI;
using OKF4net.Agents;

namespace OKF4net.Tests.Agents;

/// <summary>
/// Tests for the <c>okf_audit</c> tool. Every test pins <c>UtcNow</c>: the tool
/// deliberately exposes no <c>asOf</c> parameter, so the shared clock seam is
/// the only way its output can be made deterministic.
/// </summary>
public class OkfAuditToolTests
{
    [Theory]
    [InlineData("archived", "next quarter", "unknown (archived)")]
    [InlineData("Deprecated", "[2026-01-01]", "unknown (Deprecated)")]
    [InlineData("[deprecated]", "{a: b}", "unknown")]
    public async Task okf_read_concept_header_shows_unknown_status_with_its_raw_value_and_a_malformed_deadline(string status, string deadline, string label)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", $"---\ntype: Note\nstatus: {status}\nstale_after: {deadline}\n---\n");
        var text = await ToolsOver(tmp, new DateOnly(2026, 8, 21)).ReadConceptAsync("a");
        var header = Assert.Single(text.Split('\n'), l => l.StartsWith("> status:", StringComparison.Ordinal));
        Assert.Contains($"status: {label}", header);
        Assert.Contains("malformed-stale-after", header);
        Assert.DoesNotContain("stale: no", header);
    }

    [Fact]
    public async Task okf_audit_matches_the_core_for_unreadable_deadlines_and_unknown_status()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Note\nstatus: archived\nstale_after: next quarter\n---\n");
        var tools = ToolsOver(tmp, new DateOnly(2026, 8, 21));
        var report = ConceptAudit.Run(Bundle.Load(tmp.Path), new AuditQuery(StaleOnly: true), new FixedClock(new DateOnly(2026, 8, 21)));
        Assert.Equal(Freshness.Unreadable, Assert.Single(report.Findings).Freshness);
        var text = await tools.AuditAsync();
        Assert.Contains("1 unreadable stale_after", text);
        Assert.Contains("a  malformed-stale-after  unverified  unknown (archived)", text);
        Assert.Contains("unknown (archived)", await tools.AuditAsync(status: "unknown"));
        Assert.DoesNotContain("unknown (archived)", await tools.AuditAsync(status: "stable"));
    }

    [Fact]
    public void The_okf_audit_tool_description_no_longer_says_not_a_change_of_trust_tier()
    {
        using var tmp = new TempDir();
        var tool = Assert.Single(new OkfBundleTools(tmp.Path).GetTools().OfType<AIFunction>(), t => t.Name == "okf_audit");
        var schema = tool.JsonSchema.ToString();
        Assert.DoesNotContain("not a change of trust tier", schema);
        Assert.Contains("none current", schema);
        Assert.Contains("unknown", schema);
    }

    private static OkfBundleTools ToolsOver(TempDir tmp, DateOnly today)
        => new(tmp.Path)
        {
            UtcNow = () => new DateTime(today.Year, today.Month, today.Day, 0, 0, 0, DateTimeKind.Utc),
        };

    [Fact]
    public void Audit_is_registered_and_read_only()
    {
        var tools = new OkfBundleTools(Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v02"));

        Assert.Contains("okf_audit", tools.GetTools().OfType<AIFunction>().Select(t => t.Name));
        Assert.DoesNotContain("okf_audit", OkfBundleTools.WriteToolNames);
    }

    /// <summary>
    /// §5.5's boundary is <c>now &gt;= stale_after</c>, and both sides here are
    /// midnight UTC (the clock is pinned to a date, a date-only stale_after
    /// normalizes to one), so a concept whose stale_after names the pinned day
    /// is stale from that day's first instant. Without the pinned seam this
    /// assertion would silently depend on the day the suite runs.
    /// </summary>
    [Fact]
    public void Audit_treats_today_equals_stale_after_as_stale()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\nstale_after: 2026-08-21\n---\n");

        var onTheDay = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit();
        var theDayBefore = ToolsOver(tmp, new DateOnly(2026, 8, 20)).Audit();

        Assert.Contains("a  stale 2026-08-21", onTheDay);
        Assert.Contains("needs attention: none", theDayBefore);
    }

    [Fact]
    public void Audit_reports_counts_and_omits_the_bundle_line()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\nverified:\n  - { by: human:ada, at: 2026-01-01T00:00:00Z }\n---\n");
        tmp.Write("b.md", "---\ntype: Metric\n---\n");

        var text = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit();

        Assert.DoesNotContain("bundle:", text);
        Assert.Contains("as of:      2026-08-21", text);
        Assert.Contains("     1  human-reviewed", text);
        Assert.Contains("     1  unverified", text);
    }

    [Fact]
    public void Audit_caps_the_listing_at_twenty_findings()
    {
        using var tmp = new TempDir();
        for (var i = 0; i < 25; i++)
        {
            tmp.Write($"c{i:D2}.md", "---\ntype: Metric\nstale_after: 2026-01-01\n---\n");
        }

        var text = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit();

        Assert.Contains("… and 5 more (narrow with stale/trust/status/type)", text);

        // Finding lines are the two-space-indented ones; matching on "c" alone
        // would also catch the "concepts:" header.
        Assert.Equal(20, text.Split('\n').Count(l => l.StartsWith("  c", StringComparison.Ordinal)));
    }

    [Fact]
    public void Audit_renders_a_usage_message_for_invalid_vocabulary()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n");

        var tools = ToolsOver(tmp, new DateOnly(2026, 8, 21));

        Assert.Contains("Usage: okf_audit", tools.Audit(trust: "machine"));
        Assert.Contains("Usage: okf_audit", tools.Audit(status: "retired"));
    }

    /// <summary>
    /// A function tool returns errors, it does not throw them: a bundle that
    /// disappears after the tool was constructed must surface as an "Error: ..."
    /// string, which is what the shared RunTool guard provides.
    /// </summary>
    [Fact]
    public void Audit_returns_an_error_string_when_the_bundle_cannot_be_loaded()
    {
        var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n");
        var tools = ToolsOver(tmp, new DateOnly(2026, 8, 21));
        tmp.Dispose();  // the directory is gone before the first load

        var text = tools.Audit();

        Assert.StartsWith("Error: ", text);
    }

    [Fact]
    public void Audit_with_stale_false_and_no_filter_returns_the_whole_corpus()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n");
        tmp.Write("b.md", "---\ntype: Metric\n---\n");

        var text = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit(stale: false);

        Assert.Contains("selected (2):", text);
    }

    /// <summary>
    /// The tool follows the CLI's rule when <c>stale</c> is left unset: bare, it
    /// is the stale worklist; with another filter, staleness stops being
    /// implied. Without this, "which concepts were never verified by a human?"
    /// silently meant "…and are also stale" and answered "none" whenever the
    /// unverified concept had no <c>stale_after</c> — which is exactly the
    /// bundle the sample ships.
    /// </summary>
    [Fact]
    public void Audit_unset_stale_follows_the_cli_rule()
    {
        using var tmp = new TempDir();
        tmp.Write("fresh-unverified.md", "---\ntype: Metric\n---\n");
        tmp.Write(
            "stale-reviewed.md",
            "---\ntype: Metric\nstale_after: 2026-01-01\n"
            + "verified:\n  - { by: human:ada, at: 2026-01-01T00:00:00Z }\n---\n");

        var tools = ToolsOver(tmp, new DateOnly(2026, 8, 21));

        // Bare: the stale worklist, so the human-reviewed stale one.
        var bare = tools.Audit();
        Assert.Contains("needs attention (1):", bare);
        Assert.Contains("stale-reviewed", bare);

        // Filtered: no staleness implied, so the fresh unverified one — the
        // question the sample advertises.
        var filtered = tools.Audit(trust: "unverified");
        Assert.Contains("selected (1):", filtered);
        Assert.Contains("fresh-unverified", filtered);

        // An explicit stale still wins over the rule.
        Assert.Contains("needs attention: none", tools.Audit(stale: true, trust: "unverified"));
    }

    /// <summary>
    /// Regression guard for the bug fixed here: with <c>stale: false</c>, the
    /// selection can include perfectly fresh concepts, so calling every one of
    /// them "needs attention" would be a factual misstatement the agent could
    /// relay verbatim.
    /// </summary>
    [Fact]
    public void Audit_with_stale_false_never_says_needs_attention()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n");
        tmp.Write("b.md", "---\ntype: Metric\n---\n");

        var text = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit(stale: false);

        Assert.DoesNotContain("needs attention", text);
    }

    /// <summary>
    /// The stale-only path (the tool's default) is the one place "needs
    /// attention" is an accurate label -- every selected concept really is
    /// past its <c>stale_after</c> instant.
    /// </summary>
    [Fact]
    public void Audit_stale_only_path_still_says_needs_attention()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\nstale_after: 2026-01-01\n---\n");

        var text = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit(stale: true);

        Assert.Contains("needs attention (1):", text);
    }

    /// <summary>
    /// The freshness token for a concept with no <c>stale_after</c> at all
    /// must come from <see cref="AuditVocabulary.Freshness"/>, same as the CLI
    /// -- this line is the tool-side coverage the shared vocabulary lacked.
    /// </summary>
    [Fact]
    public void Audit_finding_line_reports_no_stale_after_when_the_field_is_absent()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\n---\n");

        var text = ToolsOver(tmp, new DateOnly(2026, 8, 21)).Audit(stale: false);

        Assert.Contains("a  no-stale-after  unverified  stable", text);
    }

    /// <summary>
    /// <c>type</c> must be trimmed like <c>status</c>/<c>trust</c> already are:
    /// a model copying a label from prose brings whitespace, and
    /// <c>AuditQuery</c>'s match is <c>string.Equals(..., Ordinal)</c>, so an
    /// untrimmed value silently selects nothing.
    /// </summary>
    [Fact]
    public void Audit_trims_the_type_filter()
    {
        var tools = new OkfBundleTools(Path.Combine(TestPaths.RepoRoot(), "tests", "fixtures", "okf_v02"))
        {
            UtcNow = () => new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc),
        };

        var text = tools.Audit(type: "Metric ");

        Assert.Contains("metrics/dau", text);
    }

    /// <summary>
    /// #156: <c>reviewOutdated</c> is a filter like the others, so it stops implying the stale
    /// worklist, and selects only the concept regenerated after its latest review.
    /// </summary>
    [Fact]
    public async Task ReviewOutdated_selects_the_concepts_changed_after_their_latest_review()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: Metric\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T11:00:00Z }\nverified:\n  - { by: human:ada, at: 2026-07-05T10:00:00Z }\n---\n");
        tmp.Write("b.md", "---\ntype: Metric\ngenerated: { by: okf4net/0.8.0, at: 2026-07-05T09:00:00Z }\nverified:\n  - { by: human:ada, at: 2026-07-05T10:00:00Z }\n---\n");

        var text = await ToolsOver(tmp, new DateOnly(2026, 8, 21)).AuditAsync(reviewOutdated: true);

        Assert.Contains("selected (1):", text);
        Assert.Contains("\n  a  ", text);
        Assert.DoesNotContain("\n  b  ", text);
    }
}
