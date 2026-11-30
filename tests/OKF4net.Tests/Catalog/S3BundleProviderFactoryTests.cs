// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Net;
using System.Text;
using Amazon;
using OKF4net.Catalog;
using OKF4net.Catalog.S3;
using OKF4net.Providers;
using OKF4net.Providers.S3;
using OKF4net.Tests.Providers.S3;

namespace OKF4net.Tests.Catalog;

/// <summary>#239: <c>"provider": "s3"</c> in <c>catalog.json</c>, through connections the host declares.</summary>
public sealed class S3BundleProviderFactoryTests
{
    private const string Bucket = "okf";
    private const string Note = "---\ntype: Metric\ntitle: Orders\ndescription: Orders per day.\n---\nCounted per purchaser.\n";

    private static S3CatalogConnection Local => new()
    {
        Credentials = S3Test.Creds,
        ServiceUrl = new Uri("http://127.0.0.1:9000"),
        ForcePathStyle = true,
        AllowInsecureHttp = true,
        RequestTimeout = TimeSpan.FromMinutes(5),
    };

    private static Dictionary<string, S3CatalogConnection> One(S3CatalogConnection connection) =>
        new(StringComparer.Ordinal) { ["main"] = connection };

    /// <summary>A factory whose providers talk to <paramref name="fake"/>, recording the sources it built.</summary>
    private static S3BundleProviderFactory Faked(FakeS3Handler fake, List<S3BundleSource>? built = null) =>
        new(One(Local), (connection, source) =>
        {
            built?.Add(source);
            return new S3BundleProvider(connection.Credentials!, source, fake);
        });

    private static KnowledgeCatalogSource Source(params (string Key, string Value)[] settings) =>
        new("remote", string.Empty, 0, true, SourceRole.Knowledge)
        {
            ProviderType = "s3",
            Settings = ProviderSettings.From(settings.Select(s => new KeyValuePair<string, string>(s.Key, s.Value))),
        };

    private static FileKnowledgeCatalog Open(TempDir root, string sources, params IBundleProviderFactory[] factories)
    {
        root.Write("catalog.json", $$"""{ "version": 1, "sources": [ {{sources}} ] }""");
        return new FileKnowledgeCatalog(new KnowledgeCatalogOptions
        {
            CatalogFilePath = Path.Combine(root.Path, "catalog.json"),
            CatalogRoot = root.Path,
            WatchForChanges = false,
            ProviderFactories = factories,
        });
    }

    private static string Remote(string settings, string id = "remote") =>
        $$"""{ "id": "{{id}}", "provider": "s3", "settings": { {{settings}} } }""";

