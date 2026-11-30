// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Catalog;
using OKF4net.Catalog.S3;

namespace OKF4net.Tests.Providers.S3.Integration;

/// <summary>#239 acceptance: a catalog source on a real store answers as the same bundle on the filesystem.</summary>
[Trait("Category", "S3Integration")]
[Collection(StoreCollection.Name)]
public class S3CatalogTests(StoreFixture fx)
{
    private S3CatalogConnection Connection(Uri endpoint) => new()
    {
        Credentials = fx.Credentials,
        ServiceUrl = endpoint,
        ForcePathStyle = true,
        AllowInsecureHttp = true,
        RequestTimeout = TimeSpan.FromSeconds(60),
    };

    private static FileKnowledgeCatalog Open(TempDir root, string source, params IBundleProviderFactory[] factories)
    {
        root.Write("catalog.json", $$"""{ "version": 1, "sources": [ {{source}} ] }""");
        return new FileKnowledgeCatalog(new KnowledgeCatalogOptions
        {
            CatalogFilePath = Path.Combine(root.Path, "catalog.json"),
            CatalogRoot = root.Path,
            WatchForChanges = false,
            ProviderFactories = factories,
        });
    }

    private static string Remote(string bucket, string prefix) =>
        $$"""{ "id": "kb", "provider": "s3", "settings": { "bucket": "{{bucket}}", "prefix": "{{prefix}}" } }""";

    [SkippableFact]
    public async Task A_catalog_search_over_the_store_answers_as_over_the_filesystem()
    {
        Skip.If(fx.SkipReason is not null, fx.SkipReason);
        var local = Path.Combine(TestPaths.RepoRoot(), "bundles", "acme_retail");
        await fx.UploadDirectoryAsync(local, "t-catalog");
        using var files = new TempDir();
        foreach (var file in Directory.EnumerateFiles(local, "*", SearchOption.AllDirectories))
        {
            files.Write(Path.Combine("kb", Path.GetRelativePath(local, file)), File.ReadAllText(file));
        }

        using var fromFiles = Open(files, """{ "id": "kb", "path": "./kb" }""");
        using var factory = new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection> { ["store"] = Connection(fx.Endpoint) });
        using var remote = new TempDir();
        using var fromStore = Open(remote, Remote(StoreFixture.Bucket, "t-catalog"), factory);

        foreach (var query in new[] { "orders", "revenue", "no-such-word-anywhere" })
        {
            var expected = await new GroupedKnowledgeResolver(fromFiles).SearchAsync(new KnowledgeQuery(query));
            var actual = await new GroupedKnowledgeResolver(fromStore).SearchAsync(new KnowledgeQuery(query));

            Assert.Equal(expected.Passages, actual.Passages);
            Assert.Equal(expected.Diagnostics, actual.Diagnostics);
        }
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_missing_bucket_or_an_unreachable_store_costs_the_source_and_names_no_storage(bool unreachable)
    {
        Skip.If(fx.SkipReason is not null, fx.SkipReason);
        var endpoint = unreachable ? new Uri("http://127.0.0.1:9") : fx.Endpoint;
        using var factory = new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection> { ["store"] = Connection(endpoint) });
        using var root = new TempDir();
        using var catalog = Open(root, Remote("acme-private-knowledge", "kb"), factory);

        var result = await new GroupedKnowledgeResolver(catalog).SearchAsync(new KnowledgeQuery("orders"));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(KnowledgeDiagnosticCode.SourceUnavailable, diagnostic.Code);
        Assert.DoesNotContain("acme-private-knowledge", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(endpoint.Authority, diagnostic.Message, StringComparison.Ordinal);
    }
}
