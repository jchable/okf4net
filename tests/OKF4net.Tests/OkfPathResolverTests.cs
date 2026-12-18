// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

public class OkfPathResolverTests
{
    private static readonly BundleKey FileKey = BundleKey.Parse("computations/revenue.md");

    [Fact]
    public void A_bare_path_resolves_from_the_folder_of_its_file()
    {
        AssertCandidate("references/query.sql", "computations/references/query.sql");
    }

    [Fact]
    public void A_leading_slash_resolves_from_the_root()
    {
        AssertCandidate(" /references/query.sql ", "references/query.sql");
    }

    [Theory]
    [InlineData("https:example.test/x")]
    [InlineData("urn:x")]
    [InlineData("C:/x")]
    [InlineData("//host")]
    [InlineData("a:b.md")]
    [InlineData("  git+ssh://host/x")]
    public void Every_uri_scheme_is_external(string value)
    {
        var (bundle, store) = Load();
        bundle.TryResolveResourceKey(Assert.Single(bundle.Concepts), value, out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Url, status);
        Assert.Null(key);
        Assert.Empty(store.Calls);
    }

    [Theory]
    [InlineData("../../secret.sql")]
    [InlineData("%2e%2e/%2e%2e/secret.sql")]
    [InlineData("/%2e%2e/secret.sql")]
    public void A_value_escaping_the_root_is_outside_and_never_read(string value)
    {
        var (bundle, store) = Load();
        AssertRefusedWithoutProviderAccess(bundle, store, value);
    }

    [Fact]
    public void Percent_decoding_is_per_segment_before_the_escape_check()
    {
        AssertCandidate("%2e%2e/my%20query.sql", "my query.sql");
        AssertCandidate("/r%C3%A9f/%252e%252e.sql", "réf/%2e%2e.sql");
        AssertCandidate("./a:b.md", "computations/a:b.md");
        AssertCandidate("a%3Ab.md", "computations/a:b.md");
    }

    [Theory]
    [InlineData("%2F")]
    [InlineData("%00")]
    [InlineData("%")]
    [InlineData("%zz")]
    [InlineData("%C3%28")]
    [InlineData("..%2f..")]
    [InlineData("%5C")]
    [InlineData("%C2%85/..")]
    public void A_malformed_or_forbidden_segment_never_reaches_the_provider(string value)
    {
        var (bundle, store) = Load();
        AssertRefusedWithoutProviderAccess(bundle, store, value);
    }

    [Theory]
    [InlineData("query.sql?rev=1#heading", "computations/query.sql")]
    [InlineData("/query.sql#heading?ignored", "query.sql")]
    [InlineData("/query%3F%23.sql?ignored", "query?#.sql")]
    public void Fragment_and_query_are_not_part_of_the_path(string value, string expected)
    {
        AssertCandidate(value, expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"0.2\"")]
    [InlineData("\"0.1\"")]
    [InlineData("0.2")]
    [InlineData("0.1")]
    [InlineData("0.20")] // YAML numbers 0.20 and 0.2 are equal.
    [InlineData("0")]
    public void The_root_fallback_applies_to_path_fields_in_a_bundle_declaring_0_2_or_none(string? version)
    {
        var (bundle, store) = Load(version);
        bundle.TryResolveResourceKey(Assert.Single(bundle.Concepts), "references/x.sql", out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Resolved, status);
        Assert.Equal(BundleKey.Parse("references/x.sql"), key);
        Assert.Equal(["exists computations/references/x.sql", "exists references/x.sql"], store.Calls);
    }

    [Theory]
    [InlineData("\"0.3\"")]
    [InlineData("\"0.20\"")]
    [InlineData("0.3")]
    [InlineData("\"0.2.1\"")]
    [InlineData("\"0.10\"")]
    [InlineData("future")]
    [InlineData("[0.2]")]
    [InlineData("[0.2")]
    public void The_root_fallback_is_off_for_0_3_and_for_an_unreadable_version(string version)
    {
        var (bundle, store) = Load(version);
        bundle.TryResolveResourceKey(Assert.Single(bundle.Concepts), "references/x.sql", out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Missing, status);
        Assert.Null(key);
        Assert.Equal(["exists computations/references/x.sql"], store.Calls);
    }

    [Fact]
    public void The_root_fallback_never_applies_to_a_value_with_a_leading_slash_or_when_the_folder_candidate_escapes()
    {
        var (bundle, store) = Load("\"0.2\"");
        bundle.TryResolveResourceKey(Assert.Single(bundle.Concepts), "/missing.sql", out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Missing, status);
        Assert.Null(key);
        Assert.Equal(["exists missing.sql"], store.Calls);

        store.ClearCalls();
        AssertRefusedWithoutProviderAccess(bundle, store, "%2e%2e/%2e%2e/references/x.sql");
    }

