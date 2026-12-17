// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Cli;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>Writer currency and history (OKF v0.3 §5.2–§5.3, lot 5 design §6).</summary>
public class BundleConceptWriterTrustTests
{
    private const string Header = "type: Note\ntitle: Note\ndescription: A note.\n";
    private const string OldGenerated = "generated: {by: human:ada, at: 2020-01-01}\n";
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
    private static Frontmatter Read(TempDir tmp) => OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "note.md"))).Frontmatter;

    [Fact]
    public void Verify_appends_a_second_event_for_the_same_actor()
    {
        using var tmp = new TempDir();
        tmp.Write("note.md", $"---\n{Header}---\nBody.\n");
        var writer = new BundleConceptWriter(tmp.Path) { UtcNow = () => Now };
        for (var i = 0; i < 2; i++)
        {
            var result = writer.RecordVerifications(["note"], "human:ada");
            Assert.True(result.Recorded, result.Message);
            Assert.Null(Assert.Single(result.Records).ReplacedAt);
        }
        Assert.Equal(2, Read(tmp).Verified.Count);
        Assert.All(Read(tmp).Verified, s => Assert.Equal("2026-12-16T10:00:00Z", s.At));
    }

    [Fact]
    public void Verify_keeps_extension_keys_and_ignored_entries_byte_for_byte()
    {
        using var tmp = new TempDir();
        const string history = "verified:\n  - { by: human:ada, at: '2020-01-01', x-proof: keep } # old\n  - by: human:ada # incomplete\n    x-note: 'retain'\n  - ignored\n";
        tmp.Write("note.md", $"---\n{Header}{history}---\nBody.\n");
        var result = new BundleConceptWriter(tmp.Path).RecordVerifications(["note"], "human:ada");
        Assert.True(result.Recorded, result.Message);
        Assert.Contains(history, File.ReadAllText(Path.Combine(tmp.Path, "note.md")), StringComparison.Ordinal);
        Assert.Equal(2, Read(tmp).Verified.Count);
    }

    [Fact]
    public void Verify_with_an_at_before_generated_at_warns_and_still_writes()
    {
        using var tmp = new TempDir();
        tmp.Write("note.md", $"---\n{Header}{OldGenerated}---\nBody.\n");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, OkfCli.Run(["verify", tmp.Path, "note", "--by", "human:ada", "--at", "2019-01-01T00:00:00Z"], TextReader.Null, stdout, stderr));
        Assert.Contains("warning:", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("generated.at", stderr.ToString(), StringComparison.Ordinal);
        Assert.Single(Read(tmp).Verified);
        Assert.Empty(Read(tmp).CurrentVerified);
        Assert.Equal("2020-01-01", Read(tmp).GeneratedAt);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task A_meaningful_write_sets_generated_at_to_now_even_when_the_old_generated_is_resent(bool async, bool typed, bool conditional)
    {
        using var tmp = new TempDir();
        var yaml = Header + OldGenerated;
        tmp.Write("note.md", $"---\n{yaml}---\nBefore.\n");
        var writer = new BundleConceptWriter(tmp.Path) { UtcNow = () => Now };
        var fm = Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(yaml));
        var result = (async, typed, conditional) switch
        {
            (false, false, false) => writer.WriteConcept("note", yaml, "After."),
            (false, false, true) => writer.WriteConcept("note", yaml, "After.", BundleWriteCondition.None),
            (false, true, false) => writer.WriteConcept("note", fm, "After."),
            (false, true, true) => writer.WriteConcept("note", fm, "After.", BundleWriteCondition.None),
            (true, false, false) => await writer.WriteConceptAsync("note", yaml, "After."),
            (true, false, true) => await writer.WriteConceptAsync("note", yaml, "After.", BundleWriteCondition.None),
            (true, true, false) => await writer.WriteConceptAsync("note", fm, "After."),
            _ => await writer.WriteConceptAsync("note", fm, "After.", BundleWriteCondition.None),
        };
        Assert.StartsWith("Written", result);
        Assert.Equal("2026-12-16T10:00:00Z", Read(tmp).GeneratedAt);
        Assert.Equal("human:ada", Read(tmp).Generated?.By?.Raw);
        Assert.Equal("2020-01-01", fm.GeneratedAt);
    }

    [Theory]
    [InlineData("generated: {by: human:ada, at: 2020-01-01, x-note: keep}\n", false)]
    [InlineData("generated: &g {by: human:ada, at: 2020-01-01, x-note: keep}\ncopy: *g\n", true)]
    [InlineData("? generated\n: {by: human:ada, at: 2020-01-01, x-note: keep}\n", true)]
    public void Meaningful_edits_use_the_announced_grade_and_read_back(string generated, bool whole)
    {
        using var tmp = new TempDir();
        var before = $"---\n{Header}{generated}verified:\n  - {{by: human:ada, at: 2021-01-01, extra: kept}} # history\n---\nBody.\n";
        tmp.Write("note.md", before);
        var wanted = OkfDocument.Parse(before).Frontmatter;
        wanted.Get("generated")!.AsMapping()!.Insert("at", new YamlString("2026-12-16T10:00:00Z"));
        var edit = FrontmatterEdit.Apply(before, wanted.AsMapping(), "After.");
        Assert.Equal(0, edit.UnannouncedEscalations);
        Assert.Equal(whole ? EditGrain.WholeFrontmatter : EditGrain.ScalarInPlace, edit.Coarsest);
        var writer = new BundleConceptWriter(tmp.Path) { UtcNow = () => Now };
        Assert.StartsWith("Written", writer.WriteConcept("note", OkfDocument.Parse(before).Frontmatter, "After."));
        Assert.Equal(edit.Text, File.ReadAllText(Path.Combine(tmp.Path, "note.md")));
        Assert.Equal("keep", Read(tmp).Get("generated")!.AsMapping()!.Get("x-note")!.AsDisplayString());
        Assert.Single(Read(tmp).Verified);
    }

    [Theory]
    [InlineData("2019-12-31T19:00:00-05:00")]
    [InlineData("2019-12-31")]
    [InlineData("unreadable")]
    public void Verify_does_not_warn_when_generated_is_not_readably_later(string generatedAt)
    {
        using var tmp = new TempDir();
        tmp.Write("note.md", $"---\n{Header}generated: {{at: {generatedAt}}}\n---\nBody.\n");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, OkfCli.Run(["verify", tmp.Path, "note", "--by", "human:ada", "--at", "2020-01-01T00:00:00Z"], TextReader.Null, stdout, stderr));
        Assert.Equal("", stderr.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("generated: {}\n")]
    [InlineData("generated: {at: 2020-01-01}\n")]
    public void A_meaningful_write_without_auto_stamp_does_not_invent_a_by(string generated)
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path) { UtcNow = () => Now };
        Assert.StartsWith("Written", writer.WriteConcept("note", Header + generated, "Body."));
        Assert.Null(Read(tmp).Generated?.By);
        Assert.Equal(generated.Length == 0 ? null : "2026-12-16T10:00:00Z", Read(tmp).GeneratedAt);
    }

    [Theory]
    [InlineData("generated: {}\n")]
    [InlineData("generated: {at: 2020-01-01}\n")]
    public void An_auto_stamped_write_keeps_an_existing_generated_without_by_as_it_is(string generated)
    {
        using var tmp = new TempDir();
        var writer = new BundleConceptWriter(tmp.Path) { AutoStampGenerated = true, UtcNow = () => Now };
        Assert.StartsWith("Written", writer.WriteConcept("note", Header + generated, "Body."));
        Assert.Null(Read(tmp).Generated?.By);
        Assert.Equal("2026-12-16T10:00:00Z", Read(tmp).GeneratedAt);
    }

    [Fact]
    public async Task A_trivial_write_never_moves_generated_at()
    {
        using var tmp = new TempDir();
        var yaml = Header + OldGenerated;
        var writer = new BundleConceptWriter(tmp.Path) { AutoStampGenerated = true, UtcNow = () => Now };
        var fm = Frontmatter.FromMapping((YamlMapping)YamlValue.Parse(yaml));
        Assert.StartsWith("Written", writer.WriteConcept("note", yaml, "Body.", change: ContentChange.Trivial));
        Assert.StartsWith("Written", await writer.WriteConceptAsync("note", fm, "Body 2.", change: ContentChange.Trivial));
        Assert.StartsWith("Written", writer.AppendToConceptAtomic("note", yaml, body => body + "\nMore.", change: ContentChange.Trivial));
        Assert.StartsWith("Written", await writer.AppendToConceptAtomicAsync("note", yaml, body => body + "\nMore.", change: ContentChange.Trivial));
        Assert.Equal("2020-01-01", Read(tmp).GeneratedAt);
        Assert.StartsWith("Written", writer.WriteConcept("new", Header, "Body.", change: ContentChange.Trivial));
        Assert.Null(OkfDocument.Parse(File.ReadAllText(Path.Combine(tmp.Path, "new.md"))).Frontmatter.Generated);
    }

    [Fact]
    public void Fmt_and_index_regeneration_never_move_generated_at()
    {
        using var tmp = new TempDir();
        tmp.Write("note.md", $"---\n{Header}{OldGenerated}---\nBody.\n");
        tmp.Write("index.md", "---\nokf_version: '0.2'\n---\nOld index.\n");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, OkfCli.Run(["fmt", Path.Combine(tmp.Path, "note.md"), "-w"], TextReader.Null, stdout, stderr));
        Assert.Equal(0, OkfCli.Run(["index", tmp.Path], TextReader.Null, stdout, stderr));
        Assert.Equal("2020-01-01", Read(tmp).GeneratedAt);
    }
}
