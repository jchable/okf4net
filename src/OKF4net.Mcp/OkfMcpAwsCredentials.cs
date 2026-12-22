// SPDX-License-Identifier: LGPL-3.0-or-later
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;
using Amazon.Runtime.Credentials;

namespace OKF4net.Mcp;

/// <summary>
/// The one place <c>okf-mcp</c> reads ambient AWS credentials. It is a leaf executable, so it may
/// opt into the SDK's default chain in its own composition root (#139, security framing §3); the
/// S3 provider itself is handed the result and never looks for a credential.
/// </summary>
internal static class OkfMcpAwsCredentials
{
    /// <summary>The credentials of this process's environment and AWS configuration files.</summary>
    public static AWSCredentials ResolveFromEnvironment() =>
        Resolve(
            Environment.GetEnvironmentVariable,
            new CredentialProfileStoreChain(),
            static () => DefaultAWSCredentialsIdentityResolver.GetCredentials());

    /// <summary>
    /// <paramref name="defaultChain"/>, except for one case it cannot serve: it refuses an SSO
    /// profile (measured with AWSSDK.Core 4.1.0). When the environment holds neither an access key
    /// nor a web identity token -- both of which that chain puts before any profile -- and the
    /// selected profile is an SSO one, it is read from the profile store. The token comes from the
    /// cache <c>aws sso login</c> fills; no sign-in is ever started from here.
    /// </summary>
    internal static AWSCredentials Resolve(
        Func<string, string?> getEnv,
        CredentialProfileStoreChain profiles,
        Func<AWSCredentials> defaultChain)
    {
        var webIdentity = !string.IsNullOrEmpty(getEnv("AWS_WEB_IDENTITY_TOKEN_FILE")) && !string.IsNullOrEmpty(getEnv("AWS_ROLE_ARN"));
        if (string.IsNullOrEmpty(getEnv("AWS_ACCESS_KEY_ID")) && !webIdentity)
        {
            var name = getEnv("AWS_PROFILE") is { Length: > 0 } selected ? selected : "default";
            if (profiles.TryGetProfile(name, out var profile)
                && (!string.IsNullOrEmpty(profile.Options.SsoSession) || !string.IsNullOrEmpty(profile.Options.SsoStartUrl))
                && profiles.TryGetAWSCredentials(name, out var credentials))
            {
                return credentials;
            }
        }

        return defaultChain();
    }
}
