// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;

namespace OkfProducer.Core.Scanning;

internal sealed class NpmManifestDetector : IPackageManifestDetector
{
    public IEnumerable<PackageManifest> Detect(PackageManifestScan scan)
    {
        if (ScanNpmManifest(scan.Root) is { } package)
        {
            yield return package;
        }
    }

    private static PackageManifest? ScanNpmManifest(string repoPath)
    {
        var path = Path.Combine(repoPath, "package.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;

            if (!root.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var name = nameElement.GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            var description = root.TryGetProperty("description", out var descriptionElement) && descriptionElement.ValueKind == JsonValueKind.String
                ? descriptionElement.GetString()
                : null;

            return new PackageManifest("npm", "package.json", name, description);
        }
        // Mirrors FileEligibility.ReferencesTestSdk's catch list: a manifest this process cannot read
        // (permissions, a path the platform rejects) is skipped like a malformed one, not fatal.
        catch (Exception e) when (e is JsonException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or System.Security.SecurityException)
        {
            return null;
        }
    }
}
