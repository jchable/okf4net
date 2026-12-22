// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OKF4net.Agents;
using OKF4net.Mcp;
using OKF4net.Providers;

// Resolve configuration up front; a misconfigured launch must fail loudly on
// stderr (stdout is reserved for the JSON-RPC stream) with a non-zero code.
if (!OkfMcpConfig.TryResolve(args, Environment.GetEnvironmentVariable, out var bundleRoot, out var readOnly, out var error))
{
    // Spec: print a one-line usage/error to stderr and exit non-zero. Kept as a
    // single line via OkfMcpConfig.FormatStartupError (unit-tested) rather than
    // an error line + a separate usage line.
    Console.Error.WriteLine(OkfMcpConfig.FormatStartupError(error));
    return 2;
}

OkfBundleTools tools;
BundleHandle? s3Handle = null;
var details = readOnly ? " (read-only)" : string.Empty;
if (OkfMcpS3Config.IsS3Root(bundleRoot))
{
    // TryResolve accepted these variables; reading them again yields the options themselves.
    if (!OkfMcpS3Config.TryParse(bundleRoot, Environment.GetEnvironmentVariable, out var s3, out error)
        || !OkfMcpS3Bundle.TryOpen(s3, OkfMcpAwsCredentials.ResolveFromEnvironment, out s3Handle, out error))
    {
        Console.Error.WriteLine(OkfMcpConfig.FormatStartupError(error));
        return 2;
    }

    tools = new OkfBundleTools(s3Handle);
    details = $" (read-only, checked for changes at most every {s3.Refresh.TotalSeconds:0} s)";
}
else
{
    tools = new OkfBundleTools(bundleRoot);
}

// Discovery can pick a bundle the user never named on the command line or in
// OKF_BUNDLE_ROOT; announce the resolved root on stderr so every resolution —
// explicit, env-supplied, or discovered — is visible, not only failures.
Console.Error.WriteLine($"okf-mcp: serving bundle root {bundleRoot}{details}");

// Disposed in reverse order of declaration: the handle first, then its provider.
using var ownedProvider = s3Handle?.Provider as IDisposable;
using var ownedHandle = s3Handle;

// A handle over a remote store can go on serving its last copy after the store stops answering.
Action? afterCall = s3Handle is null ? null : new OkfMcpLoadReport(s3Handle, Console.Error).Check;

var builder = Host.CreateApplicationBuilder();

// stdio invariant: every log line goes to stderr so it can never corrupt the
// JSON-RPC protocol carried on stdout.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

var informational = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
var version = (informational ?? "0.0.0").Split('+')[0];

OkfMcpHost.ConfigureServices(builder.Services, tools, readOnly, version, afterCall).WithStdioServerTransport();

await builder.Build().RunAsync();
return 0;
