// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;

namespace OkfProducer.Core.Scanning;

internal sealed class GoManifestDetector : IPackageManifestDetector
{
    public IEnumerable<PackageManifest> Detect(PackageManifestScan scan)
    {
        const string fileName = "go.mod";
        if (scan.ReadRootManifest(fileName) is { } text && ReadModuleName(text) is { } name)
        {
            yield return new PackageManifest("go", fileName, name, null);
        }
    }

    private static string? ReadModuleName(string text)
    {
        using var lines = new StringReader(text);
        string? module = null;
        var inBlock = false;
        while (lines.ReadLine() is { } rawLine)
        {
            var line = rawLine.AsSpan().Trim();
            if (line.IsEmpty || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (inBlock)
            {
                inBlock = line[0] != ')';
                continue;
            }

            var wordEnd = line.IndexOfAny(' ', '\t');
            var directive = wordEnd < 0 ? line : line[..wordEnd];
            var value = wordEnd < 0 ? ReadOnlySpan<char>.Empty : line[wordEnd..].TrimStart();
            if (directive.SequenceEqual("module"))
            {
                if (module is not null || ReadPathToken(value) is not { } name)
                {
                    return null;
                }

                module = name;
            }
            else
            {
                var comment = value.IndexOf("//", StringComparison.Ordinal);
                var argument = comment < 0 ? value : value[..comment];
                inBlock = argument.TrimEnd().SequenceEqual("(");
            }
        }

        return inBlock ? null : module;
    }

    private static string? ReadPathToken(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
        {
            return null;
        }

        string? name;
        ReadOnlySpan<char> rest;
        if (value[0] is '"' or '`')
        {
            var quote = value[0];
            var end = 1;
            while (end < value.Length && value[end] != quote)
            {
                end += quote == '"' && value[end] == '\\' ? 2 : 1;
            }

            if (end >= value.Length)
            {
                return null;
            }

            try
            {
                name = quote == '"' ? JsonSerializer.Deserialize<string>(value[..(end + 1)].ToString()) : value[1..end].ToString();
            }
            catch (JsonException)
            {
                return null;
            }

            rest = value[(end + 1)..].TrimStart();
        }
        else
        {
            var end = value.IndexOfAny(' ', '\t');
            var token = end < 0 ? value : value[..end];
            var comment = token.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
            {
                end = comment;
                token = token[..comment];
            }

            name = token.ToString();
            rest = end < 0 ? [] : value[end..].TrimStart();
        }

        return (rest.IsEmpty || rest.StartsWith("//", StringComparison.Ordinal))
            && name is { Length: > 0 and <= 256 }
            && !name.Any(c => (char.IsWhiteSpace(c) && !char.IsControl(c)) || c is '"' or '`' or '(' or ')' or '\\')
            ? name
            : null;
    }
}
