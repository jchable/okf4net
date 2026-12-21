// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Internal;

/// <summary>Locates inline sanctioned code by its Markdown section (OKF v0.3 §10.3).</summary>
internal static class ComputationExtractor
{
    internal static string? ExtractInline(ReadOnlySpan<char> body) => ExtractInline(body, out _);

    internal static string? ExtractInline(ReadOnlySpan<char> body, out bool containerLimitReached)
    {
        var outline = LinkScanner.ExtractOutline(body);
        containerLimitReached = outline.ContainerLimitReached;
        if (containerLimitReached)
        {
            return null;
        }

        OutlineHeading? section = null;
        var end = int.MaxValue;
        foreach (var heading in outline.Headings)
        {
            if (heading.ContainerDepth != 0)
            {
                continue;
            }

            if (section is null)
            {
                if (heading.IsAtx && heading.VisibleText == "Computation")
                {
                    section = heading;
                }
            }
            else if (heading.Level <= section.Level)
            {
                end = heading.Line;
                break;
            }
        }

        if (section is null)
        {
            return null;
        }

        foreach (var fence in outline.Fences)
        {
            if (fence.Line > section.Line && fence.Line < end)
            {
                // Keep the API's joined-lines convention. CommonMark terminates every
                // code line with LF, including the last line of an unclosed fence.
                return fence.Content.EndsWith('\n') ? fence.Content[..^1] : fence.Content;
            }
        }

        return null;
    }
}
