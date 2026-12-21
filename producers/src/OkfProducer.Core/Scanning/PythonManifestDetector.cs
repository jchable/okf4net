// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OkfProducer.Core.Scanning;

internal sealed class PythonManifestDetector : IPackageManifestDetector
{
    public IEnumerable<PackageManifest> Detect(PackageManifestScan scan)
    {
        if (scan.ReadTomlPackage("pyproject.toml", "project", "python") is { } project)
        {
            yield return project;
            yield break;
        }

        var candidates = Directory.EnumerateFiles(scan.Root, "requirements*.txt")
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => name.StartsWith("requirements", StringComparison.Ordinal)
                && name.EndsWith(".txt", StringComparison.Ordinal))
            .OrderBy(name => name != "requirements.txt")
            .ThenBy(name => name, StringComparer.Ordinal);
        foreach (var name in candidates)
        {
            if (scan.ReadRootManifest(name, allowUtf16: true) is not null)
            {
                yield return new PackageManifest("python", name, scan.RepositoryName, null);
                yield break;
            }
        }
    }
}
