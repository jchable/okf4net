// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>
/// Storage listing for memory-scope erasure, including names outside the bundle (§3.2).
/// Internal: the public provider contract stays unchanged. Providers that do not prune
/// their listing need no implementation; the shared listing consumes their ordinary one.
/// </summary>
internal interface IRawBundleListing
{
    IAsyncEnumerable<BundleListing> EnumerateRawAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct);
}
