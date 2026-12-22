// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net.Providers;

/// <summary>What <see cref="ResourceKeyResolver.Resolve"/> made of a §6.2 value.</summary>
public enum ResourceKeyOutcome
{
    /// <summary>An external URI reference (a scheme or a leading <c>//</c>), never dereferenced.</summary>
    Url,

    /// <summary>The value climbs above the bundle root.</summary>
    Unsafe,

    /// <summary>A syntactically valid key under the root whose existence and policy are checked by the caller.</summary>
    Candidate,

    /// <summary>The value resolves to the bundle root itself, which has no key.</summary>
    Root,

    /// <summary>The value names a directory prefix, whose key never names an object to read.</summary>
    Prefix,

    /// <summary>The value is empty or cannot produce a valid key, for example because of a malformed escape.</summary>
    Unresolvable,
}

/// <summary>
/// Resolves an OKF v0.3 §6.2 path value lexically. A leading <c>/</c> selects the bundle root.
/// Other local paths start in the directory containing the file. The resolver strips query and
/// fragment suffixes and percent-decodes each path segment once. There is no filesystem access.
/// See <see cref="Bundle.ResolveResourceKeyAsync"/> for the §12.1 compatibility fallback.
/// </summary>
public static class ResourceKeyResolver
{
    /// <summary>Resolves <paramref name="rawPath"/> relative to <paramref name="conceptKey"/>'s prefix or the root.</summary>
    public static ResourceKeyOutcome Resolve(BundleKey conceptKey, string rawPath, out BundleKey? key)
    {
        ArgumentNullException.ThrowIfNull(conceptKey);
        ArgumentNullException.ThrowIfNull(rawPath);
        var result = OkfPathResolver.Resolve(conceptKey, rawPath, PathContext.Field);
        key = result.Key;
        return result.Kind switch
        {
            PathResolutionKind.External => ResourceKeyOutcome.Url,
            PathResolutionKind.Outside => ResourceKeyOutcome.Unsafe,
            PathResolutionKind.Directory => key is null ? ResourceKeyOutcome.Root : ResourceKeyOutcome.Prefix,
            PathResolutionKind.Key => ResourceKeyOutcome.Candidate,
            _ => ResourceKeyOutcome.Unresolvable,
        };
    }
}
