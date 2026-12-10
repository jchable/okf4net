// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net;

/// <summary>Why a non-reserved Markdown file is not a concept (OKF v0.3 §3.2).</summary>
public enum NonConceptReason
{
    /// <summary>The file has no frontmatter block.</summary>
    NoFrontmatter,

    /// <summary>The frontmatter has no non-empty <c>type</c>.</summary>
    NoType,

    /// <summary>The file is not UTF-8 and its bytes do not begin with an exact opening fence.</summary>
    NotUtf8,
}

/// <summary>A non-reserved Markdown file skipped as a non-concept (OKF v0.3 §3.2, §11.1).</summary>
/// <param name="Key">The file's bundle-relative key.</param>
/// <param name="Reason">Why the file is not a concept.</param>
public sealed record NonConceptFile(BundleKey Key, NonConceptReason Reason)
{
    internal string? DisplacedFenceCause { get; init; }

    internal bool FenceHasTrailingBlanks { get; init; }
}
