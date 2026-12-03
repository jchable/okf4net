// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Yaml;

/// <summary>
/// The resource bounds of the YAML reader (design §6.1, "Bornes de ressources"): the only
/// reasons it refuses valid YAML 1.2.
/// </summary>
internal static class YamlLimits
{
    /// <summary>The deepest nesting of collections a document may have.</summary>
    internal const int MaxNestingDepth = 1000;

    /// <summary>The most nodes aliases may copy in one document, descendants included.</summary>
    internal const int MaxAliasCopiedNodes = 100_000;

    /// <summary>The most scalar characters aliases may copy in one document.</summary>
    internal const int MaxAliasCopiedChars = 16 * 1024 * 1024;

    /// <summary>The message of the refusal of a document nested past <see cref="MaxNestingDepth"/>.</summary>
    internal const string NestingDepthExceededMessage = "nesting depth limit exceeded";

    /// <summary>The longest implicit key YAML allows, in characters (YAML 1.2.2 §7.4.2, rule 154).</summary>
    internal const int MaxImplicitKeyLength = 1024;
}
