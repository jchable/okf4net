// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Tests;

public class ActorTests
{
    // v0.3 §7: casing selects a different, non-human scheme; warn without rejecting it.
    [Theory]
    [InlineData("Human:ada", true)]
    [InlineData("HUMAN:ada", true)]
    [InlineData("Team:ada", true)]
    [InlineData("TEAM:ada", true)]
    [InlineData("Process:ada", true)]
    [InlineData("PROCESS:ada", true)]
    [InlineData("human:ada", false)]
    [InlineData("team:ada", false)]
    [InlineData("process:ada", false)]
    [InlineData("custom:ada", false)]
    [InlineData("tool/Human:ada", false)]
    public void Case_variant_schemes_warn_in_all_actor_fields_without_changing_trust(string raw, bool warns)
    {
        using var tmp = new TempDir();
        tmp.Write("c.md", $"---\ntype: Note\ntitle: Note\ndescription: Example\n"
            + $"generated: {{by: '{raw}', at: '2026-01-01'}}\n"
            + $"verified: [{{by: '{raw}', at: '2026-01-02'}}]\n"
            + $"sources: [{{resource: 'https://example.com', author: '{raw}'}}]\n---\nBody.\n");
        var bundle = Bundle.Load(tmp.Path);
        var fm = Assert.Single(bundle.Concepts).Document.Frontmatter;
        Assert.True(Actor.Parse(raw).IsWellFormed);
        Assert.Equal(raw == "human:ada" ? TrustTier.HumanReviewed : TrustTier.MachineConfirmed, fm.TrustTier);
        var diagnostics = BundleValidator.Validate(bundle).Diagnostics
            .Where(d => d.Code.ToString() == "ActorSchemeCaseVariant").ToArray();
        Assert.Equal(warns ? 3 : 0, diagnostics.Length);
        if (warns)
        {
            Assert.Equal(new[] { "generated.by", "sources.author", "verified.by" }, diagnostics.Select(d => d.Field).Order());
            Assert.All(diagnostics, d =>
            {
                Assert.Equal(Severity.Warning, d.Severity);
                Assert.Contains("different scheme", d.Message);
                Assert.Contains("non-human", d.Message);
            });
        }

        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics,
            d => d.Code is DiagnosticCode.GeneratedInvalidActor or DiagnosticCode.VerifiedInvalidActor or DiagnosticCode.SourceInvalidAuthor);
    }

    // OKF v0.3 §7: the first colon wins only when it precedes the first slash.
    [Theory]
    [InlineData("team:finance-fpa", "Team", "finance-fpa", null, null)]
    [InlineData("svc:a/b", "Other", "a/b", null, null)]
    [InlineData("a:b/c", "Other", "b/c", null, null)]
    [InlineData("svc:abc 123", "Other", "abc 123", null, null)]
    [InlineData("svc:a:b", "Other", "a:b", null, null)]
    [InlineData("Human:ada", "Other", "ada", null, null)]
    [InlineData("agent:assistant/1.0", "Other", "assistant/1.0", null, null)]
    [InlineData("x/y:z", "Producer", null, "x", "y:z")]
    [InlineData("x/human:ada", "Producer", null, "x", "human:ada")]
    public void Parses_every_scheme_form(string raw, string kind, string? id, string? producer, string? version)
    {
        var actor = Actor.Parse(raw);
        Assert.True(actor.IsWellFormed);
        Assert.Equal(raw, actor.Raw);
        Assert.Equal(kind, actor.Kind.ToString());
        Assert.Equal(id, actor.Id);
        Assert.Equal(producer, actor.Producer);
        Assert.Equal(version, actor.Version);
        Assert.False(actor.IsHuman);
    }

    [Theory]
    [InlineData(":x")]
    [InlineData(":x/y")]
    [InlineData("x:")]
    [InlineData("team:")]
    [InlineData("a b:c")]
    [InlineData("a b:c/d")]
    [InlineData("a\tb:c")]
    [InlineData("a\u00a0b:c")]
    public void Malformed_schemes_cannot_fall_back_to_producers(string raw)
        => Assert.False(Actor.Parse(raw).IsWellFormed);

    [Theory]
    [InlineData("human:", "Human", true)]
    [InlineData("team:", "Team", false)]
    [InlineData("svc:", "Other", false)]
    public void A_hundred_thousand_character_actor_is_classified(string prefix, string kind, bool human)
    {
        var raw = prefix + new string('a', 100_000 - prefix.Length);
        var actor = Actor.Parse(raw);
        Assert.True(actor.IsWellFormed);
        Assert.Equal(kind, actor.Kind.ToString());
        Assert.Equal(human, actor.IsHuman);
        Assert.Equal(raw[prefix.Length..], actor.Id);
    }

    [Fact]
    public void Human_prefix_is_human_and_well_formed()
    {
        var a = Actor.Parse("human:ahormati");
        Assert.Equal(ActorKind.Human, a.Kind);
        Assert.Equal("ahormati", a.Id);
        Assert.True(a.IsHuman);
        Assert.True(a.IsWellFormed);
    }

    [Fact]
    public void Process_prefix_is_process_not_human()
    {
        var a = Actor.Parse("process:finance-nightly");
        Assert.Equal(ActorKind.Process, a.Kind);
        Assert.Equal("finance-nightly", a.Id);
        Assert.False(a.IsHuman);
        Assert.True(a.IsWellFormed);
    }

    [Fact]
    public void Producer_slash_version_splits_and_is_well_formed()
    {
        var a = Actor.Parse("reference_agent/gemini-2.5-pro");
        Assert.Equal(ActorKind.Producer, a.Kind);
        Assert.Equal("reference_agent", a.Producer);
        Assert.Equal("gemini-2.5-pro", a.Version);
        Assert.True(a.IsWellFormed);
    }

    [Fact]
    public void Producer_with_multiple_slashes_splits_on_the_first()
    {
        var a = Actor.Parse("a/b/c");
        Assert.Equal(ActorKind.Producer, a.Kind);
        Assert.Equal("a", a.Producer);
        Assert.Equal("b/c", a.Version);
        Assert.True(a.IsWellFormed);
    }

    [Theory]
    [InlineData("bob")]          // no prefix, no slash
    [InlineData("human:")]       // empty id
    [InlineData("process:")]     // empty id
    [InlineData("agent/")]       // empty version
    [InlineData("/v1")]          // empty producer
    [InlineData("")]             // empty
    public void Malformed_actors_are_not_well_formed(string raw)
    {
        Assert.False(Actor.Parse(raw).IsWellFormed);
    }

    [Fact]
    public void Empty_human_prefix_still_classifies_as_human_for_trust()
    {
        var a = Actor.Parse("human:");
        Assert.True(a.IsHuman);       // prefix present → trust keys off it
        Assert.False(a.IsWellFormed); // but empty id is malformed
    }
}
