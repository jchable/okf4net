// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Amazon;
using OKF4net.Providers.S3;

namespace OKF4net.Mcp;

/// <summary>An <c>s3://</c> bundle root, resolved: where the bundle is, and how often to check it for changes.</summary>
/// <param name="Source">The S3 source the provider is built from.</param>
/// <param name="Refresh">The minimum time between two checks of the bundle for changes.</param>
internal sealed record OkfMcpS3Options(S3BundleSource Source, TimeSpan Refresh);

/// <summary>
/// Reads the configuration of an <c>s3://&lt;bucket&gt;[/&lt;prefix&gt;]</c> bundle root from the
/// environment. Pure: no I/O, no credential, no AWS client. What the provider itself refuses (a
/// bucket name, plain HTTP without an opt-in) is left to it, at <see cref="OkfMcpS3Bundle.TryOpen"/>.
/// </summary>
internal static partial class OkfMcpS3Config
{
    public const string RegionEnv = "OKF_MCP_S3_REGION";
    public const string EndpointEnv = "OKF_MCP_S3_ENDPOINT";
    public const string PathStyleEnv = "OKF_MCP_S3_PATH_STYLE";
    public const string AnonymousEnv = "OKF_MCP_S3_ANONYMOUS";
    public const string AllowHttpEnv = "OKF_MCP_S3_ALLOW_HTTP";
    public const string RefreshSecondsEnv = "OKF_MCP_S3_REFRESH_SECONDS";

    private const string Scheme = "s3://";
    private const int DefaultRefreshSeconds = 60;

    // A region name's shape only: RegionEndpoint accepts any string and builds a host name from it.
    [GeneratedRegex(@"\A[a-z]{2,}(-[a-z]+)+-[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex AmazonRegionShape();

    /// <summary>Whether a bundle root names an S3 bundle rather than a directory.</summary>
    public static bool IsS3Root(string root) => root.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves <paramref name="root"/> and the <c>OKF_MCP_S3_*</c> variables. The text after
    /// <c>s3://</c> is split at its first <c>/</c> and is never percent-decoded. On failure
    /// <paramref name="error"/> is one line naming what to fix.
    /// </summary>
    public static bool TryParse(
        string root,
        Func<string, string?> getEnv,
        [NotNullWhen(true)] out OkfMcpS3Options? options,
        [NotNullWhen(false)] out string? error)
    {
        options = null;

        var rest = root[Scheme.Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        var bucket = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? string.Empty : rest[(slash + 1)..];
        if (bucket.Length == 0)
        {
            error = "an s3:// bundle root needs a bucket: s3://<bucket> or s3://<bucket>/<prefix>.";
            return false;
        }

        // One trailing slash is ignored, never more: "s3://bucket/$TEAM/" with TEAM empty is
        // "s3://bucket//", and trimming that away would serve the whole bucket. A stray slash
        // left in a longer prefix is the provider's to refuse.
        if (path == "/")
        {
            error = "the s3:// root ends in '//', which names no prefix: use s3://<bucket> to serve the whole bucket.";
            return false;
        }

        var prefix = path.EndsWith('/') ? path[..^1] : path;

        var refresh = DefaultRefreshSeconds;
        if (Value(getEnv, RefreshSecondsEnv) is { } seconds
            && (!int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out refresh) || refresh <= 0))
        {
            error = $"{RefreshSecondsEnv} must be a positive whole number of seconds.";
            return false;
        }

        var source = new S3BundleSource
        {
            Bucket = bucket,
            Prefix = prefix,
            ForcePathStyle = OkfMcpConfig.IsTruthy(getEnv(PathStyleEnv)),
            Anonymous = OkfMcpConfig.IsTruthy(getEnv(AnonymousEnv)),
            AllowInsecureHttp = OkfMcpConfig.IsTruthy(getEnv(AllowHttpEnv)),
        };

        if (Value(getEnv, EndpointEnv) is { } endpoint)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            {
                error = $"{EndpointEnv} must be an absolute http(s) URL, for example https://store.example.com.";
                return false;
            }

            // With a compatible store, a region only scopes the signature. The AWS_* variables
            // describe the user's Amazon account, not that store, so they are not read here.
            source = source with { ServiceUrl = url, SigningRegion = Value(getEnv, RegionEnv) };
        }
        else
        {
            var region = Value(getEnv, RegionEnv) ?? Value(getEnv, "AWS_REGION") ?? Value(getEnv, "AWS_DEFAULT_REGION");
            if (region is null)
            {
                error = $"an s3:// bundle needs a region ({RegionEnv}, or AWS_REGION) for Amazon S3, or {EndpointEnv} for a compatible store.";
                return false;
            }

            if (!AmazonRegionShape().IsMatch(region))
            {
                error = $"the region given by {RegionEnv} or AWS_REGION is not an Amazon region name, for example eu-west-3.";
                return false;
            }

            source = source with { Region = RegionEndpoint.GetBySystemName(region) };
        }

        options = new OkfMcpS3Options(source, TimeSpan.FromSeconds(refresh));
        error = null;
        return true;
    }

    private static string? Value(Func<string, string?> getEnv, string name) =>
        getEnv(name)?.Trim() is { Length: > 0 } value ? value : null;
}