    [Fact]
    public void The_manifest_may_name_a_connection_a_bucket_a_prefix_and_a_display_name_only()
    {
        using var factory = new S3BundleProviderFactory(One(Local));

        Assert.Equal("s3", factory.ProviderType);
        Assert.Equal(["bucket", "connection", "displayName", "prefix"], factory.AcceptedSettings.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("endpoint", "https://attacker.example.com")]
    [InlineData("serviceUrl", "https://attacker.example.com")]
    [InlineData("region", "eu-west-3")]
    [InlineData("allowInsecureHttp", "true")]
    [InlineData("anonymous", "true")]
    [InlineData("accessKey", "AKIDEXAMPLE")]
    public void Where_the_credentials_go_is_never_the_manifests_to_say(string name, string value)
    {
        var built = new List<S3BundleSource>();
        using var factory = Faked(new FakeS3Handler(), built);
        using var root = new TempDir();

        var rejected = Assert.Throws<CatalogException>(
            () => Open(root, Remote($"\"bucket\": \"{Bucket}\", \"{name}\": \"{value}\""), factory));

        Assert.Contains($"[{CatalogDiagnosticCode.IllegalSetting}]", rejected.Message, StringComparison.Ordinal);
        Assert.Empty(built);
    }

    [Fact]
    public void A_provider_takes_the_connections_options_and_the_manifests_storage()
    {
        var built = new List<S3BundleSource>();
        using var factory = Faked(new FakeS3Handler(), built);

        var provider = factory.Create(Source(("bucket", Bucket), ("prefix", "docs/kb/"), ("displayName", "shared")));

        var source = Assert.Single(built);
        Assert.Equal((Bucket, "docs/kb", "shared"), (source.Bucket, source.Prefix, source.DisplayName));
        Assert.Equal(Local.ServiceUrl, source.ServiceUrl);
        Assert.True(source.ForcePathStyle);
        Assert.True(source.AllowInsecureHttp);
        Assert.Equal(TimeSpan.FromMinutes(5), source.RequestTimeout);
        Assert.Equal("s3:shared/docs/kb", provider.Location);
    }

    [Fact]
    public void An_amazon_connection_and_an_anonymous_one_build_real_providers()
    {
        using var factory = new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection>(StringComparer.Ordinal)
        {
            ["aws"] = new() { Credentials = S3Test.Creds, Region = RegionEndpoint.EUWest3 },
            ["public"] = new() { Anonymous = true, Region = RegionEndpoint.EUWest3 },
        });

        var signed = factory.Create(Source(("connection", "aws"), ("bucket", "my-bucket")));
        var unsigned = factory.Create(Source(("connection", "public"), ("bucket", "my-bucket")));

        Assert.NotEqual(signed.Id, unsigned.Id);
    }

    [Fact]
    public void The_same_configuration_is_served_by_one_provider_and_another_by_another()
    {
        // The catalog never disposes a provider and asks for one again whenever it rebuilds a
        // handle, so a factory that built one per call would leak a client per reload.
        var built = new List<S3BundleSource>();
        using var factory = Faked(new FakeS3Handler(), built);

        var first = factory.Create(Source(("bucket", Bucket), ("prefix", "kb")));
        var again = factory.Create(Source(("bucket", Bucket), ("prefix", "kb/")) with { Priority = 5 });
        var other = factory.Create(Source(("bucket", Bucket), ("prefix", "other")));

        Assert.Same(first, again);
        Assert.NotSame(first, other);
        Assert.Equal(2, built.Count);
    }

    [Fact]
    public async Task A_rejected_reload_does_not_build_the_same_provider_again()
    {
        var built = new List<S3BundleSource>();
        using var factory = Faked(new FakeS3Handler(), built);
        using var root = new TempDir();
        var good = Remote($"\"bucket\": \"{Bucket}\"");
        using var catalog = Open(root, good, factory);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            // A second S3 source that is new each time it is tried, beside one that cannot be built.
            root.Write("catalog.json", $$"""{ "version": 1, "sources": [ {{good}}, {{Remote($"\"bucket\": \"{Bucket}\", \"prefix\": \"added\"", "added")}}, {{Remote("\"bucket\": \"No Such Bucket\"", "bad")}} ] }""");
            await catalog.ReloadAsync();
        }

