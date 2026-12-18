// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Providers;

namespace OKF4net.Internal;

internal enum PathContext
{
    Link,
    Field,
    LegacyFieldRoot,
}

internal enum PathResolutionKind
{
    External,
    Outside,
    Unresolvable,
    Directory,
    Key,
}

internal readonly record struct PathResolution(PathResolutionKind Kind, BundleKey? Key = null);

/// <summary>Lexical URI-reference resolution on bundle keys (OKF v0.3 §6).</summary>
internal static class OkfPathResolver
{
    internal const string EdgeWhitespace = " \t\r\n";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Encodes a slash-separated raw path as an OKF v0.3 §6 URI path.</summary>
    internal static string EncodePath(string path) =>
        string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    internal static PathResolution Resolve(BundleKey fileKey, string value, PathContext context)
    {
        var path = value.AsSpan().Trim(EdgeWhitespace);
        if (path.IsEmpty)
        {
            return new(PathResolutionKind.Unresolvable);
        }

        var kind = Classify(path);
        if (kind == FrontmatterResourceKind.Url)
        {
            return new(PathResolutionKind.External);
        }

        // The first query or fragment delimiter ends the path, even if the suffix contains both.
        var end = path.IndexOfAny('?', '#');
        if (end >= 0)
        {
            path = path[..end];
        }

        var segments = new List<string>();
        if (kind == FrontmatterResourceKind.ConceptRelative && context != PathContext.LegacyFieldRoot)
        {
            segments.AddRange(fileKey.Segments.Take(fileKey.Segments.Count - 1));
        }

        var lastSegmentIsDot = false;
        foreach (var range in path.Split('/'))
        {
            var raw = path[range];
            if (raw.IsEmpty)
            {
                continue;
            }

            var segment = DecodeSegment(raw);
            if (segment is null || segment.Any(c => c is '/' or '\\' || char.IsControl(c)))
            {
                return new(PathResolutionKind.Unresolvable);
            }

            lastSegmentIsDot = segment is "." or "..";
            switch (segment)
            {
                case ".":
                    break;
                case "..":
                    if (segments.Count == 0)
                    {
                        return new(PathResolutionKind.Outside);
                    }

                    segments.RemoveAt(segments.Count - 1);
                    break;
                default:
                    segments.Add(segment);
                    break;
            }
        }

        if (segments.Count == 0)
        {
            return new(PathResolutionKind.Directory);
        }

        // A terminal dot segment has the same directory semantics as a trailing slash (§6).
        var directory = lastSegmentIsDot || path.IsEmpty || path[^1] == '/';
        return BundleKey.TryParse(string.Join('/', segments), out var key, out _)
            ? new(directory ? PathResolutionKind.Directory : PathResolutionKind.Key, key)
            : new(PathResolutionKind.Unresolvable);
    }

    internal static FrontmatterResourceKind Classify(ReadOnlySpan<char> value)
    {
        value = value.Trim(EdgeWhitespace);
        if (value.StartsWith("//", StringComparison.Ordinal) || HasUriScheme(value))
        {
            return FrontmatterResourceKind.Url;
        }

        return !value.IsEmpty && value[0] == '/'
            ? FrontmatterResourceKind.BundleRelative
            : FrontmatterResourceKind.ConceptRelative;
    }

    internal static bool HasUriScheme(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || !char.IsAsciiLetter(value[0]))
        {
            return false;
        }

        foreach (var c in value[1..])
        {
            if (c == ':')
            {
                return true;
            }

            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                break;
            }
        }

        return false;
    }

    private static string? DecodeSegment(ReadOnlySpan<char> raw)
    {
        var escape = raw.IndexOf('%');
        if (escape < 0)
        {
            return raw.ToString();
        }

        var decoded = new StringBuilder();
        var bytes = new byte[raw.Length / 3];
        while (escape >= 0)
        {
            decoded.Append(raw[..escape]);
            raw = raw[escape..];
            var count = 0;
            do
            {
                if (raw.Length < 3 || !char.IsAsciiHexDigit(raw[1]) || !char.IsAsciiHexDigit(raw[2]))
                {
                    return null;
                }

                bytes[count++] = (byte)((HexValue(raw[1]) << 4) | HexValue(raw[2]));
                raw = raw[3..];
            }
            while (!raw.IsEmpty && raw[0] == '%');

            try
            {
                decoded.Append(StrictUtf8.GetString(bytes, 0, count));
            }
            catch (DecoderFallbackException)
            {
                return null;
            }

            escape = raw.IndexOf('%');
        }

        return decoded.Append(raw).ToString();
    }

    private static int HexValue(char c) => char.IsAsciiDigit(c) ? c - '0' : char.ToUpperInvariant(c) - 'A' + 10;
}
