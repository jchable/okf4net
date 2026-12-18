// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests;

public class TrustCurrencyTests
{
    private static Frontmatter Read(string yaml) =>
        Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(yaml));

    [Fact]
    public void The_legacy_overload_is_obsolete_and_treats_all_events_as_current()
    {
        var method = typeof(Trust).GetMethod(nameof(Trust.DeriveTier), [typeof(IReadOnlyList<Stamp>)])!;
        var obsolete = Assert.IsType<ObsoleteAttribute>(Attribute.GetCustomAttribute(method, typeof(ObsoleteAttribute)));
        Assert.False(obsolete.IsError);
        Assert.Contains("DeriveTier(verified, generated, legacyTimestamp)", obsolete.Message);
        Stamp[] history = [new(Actor.Parse("human:ada"), "unreadable")];
#pragma warning disable CS0618 // The compatibility overload is deliberately exercised.
        Assert.Equal(TrustTier.HumanReviewed, Trust.DeriveTier(history));
#pragma warning restore CS0618
        Assert.Equal(TrustTier.Unverified, Trust.DeriveTier(history, null, null));
    }

    [Theory]
    [InlineData("2026-06-30T12:00:00Z")]
    [InlineData("2026-06-30T14:00:00+02:00")]
    [InlineData("2026-06-30T08:00:01-04:00")]
    public void An_event_at_or_after_generated_at_is_current(string at)
    {
        var fm = Read($"generated: {{by: bot/1, at: 2026-06-30T12:00:00Z}}\nverified: {{by: 'human:ada', at: '{at}'}}");
        Assert.Equal(TrustTier.HumanReviewed, fm.TrustTier);
        Assert.Equal(fm.Verified, fm.CurrentVerified);
    }

    [Theory]
    [InlineData("2026-06-30T11:59:59Z")]
    [InlineData("2026-06-30T13:59:59+02:00")]
    public void An_event_before_generated_at_is_not_current(string at)
    {
        var fm = Read($"generated: {{by: bot/1, at: 2026-06-30T12:00:00Z}}\nverified: {{by: 'human:ada', at: '{at}'}}");
        Assert.Equal(TrustTier.Unverified, fm.TrustTier);
        Assert.Single(fm.Verified); // History remains visible (§5.3).
        Assert.Empty(fm.CurrentVerified);
    }

    [Theory]
    [InlineData("{by: bot/1}")]
    [InlineData("{by: bot/1, at: nonsense}")]
    [InlineData("{by: bot/1, at: []}")]
    [InlineData("{}")]
    public void Generated_without_a_readable_at_makes_no_event_current(string generated)
    {
        var fm = Read($"generated: {generated}\nverified: {{by: 'human:ada', at: 2026-07-01}}");
        Assert.Equal(TrustTier.Unverified, fm.TrustTier);
        Assert.Empty(fm.CurrentVerified);
    }

    [Theory]
    [InlineData("")]
    [InlineData("generated: null\n")]
    [InlineData("generated: []\n")]
    [InlineData("generated: invalid\n")]
    public void Without_generated_every_event_is_current(string generation)
    {
        var fm = Read(generation + "verified: [{by: 'human:ada', at: 2026-01-01}, {by: 'process:nightly', at: 2026-07-01}]");
        Assert.Equal(TrustTier.HumanReviewed, fm.TrustTier);
        Assert.Equal(fm.Verified, fm.CurrentVerified);
    }

    [Theory]
    [InlineData("0.2")]
    [InlineData("0.3")]
    public void A_legacy_timestamp_stands_in_for_generated_at(string version)
    {
        var fm = Read($"okf_version: '{version}'\ntimestamp: 2026-06-30T12:00:00\nverified: [{{by: 'human:ada', at: 2026-01-01}}, {{by: 'process:nightly', at: 2026-07-01}}]");
        Assert.Equal(TrustTier.MachineConfirmed, fm.TrustTier);
        Assert.Equal(fm.Verified[1], Assert.Single(fm.CurrentVerified));
    }

    [Fact]
    public void An_unreadable_legacy_timestamp_is_ignored()
    {
        var fm = Read("timestamp: nonsense\nverified: {by: 'human:ada', at: 2026-01-01}");
        Assert.Equal(TrustTier.HumanReviewed, fm.TrustTier);
    }

    [Theory]
    [InlineData("")]
    [InlineData("generated: {by: bot/1, at: 2026-01-01}\n")]
    public void An_event_with_an_unreadable_at_is_never_current(string generation)
    {
        var fm = Read(generation + "verified: {by: 'human:ada', at: nonsense}");
        Assert.Equal(TrustTier.Unverified, fm.TrustTier);
        Assert.Single(fm.Verified);
        Assert.Empty(fm.CurrentVerified);
    }

    [Theory]
    [InlineData("process:nightly", TrustTier.MachineConfirmed)]
    [InlineData("team:finance", TrustTier.MachineConfirmed)]
    [InlineData("Human:ada", TrustTier.MachineConfirmed)]
    [InlineData("human:", TrustTier.MachineConfirmed)]
    [InlineData("human:ada", TrustTier.HumanReviewed)]
    public void Tier_is_unverified_machine_or_human_from_current_events_only(string actor, TrustTier expected)
    {
        var fm = Read($"generated: {{by: bot/1, at: 2026-06-30}}\nverified: [{{by: 'human:old', at: 2026-01-01}}, {{by: '{actor}', at: 2026-07-01}}]");
        Assert.Equal(expected, fm.TrustTier);
        Assert.Equal(TrustTier.Unverified, Read("generated: {by: bot/1, at: 2026-06-30}").TrustTier);
    }

    [Fact]
    public void The_latest_event_is_the_one_with_the_latest_at_not_the_last_listed()
    {
        Stamp latest = new(Actor.Parse("process:first"), "2026-07-01T12:00:00Z");
        Stamp tied = new(Actor.Parse("human:tie"), "2026-07-01T14:00:00+02:00");
        Stamp earlier = new(Actor.Parse("human:earlier"), "2026-07-01T13:59:59+02:00");
        Stamp unreadable = new(Actor.Parse("human:invalid"), "nonsense");
        Assert.Equal(latest, Trust.LatestEvent([earlier, latest, tied, unreadable, earlier]));
        Assert.Null(Trust.LatestEvent([unreadable, new Stamp(Actor.Parse("human:missing"), null)]));
        Assert.Null(Trust.LatestEvent([]));
    }

    [Fact]
    public void Current_events_keep_document_order_and_do_not_rewrite_yaml()
    {
        var fm = Read("generated: {at: 2026-06-30}\nverified: [{by: 'process:newest', at: 2026-07-02}, {by: 'human:old', at: 2026-01-01}, {by: 'process:next', at: 2026-07-01}, {by: 'human:incomplete'}]");
        var before = fm.AsMapping().ToYamlString();
        Assert.Equal(new[] { fm.Verified[0], fm.Verified[2] }, fm.CurrentVerified);
        Assert.Equal(fm.CurrentVerified, Trust.CurrentEvents(fm.Verified, fm.Generated, fm.Timestamp));
        Assert.Equal(TrustTier.MachineConfirmed, Trust.DeriveTier(fm.Verified, fm.Generated, fm.Timestamp));
        Assert.Equal(before, fm.AsMapping().ToYamlString());
    }

    [Theory]
    [InlineData("{by: bot/1}", TrustTier.Unverified)]
    [InlineData("{at: 2026-01-01}", TrustTier.HumanReviewed)]
    public void A_present_generated_mapping_takes_precedence_over_the_legacy_timestamp(string generated, TrustTier expected)
    {
        var fm = Read($"generated: {generated}\ntimestamp: 2099-01-01\nverified: {{by: 'human:ada', at: 2026-07-01}}");
        Assert.Equal(expected, fm.TrustTier);
    }
}
