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

    /// <summary>
    /// The most characters aliases may copy in one document: the scalars' text, and the tags
    /// the copies keep (ruling R21 b), which are written with every copy.
    /// </summary>
    internal const int MaxAliasCopiedChars = 16 * 1024 * 1024;

    /// <summary>
    /// The most block indentation the nodes aliases copy in one document would take when
    /// written: the sum, over the copied nodes, of 2 x the node's depth where the copy stands,
    /// the root's children at depth 1 (ruling R21 c). A deep anchored value copied a few dozen
    /// times stays within the node bound and would still be written as tens of megabytes of
    /// indentation by every consumer that writes it (the viewer, the agent tools, the writer).
    /// </summary>
    internal const int MaxAliasCopiedIndentation = 16 * 1024 * 1024;

    /// <summary>The message of the refusal of a document nested past <see cref="MaxNestingDepth"/>.</summary>
    internal const string NestingDepthExceededMessage = "nesting depth limit exceeded";

    /// <summary>
    /// The message of the emitter's second guard beside <see cref="MaxNestingDepth"/>: every
    /// level it writes also asks <see cref="System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack"/>
    /// whether the current thread has stack left, and refuses with a catchable exception when it
    /// does not. The reader never recurses and needs no such guard. It keeps the limit's
    /// wording, so a caller matching "nesting depth limit exceeded" sees both.
    /// </summary>
    internal const string InsufficientStackMessage = "nesting depth limit exceeded: not enough stack left on this thread";

    /// <summary>
    /// The most characters of tags resolved through a tag handle (prefix plus suffix) in one
    /// document: a long <c>%TAG</c> prefix would otherwise be copied into every tag that uses it.
    /// </summary>
    internal const int MaxResolvedTagChars = 16 * 1024 * 1024;

    /// <summary>The longest implicit key YAML allows, in characters (YAML 1.2.2 §7.4.2, rule 154).</summary>
    internal const int MaxImplicitKeyLength = 1024;
}
