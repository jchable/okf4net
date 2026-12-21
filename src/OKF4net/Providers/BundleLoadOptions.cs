// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>What a host controls when loading a bundle through a provider (spec §2, §6).</summary>
public sealed record BundleLoadOptions
{
    /// <summary>The spec's defaults: default bounds, <see cref="BundleKeyPolicy.Native"/>, no extra validator.</summary>
    public static BundleLoadOptions Default { get; } = new();

    /// <summary>The bounds enforced by the core and handed to the provider for its own walks.</summary>
    public BundleLimits Limits { get; init; } = BundleLimits.Default;

    /// <summary>
    /// The portability policy applied on top of the provider's native constraints.
    /// <see cref="BundleKeyPolicy.Native"/> by default: the load refuses only what this
    /// provider's storage itself cannot hold or would alias, because OKF §11.1 makes a bundle
    /// conformant whatever its names. What the portable profile would refuse beyond that is
    /// reported in <see cref="Bundle.PortabilityIssues"/> and, by the validator, as
    /// <see cref="DiagnosticCode.KeyNotPortable"/> warnings. <see cref="BundleKeyPolicy.Strict"/>
    /// is the opt-in portable profile, for hosts that must produce or consume bundles that
    /// survive any filesystem.
    /// </summary>
    public BundleKeyPolicy KeyPolicy { get; init; } = BundleKeyPolicy.Native;

    /// <summary>Host validators that may only restrict further; each returns a reason or <see langword="null"/>.</summary>
    public IReadOnlyList<Func<BundleKey, string?>>? ExtraKeyValidators { get; init; }

    /// <summary>Storage for parsed concept bodies. The default (<see langword="null"/>) keeps UTF-16 strings.</summary>
    public BundleBodyOptions? BodyOptions { get; init; }

    internal void ValidateBodyOptions(bool validateCeiling = true)
    {
        if (BodyOptions is not { } body)
        {
            return;
        }

        if (body.Storage is not (BundleBodyStorageMode.Compact or BundleBodyStorageMode.Evictable))
        {
            throw new ArgumentOutOfRangeException(nameof(BodyOptions), body.Storage, "unknown body storage mode");
        }

        if (body.Search is not (BundleBodySearchMode.Exact or BundleBodySearchMode.Fast))
        {
            throw new ArgumentOutOfRangeException(nameof(BodyOptions), body.Search, "unknown body search mode");
        }

        if (body.Search == BundleBodySearchMode.Fast && body.Storage != BundleBodyStorageMode.Evictable)
        {
            throw new ArgumentException("fast body search requires evictable storage", nameof(BodyOptions));
        }

        if (body.MaxCacheBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BodyOptions), body.MaxCacheBytes, "the body cache limit must be nonnegative");
        }

        if (body.Storage == BundleBodyStorageMode.Compact && body.MaxCacheBytes.HasValue)
        {
            throw new ArgumentException("a body cache limit requires evictable storage", nameof(BodyOptions));
        }

        if (validateCeiling && body.Storage == BundleBodyStorageMode.Evictable && MemoryCeilingBytes is null)
        {
            throw new ArgumentException("evictable body storage requires a positive memory ceiling", nameof(MemoryCeilingBytes));
        }

        if (body.Storage == BundleBodyStorageMode.Evictable && Limits.MaxConcurrentRequests <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Limits), Limits.MaxConcurrentRequests, "evictable body storage requires a positive request limit");
        }
    }

    /// <summary>
    /// The most memory the image may take, in bytes, as <see cref="Bundle.EstimatedMemoryBytes"/> estimates it
    /// (#151), or <see langword="null"/> (the default) for no ceiling. A load that would exceed it is refused
    /// with <see cref="BundleMemoryCeilingExceededException"/> (inside the <see cref="BundleLoadException"/>):
    /// as soon as the running estimate crosses it. The default load also checks the declared concept sizes
    /// before reading any concept. Compact loads base the estimate on retained storage. The ceiling bounds
    /// one image: during a refresh the previous image is still held, so
    /// the peak can reach twice the ceiling. Refused, a <see cref="BundleHandle"/> keeps serving its previous
    /// image, flagged stale.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A ceiling that is not positive.</exception>
    public long? MemoryCeilingBytes
    {
        get;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "a memory ceiling must be positive");
            }

            field = value;
        }
    }
}
