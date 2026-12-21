// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.RegularExpressions;
using OKF4net.Internal;

namespace OKF4net.Tests;

// OKF v0.3 §5 and lot 4 design §3: strict RFC 3339 forms, separate Appendix B fallback.
public class OkfTimestampTests
{
    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0, int second = 0)
        => new(year, month, day, hour, minute, second, TimeSpan.Zero);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(TimeSpan.TicksPerMillisecond, 1)]
    [InlineData(-1, 0)]
    [InlineData(-TimeSpan.TicksPerMillisecond, -1)]
    public void Ceiling_unix_milliseconds_rounds_up(long ticksFromEpoch, long expected)
    {
        var instant = DateTimeOffset.UnixEpoch.AddTicks(ticksFromEpoch);
        Assert.Equal(expected, OkfTimestamp.CeilingUnixMilliseconds(instant));
    }

    [Fact]
    public void Ceiling_unix_milliseconds_preserves_no_deadline()
    {
        Assert.Null(OkfTimestamp.CeilingUnixMilliseconds(null));
    }

    [Fact]
    public void Fixed_utc_format_writes_seven_fractional_digits_even_at_a_whole_second()
    {
        Assert.Equal("2026-06-30T14:00:00.0000000Z", OkfTimestamp.FormatFixedUtc(Utc(2026, 6, 30, 14)));
    }

    [Fact]
    public void Fixed_utc_format_applies_the_offset_and_preserves_ticks()
    {
        var instant = new DateTimeOffset(2026, 6, 30, 16, 0, 0, TimeSpan.FromHours(2)).AddTicks(1);
        Assert.Equal("2026-06-30T14:00:00.0000001Z", OkfTimestamp.FormatFixedUtc(instant));
    }

    [Fact]
    public void The_section_5_form_parses_and_is_not_legacy()
    {
        Assert.True(OkfTimestamp.TryParse("2026-06-30T14:00:00Z", out var instant));
        Assert.Equal(Utc(2026, 6, 30, 14, 0, 0), instant);
    }

    [Fact]
    public void A_non_utc_offset_is_normalized_to_utc_and_is_not_legacy()
    {
        Assert.True(OkfTimestamp.TryParse("2026-06-30T14:00:00+02:00", out var instant));
        Assert.Equal(Utc(2026, 6, 30, 12, 0, 0), instant);
    }

    [Fact]
    public void A_bare_date_is_read_as_midnight_utc()
    {
        Assert.True(OkfTimestamp.TryParse("2026-07-01", out var instant));
        Assert.Equal(Utc(2026, 7, 1), instant);
    }

    [Fact]
    public void A_legacy_zoneless_datetime_is_assumed_utc()
    {
        Assert.True(OkfTimestamp.TryParseLegacy("2026-07-01T12:00:00", out var instant));
        Assert.Equal(Utc(2026, 7, 1, 12, 0, 0), instant);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-date")]
    [InlineData("2026-13-01T00:00:00Z")]
    [InlineData("2026-07-01T25:00:00Z")]
    public void Malformed_values_are_rejected(string raw)
    {
        Assert.False(OkfTimestamp.TryParse(raw, out _));
    }

    [Theory]
    [InlineData("01/02/2026")]
    [InlineData("2026")]
    [InlineData("July 1, 2026")]
    public void Culture_shaped_values_are_rejected_not_silently_accepted_as_legacy(string raw)
    {
        Assert.False(OkfTimestamp.TryParse(raw, out _));
    }

    [Fact]
    public void Round_trips_with_FormatUtc()
    {
        var written = OkfTimestamp.FormatUtc(new DateTime(2026, 6, 30, 14, 0, 0, DateTimeKind.Utc));

        Assert.Equal("2026-06-30T14:00:00Z", written);
        Assert.True(OkfTimestamp.TryParse(written, out var instant));
        Assert.Equal(Utc(2026, 6, 30, 14, 0, 0), instant);
    }

    [Theory]
    [InlineData("2026-07-01T00:00:00Z", true)]
    [InlineData("2026-07-01T00:00:00+00:00", false)]
    [InlineData("2026-07-01", false)]
    [InlineData("2026-07-01T00:00:00.000Z", false)]
    public void IsEmittedUtcForm_accepts_exactly_what_FormatUtc_writes(string raw, bool expected)
    {
        Assert.Equal(expected, OkfTimestamp.IsEmittedUtcForm(raw));
        Assert.True(OkfTimestamp.IsEmittedUtcForm(OkfTimestamp.FormatUtc(new DateTime(2026, 7, 1, 12, 30, 0, DateTimeKind.Utc))));
    }

    [Fact]
    public void Every_timestamp_the_spec_itself_writes_is_conformant()
    {
        var specPath = Path.Combine(TestPaths.RepoRoot(), "docs", "spec", "SPEC.md");
        var spec = File.ReadAllText(specPath);

        var literals = Regex.Matches(spec, @"[0-9]{4}-[0-9]{2}-[0-9]{2}(?:[Tt][0-9:.]+([Zz]|[+-][0-9:]+))?")
            .Select(m => m.Value)
            .Distinct()
            .ToList();

        Assert.Contains("2026-06-30", literals);
        Assert.Contains("2026-06-30T14:00:00Z", literals);

        foreach (var literal in literals)
        {
            var form = OkfTimestamp.Classify(literal, out _);
            Assert.True(form is TimestampForm.Conformant, $"{literal} classified {form}, expected Conformant");
        }
        var everyShape = Regex.Matches(
                spec,
                @"\b[0-9][0-9A-Za-z:,.\-]*[Tt][0-9][0-9:,.]*(?:[Zz]|[+-][0-9]{2}(?::?[0-9]{2})?)")
            .Select(m => m.Value)
            .Distinct()
            .ToList();

        var unseen = everyShape.Except(literals).ToList();
        Assert.True(
            unseen.Count == 0,
            $"The spec now writes {unseen.Count} timestamp literal(s) the §5 extraction cannot see, so they are "
            + $"not being validated: {string.Join(", ", unseen)}. Widen the extraction, or state plainly in the "
            + "design doc that the oracle no longer covers every literal the spec writes.");
    }

    [Theory]
    [InlineData("2026-06-30T14:00:00Z", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00+02:00", nameof(TimestampForm.Conformant))]
    [InlineData("2026-05-28T22:53:05+00:00", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00.123Z", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-30T14:00:00-05:00", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00.123456789Z", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00,123Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-30T14:00:00+02", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-30T14:00:00-05", nameof(TimestampForm.Unreadable))]
    [InlineData("0001-01-01T00:00:00Z", nameof(TimestampForm.Conformant))]
    [InlineData("0001-01-02T01:00:00Z", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00-00:00", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00-00", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-6-3T14:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-3T14:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-30T14:00:00z", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30T14:00:00+0200", nameof(TimestampForm.Unreadable))]
    [InlineData("06/30/2026 14:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-30T4:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-06-30t14:00:00Z", nameof(TimestampForm.Conformant))]
    [InlineData("2026-06-30 14:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-07-01", nameof(TimestampForm.Conformant))]
    [InlineData("2026-07-01T12:00:00", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-07-01 12:00:00", nameof(TimestampForm.Unreadable))]
    [InlineData("", nameof(TimestampForm.Unreadable))]
    [InlineData("not-a-date", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-13-01T00:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("2026-01-01T25:00:00Z", nameof(TimestampForm.Unreadable))]
    [InlineData("01/02/2026", nameof(TimestampForm.Unreadable))]
    [InlineData("2026", nameof(TimestampForm.Unreadable))]
    [InlineData("July 1, 2026", nameof(TimestampForm.Unreadable))]
    [InlineData("0001-13-45T00:00:00Z", nameof(TimestampForm.Unreadable))]
    public void Classify_matches_the_expected_form(string raw, string expected)
    {
        Assert.Equal(Enum.Parse<TimestampForm>(expected), OkfTimestamp.Classify(raw, out _));
    }

    [Fact]
    public void A_non_rfc3339_spelling_yields_no_instant()
    {
        var form = OkfTimestamp.Classify("2026-6-3T14:00:00Z", out var instant);

        Assert.Equal(TimestampForm.Unreadable, form);
        Assert.Equal(default, instant);
    }

    [Fact]
    public void A_comma_decimal_sign_is_unreadable()
    {
        var form = OkfTimestamp.Classify("2026-06-30T14:00:00,123Z", out var instant);

        Assert.Equal(TimestampForm.Unreadable, form);
        Assert.Equal(default, instant);
    }

    [Fact]
    public void A_negative_zero_offset_is_conformant_and_yields_its_instant()
    {
        var form = OkfTimestamp.Classify("2026-06-30T14:00:00-00:00", out var instant);

        Assert.Equal(TimestampForm.Conformant, form);
        Assert.Equal(Utc(2026, 6, 30, 14, 0, 0), instant);
    }

    [Theory]
    [InlineData("20200630T140000Z")]          // wholly basic format
    [InlineData("2026-W27-1T14:00:00Z")]      // week date
    [InlineData("2026-181T14:00:00Z")]        // ordinal date
    public void Iso8601_forms_outside_rfc3339_are_Unreadable(string raw)
    {
        Assert.Equal(TimestampForm.Unreadable, OkfTimestamp.Classify(raw, out var instant));
        Assert.Equal(default, instant);
    }

    [Fact]
    public void End_of_day_24_00_is_Unreadable_and_that_is_correct_not_a_gap()
    {
        Assert.Equal(TimestampForm.Unreadable, OkfTimestamp.Classify("2020-06-30T24:00:00Z", out var instant));
        Assert.Equal(default, instant);
    }

    [Theory]
    [InlineData("10:00Z")]
    [InlineData("10:00+02:00")]
    [InlineData("T10:00:00Z")]
    [InlineData("T10:00Z")]
    [InlineData("23:00:00.000-02:00")]
    public void A_value_without_a_date_is_unreadable_not_todays_date(string raw)
    {
        Assert.Equal(TimestampForm.Unreadable, OkfTimestamp.Classify(raw, out _));
    }

    [Fact]
    public void The_earliest_representable_instant_is_conformant_and_keeps_its_instant()
    {
        var form = OkfTimestamp.Classify("0001-01-01T00:00:00Z", out var instant);

        Assert.Equal(TimestampForm.Conformant, form);
        Assert.Equal(Utc(1, 1, 1), instant);
        Assert.Equal(1, instant.Year);
    }

    [Fact]
    public void A_non_rfc3339_spelling_with_a_date_is_unreadable()
    {
        Assert.Equal(TimestampForm.Unreadable, OkfTimestamp.Classify("2026-06-30 10:00Z", out var instant));
        Assert.Equal(default, instant);
    }

    [Fact]
    public void Accepts_full_date_as_start_of_day_utc()
    {
        Assert.Equal(TimestampForm.Conformant, OkfTimestamp.Classify("2026-06-30", out var instant));
        Assert.Equal(Utc(2026, 6, 30), instant);
    }

    [Theory]
    [InlineData("2026-06-30T14:00:00Z", "2026-06-30T14:00:00Z")]
    [InlineData("2026-06-30t14:00:00z", "2026-06-30T14:00:00Z")]
    [InlineData("2026-06-30T14:00:00-00:00", "2026-06-30T14:00:00Z")]
    [InlineData("2026-06-30T14:00:00+23:59", "2026-06-29T14:01:00Z")]
    [InlineData("2026-06-30T14:00:00-23:59", "2026-07-01T13:59:00Z")]
    [InlineData("2026-06-30T14:00:00.12345678901234567890Z", "2026-06-30T14:00:00.1234567Z")]
    [InlineData("2026-06-30T23:59:60Z", "2026-07-01T00:00:00Z")]
    [InlineData("2026-06-30T23:59:60.999999999Z", "2026-07-01T00:00:00.9999999Z")]
    [InlineData("0001-01-01T00:00:00Z", "0001-01-01T00:00:00Z")]
    [InlineData("9999-12-31T23:59:60+23:59", "9999-12-31T00:01:00Z")]
    [InlineData("9999-12-31T23:59:59.999999999Z", "9999-12-31T23:59:59.9999999Z")]
    public void Accepts_date_time_forms(string raw, string expected)
    {
        Assert.Equal(TimestampForm.Conformant, OkfTimestamp.Classify(raw, out var instant));
        Assert.Equal(expected, OkfTimestamp.FormatInstantUtc(instant));
        Assert.Equal(TimeSpan.Zero, instant.Offset);
    }

    [Theory]
    [InlineData("2026-06-30T14:00:00")]
    [InlineData("2026-06-30T14:00Z")]
    [InlineData("2026-06-30T14:00:00+0200")]
    [InlineData("2026-06-30T14:00:00+02")]
    [InlineData("2026-06-30T14:00:00,123Z")]
    [InlineData("2026-06-30 14:00:00Z")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-29")]
    [InlineData("0000-01-01")]
    [InlineData("0000-01-01T00:00:00Z")]
    [InlineData("9999-12-31T23:59:60Z")]
    [InlineData("0001-01-01T00:00:00+23:59")]
    [InlineData("9999-12-31T23:59:59-23:59")]
    [InlineData("2026-06-30T14:00:00+24:00")]
    [InlineData("2026-06-30T14:00:00+00:60")]
    [InlineData("2026-06-30T14:00:61Z")]
    [InlineData("2026-06-30T14:00:00.Z")]
    [InlineData(" 2026-06-30T14:00:00Z")]
    [InlineData("2026-06-30T14:00:00Z\n")]
    [InlineData("２０２６-06-30T14:00:00Z")]
    public void Refuses_every_other_spelling(string raw)
    {
        Assert.Equal(TimestampForm.Unreadable, OkfTimestamp.Classify(raw, out var instant));
        Assert.Equal(default, instant);
    }
}
