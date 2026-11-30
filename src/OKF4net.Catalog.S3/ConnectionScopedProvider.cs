// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Providers.S3;

namespace OKF4net.Catalog.S3;

/// <summary>
/// An <see cref="S3BundleProvider"/> whose <see cref="Id"/> also says which declared connection
/// reads it. Fused searches drop a source whose id they have already seen, unread, and the
/// provider's own id knows the endpoint, bucket and prefix but not who is asking: two tenants of
/// one compatible store, or two access policies, can show different objects under the same three.
/// Everything else is the inner provider's. The factory owns and disposes the inner one.
/// </summary>
internal sealed class ConnectionScopedProvider(S3BundleProvider inner, string connection) : IBundleProvider
{
    /// <summary>The connection's name is the host's own and no secret.</summary>
    public string Id { get; } = $"{inner.Id}@{connection}";

    public string Location => inner.Location;

    public BundleProviderCapabilities Capabilities => inner.Capabilities;

    public BundleKeyConstraints NativeConstraints => inner.NativeConstraints;

    public ValueTask<BundleVersion> GetVersionAsync(BundleLimits limits, CancellationToken ct) =>
        inner.GetVersionAsync(limits, ct);

    public IAsyncEnumerable<BundleListing> EnumerateAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) =>
        inner.EnumerateAsync(prefix, limits, ct);

    public ValueTask<BundleObject> ReadAsync(BundleKey key, BundleObjectVersion? expected, CancellationToken ct) =>
        inner.ReadAsync(key, expected, ct);

    public ValueTask<bool> ExistsAsync(BundleKey key, CancellationToken ct) => inner.ExistsAsync(key, ct);

    public ValueTask<BundleObjectVersion> WriteAsync(
        BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition, CancellationToken ct) =>
        inner.WriteAsync(key, content, condition, ct);

    public ValueTask DeleteAsync(BundleKey key, BundleWriteCondition condition, CancellationToken ct) =>
        inner.DeleteAsync(key, condition, ct);
}
