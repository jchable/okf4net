// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OkfProducer.Core.CodeGraph;

/// <summary>
/// One call expression found in source, before resolution. <see cref="Offset"/> is a UTF-8 byte
/// offset into <see cref="RelativePath"/>'s contents (see <see cref="SymbolFact"/> for why).
/// </summary>
public sealed record CallSite(
    string CallerContainer,
    string CallerName,
    string CalledName,
    string RelativePath,
    int Offset)
{
    /// <summary>The language of the caller and any resolved target.</summary>
    public string? Language { get; init; }

    // A TypeScript this.member() call can only name a member of its enclosing type here.
    internal string? RequiredTargetContainer { get; init; }

    // Older callers can omit Language when their graph has exactly one language.
    internal static string? SingleLanguage(IEnumerable<string> languages)
    {
        var distinct = languages.Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return distinct.Length == 1 ? distinct[0] : null;
    }
}
