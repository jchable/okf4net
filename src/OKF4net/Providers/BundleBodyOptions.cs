// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>How a loaded bundle stores its parsed concept bodies.</summary>
public enum BundleBodyStorageMode
{
    /// <summary>Keeps all parsed bodies resident as UTF-8.</summary>
    Compact = 0,

    /// <summary>Keeps parsed UTF-8 bodies in a bounded cache and reads misses at the loaded version.</summary>
    Evictable = 1,
}

/// <summary>Opt-in storage options for the bodies of loaded concepts.</summary>
public sealed record BundleBodyOptions
{
    /// <summary>The storage representation. Defaults to <see cref="BundleBodyStorageMode.Compact"/>.</summary>
    public BundleBodyStorageMode Storage { get; init; } = BundleBodyStorageMode.Compact;

    /// <summary>
    /// The cache limit for evictable bodies. Null uses the part of the memory ceiling left by the
    /// skeleton. Zero bypasses the cache.
    /// </summary>
    public long? MaxCacheBytes { get; init; }
}
