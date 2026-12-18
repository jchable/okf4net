// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Yaml;

namespace OKF4net.Tests;

public class RootIndexMetadataTests
{
    private const string MetadataBlock = "---\nokf_version: '0.2'\ntitle: Retail analytics\ndescription: Scope of the bundle.\nlicense: CC-BY-4.0\nx-acme-team: finance\nowner: [ops, data]\n---\n";
    private const string Listing = "# Listing\n";
    private const string Concept = "---\ntype: Note\ntitle: A\ndescription: a.\n---\nBody.\n";
    private const string Regenerated = "\n# Note\n\n* [A](a.md) - a.\n";

    [Fact]
    public void A_root_index_with_title_description_license_and_extension_keys_is_valid()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", MetadataBlock + Listing);
        var bundle = Bundle.Load(tmp.Path);

        Assert.Empty(BundleValidator.Validate(bundle).Diagnostics);
        Assert.Empty(bundle.Concepts);
    }

    [Theory]
    [InlineData("\n", "'0.2'")]
    [InlineData("\r\n", "0.20")]
    [InlineData("\r", "\"0.2\"")]
    public void Regenerate_keeps_the_whole_root_frontmatter_byte_for_byte(string eol, string version)
    {
        using var tmp = new TempDir();
        var block = $"---\n# pinned metadata\nokf_version: {version}  # keep spelling\ntitle: &title 'Retail analytics'\ndescription: |-\n  A scope.\nlicense: MIT\nx-acme-title: *title\nx-acme-nested: {{scope: [one, 'two']}} # keep me\n---\n"
            .Replace("\n", eol, StringComparison.Ordinal);
        var root = tmp.Write("index.md", block + Listing);
        tmp.Write("a.md", Concept);

        Assert.Equal(0, TestPaths.Run(["index", tmp.Path]).Code);
        var expected = block + Regenerated.Replace("\n", eol, StringComparison.Ordinal);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(root));
    }

    [Theory]
    [InlineData("title: 'Retail analytics' # keep me\nx-acme-id: 007\n")]
    [InlineData("{} # keep the empty mapping\n")]
    public void Regenerate_keeps_a_root_without_okf_version(string yaml)
    {
        using var tmp = new TempDir();
        var block = $"---\n{yaml}---\n";
        var root = tmp.Write("index.md", block + Listing);
        tmp.Write("a.md", Concept);

        Assert.Contains(root, IndexGenerator.RegenerateIndexes(tmp.Path));
        Assert.Equal(block + Regenerated, File.ReadAllText(root));
        Assert.Null(Bundle.Load(tmp.Path).OkfVersion);
    }

    [Theory]
    [InlineData("\n---\ntitle: keep\n---\n")]
    [InlineData("\r--- # opening\r'x-acme-key': keep\r")]
    [InlineData("\r\n\uFEFF---\r\n{future: keep}\r\n---\r\n")]
    [InlineData("\n---\n? [a, b]\n: keep\n---\n")]
    [InlineData("\n---\n%YAML 1.2\n--- # YAML document start\n{future: keep}\n---\n")]
    [InlineData("\n---\n  x: \"hello\n    ---\n    world\"\n--- # closing\n")]
    [InlineData("\n---\ngarbage\n")]
    [InlineData("\n--- trailing text\n")]
    [InlineData("\uFEFF\r\n\r--- trailing text\r")]
    public void A_demoted_frontmatter_block_with_any_key_is_not_turned_into_body(string block)
    {
        using var tmp = new TempDir();
        var root = tmp.Write("index.md", block + Listing);
        tmp.Write("a.md", Concept);
        var bytes = File.ReadAllBytes(root);

        var result = TestPaths.Run(["index", tmp.Path]);

        Assert.Contains("the existing index.md was left as it is: line ", result.Out);
        Assert.Equal(bytes, File.ReadAllBytes(root));
    }

    [Theory]
    [InlineData("tick `here", "`later", "\\`later")]
    [InlineData("<a title='", "'>", "'\\>")]
    [InlineData("A &amp; B", "<!-- comment &amp; [Extra](elsewhere.md)", "\\<!-- comment \\&amp; \\[Extra\\](elsewhere.md)")]
    public void Generated_index_entries_treat_titles_and_descriptions_as_literal_text(string title, string description, string escapedDescription)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", $"---\ntype: Note\ntitle: '{title.Replace("'", "''", StringComparison.Ordinal)}'\ndescription: '{description.Replace("'", "''", StringComparison.Ordinal)}'\n---\n");

        IndexGenerator.RegenerateIndexes(tmp.Path);

        var index = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        var link = Assert.Single(LinkScanner.ExtractLinks(index));
        Assert.Equal("a.md", link.Target);
        Assert.Equal(title, Internal.MarkdownHeadingText.Unescape(link.Text));
        Assert.EndsWith($" - {escapedDescription}\n", index);
        Assert.DoesNotContain(BundleValidator.Validate(Bundle.Load(tmp.Path)).Diagnostics,
            diagnostic => diagnostic.Code == DiagnosticCode.IndexEntryNotALink);
    }

    [Fact]
    public void A_subdirectory_index_with_an_empty_mapping_block_is_flagged()
    {
        using var tmp = new TempDir();
        tmp.Write("sub/index.md", "---\n{}\n---\n" + Listing);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Equal(DiagnosticCode.IndexHasFrontmatter, Assert.Single(report.Of(Severity.Error)).Code);
        Assert.False(report.IsConformant);
    }

    [Fact]
    public void Bundle_Metadata_exposes_title_description_license_extensions()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", MetadataBlock + Listing);
        tmp.Write("a.md", "---\ntype: Note\n---\n");
        var bundle = Bundle.Load(tmp.Path);
        tmp.Write("index.md", "---\ntitle: Changed after load\n---\n" + Listing);

        var metadata = bundle.Metadata;
        Assert.Equal(bundle.OkfVersion, metadata.OkfVersion);
        Assert.Equal("Retail analytics", metadata.Title);
        Assert.Equal("Scope of the bundle.", metadata.Description);
        Assert.Equal("CC-BY-4.0", metadata.License);
        var extensions = metadata.Extensions;
        Assert.Equal(2, extensions.Count);
        Assert.Equal("finance", extensions.Get("x-acme-team")?.AsString());
        Assert.IsType<YamlSequence>(extensions.Get("owner"));
        Assert.Null(Assert.Single(bundle.Concepts).Document.Frontmatter.Get("x-acme-team"));
    }

    [Fact]
    public void The_memory_ceiling_counts_root_metadata_retained_by_the_bundle()
    {
        var storage = new InMemoryBundleProvider();
        storage.Add("index.md", $"---\nx-example: '{new string('x', 4096)}'\n---\n" + Listing);
        var options = new BundleLoadOptions { MemoryCeilingBytes = 256 };

        Assert.True(Bundle.Load(storage).EstimatedMemoryBytes > options.MemoryCeilingBytes);
        var exception = Assert.Throws<BundleLoadException>(() => Bundle.Load(storage, options));
        Assert.IsType<BundleMemoryCeilingExceededException>(exception.InnerException);
    }

    [Theory]
    [InlineData("./legal/terms%20and%20conditions.txt", false)]
    [InlineData("/legal/terms%20and%20conditions.txt#notice", false)]
    [InlineData("LICENSE", false)]
    [InlineData("MIT OR (Apache-2.0 AND GPL-2.0+ WITH Classpath-exception-2.0)", false)]
    [InlineData("DocumentRef-local:LicenseRef-custom", false)]
    [InlineData("Future-License-1.0", false)]
    [InlineData("legal/missing.txt", true)]
    [InlineData("./legal", true)]
    [InlineData("../outside.txt", true)]
    [InlineData("%2e%2e/outside.txt", true)]
    [InlineData("https://example.test/MIT", true)]
    [InlineData("garbage and punctuation !", true)]
    [InlineData("MIT OR (Apache-2.0 AND)", true)]
    [InlineData("MIT +", true)]
    [InlineData("(MIT OR Apache-2.0) WITH Classpath-exception-2.0", true)]
    [InlineData("MIT OR OR", true)]
    [InlineData("LicenseRef-", true)]
    [InlineData("MIT WITH DocumentRef-local:LicenseRef-custom", true)]
    public void License_is_a_path_or_an_spdx_expression_or_warned(string license, bool warning)
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", $"---\nlicense: '{license}'\n---\n" + Listing);
        tmp.Write("legal/terms and conditions.txt", "Terms.");
        tmp.Write("LICENSE", "Terms.");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        if (warning)
        {
            var diagnostic = Assert.Single(report.Diagnostics);
            Assert.Equal(Severity.Warning, diagnostic.Severity);
            Assert.Equal(DiagnosticCode.InvalidBundleLicense, diagnostic.Code);
            Assert.Equal("license", diagnostic.Field);
        }
        else
        {
            Assert.Empty(report.Diagnostics);
        }

        Assert.True(report.IsConformant);
    }

    [Theory]
    [InlineData("okf_version", "[0.2]", DiagnosticCode.BundleMetadataNotText)]
    [InlineData("title", "17", DiagnosticCode.ScalarNotText)]
    [InlineData("description", "{a: b}", DiagnosticCode.BundleMetadataNotText)]
    [InlineData("license", "false", DiagnosticCode.ScalarNotText)]
    public void A_root_metadata_value_of_the_wrong_shape_warns(string key, string value, DiagnosticCode code)
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", $"---\n{key}: {value}\n---\n" + Listing);

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal(key, diagnostic.Field);
        Assert.Equal(code, diagnostic.Code);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Info_shows_metadata_when_present()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", MetadataBlock + Listing);

        var output = TestPaths.Run(["info", tmp.Path]);
        Assert.Equal(0, output.Code);
        Assert.Contains("okf_version: 0.2\n", output.Out);
        Assert.Contains("title: Retail analytics\n", output.Out);
        Assert.Contains("description: Scope of the bundle.\n", output.Out);
        Assert.Contains("license: CC-BY-4.0\n", output.Out);
        Assert.Contains("x-acme-team: finance", output.Out);

        var json = TestPaths.Run(["info", tmp.Path, "--json"]);
        Assert.Equal(0, json.Code);
        using var parsed = JsonDocument.Parse(json.Out);
        var info = parsed.RootElement;
        Assert.Equal("0.2", info.GetProperty("okfVersion").GetString());
        Assert.Equal("Retail analytics", info.GetProperty("title").GetString());
        Assert.Equal("Scope of the bundle.", info.GetProperty("description").GetString());
        Assert.Equal("CC-BY-4.0", info.GetProperty("license").GetString());
        Assert.Contains("x-acme-team: finance", info.GetProperty("extensions").GetString());
    }
}
