// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

internal static class DisplayText
{
    /// <summary>Truncates at a code point boundary, counting the ellipsis towards the limit.</summary>
    internal static string TruncateCodePoints(string text, int limit)
    {
        var visited = 0;
        return TruncateCodePoints(text, limit, ref visited);
    }

    internal static string TruncateCodePoints(string text, int limit, ref int visited)
    {
        var cut = 0;
        var points = 0;
        for (var i = 0; i < text.Length && points <= limit; points++)
        {
            if (points == limit - 1)
            {
                cut = i;
            }

            visited++;
            i += char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
        }

        return points <= limit ? text : string.Concat(text.AsSpan(0, cut).TrimEnd(), "\u2026");
    }
}
