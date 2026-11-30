// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Providers.S3;

namespace OKF4net.Catalog.S3;

/// <summary>
/// Serves the <c>catalog.json</c> sources that name <c>"provider": "s3"</c>, over the
/// <see cref="S3CatalogConnection"/>s the host declares.
/// </summary>
/// <remarks>
/// <para>A source's settings are <c>bucket</c>, <c>prefix</c> (the whole bucket when absent),
/// <c>displayName</c>, and <c>connection</c>, which may be left out only when a single connection
/// was declared. Nothing else: an endpoint, a region or a credential written in a manifest is
/// rejected as <see cref="CatalogDiagnosticCode.IllegalSetting"/>, so a manifest never chooses
/// where credentials are sent. A source the factory cannot serve rejects the whole load, as
/// <see cref="CatalogDiagnosticCode.ProviderUnavailable"/>. A bucket that is missing or refused is
/// found later, when the source is read, and costs that source only.</para>
/// <para><b>One provider per configuration.</b> The catalog never disposes a provider, and asks for
/// one again whenever it rebuilds a handle, so the factory keeps each provider it built and hands
/// it out again for the same connection, bucket, prefix and display name. They are released when
/// the factory is disposed: dispose it after the catalog. A manifest that keeps changing those
/// values keeps adding providers until then.</para>
/// <para><b>Set a refresh policy.</b> A catalog source is checked on every access by default, and
/// over S3 each check lists the whole prefix, one request per 1,000 objects. A factory cannot
/// choose the policy: the host does, with
/// <see cref="KnowledgeCatalogOptions.RefreshPolicyFor"/> and
/// <see cref="BundleRefreshPolicy.Every"/>.</para>
/// </remarks>
public sealed class S3BundleProviderFactory : IBundleProviderFactory, IDisposable
{
    private const string ConnectionSetting = "connection";
    private const string BucketSetting = "bucket";
    private const string PrefixSetting = "prefix";
    private const string DisplayNameSetting = "displayName";

    private readonly Dictionary<string, S3CatalogConnection> _connections = new(StringComparer.Ordinal);
    private readonly Func<S3CatalogConnection, S3BundleSource, S3BundleProvider> _build;
    private readonly Dictionary<(string Connection, string Bucket, string Prefix, string? DisplayName), (S3BundleProvider Owned, IBundleProvider Served)> _providers = [];
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>A factory over <paramref name="connections"/>, keyed by the name a manifest uses. No request is sent.</summary>
    /// <param name="connections">At least one connection; the dictionary is copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connections"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">No connection, an unnamed one, or one that cannot work; the message names it.</exception>
    public S3BundleProviderFactory(IReadOnlyDictionary<string, S3CatalogConnection> connections)
        : this(connections, Build)
    {
    }

    /// <summary>Tests only: <paramref name="build"/> builds the providers, over a fake network.</summary>
    internal S3BundleProviderFactory(
        IReadOnlyDictionary<string, S3CatalogConnection> connections,
        Func<S3CatalogConnection, S3BundleSource, S3BundleProvider> build)
    {
        ArgumentNullException.ThrowIfNull(connections);
        if (connections.Count == 0)
        {
            throw new ArgumentException("Declare at least one connection.", nameof(connections));
        }

        foreach (var (name, connection) in connections)
        {
            if (string.IsNullOrWhiteSpace(name) || connection is null)
            {
                throw new ArgumentException("Every connection needs a name and a value.", nameof(connections));
            }

            Check(name, connection);
            _connections.Add(name, connection);
        }

        _build = build;
    }

    /// <inheritdoc/>
    public string ProviderType => "s3";

    /// <inheritdoc/>
    public IReadOnlySet<string> AcceptedSettings { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        ConnectionSetting, BucketSetting, PrefixSetting, DisplayNameSetting,
    };

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// No <c>bucket</c>, no <c>connection</c> where several were declared, an undeclared
    /// connection, or a bucket, prefix or display name the provider refuses.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The factory was disposed.</exception>
    public IBundleProvider Create(KnowledgeCatalogSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var (name, connection) = ConnectionOf(source);
        if (!source.Settings.TryGetValue(BucketSetting, out var bucket))
        {
            throw new ArgumentException($"An s3 source needs the '{BucketSetting}' setting.", nameof(source));
        }

        var prefix = source.Settings.TryGetValue(PrefixSetting, out var written) ? PrefixOf(written) : string.Empty;
        var displayName = source.Settings.TryGetValue(DisplayNameSetting, out var display) ? display : null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var key = (name, bucket, prefix, displayName);
            if (!_providers.TryGetValue(key, out var provider))
            {
                var owned = _build(connection, connection.ToSource(bucket, prefix, displayName));
                provider = (owned, new ConnectionScopedProvider(owned, name));
                _providers.Add(key, provider);
            }

            return provider.Served;
        }
    }

    /// <summary>
    /// A written prefix with one trailing <c>/</c> ignored. Never more: <c>"{team}/"</c> with an
    /// empty team is <c>"/"</c>, and trimming that away would read the whole bucket. What is left
    /// with a stray slash is the provider's to refuse.
    /// </summary>
    private static string PrefixOf(string written)
    {
        if (!written.EndsWith('/'))
        {
            return written;
        }

        return written.Length > 1
            ? written[..^1]
            : throw new ArgumentException(
                $"The '{PrefixSetting}' setting is \"/\", which names nothing: leave it out to read the whole bucket.", nameof(written));
    }

    /// <summary>Disposes every provider the factory built. A read through one of them then fails.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var (owned, _) in _providers.Values)
            {
                owned.Dispose();
            }

            _providers.Clear();
        }
    }

    private (string Name, S3CatalogConnection Connection) ConnectionOf(KnowledgeCatalogSource source)
    {
        if (source.Settings.TryGetValue(ConnectionSetting, out var name))
        {
            return _connections.TryGetValue(name, out var named)
                ? (name, named)
                : throw new ArgumentException($"'{name}' is not a connection declared to this factory.", nameof(source));
        }

        if (_connections.Count != 1)
        {
            throw new ArgumentException(
                $"Several connections are declared: the source needs the '{ConnectionSetting}' setting.", nameof(source));
        }

        var only = _connections.Single();
        return (only.Key, only.Value);
    }

    private static S3BundleProvider Build(S3CatalogConnection connection, S3BundleSource source) =>
        connection.Anonymous
            ? new S3BundleProvider(source)
            : new S3BundleProvider(connection.Credentials!, source);

    /// <summary>
    /// Refuses here, where the host reads the reason, a connection that no source could use: a
    /// catalog diagnostic would later carry an exception's type name and nothing else. Building a
    /// provider over a stand-in bucket applies the provider's own rules and sends nothing.
    /// </summary>
    private static void Check(string name, S3CatalogConnection connection)
    {
        if ((connection.Credentials is null) != connection.Anonymous)
        {
            throw new ArgumentException(
                $"Connection '{name}' needs exactly one of Credentials and Anonymous.", nameof(connection));
        }

        try
        {
            Build(connection, connection.ToSource("okf-connection-check", string.Empty, displayName: null)).Dispose();
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException($"Connection '{name}' cannot work: {e.Message}", nameof(connection), e);
        }
    }
}
