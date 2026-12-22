// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Mcp;

/// <summary>
/// Tells the operator what a <see cref="BundleHandle"/> keeps to itself. After a first load, a
/// reload that fails is absorbed and the last copy goes on being served, so an expired session or
/// a revoked access would otherwise look like a healthy server serving current knowledge. This is
/// the host log of #139 (security framing §3): it carries the causes, which no tool result does.
/// </summary>
/// <param name="handle">The handle the tools read through.</param>
/// <param name="log">Where the lines go. <c>Program</c> passes stderr: stdout is the protocol's.</param>
internal sealed class OkfMcpLoadReport(BundleHandle handle, TextWriter log)
{
    private const int MaxCauses = 5;

    private readonly object _gate = new();
    private string? _reported;

    /// <summary>
    /// Writes one line when the state of the last load has changed since the previous call: a new
    /// failure, or the end of one. Called after each tool call; the same failure repeated is
    /// written once.
    /// </summary>
    public void Check()
    {
        lock (_gate)
        {
            var failure = handle.LastLoadError;
            var described = failure is null ? null : Describe(failure);
            if (described == _reported)
            {
                return;
            }

            _reported = described;
            log.WriteLine(described is null
                ? "okf-mcp: the bundle is readable again."
                : handle.IsStale
                    ? $"okf-mcp: the bundle could not be read again; still serving the last copy that loaded. {described}"
                    : $"okf-mcp: the bundle could not be loaded. {described}");
        }
    }

    /// <summary>The failure and its causes, outermost first, on one line.</summary>
    private static string Describe(Exception failure)
    {
        var causes = new List<string>();
        for (Exception? e = failure; e is not null && causes.Count < MaxCauses; e = e.InnerException)
        {
            causes.Add($"{e.GetType().Name}: {e.Message}");
        }

        return string.Join(" <- ", causes).ReplaceLineEndings(" ");
    }
}
