// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Attestation.Internal;
using OKF4net.Internal;

namespace OKF4net.Attestation.Containers.Internal;

/// <summary>
/// Checks the types of supplied values for the parameters declared in the
/// contract (v0.3 §10.2). Direct binder calls use the same name filter as
/// the orchestrator (v0.3 §10.3).
/// </summary>
internal static class DeclaredParameterFilter
{
    /// <summary>
    /// Returns a new dictionary containing only the entries of
    /// <paramref name="values"/> whose key names a parameter in
    /// <paramref name="declared"/>, each checked against that parameter's
    /// declared <c>type</c> via <see cref="CheckType"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> FilterAndTypeCheck(
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyList<ComputationParameter> declared)
    {
        var result = DeclaredParameterValues.Filter(values, declared);
        foreach (var parameter in declared)
        {
            if (result.TryGetValue(parameter.Name, out var value))
            {
                CheckType(value, parameter.Type);
            }
        }

        return result;
    }

    /// <summary>
    /// Rejects a value whose CLR type is incompatible with a known declared
    /// <paramref name="declaredType"/> string. An unrecognized type name is
    /// accepted as-is (§3's permissive-loading philosophy: judgment on
    /// unknown shapes is deferred, not a hard failure here).
    /// </summary>
    private static void CheckType(object? value, string? declaredType)
    {
        if (value is null || declaredType is null)
        {
            return;
        }

        var ok = declaredType switch
        {
            "integer" => value is int or long,
            "number" => value is int or long or float or double or decimal,
            "boolean" => value is bool,
            "string" => value is string,
            "date" => value is DateOnly or DateTime or DateTimeOffset
                || value is string { Length: 10 } date && OkfTimestamp.IsConformant(date),
            "timestamp" => value is DateTime or DateTimeOffset
                || value is string { Length: > 10 } timestamp && OkfTimestamp.IsConformant(timestamp),
            _ => true,
        };

        if (!ok)
        {
            var detail = value is string && declaredType is "date" or "timestamp"
                ? "has an invalid RFC 3339 format for that type"
                : $"has an incompatible CLR type: {value.GetType().Name}";
            throw new AttestationDiagnosticException($"parameter value for declared type '{declaredType}' {detail}");
        }
    }
}
