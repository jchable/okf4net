// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;
using OKF4net.Internal;
using OkfProducer.Core.Generation;

namespace OkfProducer.Core.Scanning;

/// <summary>
/// Detects package manifests and a root README. Unreadable manifests are skipped and an
/// unreadable README uses the repository name. An unreadable repository root is a usage error.
/// </summary>
public sealed class RepositoryScanner : IRepositoryScanner
{
    // This order is part of the scan result. Preserve the legacy order and append new ecosystems.
    private static readonly IPackageManifestDetector[] Detectors =
    [
        new NpmManifestDetector(), new NuGetManifestDetector(),
        new PythonManifestDetector(), new GoManifestDetector(), new RustManifestDetector(),
    ];

    /// <inheritdoc/>
    public RepositorySnapshot Scan(string repoPath)
    {
        var repoName = new DirectoryInfo(repoPath).Name;
        var scan = new PackageManifestScan(repoPath, repoName);
        var packages = new List<PackageManifest>();
        foreach (var detector in Detectors)
        {
            foreach (var package in detector.Detect(scan))
            {
                var name = SanitizeMetadata(package.Name);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var version = SanitizeMetadata(package.Version);
                packages.Add(package with
                {
                    Name = name,
                    Version = string.IsNullOrWhiteSpace(version) ? null : version,
                    Description = SanitizeMetadata(package.Description, multiline: true),
                });
            }
        }

        var docs = new List<DocFile>();
        var readmePath = Path.Combine(repoPath, "README.md");
        if (File.Exists(readmePath))
        {
            docs.Add(new DocFile("README.md", ExtractTitle(readmePath) ?? repoName));
        }

        return new RepositorySnapshot(repoPath, repoName, packages, docs);
    }

    // Package text crosses into titles, headings and code spans (OKF v0.3 §4.1 and §4.2).
    // Keep ordinary text, and retain line breaks and tabs in descriptions.
    private static string? SanitizeMetadata(string? value, bool multiline = false)
    {
        if (value is null)
        {
            return null;
        }

        var clean = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (ModelText.IsTagPair(value, i))
            {
                i++;
                continue;
            }

            var c = value[i];
            if ((multiline && c is '\t' or '\n' or '\r')
                || (ModelText.Classify(c) == ModelTextCharClass.Ordinary && c is not ('\t' or '\u200c' or '\u200d')))
            {
                clean.Append(c);
            }
        }

        return clean.ToString();
    }

    /// <summary>
    /// Whether <paramref name="path"/> lies at or under the repository at <paramref name="repoPath"/> --
    /// <see cref="BundlePaths.IsAtOrUnderRoot"/>, the same containment question the code stage asks of
    /// every <c>Compile</c> item, rather than a local answer to it.
    ///
    /// <para><b>Why this moved (E11 fix round 1).</b> It used to be
    /// <c>BundlePaths.IsInside(Path.GetFullPath(repoPath).TrimEnd(separator), path)</c>: a plain string
    /// prefix test built for the bundle writer's already-resolved roots. It answered differently from the
    /// shared check on an unnormalised climb (<c>repo/../other/x.csproj</c> starts with <c>repo/</c>, so
    /// it read as inside) and on the root itself, and on macOS -- read-verified, not run -- on a casing
    /// difference, since <see cref="BundlePaths.PathComparison"/> is ordinal there while
    /// <see cref="Path.GetRelativePath(string, string)"/> is not. None of those is reachable through
    /// the solution parser on Windows or Linux today, because every project path it
    /// yields has been through <see cref="Path.GetFullPath(string)"/>; the point is that there is one
    /// answer, so a future caller cannot inherit the other one. The root is deliberately passed
    /// untrimmed: trimming a filesystem root (<c>C:\</c> to <c>C:</c>) turns it into a drive-RELATIVE
    /// path, which <see cref="Path.GetRelativePath(string, string)"/> would resolve against that drive's
    /// current directory.</para>
    /// </summary>
    internal static bool IsRepositoryPath(string repoPath, string path) =>
        BundlePaths.IsAtOrUnderRoot(Path.GetFullPath(repoPath), path);

    /// <summary>
    /// The first Markdown ATX heading (<c>#</c>) outside a fenced code block, or <see langword="null"/>
    /// when there is none -- including when <paramref name="readmePath"/> cannot be read at all. The
    /// caller (<see cref="Scan"/>) already falls back to the repository name in that case: the README
    /// still exists and is still a doc entry, only its title degrades.
    /// </summary>
    private static string? ExtractTitle(string readmePath)
    {
        try
        {
            var inFencedCodeBlock = false;
            foreach (var line in File.ReadLines(readmePath))
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    inFencedCodeBlock = !inFencedCodeBlock;
                    continue;
                }

                if (inFencedCodeBlock)
                {
                    continue;
                }

                if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                {
                    var heading = trimmed[2..].Trim();
                    return heading.Length == 0 ? null : heading;
                }
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
