// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net;

/// <summary>
/// How a §6.2 path-valued frontmatter field's raw string is shaped, which
/// determines how <see cref="Bundle.TryResolveResourceKey"/> resolves it.
/// </summary>
public enum FrontmatterResourceKind
{
    /// <summary>An external URI reference with a scheme or a leading <c>//</c>. Never resolved to a local path.</summary>
    Url,

    /// <summary>A local path with a leading <c>/</c>, resolved from the bundle root (OKF v0.3 §6).</summary>
    BundleRelative,

    /// <summary>
    /// A local path resolved first from the concept's directory (OKF v0.3 §6).
    /// A missing candidate can fall back to the root for earlier bundles (§12.1).
    /// </summary>
    ConceptRelative,

    /// <summary>A provenance scope descriptor, which has no followable path (OKF v0.3 §5.1, §6.2).</summary>
    ScopeDescriptor,
}

/// <summary>The outcome of resolving a §6.2 path-valued frontmatter field to a key via <see cref="Bundle.TryResolveResourceKey"/> (or, before the seam, to a filesystem path).</summary>
public enum ResourceResolutionStatus
{
    /// <summary>The value is an external URI reference and was never resolved to a local path.</summary>
    Url,

    /// <summary>The resolved path is within the bundle root and the file exists.</summary>
    Resolved,

    /// <summary>The resolved path is within the bundle root but the file does not exist.</summary>
    Missing,

    /// <summary>
    /// The value would escape the bundle root, cannot produce a valid key, or was refused by the key policy or provider.
    /// </summary>
    Unsafe,
}

/// <summary>
/// One path-valued frontmatter field (§6.2), as enumerated by
/// <see cref="OkfDocument.FrontmatterResources"/>.
/// </summary>
/// <param name="Field">
/// The field's dotted/indexed label, e.g. <c>resource</c>, <c>sources[0].resource</c>,
/// <c>computation</c>, <c>executor.resource</c>, <c>attester.resource</c>, or <c>superseded_by</c>.
/// </param>
/// <param name="RawPath">The field's raw string value, exactly as written in the frontmatter.</param>
/// <param name="Kind">How <paramref name="RawPath"/> is shaped (§6.2).</param>
public readonly record struct FrontmatterResource(string Field, string RawPath, FrontmatterResourceKind Kind);

/// <summary>Classifies §6.2 path-valued frontmatter values.</summary>
internal static class FrontmatterResourceClassifier
{
    internal static FrontmatterResourceKind KindOf(string rawPath) => OkfPathResolver.Classify(rawPath);

    internal static FrontmatterResourceKind SourceKindOf(string rawPath)
    {
        var trimmed = rawPath.AsSpan().Trim(OkfPathResolver.EdgeWhitespace);
        return trimmed.Contains(' ') && !OkfPathResolver.HasUriScheme(trimmed)
            ? FrontmatterResourceKind.ScopeDescriptor
            : OkfPathResolver.Classify(trimmed);
    }
}
