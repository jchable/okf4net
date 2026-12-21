// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Xml.Linq;
using OkfProducer.Core.Generation;

namespace OkfProducer.Core.Scanning;

/// <summary>Finds solution-referenced projects, or all projects when no solution exists.</summary>
internal sealed class NuGetManifestDetector : IPackageManifestDetector
{
    public IEnumerable<PackageManifest> Detect(PackageManifestScan scan)
    {
        foreach (var csprojPath in ResolveCsprojPaths(scan.Root))
        {
            if (ScanNuGetManifest(scan.Root, csprojPath) is { } package)
            {
                yield return package;
            }
        }
    }

    private static readonly string[] ExcludedDirectoryNames = ["bin", "obj", ".git", "node_modules"];

    /// <summary>
    /// Every <c>.csproj</c> this repository presents as a package: the union of what its solutions
    /// reference, or -- only when it has no solution at all -- every <c>.csproj</c> in the tree.
    ///
    /// <para><b>Why solutions are looked for at every depth, not just at the root.</b> A root-only
    /// lookup is not a narrower search, it is a different rule: the first root solution found decides
    /// the whole answer and silently discards every project belonging to a solution nested below it.
    /// Measured on the OKF4net repository, that rule detected the 9 projects of <c>OKF4net.sln</c> and
    /// missed the 8 others, so the 194 <c>code/</c> concepts under the <c>OkfProducer</c> namespace
    /// belonged to no package concept and formed a component nothing reached from <c>overview</c> --
    /// which <c>okf validate</c> does not report, because an orphan dangles nothing.</para>
    ///
    /// <para>What does NOT change: a <c>.csproj</c> that no solution references is still not a
    /// package. The recursive <c>.csproj</c> walk stays a fallback for solution-less repositories
    /// rather than becoming a union with it, so a test fixture or a scratch project sitting outside
    /// every solution keeps being excluded.</para>
    /// </summary>
    private static IReadOnlyList<string> ResolveCsprojPaths(string repoPath)
    {
        var slnPaths = EnumerateFilesRecursively(repoPath, "*.sln").ToList();
        if (slnPaths.Count == 0)
        {
            return EnumerateFilesRecursively(repoPath, "*.csproj")
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // A solution's project paths are relative and may climb out of the repository (`..\..\Shared`).
        // Such a project has no repository-relative path to publish -- Path.GetRelativePath would emit
        // a `../..` prefix, which every downstream `resource` and `sources` field would then carry --
        // so it is not this repository's package to describe.
        return slnPaths
            .SelectMany(ParseSolutionProjectPaths)
            .Where(File.Exists)
            .Where(path => RepositoryScanner.IsRepositoryPath(repoPath, path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> ParseSolutionProjectPaths(string slnPath)
    {
        // Read eagerly, inside the try, rather than iterating File.ReadLines directly below: this
        // method is a yield iterator, and `yield return` cannot appear inside a try block that has a
        // catch clause, so the read has to fully happen (and fully fail, if it is going to) before any
        // yielding starts.
        string[] lines;
        try
        {
            lines = File.ReadLines(slnPath).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            lines = [];
        }

        var slnDirectory = Path.GetDirectoryName(slnPath)!;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith("Project(", StringComparison.Ordinal))
            {
                continue;
            }

            // Project("{TypeGuid}") = "Name", "RelativePath", "{ProjectGuid}" -- splitting on '"'
            // puts the relative path at index 5 (index 3 is the display name, a solution-folder
            // pseudo-project or non-.csproj-extension entry is filtered out below).
            var parts = trimmed.Split('"');
            if (parts.Length < 6)
            {
                continue;
            }

            var relativePath = parts[5];
            if (!relativePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return Path.GetFullPath(Path.Combine(slnDirectory, relativePath.Replace('\\', '/')));
        }
    }

    /// <summary>
    /// Every file matching <paramref name="searchPattern"/> at or below <paramref name="directory"/>,
    /// skipping <see cref="ExcludedDirectoryNames"/>, a subdirectory that is itself a link (so the walk
    /// cannot loop back through one onto a repository it has already visited), and a subdirectory whose
    /// listing this process cannot read. Shared by the solution walk and the <c>.csproj</c> fallback so
    /// the two cannot come to disagree about which directories are build output.
    ///
    /// <para><paramref name="isRoot"/> draws the one line this permissiveness does not cross: an
    /// unreadable <paramref name="directory"/> is swallowed when it is a subdirectory reached by
    /// recursion (<see langword="false"/>), but propagates when it is the repository root itself
    /// (<see langword="true"/>, the default for every external caller) -- see RepositoryScanner's summary
    /// for why. The root is never checked for being a link, for the same reason: an operator may
    /// legitimately point <c>--repo</c> at a junction.</para>
    /// </summary>
    private static IEnumerable<string> EnumerateFilesRecursively(string directory, string searchPattern, bool isRoot = true)
    {
        // Listed eagerly, inside the try, rather than enumerated lazily below: this method is a yield
        // iterator, and `yield return` cannot appear inside a try block that has a catch clause, so the
        // listing has to fully happen (and fully fail, if it is going to) before any yielding starts.
        List<string> files;
        List<string> subDirectories;
        try
        {
            files = Directory.EnumerateFiles(directory, searchPattern, SearchOption.TopDirectoryOnly).ToList();
            subDirectories = Directory.EnumerateDirectories(directory).ToList();
        }
        catch (Exception e) when (!isRoot && (e is IOException or UnauthorizedAccessException))
        {
            files = [];
            subDirectories = [];
        }

        foreach (var file in files)
        {
            yield return file;
        }

        foreach (var subDirectory in subDirectories)
        {
            if (ExcludedDirectoryNames.Contains(Path.GetFileName(subDirectory), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (BundlePaths.IsReparsePoint(subDirectory))
            {
                continue;
            }

            foreach (var file in EnumerateFilesRecursively(subDirectory, searchPattern, isRoot: false))
            {
                yield return file;
            }
        }
    }

    private static PackageManifest? ScanNuGetManifest(string repoPath, string csprojPath)
    {
        try
        {
            var xml = XDocument.Load(csprojPath);
            var propertyGroups = (xml.Root?.Elements().Where(e => e.Name.LocalName == "PropertyGroup") ?? [])
                .ToList();
            var name = propertyGroups
                .SelectMany(group => group.Elements())
                .FirstOrDefault(e => e.Name.LocalName == "PackageId")?.Value;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = Path.GetFileNameWithoutExtension(csprojPath);
            }

            var description = propertyGroups
                .SelectMany(group => group.Elements())
                .FirstOrDefault(e => e.Name.LocalName == "Description")?.Value;
            // Only the separator this platform produced is folded to '/': on POSIX a '\' is part of a
            // directory's NAME, and folding it would turn a directory called `..\x` into `../x` (#117).
            var relativePath = Path.GetRelativePath(repoPath, csprojPath).Replace(Path.DirectorySeparatorChar, '/');

            return new PackageManifest("nuget", relativePath, name, string.IsNullOrWhiteSpace(description) ? null : description);
        }
        // Mirrors FileEligibility.ReferencesTestSdk's catch list: a manifest this process cannot read
        // (permissions, a path the platform rejects) is skipped like a malformed one, not fatal.
        catch (Exception e) when (e is System.Xml.XmlException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or System.Security.SecurityException)
        {
            return null;
        }
    }
}
