// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Internal;

namespace OKF4net.Tests;

public class DisplayTextTests
{
    [Fact]
    public void Text_at_the_limit_is_preserved()
    {
        var text = new string('a', 200);
        Assert.Equal(text, DisplayText.TruncateCodePoints(text, 200));
    }

    [Fact]
    public void Ellipsis_counts_towards_the_limit()
    {
        Assert.Equal(new string('a', 199) + "\u2026", DisplayText.TruncateCodePoints(new string('a', 201), 200));
    }

    [Fact]
    public void Truncation_preserves_surrogate_pairs()
    {
        const string face = "\U0001F600";
        var text = string.Concat(Enumerable.Repeat(face, 201));
        Assert.Equal(string.Concat(Enumerable.Repeat(face, 199)) + "\u2026", DisplayText.TruncateCodePoints(text, 200));
    }

    [Fact]
    public void Whitespace_at_the_cut_is_removed_before_the_ellipsis()
    {
        var text = "a" + new string(' ', 198) + "bc";
        Assert.Equal("a\u2026", DisplayText.TruncateCodePoints(text, 200));
    }

    [Fact]
    public void Truncation_visits_at_most_one_code_point_past_the_limit()
    {
        const int limit = 200;
        var text = new string('a', 1024 * 1024);
        var visited = 0;
        Assert.Equal(new string('a', 199) + "\u2026", DisplayText.TruncateCodePoints(text, limit, ref visited));
        Assert.InRange(visited, 1, limit + 1);
    }
}
