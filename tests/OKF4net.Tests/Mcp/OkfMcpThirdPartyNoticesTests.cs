// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OKF4net.Tests.Mcp;

/// <summary>
/// okf-mcp is a dotnet tool, so its package carries its dependencies: what it redistributes is listed, with each
/// licence text, in <c>src/OKF4net.Mcp/THIRD-PARTY-NOTICES.md</c> (#312). These tests compare that file with what
/// is really restored for okf-mcp, so a dependency added, removed or relicensed by a bump fails here. They do not
/// read the packed .nupkg: release.yml checks that the package holds the notices.
/// </summary>
public class OkfMcpThirdPartyNoticesTests
{
    private static string McpDirectory => Path.Combine(TestPaths.RepoRoot(), "src", "OKF4net.Mcp");

    [Fact]
    public void The_notices_list_exactly_the_packages_okf_mcp_redistributes()
    {
        var listed = Rows().Select(r => r.Id).Order(StringComparer.Ordinal).ToList();
        var shipped = ShippedPackages().Select(p => p.Id).Order(StringComparer.Ordinal).ToList();

        Assert.NotEmpty(shipped);
        Assert.Empty(shipped.Except(listed)); // redistributed and not listed
        Assert.Empty(listed.Except(shipped)); // listed and no longer redistributed
        Assert.Equal(shipped, listed);
    }

    [Fact]
    public void Each_listed_licence_is_the_one_the_package_declares()
    {
        var rows = Rows().ToDictionary(r => r.Id, StringComparer.Ordinal);
        var wrong = new List<string>();
        foreach (var package in ShippedPackages())
        {
            var nuspec = XDocument.Load(Path.Combine(package.Directory, package.Id.ToLowerInvariant() + ".nuspec"));
            var licence = nuspec.Descendants().SingleOrDefault(e => e.Name.LocalName == "license");
            var declared = licence?.Attribute("type")?.Value == "expression" ? licence.Value : "(no licence expression)";
            if (rows.TryGetValue(package.Id, out var row) && row.Licence != declared)
            {
                wrong.Add($"{package.Id} {package.Version} declares {declared}, the notices say {row.Licence}");
            }
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public void Each_row_links_licence_texts_that_exist()
    {
        foreach (var row in Rows())
        {
            Assert.True(row.Texts.Count > 0, $"{row.Id} links no licence text");
            foreach (var text in row.Texts)
            {
                var path = Path.Combine(McpDirectory, text);
                Assert.True(File.Exists(path), $"{row.Id}: {text} does not exist");
                Assert.True(new FileInfo(path).Length > 0, $"{row.Id}: {text} is empty");
            }
        }
    }

    [Fact]
    public void A_licence_or_notice_file_a_package_carries_is_reproduced_for_it()
    {
        var rows = Rows().ToDictionary(r => r.Id, StringComparer.Ordinal);
        var missing = new List<string>();
        var carried = 0;
        foreach (var package in ShippedPackages())
        {
            foreach (var file in Directory.EnumerateFiles(package.Directory).Where(IsLicenceOrNotice))
            {
                carried++;
                var expected = Normalized(file);
                var linked = rows.TryGetValue(package.Id, out var row) ? row.Texts : [];
                if (!linked.Any(t => File.Exists(Path.Combine(McpDirectory, t)) && Normalized(Path.Combine(McpDirectory, t)) == expected))
                {
                    missing.Add($"{package.Id} {package.Version}: {Path.GetFileName(file)}");
                }
            }
        }

        Assert.True(carried > 0, "no shipped package carries a licence file: the package folders were not read");
        Assert.Empty(missing);
    }

    private static bool IsLicenceOrNotice(string path) =>
        Path.GetFileName(path) is var name &&
        (name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("THIRD-PARTY-NOTICES", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase));

    private static string Normalized(string path) => File.ReadAllText(path).ReplaceLineEndings("\n");

    private sealed record Row(string Id, string Licence, IReadOnlyList<string> Texts);

    /// <summary>The package table: <c>| `Id` | licence | [name](path), … |</c>.</summary>
    private static List<Row> Rows()
    {
        var path = Path.Combine(McpDirectory, "THIRD-PARTY-NOTICES.md");
        Assert.True(File.Exists(path), $"{path} does not exist");
        return File.ReadLines(path)
            .Select(line => Regex.Match(line, @"^\| `(?<id>[^`]+)` \| (?<licence>[^|]+?) \| (?<texts>.+) \|$"))
            .Where(m => m.Success)
            .Select(m => new Row(
                m.Groups["id"].Value,
                m.Groups["licence"].Value,
                Regex.Matches(m.Groups["texts"].Value, @"\]\((?<path>[^)]+)\)").Select(l => l.Groups["path"].Value).ToList()))
            .ToList();
    }

    private sealed record Package(string Id, string Version, string Directory);

    /// <summary>
    /// The NuGet packages with at least one run-time file in okf-mcp's own dependency file (the one the build copies
    /// beside these tests), each with the folder it was restored to, from okf-mcp's own restore.
    /// </summary>
    private static List<Package> ShippedPackages()
    {
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "okf-mcp.deps.json")));
        using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(McpDirectory, "obj", "project.assets.json")));
        var folders = assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(f => f.Name).ToList();

        var targetName = deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        var target = deps.RootElement.GetProperty("targets").GetProperty(targetName);
        var packages = new List<Package>();
        foreach (var library in deps.RootElement.GetProperty("libraries").EnumerateObject())
        {
            if (library.Value.GetProperty("type").GetString() != "package" || !CarriesRuntimeFiles(target.GetProperty(library.Name)))
            {
                continue;
            }

            var relative = library.Value.GetProperty("path").GetString()!;
            var directory = folders.Select(f => Path.Combine(f, relative)).First(System.IO.Directory.Exists);
            var slash = library.Name.IndexOf('/', StringComparison.Ordinal);
            packages.Add(new Package(library.Name[..slash], library.Name[(slash + 1)..], directory));
        }

        return packages;
    }

    private static bool CarriesRuntimeFiles(JsonElement entry) =>
        new[] { "runtime", "runtimeTargets", "resources", "native" }.Any(group =>
            entry.TryGetProperty(group, out var files) &&
            files.EnumerateObject().Any(f => !f.Name.EndsWith("/_._", StringComparison.Ordinal)));
}
