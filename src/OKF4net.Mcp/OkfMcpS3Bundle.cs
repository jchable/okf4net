// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics.CodeAnalysis;
using Amazon.Runtime;
using OKF4net.Providers;
using OKF4net.Providers.S3;

namespace OKF4net.Mcp;

/// <summary>Opens the handle <c>okf-mcp</c> serves an S3 bundle from.</summary>
internal static class OkfMcpS3Bundle
{
    /// <summary>
    /// Builds the provider and its handle. No request is sent: a bucket that is missing or refused
    /// shows at the first tool call. The caller disposes the handle, then its provider.
    /// <paramref name="credentials"/> is not called for an anonymous source. On failure
    /// <paramref name="error"/> is one line for the operator.
    /// </summary>
    public static bool TryOpen(
        OkfMcpS3Options options,
        Func<AWSCredentials> credentials,
        [NotNullWhen(true)] out BundleHandle? handle,
        [NotNullWhen(false)] out string? error)
    {
        handle = null;

        AWSCredentials? resolved = null;
        if (!options.Source.Anonymous)
        {
            try
            {
                resolved = credentials();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // The SDK's own text, for the operator's log: it names the sources it tried.
                error = $"could not resolve AWS credentials ({e.Message}). For a public bucket, set {OkfMcpS3Config.AnonymousEnv}=1."
                    .ReplaceLineEndings(" ");
                return false;
            }
        }

        S3BundleProvider provider;
        try
        {
            provider = resolved is null
                ? new S3BundleProvider(options.Source)
                : new S3BundleProvider(resolved, options.Source);
        }
        catch (ArgumentException e)
        {
            error = Explain(e);
            return false;
        }

        handle = new BundleHandle(provider, BundleLoadOptions.Default, BundleRefreshPolicy.Every(options.Refresh));
        error = null;
        return true;
    }

    /// <summary>The provider's refusal, without the framework's parameter suffix, with the variable that lifts it.</summary>
    private static string Explain(ArgumentException refusal)
    {
        var message = refusal.Message;
        var suffix = message.IndexOf(" (Parameter ", StringComparison.Ordinal);
        message = (suffix < 0 ? message : message[..suffix]).ReplaceLineEndings(" ");

        if (message.Contains("AllowInsecureHttp", StringComparison.Ordinal))
        {
            return $"{message} Set {OkfMcpS3Config.AllowHttpEnv}=1.";
        }

        return message.Contains("ForcePathStyle", StringComparison.Ordinal)
            ? $"{message} Set {OkfMcpS3Config.PathStyleEnv}=1."
            : message;
    }
}
