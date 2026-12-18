// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>The ASCII segment rule used by catalog and memory identifiers and by slug generation.</summary>
internal static class CatalogIdentifier
{
    internal static void ValidateSegment(string segment)
    {
        if (!IsValidSegment(segment))
        {
            throw new ConceptIdException($"Invalid concept id segment: {DebugQuote.Quote(segment)}");
        }
    }

    internal static bool IsValidSegment(string segment)
    {
        if (segment.Length == 0 || !IsFirstCharacter(segment[0]))
        {
            return false;
        }

        for (var i = 1; i < segment.Length; i++)
        {
            if (!IsLaterCharacter(segment[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsFirstCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    internal static bool IsLaterCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-';
}
