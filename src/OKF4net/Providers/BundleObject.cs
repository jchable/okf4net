// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Providers;

/// <summary>An opaque version token for one object; only the provider knows how it is built. Compared ordinally.</summary>
public readonly record struct BundleObjectVersion(string Token)
{
    // Filesystem write evidence, outside the opaque content token's identity.
    internal long? CommittedModifiedTicks { get; init; }

    /// <summary>Compares the provider's opaque tokens.</summary>
    public bool Equals(BundleObjectVersion other) => Token == other.Token;

    /// <inheritdoc/>
    public override int GetHashCode() => Token is null ? 0 : StringComparer.Ordinal.GetHashCode(Token);
}

/// <summary>An opaque version token for a whole bundle, cheap to obtain; drives refresh decisions. Compared ordinally.</summary>
public readonly record struct BundleVersion(string Token);

/// <summary>One entry of a provider listing: the raw name (relative to the root, <c>/</c>-separated, not yet validated), its length and version when the backend gives them for free.</summary>
public sealed record BundleListing(string RawName, long? Length, BundleObjectVersion? Version)
{
    // Filesystem listing evidence. Its object version is a content hash and is not known at listing time.
    internal long? ModifiedTicks { get; init; }

    /// <summary>Compares the provider's public listing fields.</summary>
    public bool Equals(BundleListing? other) =>
        other is not null && RawName == other.RawName && Length == other.Length && Version == other.Version;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(RawName, Length, Version);
}

/// <summary>An object read from a provider: its content stream (owned by this instance) and its version. The core reads the stream counting bytes (spec §6).</summary>
public sealed class BundleObject : IDisposable, IAsyncDisposable
{
    /// <summary>Creates an object over <paramref name="content"/>; disposing the object disposes the stream.</summary>
    public BundleObject(Stream content, BundleObjectVersion version, long? length)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
        Version = version;
        Length = length;
    }

    /// <summary>The content, positioned at its start.</summary>
    public Stream Content { get; }

    /// <summary>The object's version at the time of the read.</summary>
    public BundleObjectVersion Version { get; }

    /// <summary>The length in bytes when the provider knows it before reading.</summary>
    public long? Length { get; }

    /// <inheritdoc/>
    public void Dispose() => Content.Dispose();

    /// <summary>Disposes <see cref="Content"/> asynchronously.</summary>
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>How a write or delete is conditioned (spec §4).</summary>
public enum BundleWriteConditionKind
{
    /// <summary>Unconditional.</summary>
    None,

    /// <summary>Succeeds only if no object exists under the key (a create).</summary>
    MustNotExist,

    /// <summary>Succeeds only if the current version equals <see cref="BundleWriteCondition.Expected"/>.</summary>
    IfMatch,
}

/// <summary>The condition a provider checks atomically with a write or delete (spec §4).</summary>
public readonly record struct BundleWriteCondition(BundleWriteConditionKind Kind, BundleObjectVersion? Expected)
{
    /// <summary>Unconditional.</summary>
    public static BundleWriteCondition None => new(BundleWriteConditionKind.None, null);

    /// <summary>Create only.</summary>
    public static BundleWriteCondition MustNotExist => new(BundleWriteConditionKind.MustNotExist, null);

    /// <summary>Replace only if the current version is <paramref name="expected"/>.</summary>
    public static BundleWriteCondition IfMatch(BundleObjectVersion expected) => new(BundleWriteConditionKind.IfMatch, expected);
}

/// <summary>What a provider can do beyond reading (spec §3): reading is never optional.</summary>
/// <param name="CanWrite">Whether <see cref="IBundleProvider.WriteAsync"/> and <see cref="IBundleProvider.DeleteAsync"/> may be used; when <see langword="false"/> they throw <see cref="BundleReadOnlyException"/>.</param>
/// <param name="CompletesSynchronously">Whether every operation of the provider returns an already-completed task (#152). Only such a provider can serve the library's synchronous entry points, which refuse a side-effecting call on any other before starting it, and never wait for an incomplete task. The filesystem provider is one; it defaults to <see langword="false"/> so a host's provider is asynchronous unless it says otherwise.</param>
public sealed record BundleProviderCapabilities(bool CanWrite, bool CompletesSynchronously = false);

/// <summary>The bounds of spec §6. The core enforces sizes, counts and depth on what it receives; a provider enforces the same on its own walks, and the network bounds on its requests.</summary>
public sealed record BundleLimits
{
    /// <summary>
    /// The spec's defaults: finite, so that a hostile or runaway provider cannot exhaust
    /// memory, and large enough that no real bundle reaches them (OKF §11.1 imposes no size
    /// constraint). Hosts reading untrusted storage should lower them.
    /// </summary>
    public static BundleLimits Default { get; } = new();

    /// <summary>Largest object the core reads, in bytes (256 MiB).</summary>
    public long MaxObjectBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>
    /// Largest listing, every listed entry counted whatever its name (10 000 000).
    /// Bundle loading through the filesystem provider or its in-library wrappers does not enter dot
    /// directories (their names count, their contents do not). Its public listing, also used through a host's own
    /// decorator, counts them; S3 and embedded-resource listings count dot objects too.
    /// </summary>
    public int MaxEntries { get; init; } = 10_000_000;

    /// <summary>
    /// Deepest name a listing may hold, in segments (1 024). The core skips dot names
    /// (OKF v0.3 §3.2); a public filesystem listing applies this bound to every name.
    /// Other directories and non-<c>.md</c> files count, so the default sits
    /// well above the deepest key the 1 024-byte <see cref="BundleKey.MaxUtf8Bytes"/> admits
    /// (at most 512 segments).
    /// <para><b>Stack.</b> <see cref="FileSystemBundleProvider"/> walks the tree recursively and
    /// needs roughly 0.6 KB of stack per level, so the default depth takes about 0.6 MB. A host
    /// that runs <c>Bundle.Load</c> over untrusted storage on a thread of 512 KB or less should
    /// lower this bound: a stack overflow cannot be caught.</para>
    /// </summary>
    public int MaxDepth { get; init; } = 1024;

    /// <summary>Longest key, in UTF-8 bytes (1 024; also <see cref="BundleKey.MaxUtf8Bytes"/>).</summary>
    public int MaxKeyBytes { get; init; } = BundleKey.MaxUtf8Bytes;

    /// <summary>Per-request timeout for network providers (30 s); unused by the filesystem.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Concurrent requests for network providers (16); unused by the filesystem.</summary>
    public int MaxConcurrentRequests { get; init; } = 16;
}
