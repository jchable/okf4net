// SPDX-License-Identifier: LGPL-3.0-or-later
using System.IO.Pipelines;
using System.Net;
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OKF4net.Agents;
using OKF4net.Mcp;
using OKF4net.Providers;
using OKF4net.Providers.S3;
using OKF4net.Tests.Providers.S3;

namespace OKF4net.Tests.Mcp;

/// <summary>#238: <c>okf-mcp</c> over an <c>s3://</c> bundle.</summary>
public sealed class OkfMcpS3Tests
{
    private const string Bucket = "acme-private-knowledge";

    private static Func<string, string?> Env(params (string Key, string Value)[] pairs)
    {
        var map = pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return key => map.TryGetValue(key, out var v) ? v : null;
    }

    private static OkfMcpS3Options Parse(string root, params (string Key, string Value)[] env)
    {
        Assert.True(OkfMcpS3Config.TryParse(root, Env(env), out var options, out var error), error);
        return options!;
    }

    private static string Refused(string root, params (string Key, string Value)[] env)
    {
        Assert.False(OkfMcpS3Config.TryParse(root, Env(env), out var options, out var error));
        Assert.Null(options);
        Assert.NotNull(error);
        Assert.DoesNotContain('\n', error);
        return error;
    }

    [Theory]
    [InlineData("s3://my-bucket", "my-bucket", "")]
    [InlineData("s3://my-bucket/", "my-bucket", "")]
    [InlineData("S3://my-bucket/docs/kb/", "my-bucket", "docs/kb")]
    [InlineData("s3://my-bucket/a%20b", "my-bucket", "a%20b")] // never percent-decoded
    public void The_root_names_the_bucket_and_the_prefix(string root, string bucket, string prefix)
    {
        var options = Parse(root, ("OKF_MCP_S3_REGION", "eu-west-3"));

        Assert.Equal(bucket, options.Source.Bucket);
        Assert.Equal(prefix, options.Source.Prefix);
    }

    [Theory]
    [InlineData("OKF_MCP_S3_REGION")]
    [InlineData("AWS_REGION")]
    [InlineData("AWS_DEFAULT_REGION")]
    public void An_amazon_bundle_takes_its_region_from_the_servers_variable_or_the_aws_ones(string variable)
    {
        var options = Parse("s3://my-bucket", (variable, "eu-west-3"));

        Assert.Equal("eu-west-3", options.Source.Region!.SystemName);
        Assert.Null(options.Source.ServiceUrl);
        Assert.False(options.Source.Anonymous);
        Assert.False(options.Source.ForcePathStyle);
        Assert.False(options.Source.AllowInsecureHttp);
        Assert.Equal(TimeSpan.FromSeconds(60), options.Refresh);
    }

    [Fact]
    public void The_servers_region_variable_wins_over_the_aws_ones()
    {
        var options = Parse("s3://my-bucket", ("OKF_MCP_S3_REGION", "eu-west-3"), ("AWS_REGION", "us-east-1"));

        Assert.Equal("eu-west-3", options.Source.Region!.SystemName);
    }

    [Fact]
    public void With_an_endpoint_the_region_variable_is_the_signing_region_and_the_aws_ones_are_ignored()
    {
        var plain = Parse("s3://my-bucket", ("OKF_MCP_S3_ENDPOINT", "https://store.example.com"), ("AWS_REGION", "eu-west-3"));
        var signed = Parse("s3://my-bucket", ("OKF_MCP_S3_ENDPOINT", "https://store.example.com"), ("OKF_MCP_S3_REGION", "fr-par"));

        Assert.Null(plain.Source.Region);
        Assert.Null(plain.Source.SigningRegion);
        Assert.Equal(new Uri("https://store.example.com"), plain.Source.ServiceUrl);
        Assert.Equal("fr-par", signed.Source.SigningRegion);
    }

    [Fact]
    public void The_sensitive_options_are_off_unless_asked_for()
    {
        var options = Parse(
            "s3://my-bucket",
            ("OKF_MCP_S3_ENDPOINT", "http://127.0.0.1:9000"),
            ("OKF_MCP_S3_ALLOW_HTTP", "1"),
            ("OKF_MCP_S3_PATH_STYLE", "true"),
            ("OKF_MCP_S3_ANONYMOUS", "yes"),
            ("OKF_MCP_S3_REFRESH_SECONDS", "5"));

        Assert.True(options.Source.AllowInsecureHttp);
        Assert.True(options.Source.ForcePathStyle);
        Assert.True(options.Source.Anonymous);
        Assert.Equal(TimeSpan.FromSeconds(5), options.Refresh);
    }

