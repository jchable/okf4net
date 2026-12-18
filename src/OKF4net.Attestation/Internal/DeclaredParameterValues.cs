// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Attestation.Internal;

internal static class DeclaredParameterValues
{
    /// <summary>Copies only supplied values whose names match the contract verbatim (v0.3 §10.3).</summary>
    internal static Dictionary<string, object?> Filter(
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyList<ComputationParameter> declared)
    {
        var names = declared.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        return values.Where(pair => names.Contains(pair.Key)).ToDictionary(StringComparer.Ordinal);
    }
}
