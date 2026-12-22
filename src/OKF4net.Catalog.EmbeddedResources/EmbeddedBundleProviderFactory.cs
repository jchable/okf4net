// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using OKF4net.Providers;
using OKF4net.Providers.EmbeddedResources;

namespace OKF4net.Catalog.EmbeddedResources;

/// <summary>
/// Serves the <c>catalog.json</c> sources that name <c>"provider": "embedded"</c> from bundles
/// embedded in the assemblies the host hands over. A manifest chooses among those assemblies and
/// never names one to load: what code a process loads is not configuration, and loading by name
/// does not survive trimming or Native AOT.
/// </summary>
/// <remarks>
/// A source's settings are <c>prefix</c>, the <c>Prefix</c> of the <c>OkfBundle</c> item, and
/// <c>assembly</c>, an assembly's simple name -- which may be left out only when a single assembly
/// was handed over. A source the factory cannot serve rejects the load it is part of, as
/// <see cref="CatalogDiagnosticCode.ProviderUnavailable"/>: the whole manifest, not that source
/// alone. At a reload the previous snapshot is kept. The providers hold nothing to dispose.
/// </remarks>
public sealed class EmbeddedBundleProviderFactory : IBundleProviderFactory
{
    private const string PrefixSetting = "prefix";
    private const string AssemblySetting = "assembly";

    private readonly Dictionary<string, Assembly> _assemblies = new(StringComparer.Ordinal);

    /// <summary>A factory over <paramref name="assemblies"/>, the only ones a manifest can reach.</summary>
    /// <param name="assemblies">At least one run-time assembly; no two with the same simple name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">No assembly, a <see langword="null"/> or dynamic one, or two with one simple name.</exception>
    public EmbeddedBundleProviderFactory(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Length == 0)
        {
            throw new ArgumentException("Hand over at least one assembly holding an embedded bundle.", nameof(assemblies));
        }

        foreach (var assembly in assemblies)
        {
            if (assembly is null || assembly.IsDynamic)
            {
                throw new ArgumentException("Every assembly must be a run-time assembly, not null and not dynamic.", nameof(assemblies));
            }

            var name = assembly.GetName().Name ?? string.Empty;
            if (!_assemblies.TryAdd(name, assembly))
            {
                throw new ArgumentException(
                    $"Two assemblies have the simple name '{name}', which is how a manifest names one.", nameof(assemblies));
            }
        }
    }

    /// <inheritdoc/>
    public string ProviderType => "embedded";

    /// <inheritdoc/>
    public IReadOnlySet<string> AcceptedSettings { get; } =
        new HashSet<string>(StringComparer.Ordinal) { PrefixSetting, AssemblySetting };

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// No <c>prefix</c>, no <c>assembly</c> where several were handed over, an assembly that was
    /// not handed over, or a prefix under which the assembly holds no resource.
    /// </exception>
    public IBundleProvider Create(KnowledgeCatalogSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!source.Settings.TryGetValue(PrefixSetting, out var prefix))
        {
            throw new ArgumentException($"An embedded source needs the '{PrefixSetting}' setting.", nameof(source));
        }

        Assembly? assembly;
        if (source.Settings.TryGetValue(AssemblySetting, out var name))
        {
            if (!_assemblies.TryGetValue(name, out assembly))
            {
                throw new ArgumentException($"'{name}' is not among the assemblies handed to this factory.", nameof(source));
            }
        }
        else if (_assemblies.Count == 1)
        {
            assembly = _assemblies.Values.Single();
        }
        else
        {
            throw new ArgumentException(
                $"Several assemblies were handed to this factory: the source needs the '{AssemblySetting}' setting.", nameof(source));
        }

        return new EmbeddedResourceBundleProvider(assembly, prefix);
    }
}
