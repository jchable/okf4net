// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using OKF4net.Catalog;
using OKF4net.Catalog.EmbeddedResources;
using OKF4net.Providers.EmbeddedResources;

namespace OKF4net.Tests.Catalog;

/// <summary>#236: <c>"provider": "embedded"</c> in <c>catalog.json</c>.</summary>
public sealed class EmbeddedBundleProviderFactoryTests
{
    /// <summary>This assembly embeds <c>bundles/acme_retail</c> under the prefix <c>acme_retail</c>.</summary>
    private static readonly Assembly Bundled = typeof(EmbeddedBundleProviderFactoryTests).Assembly;

    private static readonly string BundledName = Bundled.GetName().Name!;

    private static FileKnowledgeCatalog Open(TempDir root, string sourceJson, params IBundleProviderFactory[] factories)
    {
        root.Write("catalog.json", $$"""{ "version": 1, "sources": [ {{sourceJson}} ] }""");
        return new FileKnowledgeCatalog(new KnowledgeCatalogOptions
        {
            CatalogFilePath = Path.Combine(root.Path, "catalog.json"),
            CatalogRoot = root.Path,
            WatchForChanges = false,
            ProviderFactories = factories,
        });
    }

    private static string Embedded(string settings) => $$"""{ "id": "retail", "provider": "embedded", "settings": { {{settings}} } }""";

    private static async Task<KnowledgeContext> Search(IKnowledgeCatalog catalog, string text) =>
        await new GroupedKnowledgeResolver(catalog).SearchAsync(new KnowledgeQuery(text));

    [Fact]
    public void It_serves_the_embedded_type_and_accepts_a_prefix_and_an_assembly_only()
    {
        var factory = new EmbeddedBundleProviderFactory(Bundled);

        Assert.Equal("embedded", factory.ProviderType);
        Assert.Equal(["assembly", "prefix"], factory.AcceptedSettings.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("orders")]
    [InlineData("revenue")]
    [InlineData("no-such-word-anywhere")]
    public async Task A_search_answers_as_it_does_over_the_same_bundle_on_the_filesystem(string query)
    {
        using var files = new TempDir();
        Copy(Path.Combine(TestPaths.RepoRoot(), "bundles", "acme_retail"), Path.Combine(files.Path, "retail"));
        using var fromFiles = Open(files, """{ "id": "retail", "path": "./retail" }""");
        using var embedded = new TempDir();
        using var fromAssembly = Open(embedded, Embedded("\"prefix\": \"acme_retail\""), new EmbeddedBundleProviderFactory(Bundled));

        var expected = await Search(fromFiles, query);
        var actual = await Search(fromAssembly, query);

        Assert.Equal(expected.Passages, actual.Passages);
        Assert.Equal(expected.Diagnostics, actual.Diagnostics);
    }

    [Theory]
    [InlineData("\"prefix\": \"no-such-bundle\"")]
    [InlineData("\"assembly\": \"OKF4net.Tests\"")] // no prefix
    [InlineData("\"prefix\": \"acme_retail\", \"assembly\": \"System.Private.CoreLib\"")] // never loaded by name
    public void A_source_that_cannot_be_served_is_a_provider_unavailable_diagnostic(string settings)
    {
        using var root = new TempDir();

        var rejected = Assert.Throws<CatalogException>(() => Open(root, Embedded(settings), new EmbeddedBundleProviderFactory(Bundled)));

        Assert.Contains($"[{CatalogDiagnosticCode.ProviderUnavailable}]", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reload_naming_an_unknown_prefix_keeps_the_previous_snapshot()
    {
        using var root = new TempDir();
        using var catalog = Open(root, Embedded("\"prefix\": \"acme_retail\""), new EmbeddedBundleProviderFactory(Bundled));
        root.Write("catalog.json", $$"""{ "version": 1, "sources": [ {{Embedded("\"prefix\": \"gone\"")}} ] }""");

        var snapshot = await catalog.ReloadAsync();

        Assert.Equal(1, snapshot.Generation);
        Assert.Equal(CatalogDiagnosticCode.ProviderUnavailable, Assert.Single(catalog.LastReloadDiagnostics).Code);
        Assert.NotEmpty((await Search(catalog, "orders")).Passages);
    }

    [Fact]
    public void A_setting_it_does_not_accept_is_rejected_before_anything_is_created()
    {
        using var root = new TempDir();

        var rejected = Assert.Throws<CatalogException>(() => Open(
            root, Embedded("\"prefix\": \"acme_retail\", \"path\": \"/etc\""), new EmbeddedBundleProviderFactory(Bundled)));

        Assert.Contains($"[{CatalogDiagnosticCode.IllegalSetting}]", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_several_assemblies_the_manifest_has_to_say_which()
    {
        // Never "the only one that has the prefix": adding an assembly must not change what a
        // manifest means without a word.
        var factory = new EmbeddedBundleProviderFactory(Bundled, typeof(Bundle).Assembly);

        Assert.Throws<ArgumentException>(() => factory.Create(Source(("prefix", "acme_retail"))));
        var provider = factory.Create(Source(("prefix", "acme_retail"), ("assembly", BundledName)));

        Assert.IsType<EmbeddedResourceBundleProvider>(provider);
        Assert.False(string.IsNullOrWhiteSpace(provider.Id));
        Assert.Equal(provider.Id, factory.Create(Source(("prefix", "acme_retail"), ("assembly", BundledName))).Id);
    }

    [Fact]
    public void The_host_has_to_hand_over_a_list_of_distinct_assemblies()
    {
        Assert.Throws<ArgumentException>(() => new EmbeddedBundleProviderFactory());
        Assert.Throws<ArgumentNullException>(() => new EmbeddedBundleProviderFactory(null!));
        Assert.Throws<ArgumentException>(() => new EmbeddedBundleProviderFactory(Bundled, null!));
        Assert.Throws<ArgumentException>(() => new EmbeddedBundleProviderFactory(Bundled, Bundled));
    }

    [Fact]
    public void The_package_references_only_the_catalog_the_embedded_provider_the_core_and_the_bcl()
    {
        var references = typeof(EmbeddedBundleProviderFactory).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        Assert.Equal(["OKF4net", "OKF4net.Catalog", "OKF4net.Providers.EmbeddedResources"], references);
    }

    private static KnowledgeCatalogSource Source(params (string Key, string Value)[] settings) =>
        new("retail", string.Empty, 0, true, SourceRole.Knowledge)
        {
            ProviderType = "embedded",
            Settings = ProviderSettings.From(settings.Select(s => new KeyValuePair<string, string>(s.Key, s.Value))),
        };

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(from))
        {
            Copy(directory, Path.Combine(to, Path.GetFileName(directory)));
        }
    }
}
