// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>
/// An error produced while EMITTING YAML — a <see cref="YamlValue"/> the
/// emitter refuses to write: one nested deeper than the parser's nesting
/// limit, one that reuses collections or long strings so much that writing
/// every reuse in full (the emitter writes no anchors or aliases) would pass
/// the emitter's sharing limit, one whose text would pass the emitter's total
/// output limit, a mapping with two keys YAML holds equal, or a value with a
/// tag the reader would not give back. All but the last can only be built in
/// code; the last can also be read, from a tag only a <c>%TAG</c> directive
/// writes.
///
/// It derives from <see cref="OkfException"/> for one reason: the parser
/// signals the same condition as a <see cref="YamlParseException"/>, which is
/// an <see cref="OkfException"/>, and every layer that turns library failures
/// into data already catches that base type
/// (<c>BundleConceptWriter</c>'s <c>RunTool</c>, the CLI's top-level handler).
/// A bare <see cref="InvalidOperationException"/> here escaped both: it threw
/// out of <c>okf_verify</c> into the MCP host, and killed the CLI with a stack
/// trace — while <c>VerificationOutcome</c> promises errors-as-data, never
/// thrown. The type is what makes that promise true on every path, so an
/// emitter failure must never be signalled with anything else.
/// </summary>
public sealed class YamlEmitException : OkfException
{
    /// <summary>Creates the exception with a descriptive message.</summary>
    /// <param name="message">What could not be emitted.</param>
    public YamlEmitException(string message)
        : base($"YAML emit error: {message}")
    {
    }
}
