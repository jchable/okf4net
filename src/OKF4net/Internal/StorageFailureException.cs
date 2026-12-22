// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Internal;

/// <summary>A path-free diagnostic for a failure raised at a storage boundary.</summary>
internal sealed class StorageFailureException(string subject, bool read, Exception cause)
    : OkfException(Describe(subject, read, cause), cause)
{
    private static string Describe(string subject, bool read, Exception cause) =>
        $"{subject} could not be {(read ? "read" : "written")} ({cause.GetType().Name})";

    internal static async ValueTask<T> TranslateAsync<T>(Func<ValueTask<T>> operation, string subject, bool read, bool translate = true)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception e) when (translate && e is not (BundleProviderException or BundleObjectTooLargeException or PathFreeIOException
            or BundleLoadException or BundleKeyException or Bundle.MarkdownEncodingException or StorageFailureException
            or OperationCanceledException or OutOfMemoryException))
        {
            throw new StorageFailureException(subject, read, e);
        }
    }
}

/// <summary>A library-authored I/O exception whose message is safe to show to the caller.</summary>
internal abstract class PathFreeIOException(string message, Exception cause) : IOException(message, cause);
