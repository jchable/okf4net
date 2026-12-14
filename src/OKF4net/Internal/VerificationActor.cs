// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace OKF4net.Internal;

/// <summary>The shared write-time identity check for verification actors (OKF v0.3 §7).</summary>
internal static class VerificationActor
{
    // Actor.Parse remains the permissive reader: changing its well-formedness
    // would change diagnostics for stored files. A new verification must name
    // someone: neither an invisible id nor an invisible producer/version does.
    internal static bool IsValid(string raw)
    {
        var actor = Actor.Parse(raw);
        return actor.IsWellFormed && (actor.Id is { } id
            ? HasVisibleCharacter(id)
            : HasVisibleCharacter(actor.Producer!) && HasVisibleCharacter(actor.Version!));
    }

    private static bool HasVisibleCharacter(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned
                || IsInvisibleLetterOrMark(rune.Value))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    // Default-ignorable letters/marks are not whitespace or Format: Hangul
    // fillers, combining grapheme joiner, Khmer inherent vowels and variation
    // selectors (including supplementary selectors). Ordinary combining marks
    // and non-Latin letters remain valid; identities are never trimmed or folded.
    private static bool IsInvisibleLetterOrMark(int value) => value is
        0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5
        or >= 0x180B and <= 0x180D or 0x180F
        or 0x3164 or >= 0xFE00 and <= 0xFE0F or 0xFFA0
        or >= 0xE0100 and <= 0xE01EF;
}
