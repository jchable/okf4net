# OKF4net.Catalog.S3

Declares a bundle in Amazon S3, or in an S3-compatible store, as a source of an
[`OKF4net.Catalog`](https://github.com/jchable/okf4net/blob/main/src/OKF4net.Catalog/README.md)
knowledge catalog. It is a thin factory over
[`OKF4net.Providers.S3`](https://github.com/jchable/okf4net/blob/main/src/OKF4net.Providers.S3/README.md),
kept in its own package so that reading a bundle from S3 does not bring the
catalog with it.

```sh
dotnet add package OKF4net.Catalog.S3
```

## The application declares where; the manifest chooses what

```csharp
using Amazon;
using OKF4net.Catalog;
using OKF4net.Catalog.S3;
using OKF4net.Providers;

// `credentials` is an AWSCredentials your application builds. Nothing is read from the environment.
var s3 = new S3BundleProviderFactory(new Dictionary<string, S3CatalogConnection>
{
    ["company"] = new() { Credentials = credentials, Region = RegionEndpoint.EUWest3 },
});

var catalog = new FileKnowledgeCatalog(new KnowledgeCatalogOptions
{
    CatalogFilePath = "knowledge/catalog.json",
    CatalogRoot = "knowledge",
    ProviderFactories = [s3],
    // See "Refresh and cost" below.
    RefreshPolicyFor = source => source.ProviderType == "s3"
        ? BundleRefreshPolicy.Every(TimeSpan.FromMinutes(5))
        : null,
});

// ... at shutdown: the catalog first, then the factory.
catalog.Dispose();
s3.Dispose();
```

```json
{
  "version": 1,
  "sources": [
    {
      "id": "policies",
      "provider": "s3",
      "settings": { "connection": "company", "bucket": "company-knowledge", "prefix": "policies" }
    }
  ]
}
```

With `OKF4net.Catalog.Hosting`, register the same instance with
`AddProviderFactory(s3)` inside `AddKnowledge`. The factory stays yours to
dispose. Hosting has no per-source refresh policy: its `RefreshPolicy` applies
to every source, filesystem ones included.

| Setting | Required | Meaning |
|---|---|---|
| `bucket` | yes | The bucket. |
| `prefix` | no | The bundle's key prefix; the whole bucket when absent or empty. One trailing `/` is ignored; `/` alone is refused rather than read as the whole bucket. |
| `connection` | when several are declared | The name of a declared connection. |
| `displayName` | no | The name shown in place of the bucket in locations a model can see. |

**Nothing else is accepted.** An endpoint, a region, a switch or a credential in
`catalog.json` rejects the load as `IllegalSetting`, before any provider is
built. Credentials are never sent anywhere the application did not name. This is
deliberately narrower than "the manifest is trusted configuration": the endpoint
a request is signed for receives the access key id, the signature and any
session token, and what it answers is content a model will read.

A manifest still chooses the **bucket and prefix** read with a connection's
credentials. Give those credentials access to nothing a manifest author should
not be able to have searched: `s3:ListBucket` and `s3:GetObject`, on the buckets
meant for the catalog.

A connection (`S3CatalogConnection`) takes exactly one of `Region` and
`ServiceUrl`, exactly one of `Credentials` and `Anonymous`, and the options of
`S3BundleSource`: `ForcePathStyle`, `AllowInsecureHttp`, `SigningRegion`,
`RequestTimeout`, `MaxConcurrentRequests`, `MaxObjectBytes`, `Checksums`. A
connection that cannot work throws from the factory's constructor, with its name
and the reason.

## Refresh and cost

A catalog source is checked on every access by default. Over S3 a check lists
the whole prefix, **one request per 1,000 objects**, before each search. Set a
policy for these sources with `KnowledgeCatalogOptions.RefreshPolicyFor`, as
above; a factory cannot choose it. When the listing has changed, the bundle is
read again in full.

## Providers are reused, and released by the factory

The catalog never disposes a provider, and asks for one again whenever it
rebuilds a source's handle. The factory therefore keeps what it built and hands
the same provider out for the same connection, bucket, prefix and display name;
sources that share them share its `MaxConcurrentRequests`. Everything is
released by `Dispose`. A manifest that keeps changing those four values keeps
adding providers until then.

A provider's id names its connection, so a fused search treats the same bucket
and prefix read through two connections as two sources: two tenants or two access
policies need not see the same objects. Through one connection they are one
source, searched once.

## When something is wrong

| What | Where it shows | Effect |
|---|---|---|
| A setting not in the table | `IllegalSetting` | The load is rejected. |
| No bucket, an unknown or missing connection, a bucket or prefix the provider refuses | `ProviderUnavailable` | The **whole load** is rejected: at start-up the catalog throws, at a reload the previous snapshot stays. The diagnostic names the exception's type only. |
| A bucket that does not exist, a refused access, an unreachable store | `SourceUnavailable` at search time | That source only. |
| The same, after the source loaded once | `SourceStale` | The last copy goes on being searched. |

No diagnostic names a bucket, an endpoint or a request id.

## Licence

LGPL-3.0-or-later. Through `OKF4net.Providers.S3` it depends on `AWSSDK.S3`
(Apache-2.0), which is not part of this repository.
