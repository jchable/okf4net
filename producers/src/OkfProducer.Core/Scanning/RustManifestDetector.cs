// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OkfProducer.Core.Scanning;

internal sealed class RustManifestDetector : IPackageManifestDetector
{
    public IEnumerable<PackageManifest> Detect(PackageManifestScan scan)
    {
        if (scan.ReadTomlPackage("Cargo.toml", "package", "rust") is { } package)
        {
            yield return package;
        }
    }
}
