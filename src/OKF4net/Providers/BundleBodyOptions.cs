// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>How a loaded bundle stores its parsed concept bodies.</summary>
public enum BundleBodyStorageMode
{
    /// <summary>Keeps all parsed bodies resident as UTF-8.</summary>
    Compact = 0,
}

/// <summary>Opt-in storage options for the bodies of loaded concepts.</summary>
public sealed record BundleBodyOptions
{
    /// <summary>The storage representation. Defaults to <see cref="BundleBodyStorageMode.Compact"/>.</summary>
    public BundleBodyStorageMode Storage { get; init; } = BundleBodyStorageMode.Compact;
}
