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

/// <summary>How search uses the bodies of loaded concepts.</summary>
public enum BundleBodySearchMode
{
    /// <summary>Scores every eligible body, reading cold bodies at the loaded version.</summary>
    Exact = 0,

    /// <summary>Scores resident bodies and uses only metadata for cold concepts, without initiating reads.</summary>
    Fast = 1,
}

/// <summary>Opt-in storage and search options for the bodies of loaded concepts.</summary>
public sealed record BundleBodyOptions
{
    /// <summary>The storage representation. Defaults to <see cref="BundleBodyStorageMode.Compact"/>.</summary>
    public BundleBodyStorageMode Storage { get; init; } = BundleBodyStorageMode.Compact;

    /// <summary>
    /// The search mode. Defaults to <see cref="BundleBodySearchMode.Exact"/>.
    /// <see cref="BundleBodySearchMode.Fast"/> requires <see cref="BundleBodyStorageMode.Evictable"/> storage
    /// and gives exact scores when all bodies fit in the cache.
    /// </summary>
    public BundleBodySearchMode Search { get; init; } = BundleBodySearchMode.Exact;

    /// <summary>
    /// The cache limit for evictable bodies. Null uses the part of the memory ceiling left by the
    /// skeleton. Zero bypasses the cache.
    /// </summary>
    public long? MaxCacheBytes { get; init; }
}