    [Theory]
    [InlineData("s3://", "OKF_MCP_S3_REGION", "eu-west-3", "bucket")]
    [InlineData("s3:///docs", "OKF_MCP_S3_REGION", "eu-west-3", "bucket")]
    [InlineData("s3://my-bucket", null, null, "OKF_MCP_S3_REGION")]
    [InlineData("s3://my-bucket", "OKF_MCP_S3_REGION", "not a region", "region")]
    [InlineData("s3://my-bucket", "OKF_MCP_S3_ENDPOINT", "store.example.com", "OKF_MCP_S3_ENDPOINT")]
    public void A_configuration_that_cannot_work_is_refused_with_the_variable_to_fix(
        string root, string? variable, string? value, string expected)
    {
        var error = Refused(root, variable is null ? [] : [(variable, value!)]);

        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("s3://my-bucket//")]
    [InlineData("s3://my-bucket///")]
    [InlineData("s3://my-bucket/docs//")]
    [InlineData("s3://my-bucket//docs")]
    public void A_stray_slash_is_refused_not_trimmed_into_a_wider_bundle(string root)
    {
        // "s3://bucket/$TEAM/" with TEAM empty is "s3://bucket//": trimmed away, it would serve the
        // whole bucket to the model.
        var parsed = OkfMcpS3Config.TryParse(root, Env(("OKF_MCP_S3_REGION", "eu-west-3")), out var options, out _);

        if (parsed)
        {
            // What the configuration lets through, the provider must refuse.
            Assert.False(OkfMcpS3Bundle.TryOpen(options!, () => S3Test.Creds, out _, out _));
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("soon")]
    [InlineData("9999999999")]
    public void A_refresh_interval_that_is_not_a_positive_number_of_seconds_is_refused(string value)
    {
        var error = Refused("s3://my-bucket", ("OKF_MCP_S3_REGION", "eu-west-3"), ("OKF_MCP_S3_REFRESH_SECONDS", value));

        Assert.Contains("OKF_MCP_S3_REFRESH_SECONDS", error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_s3_root_resolves_without_being_a_directory_from_the_argument_or_the_variable()
    {
        var env = Env(("OKF_BUNDLE_ROOT", "s3://my-bucket/kb"), ("OKF_MCP_S3_REGION", "eu-west-3"));

        Assert.True(OkfMcpConfig.TryResolve([], env, out var fromEnv, out var readOnly, out var error), error);
        Assert.True(OkfMcpConfig.TryResolve(["s3://other-bucket"], env, out var fromArgument, out _, out _));

        Assert.Equal("s3://my-bucket/kb", fromEnv);
        Assert.Equal("s3://other-bucket", fromArgument);
        Assert.True(readOnly);
    }

    [Fact]
    public void Asking_to_write_to_an_s3_bundle_stops_the_server_instead_of_dropping_the_tools()
    {
        var ok = OkfMcpConfig.TryResolve(
            ["s3://my-bucket"],
            Env(("OKF_MCP_S3_REGION", "eu-west-3"), ("OKF_MCP_WRITABLE", "1")),
            out _, out _, out var error);

        Assert.False(ok);
        Assert.Contains("read-only", error, StringComparison.Ordinal);
        Assert.Contains("OKF_MCP_WRITABLE", error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_forced_read_only_variable_still_wins_over_a_leftover_writable_one()
    {
        var ok = OkfMcpConfig.TryResolve(
            ["s3://my-bucket"],
            Env(("OKF_MCP_S3_REGION", "eu-west-3"), ("OKF_MCP_WRITABLE", "1"), ("OKF_MCP_READONLY", "1")),
            out _, out var readOnly, out var error);

        Assert.True(ok, error);
        Assert.True(readOnly);
    }

    [Fact]
    public void A_source_the_provider_refuses_is_a_one_line_startup_error_that_does_not_name_the_bucket()
    {
        // Parses, but the provider requires an explicit opt-in for plain http.
        var options = Parse($"s3://{Bucket}", ("OKF_MCP_S3_ENDPOINT", "http://127.0.0.1:9000"), ("OKF_MCP_S3_PATH_STYLE", "1"));

        var opened = OkfMcpS3Bundle.TryOpen(options, () => S3Test.Creds, out var handle, out var error);

        Assert.False(opened);
        Assert.Null(handle);
        Assert.Contains("AllowInsecureHttp", error, StringComparison.Ordinal);
        Assert.Contains("OKF_MCP_S3_ALLOW_HTTP", error, StringComparison.Ordinal);
        Assert.DoesNotContain(Bucket, error, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", error, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', error!);
    }

    [Fact]
    public void An_opened_bundle_is_served_under_the_interval_refresh_policy()
    {
        var options = Parse("s3://my-bucket/kb", ("OKF_MCP_S3_REGION", "eu-west-3"), ("OKF_MCP_S3_REFRESH_SECONDS", "120"));

        Assert.True(OkfMcpS3Bundle.TryOpen(options, () => S3Test.Creds, out var handle, out var error), error);

        // The provider is declared first, so it is disposed last: handle, then provider.
        using ((IDisposable)handle!.Provider)
        using (handle)
        {
            Assert.Equal(BundleRefreshMode.Interval, handle.RefreshPolicy.Mode);
            Assert.Equal(TimeSpan.FromSeconds(120), handle.RefreshPolicy.Interval);
            Assert.False(handle.Provider.Capabilities.CanWrite);
        }
    }

    [Fact]
    public void An_anonymous_bundle_never_asks_for_credentials()
    {
        var options = Parse("s3://my-bucket", ("OKF_MCP_S3_REGION", "eu-west-3"), ("OKF_MCP_S3_ANONYMOUS", "1"));

        Assert.True(
            OkfMcpS3Bundle.TryOpen(options, () => throw new InvalidOperationException("asked"), out var handle, out var error),
            error);
        ((IDisposable)handle!.Provider).Dispose();
    }

    [Fact]
    public void Credentials_that_cannot_be_resolved_are_a_one_line_startup_error()
    {
        var options = Parse("s3://my-bucket", ("OKF_MCP_S3_REGION", "eu-west-3"));

        var opened = OkfMcpS3Bundle.TryOpen(
            options, () => throw new AmazonClientException("no source\nsecond line"), out var handle, out var error);

        Assert.False(opened);
        Assert.Null(handle);
        Assert.Contains("credentials", error, StringComparison.Ordinal);
        Assert.Contains("no source", error, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', error!);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void An_sso_profile_is_read_from_the_profile_store_unless_the_environment_holds_keys(bool environmentKeys, bool usesDefaultChain)
    {
        // The SDK's default chain refuses an SSO profile; the profile store resolves it. Environment
        // keys outrank any profile, as in that chain.
        using var tmp = new TempDir();
        var file = tmp.Write(
            "credentials",
            "[work]\nsso_start_url = https://example.awsapps.com/start\nsso_region = eu-west-1\n"
            + "sso_account_id = 123456789012\nsso_role_name = Reader\n");
        var fallback = new BasicAWSCredentials("AKIDEXAMPLE", "secret");
        var env = environmentKeys
            ? Env(("AWS_PROFILE", "work"), ("AWS_ACCESS_KEY_ID", "AKIDEXAMPLE"))
            : Env(("AWS_PROFILE", "work"));

        var credentials = OkfMcpAwsCredentials.Resolve(env, new CredentialProfileStoreChain(file), () => fallback);

        Assert.Equal(usesDefaultChain, ReferenceEquals(fallback, credentials));
        if (!usesDefaultChain)
        {
            Assert.IsType<SSOAWSCredentials>(credentials);
        }
    }

    [Fact]
    public void A_web_identity_token_outranks_an_sso_profile_as_in_the_default_chain()
    {
        // Taking the profile here would sign the requests as somebody else.
        using var tmp = new TempDir();
        var file = tmp.Write(
            "credentials",
            "[default]\nsso_start_url = https://example.awsapps.com/start\nsso_region = eu-west-1\n"
            + "sso_account_id = 123456789012\nsso_role_name = Reader\n");
        var fallback = new BasicAWSCredentials("AKIDEXAMPLE", "secret");
        var env = Env(("AWS_WEB_IDENTITY_TOKEN_FILE", "/var/run/token"), ("AWS_ROLE_ARN", "arn:aws:iam::123456789012:role/pod"));

        var credentials = OkfMcpAwsCredentials.Resolve(env, new CredentialProfileStoreChain(file), () => fallback);

        Assert.Same(fallback, credentials);
    }

    [Theory]
    [InlineData("https://store.example.com/s3", null, "OKF_MCP_S3_ENDPOINT")]
    [InlineData("https://store.example.com", "EU_WEST", "OKF_MCP_S3_REGION")]
    public void A_refusal_names_the_variable_the_operator_set(string endpoint, string? region, string expected)
    {
        var env = new List<(string, string)> { ("OKF_MCP_S3_ENDPOINT", endpoint) };
        if (region is not null)
        {
            env.Add(("OKF_MCP_S3_REGION", region));
        }

        var options = Parse("s3://my-bucket", [.. env]);

        Assert.False(OkfMcpS3Bundle.TryOpen(options, () => S3Test.Creds, out _, out var error));
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("s3://My_Bucket")]
    [InlineData("s3://my-bucket/a//b")]
    public void A_refused_bucket_or_prefix_points_at_the_root(string root)
    {
        var options = Parse(root, ("OKF_MCP_S3_REGION", "eu-west-3"));

        Assert.False(OkfMcpS3Bundle.TryOpen(options, () => S3Test.Creds, out _, out var error));
        Assert.Contains("s3://", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_copy_served_after_a_failed_reload_is_marked_in_mcp_and_reported_to_the_operator_once()
    {
        const string StaleNotice = "Note: the bundle is stale. This result may reflect the last copy that loaded.\n";
        var fake = S3Test.Serving(S3Test.Objects(("kb/a.md", "---\ntype: Note\ntitle: A\ndescription: x\n---\nOld body.\n")));
        var serving = fake.Respond;
        using var provider = new S3BundleProvider(S3Test.Creds, S3Test.Local(), fake);
        using var handle = new BundleHandle(provider, BundleLoadOptions.Default, BundleRefreshPolicy.OnAccess);
        var log = new StringWriter();
        var report = new OkfMcpLoadReport(handle, log);
        var (server, client) = await ConnectAsync(OkfMcpToolset.Build(new OkfBundleTools(handle), readOnly: true, report.Check));
        await using var _ = server;
        await using var __ = client;
        var read = new Dictionary<string, object?> { ["conceptId"] = "a" };

        var fresh = Text(await client.CallToolAsync("okf_read_concept", read));
        Assert.Contains("Old body.", fresh, StringComparison.Ordinal);
        Assert.DoesNotContain(StaleNotice, fresh, StringComparison.Ordinal);
        Assert.Equal(string.Empty, log.ToString());

        fake.Respond = (_, _) => Task.FromResult(FakeS3Handler.Xml(HttpStatusCode.Forbidden, FakeS3Handler.Error("AccessDenied")));
        var stale = Text(await client.CallToolAsync("okf_read_concept", read));
        var stillStale = Text(await client.CallToolAsync("okf_read_concept", read));

        Assert.DoesNotContain("AccessDenied", stale, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(S3RequestException), stale, StringComparison.Ordinal);
        Assert.DoesNotContain(provider.Id, stale, StringComparison.Ordinal);
        var failure = Assert.Single(Lines(log));
        Assert.Contains("still serving the last copy", failure, StringComparison.Ordinal);
        Assert.Contains("S3RequestException", failure, StringComparison.Ordinal); // the cause, not only the wrapper

        fake.Respond = serving;
        var recovered = Text(await client.CallToolAsync("okf_read_concept", read));

        Assert.Equal(2, Lines(log).Length);
        Assert.Contains("readable again", Lines(log)[1], StringComparison.Ordinal);
        Assert.Equal(fresh, recovered);
        Assert.Equal(StaleNotice + "\n" + fresh, stale);
        Assert.Equal(stale, stillStale);
    }

    [Fact]
    public async Task A_bundle_that_never_loaded_is_reported_with_its_cause()
    {
        var fake = new FakeS3Handler
        {
            Respond = (_, _) => Task.FromResult(FakeS3Handler.Xml(HttpStatusCode.NotFound, FakeS3Handler.Error("NoSuchBucket"))),
        };
        using var provider = new S3BundleProvider(S3Test.Creds, S3Test.Local(), fake);
        using var handle = new BundleHandle(provider, BundleLoadOptions.Default, BundleRefreshPolicy.OnAccess);
        var log = new StringWriter();
        var report = new OkfMcpLoadReport(handle, log);
        var (server, client) = await ConnectAsync(OkfMcpToolset.Build(new OkfBundleTools(handle), readOnly: true, report.Check));
        await using var _ = server;
        await using var __ = client;

        await client.CallToolAsync("okf_browse", new Dictionary<string, object?>());

        var line = Assert.Single(Lines(log));
        Assert.Contains("could not be loaded", line, StringComparison.Ordinal);
        Assert.Contains("S3RequestException", line, StringComparison.Ordinal);
    }

    private static string[] Lines(StringWriter log) =>
        log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Fact]
    public void A_profile_that_is_not_sso_goes_to_the_default_chain()
    {
        using var tmp = new TempDir();
        var file = tmp.Write("credentials", "[default]\naws_access_key_id = AKIDEXAMPLE\naws_secret_access_key = secret\n");
        var fallback = new BasicAWSCredentials("AKIDEXAMPLE", "secret");

        var credentials = OkfMcpAwsCredentials.Resolve(Env(), new CredentialProfileStoreChain(file), () => fallback);

        Assert.Same(fallback, credentials);
    }

    [Fact]
    public async Task Over_mcp_an_s3_bundle_offers_the_read_tools_only_and_never_names_its_bucket()
    {
        var fake = S3Test.Serving(S3Test.Objects(
            ("kb/index.md", "---\nokf_version: \"0.2\"\n---\n# Index\n\n* [DAU](metrics/dau.md) - Users per day.\n"),
            ("kb/metrics/dau.md", "---\ntype: Metric\ntitle: DAU\ndescription: Users per day.\n---\nCounted per purchaser.\n")));
        var respond = fake.Respond;
        fake.Respond = (request, ct) =>
        {
            // The fake serves its objects under the bucket "okf"; this source names a longer one.
            var path = request.RequestUri!.AbsoluteUri.Replace("/" + Bucket, "/okf", StringComparison.Ordinal);
            request.RequestUri = new Uri(path);
            return respond(request, ct);
        };
        using var provider = new S3BundleProvider(S3Test.Creds, S3Test.Local() with { Bucket = Bucket }, fake);
        using var handle = new BundleHandle(provider, BundleLoadOptions.Default, BundleRefreshPolicy.Every(TimeSpan.FromMinutes(5)));
        var (server, client) = await ConnectAsync(OkfMcpToolset.Build(new OkfBundleTools(handle), readOnly: true));
        await using var _ = server;
        await using var __ = client;

        var names = (await client.ListToolsAsync()).Select(t => t.Name).ToHashSet();
        var outputs = new List<string>();
        foreach (var (tool, arguments) in new (string, Dictionary<string, object?>)[]
        {
            ("okf_read_concept", new() { ["conceptId"] = "metrics/dau" }),
            ("okf_browse", []),
            ("okf_search", new() { ["query"] = "purchaser" }),
            ("okf_graph", []),
            ("okf_validate_bundle", []),
            ("okf_audit", []),
            ("okf_changes_since", []),
        })
        {
            outputs.Add(Text(await client.CallToolAsync(tool, arguments)));
        }

        Assert.Equal(8, names.Count);
        Assert.DoesNotContain("okf_write_concept", names);
        Assert.Contains("Counted per purchaser.", outputs[0], StringComparison.Ordinal);
        Assert.Contains("metrics/dau", outputs[2], StringComparison.Ordinal);
        Assert.All(outputs, o => Assert.DoesNotContain(Bucket, o, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "NoSuchBucket")]
    [InlineData(HttpStatusCode.Forbidden, "AccessDenied")]
    public async Task Over_mcp_a_store_that_refuses_is_an_error_result_that_never_names_the_bucket(HttpStatusCode status, string code)
    {
        var fake = new FakeS3Handler
        {
            Respond = (_, _) => Task.FromResult(FakeS3Handler.Xml(status, FakeS3Handler.Error(code))),
        };
        using var provider = new S3BundleProvider(S3Test.Creds, S3Test.Local() with { Bucket = Bucket }, fake);
        using var handle = new BundleHandle(provider, BundleLoadOptions.Default, BundleRefreshPolicy.Every(TimeSpan.FromMinutes(5)));
        var (server, client) = await ConnectAsync(OkfMcpToolset.Build(new OkfBundleTools(handle), readOnly: true));
        await using var _ = server;
        await using var __ = client;

        foreach (var tool in new[] { "okf_browse", "okf_validate_bundle" })
        {
            var text = Text(await client.CallToolAsync(tool, new Dictionary<string, object?>()));

            Assert.StartsWith("Error:", text, StringComparison.Ordinal);
            Assert.DoesNotContain(Bucket, text, StringComparison.Ordinal);
            Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
        }
    }

    private static async Task<(McpServer Server, McpClient Client)> ConnectAsync(IReadOnlyList<McpServerTool> tools)
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var server = McpServer.Create(
            new StreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()),
            new McpServerOptions { ToolCollection = [.. tools] });
        _ = server.RunAsync();
        var client = await McpClient.CreateAsync(
            new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()));
        return (server, client);
    }

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text));
}
