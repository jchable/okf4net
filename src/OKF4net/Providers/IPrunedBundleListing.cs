// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>
/// Bundle listing that avoids descending into dot directories (OKF v0.3 §3.2).
/// The public storage listing remains complete, including for scope erasure through host
/// decorators. Providers without this optimization use their public listing instead;
/// the core still filters dot names in either case.
/// </summary>
internal interface IPrunedBundleListing
{
    IAsyncEnumerable<BundleListing> EnumeratePrunedAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct);
}
