// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Cli;
using OKF4net.Internal;
using OKF4net.Providers;

namespace OKF4net.Tests;

/// <summary>Concept classification and non-concept warnings (OKF v0.3 §3.1, §3.2, §11.1).</summary>
public class NonConceptFileTests
{
    [Fact]
    public void Files_without_frontmatter_or_type_are_not_concepts()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: T\n---\n[readme](README.md)\n");
        tmp.Write("README.md", "Read me.\n");
        tmp.Write("SKILL.md", "---\ntitle: Skill\n---\n");
        tmp.Write("e.md", "---\ntype: \"\"\n---\n");

        var bundle = Bundle.Load(tmp.Path);

        Assert.Equal(1, bundle.Count);
        Assert.Equal(["README.md", "SKILL.md", "e.md"], bundle.NonConceptFiles.Select(f => f.Key.ToString()));
        Assert.Equal([NonConceptReason.NoFrontmatter, NonConceptReason.NoType, NonConceptReason.NoType], bundle.NonConceptFiles.Select(f => f.Reason));
        foreach (var id in new[] { "README", "SKILL", "e" })
        {
            Assert.Null(bundle.Get(ConceptId.Parse(id)));
        }

        var link = Assert.Single(bundle.LinksFrom(ConceptId.Parse("a")));
        Assert.Equal(ConceptId.Parse("README"), link.Target);
        Assert.False(link.Exists);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("''")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Each_empty_type_value_is_no_type(string value)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", $"---\ntype: {value}\n---\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.True(bundle.IsEmpty);
        Assert.Equal(NonConceptReason.NoType, Assert.Single(bundle.NonConceptFiles).Reason);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("false", true)]
    [InlineData("0.0", true)]
    [InlineData("{a: b}", false)]
    public void A_nonempty_type_qualifies_even_when_it_is_not_text(string value, bool scalar)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", $"---\ntype: {value}\n---\n");
        var bundle = Bundle.Load(tmp.Path);

        Assert.Empty(bundle.NonConceptFiles);
        var concept = Assert.Single(bundle.Concepts);
        concept.Document.ValidateConformance();
        var report = BundleValidator.Validate(bundle);
        Assert.True(report.IsConformant);
        Assert.Equal(scalar, report.Diagnostics.Any(d => d.Code == DiagnosticCode.ScalarNotText && d.Field == "type"));
    }

    [Theory]
    [InlineData("Read me.\n")]
    [InlineData("---\ntitle: Readme\ngenerated: invalid\nresource: absent.sql\n---\n[broken](absent.md)\n")]
    public void A_non_concept_is_one_warning_and_the_bundle_conforms(string text)
    {
        using var tmp = new TempDir();
        tmp.Write("README.md", text);
        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal(DiagnosticCode.MissingType, diagnostic.Code);
        Assert.Equal(BundleKey.Parse("README.md"), diagnostic.Key);
        Assert.True(report.IsConformant);
        Assert.Equal(0, OkfCli.Run(["validate", tmp.Path], TextReader.Null, TextWriter.Null, TextWriter.Null));
    }

    [Theory]
    [InlineData("\uFEFF---", DiagnosticCode.FrontmatterFenceNotAtColumn0)]
    [InlineData("  ---", DiagnosticCode.FrontmatterFenceNotAtColumn0)]
    [InlineData("--- \t", DiagnosticCode.FrontmatterFenceTrailingBlanks)]
    public void A_displaced_opening_fence_is_named(string opening, DiagnosticCode code)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", opening + "\ntype: T\n---\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.True(bundle.IsEmpty);
        Assert.Equal(NonConceptReason.NoFrontmatter, Assert.Single(bundle.NonConceptFiles).Reason);
        var report = BundleValidator.Validate(bundle);
        Assert.Equal(2, report.Diagnostics.Count);
        Assert.Contains(report.Diagnostics, d => d.Code == DiagnosticCode.MissingType);
        Assert.Contains(report.Diagnostics, d => d.Code == code);
        Assert.All(report.Diagnostics, d =>
        {
            Assert.Equal(Severity.Warning, d.Severity);
            Assert.Equal(BundleKey.Parse("a.md"), d.Key);
        });
    }

    [Theory]
    [InlineData(new byte[] { 0x63, 0x61, 0x66, 0xE9 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x52, 0, 0x65, 0 })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x2D, 0x2D, 0x2D, 0x0A, 0xFF })]
    public void A_non_utf8_file_without_an_opening_fence_is_skipped(byte[] bytes)
    {
        using var tmp = new TempDir();
        File.WriteAllBytes(tmp.Write("README.md", ""), bytes);
        tmp.Write("z.md", "---\ntype: T\n---\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(1, bundle.Count);
        var file = Assert.Single(bundle.NonConceptFiles);
        Assert.Equal(BundleKey.Parse("README.md"), file.Key);
        Assert.Equal(NonConceptReason.NotUtf8, file.Reason);
        Assert.Empty(bundle.ParseProblems);
        var diagnostic = Assert.Single(BundleValidator.Validate(bundle).Diagnostics, d => d.Key == file.Key);
        Assert.Equal(DiagnosticCode.NotUtf8, diagnostic.Code);
        Assert.Null(diagnostic.Field);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
    }

    public static TheoryData<string, byte[]> InvalidUtf8AfterTheFence() => new()
    {
        { "immediately after LF", [.. "---\n"u8, 0xFF] },
        { "inside frontmatter after a lone CR", [.. "---\rtype: "u8, 0xFF, .. "\r---\r"u8] },
        { "lone surrogate in the body after CRLF", [.. "---\r\ntype: T\r\n---\r\n"u8, 0xED, 0xA0, 0x80] },
        { "overlong sequence in the body", [.. "---\ntype: T\n---\n"u8, 0xC0, 0xAF] },
        { "truncated sequence at EOF", [.. "---\ntype: T\n---\nBody "u8, 0xF0, 0x9F, 0x92] },
    };

    [Theory]
    [MemberData(nameof(InvalidUtf8AfterTheFence))]
    [InlineData("10 MiB of garbage", null)]
    public async Task Invalid_utf8_after_the_fence_is_a_parse_error_and_loading_continues(string input, byte[]? bytes)
    {
        if (bytes is null)
        {
            bytes = new byte[10 * 1024 * 1024];
            bytes.AsSpan().Fill(0xFF);
            "---\n"u8.CopyTo(bytes);
        }

        using var tmp = new TempDir();
        File.WriteAllBytes(tmp.Write("a.md", ""), bytes);
        tmp.Write("y.md", "---\ntype: T\ntitle: Y\ndescription: Y\nresource: https://example.com\ntags: [y]\n---\n[a](a.md)\n");
        tmp.Write("z.md", "---\ntype: T\ntitle: Z\ndescription: Z\nresource: https://example.com\ntags: [z]\n---\n");
        var key = BundleKey.Parse("a.md");
        var provider = new FileSystemBundleProvider(tmp.Path);

        Check(Bundle.Load(tmp.Path));
        // The asynchronous loader also prefetches concepts in parallel.
        Check(await Bundle.LoadAsync(provider));
        Assert.Equal(1, OkfCli.Run(["validate", tmp.Path], TextReader.Null, TextWriter.Null, TextWriter.Null));

        void Check(Bundle bundle)
        {
            Assert.Equal(["y", "z"], bundle.Concepts.Select(c => c.Id.ToString()));
            var link = Assert.Single(bundle.LinksFrom(ConceptId.Parse("y")));
            Assert.True(link.TargetIsNonConceptFile, input);
            Assert.Empty(bundle.BrokenLinks());
            var file = Assert.Single(bundle.NonConceptFiles);
            Assert.Equal(key, file.Key);
            Assert.Equal(NonConceptReason.NotUtf8, file.Reason);
            Assert.Equal(key, Assert.Single(bundle.ParseProblems).Key);

            var report = BundleValidator.Validate(bundle);
            var diagnostic = Assert.Single(report.Diagnostics);
            Assert.Equal(key, diagnostic.Key);
            Assert.Equal(DiagnosticCode.NotUtf8, diagnostic.Code);
            Assert.Equal(Severity.Error, diagnostic.Severity);
            Assert.Null(diagnostic.Field);
            Assert.False(report.IsConformant);
        }
    }

    [Theory]
    [InlineData("Meeting notes.md")]
    [InlineData("café.md")]
    [InlineData("-draft.md")]
    public void A_non_concept_whose_name_is_no_concept_id_does_not_affect_conformance(string name)
    {
        // §3.2: a file without `type` is not a concept and does not affect conformance, whatever its name.
        using var tmp = new TempDir();
        tmp.Write(name, "Read me.\n");

        var bundle = Bundle.Load(tmp.Path);

        Assert.Empty(bundle.ParseProblems);
        Assert.Equal(name, Assert.Single(bundle.NonConceptFiles).Key.ToString());
        Assert.True(BundleValidator.Validate(bundle).IsConformant);
    }

    [Fact]
    public void Reserved_files_are_never_listed()
    {
        using var tmp = new TempDir();
        foreach (var key in new[] { "index.md", "log.md", "nested/index.md", "nested/log.md" })
        {
            tmp.Write(key, "---\ntype: T\n---\n");
        }

        var bundle = Bundle.Load(tmp.Path);
        Assert.Empty(bundle.Concepts);
        Assert.Empty(bundle.NonConceptFiles);
    }

    [Fact]
    public void A_bundle_of_non_concepts_only_is_conformant()
    {
        using var tmp = new TempDir();
        tmp.Write("README.md", "Read me.\n");
        tmp.Write("AGENTS.md", "Agent instructions.\n");
        tmp.Write("SKILL.md", "---\ntitle: Skill\n---\n");
        var bundle = Bundle.Load(tmp.Path);
        Assert.Equal(0, bundle.Count);
        Assert.True(bundle.IsEmpty);
        var report = BundleValidator.Validate(bundle);
        Assert.True(report.IsConformant);
        Assert.Equal(3, report.WarningCount);
        Assert.All(report.Diagnostics, d => Assert.Equal(DiagnosticCode.MissingType, d.Code));
        Assert.Equal(0, OkfCli.Run(["validate", tmp.Path], TextReader.Null, TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void A_reload_moves_a_file_between_the_two_lists()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\ntype: T\n---\n");
        using var handle = new BundleHandle(new FileSystemBundleProvider(tmp.Path), refreshPolicy: BundleRefreshPolicy.Manual);
        var initial = handle.Current;
        Assert.Single(initial.Concepts);
        Assert.Empty(initial.NonConceptFiles);

        tmp.Write("a.md", "Read me.\n");
        Assert.Same(initial, handle.Current);
        var nonConcept = handle.Refresh();
        Assert.Empty(nonConcept.Concepts);
        Assert.Single(nonConcept.NonConceptFiles);
        Assert.Null(nonConcept.Get(ConceptId.Parse("a")));

        tmp.Write("a.md", "---\ntype: T\n---\n");
        var concept = handle.Refresh();
        Assert.Single(concept.Concepts);
        Assert.Empty(concept.NonConceptFiles);
        Assert.NotNull(concept.Get(ConceptId.Parse("a")));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(1, true)]
    [InlineData(4, true)]
    public async Task Async_reads_continue_after_non_utf8_non_concepts_and_keep_the_memory_charge(int degree, bool bounded)
    {
        using var tmp = new TempDir();
        var provider = new FileSystemBundleProvider(tmp.Path);
        // Even a fence with trailing blanks is not an exact opening fence (design §4.7).
        byte[] bytes = [.. "--- \n"u8, 0xE9];
        File.WriteAllBytes(tmp.Write("a.md", ""), bytes);
        const string text = "---\ntype: null\nextra: [one, two, three]\n---\n[link](missing.md)\n";
        tmp.Write("b.md", text);
        tmp.Write("z.md", "---\ntype: T\n---\n");
        var options = new BundleLoadOptions
        {
            Limits = BundleLimits.Default with { MaxConcurrentRequests = degree },
            MemoryCeilingBytes = bounded ? 10_000 : null,
        };

        var bundle = await Bundle.LoadAsync(provider, options);

        Assert.Equal("z", Assert.Single(bundle.Concepts).Id.ToString());
        Assert.Equal(["a.md", "b.md"], bundle.NonConceptFiles.Select(f => f.Key.ToString()));
        Assert.Equal([NonConceptReason.NotUtf8, NonConceptReason.NoType], bundle.NonConceptFiles.Select(f => f.Reason));
        var concept = bundle.Concepts[0];
        var expected = SnapshotMemory.OfObject(bytes.Length) + SnapshotMemory.OfName(BundleKey.Parse("a.md"), provider.Location)
            + SnapshotMemory.OfText(text) + SnapshotMemory.OfName(BundleKey.Parse("b.md"), provider.Location)
            + SnapshotMemory.OfText("---\ntype: T\n---\n") + SnapshotMemory.OfName(BundleKey.Parse("z.md"), provider.Location)
            + SnapshotMemory.OfFrontmatter(concept.Document) + SnapshotMemory.OfNonConceptFiles(2)
            + SnapshotMemory.OfListing(provider.Enumerate(null, BundleLimits.Default).ToArray(), 3);
        Assert.Equal(expected, bundle.EstimatedMemoryBytes);
    }
}
