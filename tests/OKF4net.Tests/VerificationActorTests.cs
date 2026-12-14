// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using Microsoft.Extensions.AI;
using OKF4net.Agents;
using OKF4net.Cli;

namespace OKF4net.Tests;

/// <summary>OKF v0.3 §7: verification writes require a visible identity; reads stay permissive.</summary>
public class VerificationActorTests
{
    private const string At = "2026-12-11T00:00:00Z";
    private const string Concept = "---\ntype: Note\n---\nBody.\n";

    public static IEnumerable<object[]> InvisibleActors()
    {
        foreach (var blank in new[]
        {
            "", " ", "\u3000", "\u00ad", "\u180e", "\u115f", "\u1160", "\u3164", "\uffa0",
            "\u034f", "\ufe0f", "\U000e0100", " \u3000\u00ad\u180e\u115f",
        })
        {
            foreach (var actor in new[] { $"human:{blank}", $"team:{blank}", $"process:{blank}", $"svc:{blank}", $"{blank}/1.0", $"tool/{blank}" })
            {
                yield return [actor];
            }
        }
    }

    public static IEnumerable<object[]> VisibleActors() =>
    [
        ["human:ada", TrustTier.HumanReviewed],
        ["human:Ada Lovelace", TrustTier.HumanReviewed],
        ["human:阿达", TrustTier.HumanReviewed],
        ["human:\U00020000", TrustTier.HumanReviewed],
        ["human:A\u0301", TrustTier.HumanReviewed],
        ["team:finance", TrustTier.MachineConfirmed],
        ["svc:a/b", TrustTier.MachineConfirmed],
        ["tool/1.0", TrustTier.MachineConfirmed],
        ["my tool/版本 一", TrustTier.MachineConfirmed],
    ];

    [Theory]
    [MemberData(nameof(InvisibleActors))]
    public void Writer_refuses_an_invisible_identity_without_writing(string by)
    {
        using var tmp = BundleForTest();
        var outcome = new BundleConceptWriter(tmp.Path).RecordVerifications(["example"], by, At);

        Assert.False(outcome.Recorded);
        Assert.Empty(outcome.Records);
        Assert.Contains("actor", outcome.Message);
        AssertUnchanged(tmp);
    }

    [Theory]
    [MemberData(nameof(InvisibleActors))]
    public void Cli_refuses_an_invisible_identity_without_writing(string by)
    {
        using var tmp = BundleForTest();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = OkfCli.Run(["verify", tmp.Path, "example", "--by", by, "--at", At], TextReader.Null, stdout, stderr);

        Assert.Equal(1, code);
        Assert.Empty(stdout.ToString());
        Assert.Contains("actor", stderr.ToString());
        AssertUnchanged(tmp);
    }

    [Theory]
    [MemberData(nameof(InvisibleActors))]
    public async Task Tool_refuses_an_invisible_identity_without_writing(string by)
    {
        using var tmp = BundleForTest();
        var text = await InvokeTool(tmp, by);

        Assert.DoesNotContain("recorded", text);
        Assert.True(text.StartsWith("Error:", StringComparison.Ordinal) || text.StartsWith("Usage:", StringComparison.Ordinal), text);
        AssertUnchanged(tmp);
    }

    [Theory]
    [MemberData(nameof(VisibleActors))]
    public void Writer_accepts_a_visible_identity(string by, TrustTier tier)
    {
        using var tmp = BundleForTest();
        var outcome = new BundleConceptWriter(tmp.Path).RecordVerifications(["example"], by, At);

        Assert.True(outcome.Recorded, outcome.Message);
        AssertStored(tmp, by, tier);
    }

    [Theory]
    [MemberData(nameof(VisibleActors))]
    public void Cli_accepts_a_visible_identity(string by, TrustTier tier)
    {
        using var tmp = BundleForTest();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = OkfCli.Run(["verify", tmp.Path, "example", "--by", by, "--at", At], TextReader.Null, stdout, stderr);

        Assert.Equal(0, code);
        Assert.Empty(stderr.ToString());
        Assert.Contains("recorded example", stdout.ToString());
        AssertStored(tmp, by, tier);
    }

    [Theory]
    [MemberData(nameof(VisibleActors))]
    public async Task Tool_accepts_a_visible_identity(string by, TrustTier tier)
    {
        using var tmp = BundleForTest();
        Assert.Contains("recorded example", await InvokeTool(tmp, by));
        AssertStored(tmp, by, tier);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\u3000")]
    [InlineData("\u00ad")]
    [InlineData("\u180e")]
    [InlineData("\u115f")]
    public void Reading_an_existing_invisible_identity_keeps_its_actor_and_trust(string id)
    {
        using var tmp = new TempDir();
        var by = "human:" + id;
        tmp.Write("example.md", $"---\ntype: Note\nverified: [{{by: '{by}', at: '{At}'}}]\n---\nBody.\n");
        var bundle = Bundle.Load(tmp.Path);
        var fm = Assert.Single(bundle.Concepts).Document.Frontmatter;

        Assert.True(Actor.Parse(by).IsWellFormed);
        Assert.Equal(by, Assert.Single(fm.Verified).By!.Value.Raw);
        Assert.Equal(TrustTier.HumanReviewed, fm.TrustTier);
        Assert.DoesNotContain(BundleValidator.Validate(bundle).Diagnostics, d => d.Code == DiagnosticCode.VerifiedInvalidActor);
    }

    private static TempDir BundleForTest()
    {
        var tmp = new TempDir();
        tmp.Write("example.md", Concept);
        return tmp;
    }

    private static void AssertUnchanged(TempDir tmp)
    {
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Concept), File.ReadAllBytes(Path.Combine(tmp.Path, "example.md")));
        Assert.Equal("example.md", Path.GetFileName(Assert.Single(Directory.GetFiles(tmp.Path, "*", SearchOption.AllDirectories))));
    }

    private static void AssertStored(TempDir tmp, string by, TrustTier tier)
    {
        var fm = OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "example.md"))).Frontmatter;
        var stamp = Assert.Single(fm.Verified);
        Assert.Equal(by, stamp.By!.Value.Raw);
        Assert.Equal(At, stamp.At);
        Assert.Equal(tier, fm.TrustTier);
    }

    private static async Task<string> InvokeTool(TempDir tmp, string by)
    {
        var tool = new OkfBundleTools(tmp.Path).GetTools().OfType<AIFunction>().Single(f => f.Name == "okf_verify");
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["conceptIds"] = "example", ["by"] = by, ["at"] = At });
        return Assert.IsType<JsonElement>(result).GetString()!;
    }
}