    [Fact]
    public void Oversized_paths_and_deep_traversal_never_reach_the_provider()
    {
        var (bundle, store) = Load();
        AssertRefusedWithoutProviderAccess(bundle, store, new string('a', 100_000));
        AssertRefusedWithoutProviderAccess(bundle, store, string.Concat(Enumerable.Repeat("../", 10_000)) + "secret.sql");
    }

    [Fact]
    public void Encoded_paths_keep_case_and_unicode_spelling_and_obey_native_policy()
    {
        var store = new InMemoryBundleProvider()
            .Add(FileKey.ToString(), "---\ntype: Note\n---\n")
            .Add("Case.sql", "upper")
            .Add("case.sql", "lower")
            .Add("é.sql", "NFC")
            .Add("e\u0301.sql", "NFD");
        var bundle = Bundle.Load(store);
        var concept = Assert.Single(bundle.Concepts);
        foreach (var (value, expected) in new[] { ("/Case.sql", "upper"), ("/case.sql", "lower"), ("/%C3%A9.sql", "NFC"), ("/e%CC%81.sql", "NFD") })
        {
            bundle.TryResolveResourceKey(concept, value, out var key, out var status);
            Assert.Equal(ResourceResolutionStatus.Resolved, status);
            Assert.Equal(expected, bundle.ReadResourceText(key!));
        }

        var windows = new InMemoryBundleProvider(BundleKeyConstraintSets.Windows | BundleKeyConstraints.WindowsReservedNames)
            .Add(FileKey.ToString(), "---\ntype: Note\n---\n");
        var windowsBundle = Bundle.Load(windows);
        windows.ClearCalls();
        AssertRefusedWithoutProviderAccess(windowsBundle, windows, "/%43ON.sql");
    }

    [Theory]
    [InlineData("\u00a0query.sql", "computations/\u00a0query.sql")]
    [InlineData("/query.sql\u00a0", "query.sql\u00a0")]
    [InlineData("\r\n /query.sql\u3000\t ", "query.sql\u3000")]
    public void Only_ascii_edge_whitespace_is_trimmed(string value, string expected)
    {
        AssertCandidate(value, expected);
        var bundle = Bundle.Load(new InMemoryBundleProvider()
            .Add(FileKey.ToString(), "---\ntype: Note\n---\n")
            .Add(expected, "query"));
        bundle.TryResolveResourceKey(Assert.Single(bundle.Concepts), value, out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Resolved, status);
        Assert.Equal("query", bundle.ReadResourceText(Assert.IsType<BundleKey>(key)));
    }

    [Theory]
    [InlineData("/x.md/.")]
    [InlineData("/x.md/placeholder/..")]
    [InlineData("/x.md/.?q#f")]
    [InlineData("/x.md/placeholder/%2E%2e#f?q")]
    public void Terminal_dot_segments_never_resolve_to_a_file_in_a_path_field(string path)
    {
        var bundle = Bundle.Load(new InMemoryBundleProvider()
            .Add(FileKey.ToString(), $"---\ntype: Note\nresource: \"{path}\"\n---\n")
            .Add("x.md", "---\ntype: Note\n---\n"));
        var source = bundle.Get(ConceptId.Parse("computations/revenue"))!;

        bundle.TryResolveResourceKey(source, path, out var key, out var status);
        Assert.Null(key);
        Assert.Equal(ResourceResolutionStatus.Missing, status);
        Assert.Empty(bundle.LinksFrom(source.Id));
    }

    private static void AssertCandidate(string value, string expected)
    {
        Assert.Equal(ResourceKeyOutcome.Candidate, ResourceKeyResolver.Resolve(FileKey, value, out var key));
        Assert.Equal(BundleKey.Parse(expected), key);
    }

    private static void AssertRefusedWithoutProviderAccess(Bundle bundle, InMemoryBundleProvider store, string value)
    {
        bundle.TryResolveResourceKey(Assert.Single(bundle.Concepts), value, out var key, out var status);
        Assert.Equal(ResourceResolutionStatus.Unsafe, status);
        Assert.Null(key);
        Assert.Empty(store.Calls);
    }

    private static (Bundle Bundle, InMemoryBundleProvider Store) Load(string? version = null)
    {
        var store = new InMemoryBundleProvider()
            .Add(FileKey.ToString(), "---\ntype: Note\n---\n")
            .Add("references/x.sql", "root query");
        if (version is not null)
        {
            store.Add("index.md", $"---\nokf_version: {version}\n---\n# Index\n");
        }

        var bundle = Bundle.Load(store);
        store.ClearCalls();
        return (bundle, store);
    }
}
