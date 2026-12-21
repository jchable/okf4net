// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace OKF4net.Internal;

/// <summary>Whether a value has one of the two readable OKF v0.3 §5 forms.</summary>
internal enum TimestampForm
{
    /// <summary>Not a representable RFC 3339 date-time or full date.</summary>
    Unreadable,

    /// <summary>A representable RFC 3339 date-time or full date.</summary>
    Conformant,
}

/// <summary>The shared OKF v0.3 §5 timestamp parser and UTC formatter.</summary>
internal static class OkfTimestamp
{
    // Appendix B's legacy timestamp retains the pre-v0.3 tolerant reading.
    private static readonly string[] ZonelessFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm",
    ];


    /// <summary>The exact shape <see cref="FormatUtc"/> writes; the writer and the CLI check `--at` against this and nothing else.</summary>
    internal const string EmittedUtcFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>
    /// Formats <paramref name="utc"/> as <c>yyyy-MM-ddTHH:mm:ssZ</c> under the
    /// invariant culture. The caller is responsible for passing a UTC instant;
    /// the trailing <c>Z</c> is a literal designator, not a computed offset.
    /// </summary>
    internal static string FormatUtc(DateTime utc) =>
        utc.ToString(EmittedUtcFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats <paramref name="instant"/> as UTC, keeping its fractional seconds when it has any
    /// (<c>yyyy-MM-ddTHH:mm:ss[.fffffff]Z</c>, trailing zeros dropped), so a reader of the output can
    /// reproduce a comparison of two instants that <see cref="FormatUtc"/> would show as equal (#156).
    /// A whole-second instant is spelled exactly as <see cref="FormatUtc"/> spells it. Not a form
    /// <see cref="IsEmittedUtcForm"/> accepts: it is for reporting, never for writing a stamp.
    /// </summary>
    internal static string FormatInstantUtc(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    /// <summary>Formats an instant as UTC with exactly seven fractional digits.</summary>
    internal static string FormatFixedUtc(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Converts an instant to Unix milliseconds, rounding up so that comparison
    /// with a whole-millisecond clock never marks a concept stale early.
    /// </summary>
    internal static long? CeilingUnixMilliseconds(DateTimeOffset? instant)
    {
        if (instant is not { } value)
        {
            return null;
        }

        var ticks = value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        var milliseconds = ticks / TimeSpan.TicksPerMillisecond;
        if (ticks % TimeSpan.TicksPerMillisecond > 0)
        {
            milliseconds++;
        }

        return milliseconds;
    }

    /// <summary>Whether <paramref name="raw"/> is spelled exactly as <see cref="FormatUtc"/> spells a stamp.</summary>
    internal static bool IsEmittedUtcForm(string raw) =>
        DateTime.TryParseExact(raw, EmittedUtcFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _);


    /// <summary>Classifies a §5 value and returns its UTC instant when readable.</summary>
    internal static TimestampForm Classify(string raw, out DateTimeOffset instant) =>
        TryParse(raw, out instant) ? TimestampForm.Conformant : TimestampForm.Unreadable;

    /// <summary>Whether the value is a representable RFC 3339 date-time or full date (§5).</summary>
    internal static bool IsConformant(string raw) => TryParse(raw, out _);

    /// <summary>
    /// Reads only RFC 3339 full-date or date-time (OKF v0.3 §5). Full dates mean midnight UTC;
    /// leap seconds roll forward, and fractional digits past seven are truncated.
    /// Offsets through ±23:59 are applied in ticks before checking the UTC range.
    /// </summary>
    internal static bool TryParse(string raw, out DateTimeOffset instant)
    {
        instant = default;
        var s = raw.AsSpan();
        if (s.Length < 10 || s[4] != '-' || s[7] != '-'
            || TwoDigits(s, 0) < 0 || TwoDigits(s, 2) < 0
            || TwoDigits(s, 5) < 0 || TwoDigits(s, 8) < 0
            || !DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return false;
        }

        var ticks = date.ToDateTime(TimeOnly.MinValue).Ticks;
        if (s.Length == 10)
        {
            instant = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }

        if (s.Length < 20 || s[10] is not ('T' or 't') || s[13] != ':' || s[16] != ':')
        {
            return false;
        }

        var hour = TwoDigits(s, 11);
        var minute = TwoDigits(s, 14);
        var second = TwoDigits(s, 17);
        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 60)
        {
            return false;
        }

        var position = 19;
        var fractionTicks = 0;
        if (s[position] == '.')
        {
            var start = ++position;
            while (position < s.Length && s[position] is >= '0' and <= '9')
            {
                if (position - start < 7)
                {
                    fractionTicks = fractionTicks * 10 + s[position] - '0';
                }
                position++;
            }
            if (position == start)
            {
                return false;
            }
            for (var digits = position - start; digits < 7; digits++)
            {
                fractionTicks *= 10;
            }
        }

        var offsetMinutes = 0;
        if (position == s.Length - 1 && s[position] is 'Z' or 'z')
        {
            // UTC designator, either case per RFC 3339.
        }
        else if (position == s.Length - 6 && s[position] is '+' or '-' && s[position + 3] == ':')
        {
            var offsetHour = TwoDigits(s, position + 1);
            var offsetMinute = TwoDigits(s, position + 4);
            if (offsetHour is < 0 or > 23 || offsetMinute is < 0 or > 59)
            {
                return false;
            }
            offsetMinutes = (offsetHour * 60 + offsetMinute) * (s[position] == '-' ? -1 : 1);
        }
        else
        {
            return false;
        }

        // The intermediate sum fits Int64 even when the local leap second is past year 9999.
        // Do not construct a local DateTimeOffset: it limits offsets to ±14 hours.
        ticks += hour * TimeSpan.TicksPerHour + minute * TimeSpan.TicksPerMinute
            + second * TimeSpan.TicksPerSecond + fractionTicks - offsetMinutes * TimeSpan.TicksPerMinute;
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }
        instant = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    private static int TwoDigits(ReadOnlySpan<char> s, int start) =>
        s[start] is >= '0' and <= '9' && s[start + 1] is >= '0' and <= '9'
            ? (s[start] - '0') * 10 + s[start + 1] - '0'
            : -1;

    /// <summary>Reads Appendix B's legacy timestamp with the pre-v0.3 tolerant parser.</summary>
    internal static bool TryParseLegacy(string raw, out DateTimeOffset instant)
    {
        if (HasExplicitOffset(raw)
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var withOffset)
            && CarriesADate(raw))
        {
            instant = withOffset.ToUniversalTime();
            return true;
        }

        // Legacy: a bare YYYY-MM-DD calendar date, read as midnight UTC.
        if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            instant = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return true;
        }

        // Legacy: a datetime with no offset, assumed UTC.
        if (DateTime.TryParseExact(raw, ZonelessFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var naive))
        {
            instant = new DateTimeOffset(DateTime.SpecifyKind(naive, DateTimeKind.Utc), TimeSpan.Zero);
            return true;
        }

        instant = default;
        return false;
    }


    // A time-only value must never acquire the machine's current date. Year 1 is both a
    // real date and NoCurrentDateDefault's substitution, so it needs a lexical date prefix.
    private static readonly Regex CalendarDatePrefixPattern = new(
        @"^[0-9]+-[0-9]+-[0-9]+",
        RegexOptions.Compiled);

    private static bool CarriesADate(string raw) =>
        DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var probe)
        && (probe.Year > 1 || CalendarDatePrefixPattern.IsMatch(raw.AsSpan().Trim()));

    private static bool HasExplicitOffset(string raw)
    {
        var s = raw.AsSpan().Trim();
        if (s.Length == 0)
        {
            return false;
        }

        if (s[^1] is 'Z' or 'z')
        {
            return true;
        }

        // Any signed offset (±hh, ±hh:mm, ±hhmm) — look only past the date
        // part, so the date's own hyphens are never mistaken for one.
        for (var i = 10; i < s.Length; i++)
        {
            if (s[i] is '+' or '-')
            {
                return true;
            }
        }

        return false;
    }
}
