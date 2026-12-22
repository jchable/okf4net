// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>Checks SPDX 3.0.1 Annex B syntax for an OKF v0.3 §8.1 license, without a license list.</summary>
internal static class SpdxExpression
{
    internal static bool HasValidSyntax(string expression)
    {
        var rest = TrimSpace(expression.AsSpan());
        var depth = 0;
        while (true)
        {
            while (Take(ref rest, '('))
            {
                depth++;
                rest = TrimSpace(rest);
            }

            if (!ReadLicense(ref rest))
            {
                return false;
            }

            var separated = TrimSpace(rest).Length != rest.Length;
            rest = TrimSpace(rest);
            while (Take(ref rest, ')'))
            {
                if (depth-- == 0)
                {
                    return false;
                }

                separated = true;
                rest = TrimSpace(rest);
            }

            if (rest.IsEmpty)
            {
                return depth == 0;
            }

            if (!separated || ReadIdentifier(ref rest) is not ("AND" or "and" or "OR" or "or")
                || rest.IsEmpty || rest[0] is not (' ' or '\t' or '('))
            {
                return false;
            }

            rest = TrimSpace(rest);
        }
    }

    private static bool ReadLicense(ref ReadOnlySpan<char> rest)
    {
        if (!ReadTerm(ref rest, "LicenseRef-", out var reference))
        {
            return false;
        }

        if (!reference)
        {
            Take(ref rest, '+');
        }

        var next = TrimSpace(rest);
        if (next.Length == rest.Length || ReadIdentifier(ref next) is not ("WITH" or "with"))
        {
            return true;
        }

        rest = TrimSpace(next);
        return rest.Length != next.Length && ReadTerm(ref rest, "AdditionRef-", out _);
    }

    private static bool ReadTerm(ref ReadOnlySpan<char> rest, string referencePrefix, out bool reference)
    {
        const string DocumentPrefix = "DocumentRef-";
        var id = ReadIdentifier(ref rest);
        var qualified = id.StartsWith(DocumentPrefix, StringComparison.OrdinalIgnoreCase);
        if (qualified)
        {
            if (!HasSuffix(id, DocumentPrefix) || !Take(ref rest, ':'))
            {
                reference = false;
                return false;
            }

            id = ReadIdentifier(ref rest);
        }

        reference = HasSuffix(id, referencePrefix);
        return reference || (!qualified && !id.IsEmpty
            && id is not ("AND" or "and" or "OR" or "or" or "WITH" or "with")
            && !id.StartsWith("LicenseRef-", StringComparison.OrdinalIgnoreCase)
            && !id.StartsWith("AdditionRef-", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasSuffix(ReadOnlySpan<char> id, string prefix) =>
        id.Length > prefix.Length && id.StartsWith(prefix, StringComparison.Ordinal);

    private static ReadOnlySpan<char> ReadIdentifier(ref ReadOnlySpan<char> rest)
    {
        var end = 0;
        while (end < rest.Length && (char.IsAsciiLetterOrDigit(rest[end]) || rest[end] is '-' or '.'))
        {
            end++;
        }

        var id = rest[..end];
        rest = rest[end..];
        return id;
    }

    private static bool Take(ref ReadOnlySpan<char> rest, char token)
    {
        if (rest.IsEmpty || rest[0] != token)
        {
            return false;
        }

        rest = rest[1..];
        return true;
    }

    private static ReadOnlySpan<char> TrimSpace(ReadOnlySpan<char> value) => value.TrimStart(" \t");
}