        Assert.Equal(CatalogDiagnosticCode.ProviderUnavailable, Assert.Single(catalog.LastReloadDiagnostics).Code);
        Assert.Single(built, s => s.Bucket == Bucket && s.Prefix.Length == 0);
        Assert.Single(built, s => s.Bucket == Bucket && s.Prefix == "added");
    }

    [Fact]
    public async Task Disposing_the_factory_disposes_its_providers_and_ends_it()
    {
        var fake = S3Test.Serving(S3Test.Objects(("kb/a.md", Note)));
        var factory = Faked(fake);
        var provider = factory.Create(Source(("bucket", Bucket), ("prefix", "kb")));

        factory.Dispose();
        factory.Dispose();

        var gone = await Assert.ThrowsAsync<S3RequestException>(
            async () => await provider.GetVersionAsync(BundleLimits.Default, CancellationToken.None));
        Assert.Equal(S3FailureKind.Disposed, gone.Kind);
        Assert.Throws<ObjectDisposedException>(() => factory.Create(Source(("bucket", Bucket))));
    }

    [Fact]
    public void With_one_connection_the_manifest_may_leave_it_out_and_with_two_it_may_not()
    {
        using var one = new S3BundleProviderFactory(One(Local));
        using var two = new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection>(StringComparer.Ordinal)
        {
            ["main"] = Local,
            ["aws"] = new() { Credentials = S3Test.Creds, Region = RegionEndpoint.EUWest3 },
        });

        Assert.NotNull(one.Create(Source(("bucket", Bucket))));
        Assert.Throws<ArgumentException>(() => two.Create(Source(("bucket", Bucket))));
        Assert.NotNull(two.Create(Source(("connection", "aws"), ("bucket", "my-bucket"))));
        Assert.Throws<ArgumentException>(() => two.Create(Source(("connection", "unknown"), ("bucket", Bucket))));
        Assert.Throws<ArgumentException>(() => one.Create(Source(("prefix", "kb"))));
    }

    [Fact]
    public async Task Two_connections_reading_one_bucket_and_prefix_are_two_sources_to_a_fused_search()
    {
        // The provider's own id knows the endpoint, bucket and prefix, not who is asking. On a
        // compatible store with tenants, or under two access policies, those are not the same
        // content -- and a fused search drops a source whose id it has already seen, unread.
        var fake = S3Test.Serving(S3Test.Objects(("kb/a.md", Note)));
        using var factory = new S3BundleProviderFactory(
            new Dictionary<string, S3CatalogConnection>(StringComparer.Ordinal) { ["first"] = Local, ["second"] = Local },
            (connection, source) => new S3BundleProvider(connection.Credentials!, source, fake));
        using var root = new TempDir();
        using var catalog = Open(
            root,
            Remote($"\"connection\": \"first\", \"bucket\": \"{Bucket}\", \"prefix\": \"kb\"", "one") + ", "
                + Remote($"\"connection\": \"second\", \"bucket\": \"{Bucket}\", \"prefix\": \"kb\"", "two"),
            factory);

        var result = await new MergedKnowledgeResolver(catalog).SearchAsync(new KnowledgeQuery("purchaser"));

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == KnowledgeDiagnosticCode.DuplicateDirectory);
        Assert.Equal(["one", "two"], result.Passages.Select(p => p.SourceId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Two_sources_reading_the_same_thing_through_one_connection_are_still_deduplicated()
    {
        using var factory = Faked(S3Test.Serving(S3Test.Objects(("kb/a.md", Note))));
        using var root = new TempDir();
        using var catalog = Open(
            root,
            Remote($"\"bucket\": \"{Bucket}\", \"prefix\": \"kb\"", "one") + ", "
                + Remote($"\"bucket\": \"{Bucket}\", \"prefix\": \"kb\", \"displayName\": \"other\"", "two"),
            factory);

        var result = await new MergedKnowledgeResolver(catalog).SearchAsync(new KnowledgeQuery("purchaser"));

        Assert.Contains(result.Diagnostics, d => d.Code == KnowledgeDiagnosticCode.DuplicateDirectory);
        Assert.Single(result.Passages);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("//")]
    [InlineData("kb//")]
    [InlineData("/kb")]
    public void A_prefix_that_would_have_to_be_guessed_at_is_refused_not_widened(string prefix)
    {
        // "{team}/" with an empty team gives "/": trimming it away would read the whole bucket.
        var built = new List<S3BundleSource>();
        using var factory = new S3BundleProviderFactory(One(Local), (connection, source) =>
        {
            var provider = new S3BundleProvider(connection.Credentials!, source, new FakeS3Handler());
            built.Add(source);
            return provider;
        });

        Assert.Throws<ArgumentException>(() => factory.Create(Source(("bucket", Bucket), ("prefix", prefix))));
        Assert.Empty(built);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("kb", "kb")]
    [InlineData("kb/", "kb")]
    public void One_trailing_slash_is_ignored_and_an_empty_prefix_is_the_whole_bucket(string written, string expected)
    {
        var built = new List<S3BundleSource>();
        using var factory = Faked(new FakeS3Handler(), built);

        factory.Create(Source(("bucket", Bucket), ("prefix", written)));

        Assert.Equal(expected, Assert.Single(built).Prefix);
    }

    public static TheoryData<string, S3CatalogConnection> BrokenConnections => new()
    {
        { "no credentials and not anonymous", Local with { Credentials = null } },
        { "both credentials and anonymous", Local with { Anonymous = true } },
        { "no region and no endpoint", Local with { ServiceUrl = null } },
        { "a region and an endpoint", Local with { Region = RegionEndpoint.EUWest3 } },
        { "plain http without the opt-in", Local with { AllowInsecureHttp = false } },
        { "an endpoint with a path", Local with { ServiceUrl = new Uri("http://127.0.0.1:9000/s3") } },
    };

    [Theory]
    [MemberData(nameof(BrokenConnections))]
    public void A_connection_that_cannot_work_is_refused_when_the_factory_is_built_by_name(string why, S3CatalogConnection connection)
    {
        // Here, where the host reads the reason: later, a catalog diagnostic carries a type name only.
        var refused = Assert.Throws<ArgumentException>(() => new S3BundleProviderFactory(One(connection)));

        Assert.True(refused.Message.Contains("'main'", StringComparison.Ordinal), $"{why}: {refused.Message}");
    }

    [Fact]
    public void The_host_has_to_declare_at_least_one_named_connection()
    {
        Assert.Throws<ArgumentNullException>(() => new S3BundleProviderFactory(null!));
        Assert.Throws<ArgumentException>(() => new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection>()));
        Assert.Throws<ArgumentException>(() => new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection> { [""] = Local }));
    }

    [Fact]
    public async Task A_search_answers_as_it_does_over_the_same_bundle_on_the_filesystem()
    {
        using var files = new TempDir();
        files.Write("kb/metrics/orders.md", Note);
        using var fromFiles = Open(files, """{ "id": "remote", "path": "./kb" }""");
        using var factory = Faked(S3Test.Serving(S3Test.Objects(("kb/metrics/orders.md", Note))));
        using var remote = new TempDir();
        using var fromStore = Open(remote, Remote($"\"bucket\": \"{Bucket}\", \"prefix\": \"kb\""), factory);

        var expected = await new GroupedKnowledgeResolver(fromFiles).SearchAsync(new KnowledgeQuery("purchaser"));
        var actual = await new GroupedKnowledgeResolver(fromStore).SearchAsync(new KnowledgeQuery("purchaser"));

        Assert.NotEmpty(actual.Passages);
        Assert.Equal(expected.Passages, actual.Passages);
        Assert.Equal(expected.Diagnostics, actual.Diagnostics);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "NoSuchBucket")]
    [InlineData(HttpStatusCode.Forbidden, "AccessDenied")]
    public async Task A_store_that_refuses_is_a_source_unavailable_diagnostic_that_names_no_bucket(HttpStatusCode status, string code)
    {
        const string Private = "acme-private-knowledge";
        var fake = new FakeS3Handler { Respond = (_, _) => Task.FromResult(FakeS3Handler.Xml(status, FakeS3Handler.Error(code))) };
        using var factory = Faked(fake);
        using var root = new TempDir();
        using var catalog = Open(root, Remote($"\"bucket\": \"{Private}\""), factory);

        var result = await new GroupedKnowledgeResolver(catalog).SearchAsync(new KnowledgeQuery("orders"));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(KnowledgeDiagnosticCode.SourceUnavailable, diagnostic.Code);
        var text = new StringBuilder(diagnostic.Message).ToString();
        Assert.DoesNotContain(Private, text, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_package_references_only_the_catalog_the_s3_provider_the_core_the_aws_sdk_and_the_bcl()
    {
        var references = typeof(S3BundleProviderFactory).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal) && !n.StartsWith("AWSSDK.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        Assert.Equal(["OKF4net", "OKF4net.Catalog", "OKF4net.Providers.S3"], references);
    }
}
