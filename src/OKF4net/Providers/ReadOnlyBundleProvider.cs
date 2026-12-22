// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>
/// Downgrades a provider to read-only (spec §3): every read delegates, every write throws <see cref="BundleReadOnlyException"/> before reaching the inner provider.
/// Build it through <see cref="BundleProviderExtensions.AsReadOnly"/>: that is what keeps a notifying provider notifying
/// (<see cref="IBundleChangeNotifier"/>, so <see cref="BundleRefreshPolicy.Notify"/> still works over the downgrade). The constructor
/// alone returns a decorator that does not forward change signals.
/// </summary>
public sealed class ReadOnlyBundleProvider : IBundleProvider, IProviderScope, IPrunedBundleListing
{
    private readonly IBundleProvider _inner;

    /// <summary>Wraps <paramref name="inner"/>.</summary>
    public ReadOnlyBundleProvider(IBundleProvider inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    /// <inheritdoc/>
    public string Id => _inner.Id;

    /// <inheritdoc/>
    public string Location => _inner.Location;

    /// <inheritdoc/>
    public BundleProviderCapabilities Capabilities => new(CanWrite: false, CompletesSynchronously: _inner.Capabilities.CompletesSynchronously);

    /// <inheritdoc/>
    public BundleKeyConstraints NativeConstraints => _inner.NativeConstraints;

    /// <inheritdoc/>
    public ValueTask<BundleVersion> GetVersionAsync(BundleLimits limits, CancellationToken ct) => _inner.GetVersionAsync(limits, ct);

    /// <inheritdoc/>
    public IAsyncEnumerable<BundleListing> EnumerateAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) => _inner.EnumerateAsync(prefix, limits, ct);

    IAsyncEnumerable<BundleListing> IPrunedBundleListing.EnumeratePrunedAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) =>
        _inner is IPrunedBundleListing pruned ? pruned.EnumeratePrunedAsync(prefix, limits, ct) : _inner.EnumerateAsync(prefix, limits, ct);

    /// <inheritdoc/>
    public ValueTask<BundleObject> ReadAsync(BundleKey key, BundleObjectVersion? expected, CancellationToken ct) => _inner.ReadAsync(key, expected, ct);

    /// <inheritdoc/>
    public ValueTask<bool> ExistsAsync(BundleKey key, CancellationToken ct) => _inner.ExistsAsync(key, ct);

    /// <summary>The inner provider's scope, when it has one: the downgrade changes what can be written, never what is read.</summary>
    IDisposable IProviderScope.BeginScope() => (_inner as IProviderScope)?.BeginScope() ?? ProviderScopes.None;

    /// <inheritdoc/>
    public ValueTask<BundleObjectVersion> WriteAsync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition, CancellationToken ct) =>
        ValueTask.FromException<BundleObjectVersion>(new BundleReadOnlyException(Id));

    /// <inheritdoc/>
    public ValueTask DeleteAsync(BundleKey key, BundleWriteCondition condition, CancellationToken ct) =>
        ValueTask.FromException(new BundleReadOnlyException(Id));
}

/// <summary>Extension methods on <see cref="IBundleProvider"/>.</summary>
public static class BundleProviderExtensions
{
    /// <summary>Returns a read-only view of <paramref name="provider"/>; a provider that already is one is returned as is. A host can downgrade, never upgrade.</summary>
    public static IBundleProvider AsReadOnly(this IBundleProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider switch
        {
            // The two views this method builds, and nothing a host can write: both classes are sealed.
            ReadOnlyBundleProvider or NotifyingReadOnlyBundleProvider => provider,
            IBundleChangeNotifier notifier => new NotifyingReadOnlyBundleProvider(new ReadOnlyBundleProvider(provider), notifier),
            _ => new ReadOnlyBundleProvider(provider),
        };
    }
}

/// <summary>
/// The read-only view of a provider that signals changes: the downgrade changes what can be written, never how a change is learnt (spec §5.3).
/// It composes a <see cref="ReadOnlyBundleProvider"/> rather than deriving from it, so that class stays sealed: <c>AsReadOnly</c> returns a
/// view as it is, and a host class derived from one could have re-implemented a member and come back unwrapped (#313).
/// </summary>
internal sealed class NotifyingReadOnlyBundleProvider(ReadOnlyBundleProvider view, IBundleChangeNotifier notifier)
    : IBundleProvider, IProviderScope, IPrunedBundleListing, IBundleChangeNotifier
{
    public string Id => view.Id;

    public string Location => view.Location;

    public BundleProviderCapabilities Capabilities => view.Capabilities;

    public BundleKeyConstraints NativeConstraints => view.NativeConstraints;

    public ValueTask<BundleVersion> GetVersionAsync(BundleLimits limits, CancellationToken ct) => view.GetVersionAsync(limits, ct);

    public IAsyncEnumerable<BundleListing> EnumerateAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) => view.EnumerateAsync(prefix, limits, ct);

    IAsyncEnumerable<BundleListing> IPrunedBundleListing.EnumeratePrunedAsync(BundleKey? prefix, BundleLimits limits, CancellationToken ct) =>
        ((IPrunedBundleListing)view).EnumeratePrunedAsync(prefix, limits, ct);

    public ValueTask<BundleObject> ReadAsync(BundleKey key, BundleObjectVersion? expected, CancellationToken ct) => view.ReadAsync(key, expected, ct);

    public ValueTask<bool> ExistsAsync(BundleKey key, CancellationToken ct) => view.ExistsAsync(key, ct);

    IDisposable IProviderScope.BeginScope() => ((IProviderScope)view).BeginScope();

    public ValueTask<BundleObjectVersion> WriteAsync(BundleKey key, ReadOnlyMemory<byte> content, BundleWriteCondition condition, CancellationToken ct) =>
        view.WriteAsync(key, content, condition, ct);

    public ValueTask DeleteAsync(BundleKey key, BundleWriteCondition condition, CancellationToken ct) => view.DeleteAsync(key, condition, ct);

    public IDisposable Subscribe(Action onChange) => notifier.Subscribe(onChange);
}
