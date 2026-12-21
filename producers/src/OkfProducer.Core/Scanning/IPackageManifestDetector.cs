// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;
using OkfProducer.Core.Generation;

namespace OkfProducer.Core.Scanning;

internal interface IPackageManifestDetector
{
    IEnumerable<PackageManifest> Detect(PackageManifestScan scan);
}

internal sealed record PackageManifestScan(string Root, string RepositoryName)
{
    private const int MaxManifestBytes = 1024 * 1024;
    private static readonly UnicodeEncoding StrictUtf16Le = new(false, true, true);
    private static readonly UnicodeEncoding StrictUtf16Be = new(true, true, true);

    // Shared by the new detectors. The legacy detectors retain their existing read behavior.
    internal string? ReadRootManifest(string fileName, bool allowUtf16 = false)
    {
        var path = Path.Combine(Root, fileName);
        if (!File.Exists(path) || !BundlePaths.TryGetPathUnderRoot(Root, path, out _)
            || BundlePaths.HasLinkAncestorUnderRoot(Root, path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var length = stream.Length;
            if (length > MaxManifestBytes)
            {
                return null;
            }

            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
            {
                return null;
            }

            ReadOnlySpan<byte> contents = bytes;
            if (allowUtf16 && contents.StartsWith(StrictUtf16Le.Preamble))
            {
                return StrictUtf16Le.GetString(contents[2..]);
            }

            if (allowUtf16 && contents.StartsWith(StrictUtf16Be.Preamble))
            {
                return StrictUtf16Be.GetString(contents[2..]);
            }

            return OkfEncodings.Strict.GetString(contents.StartsWith(Encoding.UTF8.Preamble) ? contents[3..] : contents);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
            or System.Security.SecurityException or DecoderFallbackException)
        {
            return null;
        }
    }

    internal PackageManifest? ReadTomlPackage(string fileName, string table, string ecosystem)
    {
        if (ReadRootManifest(fileName) is not { } text
            || TomlPackageTable.Read(text, table) is not { } fields
            || Field(fields, "name", 256) is not { } name)
        {
            return null;
        }

        return new PackageManifest(ecosystem, fileName, name, Field(fields, "description", 4096))
        {
            Version = Field(fields, "version", 128),
        };
    }

    private static string? Field(Dictionary<string, string> fields, string key, int maxLength) =>
        fields.TryGetValue(key, out var value) && value.Length <= maxLength && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;
}
