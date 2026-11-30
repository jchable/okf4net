// SPDX-License-Identifier: LGPL-3.0-or-later
using Amazon;
using Amazon.Runtime;
using OKF4net.Providers;
using OKF4net.Providers.S3;

namespace OKF4net.Catalog.S3;

/// <summary>
/// A store the host lets <c>catalog.json</c> sources read: where it is, who signs the requests,
/// and every option that bears on where credentials go or how they travel. A manifest names a
/// connection and chooses only what to read through it. Exactly one of <see cref="Region"/> and
/// <see cref="ServiceUrl"/> is set, and exactly one of <see cref="Credentials"/> and
/// <see cref="Anonymous"/>. The options are those of <see cref="S3BundleSource"/>.
/// </summary>
public sealed record S3CatalogConnection
{
    /// <summary>The credentials requests are signed with. The host builds them; nothing is read from the environment here.</summary>
    public AWSCredentials? Credentials { get; init; }

    /// <summary>Reads public buckets without credentials: no request is signed.</summary>
    public bool Anonymous { get; init; }

    /// <summary>The Amazon S3 region.</summary>
    public RegionEndpoint? Region { get; init; }

    /// <summary>A compatible store's origin.</summary>
    public Uri? ServiceUrl { get; init; }

    /// <summary>The region of the signature's scope, with a <see cref="ServiceUrl"/> only.</summary>
    public string? SigningRegion { get; init; }

    /// <summary>Path-style addressing, which most compatible stores need.</summary>
    public bool ForcePathStyle { get; init; }

    /// <summary>Allows an <c>http://</c> <see cref="ServiceUrl"/>.</summary>
    public bool AllowInsecureHttp { get; init; }

    /// <summary>The deadline of one provider operation.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Operations in flight at once, per provider.</summary>
    public int MaxConcurrentRequests { get; init; } = 16;

    /// <summary>The largest object read, in bytes.</summary>
    public long MaxObjectBytes { get; init; } = BundleLimits.Default.MaxObjectBytes;

    /// <summary>Checksum behaviour.</summary>
    public S3ChecksumMode Checksums { get; init; } = S3ChecksumMode.WhenSupported;

    /// <summary>The source reading <paramref name="bucket"/> under <paramref name="prefix"/> through this connection.</summary>
    internal S3BundleSource ToSource(string bucket, string prefix, string? displayName) => new()
    {
        Bucket = bucket,
        Prefix = prefix,
        DisplayName = displayName,
        Region = Region,
        ServiceUrl = ServiceUrl,
        SigningRegion = SigningRegion,
        Anonymous = Anonymous,
        ForcePathStyle = ForcePathStyle,
        AllowInsecureHttp = AllowInsecureHttp,
        RequestTimeout = RequestTimeout,
        MaxConcurrentRequests = MaxConcurrentRequests,
        MaxObjectBytes = MaxObjectBytes,
        Checksums = Checksums,
    };
}
