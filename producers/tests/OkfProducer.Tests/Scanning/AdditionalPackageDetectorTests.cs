// SPDX-License-Identifier: LGPL-3.0-or-later
using OkfProducer.Core.Generation;
using OkfProducer.Core.Scanning;
using OkfProducer.Tests.Generation;

namespace OkfProducer.Tests.Scanning;

/// <summary>Exercises the new manifest detectors through the repository scanner.</summary>
public sealed class AdditionalPackageDetectorTests
{
    [Fact]
    public void Python_prefers_PEP_621_metadata_and_renders_the_declared_version()
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, "pyproject.toml"), """"
            [build-system]
            requires = ["hatchling"]
            [project]
            name = 'example-python'
            description = "A \"quoted\" # description" # trailing comment
            version = "1.2.3"
            dependencies = [
              "ignored",
            ]
            [tool.example]
            version = "9.0"
            """");
        File.WriteAllText(Path.Combine(repo.Path, "requirements.txt"), "unused==1.0");

        var snapshot = new RepositoryScanner().Scan(repo.Path);
        var package = Assert.Single(snapshot.Packages);
        Assert.Equal(("python", "pyproject.toml", "example-python", "A \"quoted\" # description"),
            (package.Ecosystem, package.RelativePath, package.Name, package.Description));
        var concept = Assert.Single(new ConceptGenerator().Generate(snapshot), c => c.Id.ToString() == "packages/example-python");
        Assert.Contains("Version: `1.2.3`", concept.Document.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "requirements.txt")]
    [InlineData(false, "requirements-dev.txt")]
    public void Python_requirements_fallback_uses_the_repository_name_and_one_manifest(bool hasPlainFile, string expectedPath)
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, "pyproject.toml"), "[tool.example]\nname = 'not-a-project'");
        File.WriteAllText(Path.Combine(repo.Path, "requirements-test.txt"), "ignored==1.0");
        File.WriteAllText(Path.Combine(repo.Path, "requirements-dev.txt"), "ignored==2.0");
        if (hasPlainFile)
        {
            File.WriteAllText(Path.Combine(repo.Path, "requirements.txt"), "ignored==3.0");
        }

        var snapshot = new RepositoryScanner().Scan(repo.Path);
        Assert.Equal(new PackageManifest("python", expectedPath, snapshot.RepoName, null), Assert.Single(snapshot.Packages));
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-8")]
    public void Requirements_recognises_BOMs_but_skips_malformed_text(string encodingName)
    {
        using var repo = new ProducerFixture.TempDir();
        var requirements = Path.Combine(repo.Path, "requirements-dev.txt");
        var encoding = System.Text.Encoding.GetEncoding(encodingName);
        File.WriteAllBytes(requirements, [.. encoding.GetPreamble(), .. encoding.GetBytes("example==1.0")]);
        var scanner = new RepositoryScanner();

        Assert.Equal("requirements-dev.txt", Assert.Single(scanner.Scan(repo.Path).Packages).RelativePath);

        File.WriteAllBytes(requirements, [.. encoding.GetPreamble(), 0xff]);
        Assert.Empty(scanner.Scan(repo.Path).Packages);
    }

    [Theory]
    [InlineData("package.json", """{"name":"ab\u202ecd\u0007\u0080","description":"safe\u200d text\twith\nlines\u2064\uDB40\uDC61"}""")]
    [InlineData("Sample.csproj", "<Project><PropertyGroup><PackageId>ab\u202ecd\u0080</PackageId><Description>safe\u200d text&#9;with&#10;lines\u2064\U000e0061</Description></PropertyGroup></Project>")]
    [InlineData("pyproject.toml", "[project]\nname = \"ab\\u202ecd\\u0007\\u0080\"\ndescription = \"safe\\u200d text\\twith\\nlines\\u2064\\U000e0061\"\nversion = \"1\\u200c.2\\u2069\"")]
    [InlineData("Cargo.toml", "[package]\nname = \"ab\\u202ecd\\u0007\\u0080\"\ndescription = \"safe\\u200d text\\twith\\nlines\\u2064\\U000e0061\"\nversion = \"1\\u200c.2\\ufeff\"")]
    [InlineData("go.mod", """module "ab\u202ecd\u0007\u0080" """)]
    public void Manifest_metadata_strips_controls_and_invisible_characters(string path, string contents)
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, path), contents);

        var snapshot = new RepositoryScanner().Scan(repo.Path);
        var package = Assert.Single(snapshot.Packages);
        Assert.Equal("abcd", package.Name);
        Assert.Equal(path == "go.mod" ? null : "safe text\twith\nlines", package.Description);
        Assert.Equal(path is "pyproject.toml" or "Cargo.toml" ? "1.2" : null, package.Version);
        var concept = Assert.Single(new ConceptGenerator().Generate(snapshot), c => c.Id.ToString() == "packages/abcd");
        Assert.Equal("abcd", concept.Document.Frontmatter.Title);
        Assert.StartsWith("# abcd\n", concept.Document.Body, StringComparison.Ordinal);
        if (package.Version is not null)
        {
            Assert.Contains("Version: `1.2`", concept.Document.Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Go_uses_the_module_path_and_ignores_the_Go_toolchain_version()
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, "go.mod"), """
            // Fixture
            module "example.org/team/project/v2" // note

            go 1.24.0
            require (
                example.org/other v0.1.0
            )
            """);

        var snapshot = new RepositoryScanner().Scan(repo.Path);
        Assert.Equal(new PackageManifest("go", "go.mod", "example.org/team/project/v2", null), Assert.Single(snapshot.Packages));
        var concept = Assert.Single(new ConceptGenerator().Generate(snapshot), c => c.Id.ToString().StartsWith("packages/", StringComparison.Ordinal));
        Assert.DoesNotContain("Version:", concept.Document.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Rust_uses_only_the_package_table_and_keeps_scan_order()
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, "package.json"), """{ "name": "node", "version": "2.0.0" }""");
        File.WriteAllText(Path.Combine(repo.Path, "Dotnet.csproj"), "<Project><PropertyGroup><Version>2.0.0</Version></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(repo.Path, "pyproject.toml"), "[project]\nname = 'python-example'");
        File.WriteAllText(Path.Combine(repo.Path, "go.mod"), "module example.org/go");
        File.WriteAllText(Path.Combine(repo.Path, "Cargo.toml"), """"
            [workspace.package]
            version = "9.0.0"
            [package]
            name = "rust-example"
            version = '0.2.0'
            description = 'A crate'
            [dependencies]
            name = "3.0.0"
            """");

        var snapshot = new RepositoryScanner().Scan(repo.Path);
        Assert.Equal(["npm", "nuget", "python", "go", "rust"], snapshot.Packages.Select(p => p.Ecosystem));
        var rust = snapshot.Packages[^1];
        Assert.Equal(("Cargo.toml", "rust-example", "A crate"), (rust.RelativePath, rust.Name, rust.Description));
        var concepts = new ConceptGenerator().Generate(snapshot);
        var versioned = Assert.Single(concepts, c => c.Document.Body.Contains("Version:", StringComparison.Ordinal));
        Assert.Equal("packages/rust-example", versioned.Id.ToString());
        Assert.Contains("Version: `0.2.0`", versioned.Document.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pyproject.toml", "[project]\nname = 'valid'\nversion = \"unterminated")]
    [InlineData("pyproject.toml", "[project]\nname = 'first'\n\"name\" = 'duplicate'")]
    [InlineData("Cargo.toml", "[package]\nname = 'valid'\ndescription = 'valid' garbage")]
    [InlineData("Cargo.toml", "[package]\nname = 'first'\n[package]\nname = 'duplicate'")]
    [InlineData("go.mod", "module example.org/first\nmodule example.org/duplicate")]
    [InlineData("go.mod", "module \"example.org/unterminated")]
    public void Malformed_or_duplicate_metadata_is_skipped(string path, string content)
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, path), content);

        Assert.Empty(new RepositoryScanner().Scan(repo.Path).Packages);
    }

    [Theory]
    [InlineData("pyproject.toml", "[project]\nname = 'valid'")]
    [InlineData("Cargo.toml", "[package]\nname = 'valid'")]
    [InlineData("go.mod", "module example.org/valid")]
    [InlineData("requirements.txt", "valid==1.0")]
    public void Huge_manifests_are_skipped_even_with_a_valid_prefix(string path, string prefix)
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, path), prefix + "\n#" + new string('x', 2 * 1024 * 1024));

        Assert.Empty(new RepositoryScanner().Scan(repo.Path).Packages);
    }

    [Theory]
    [InlineData("pyproject.toml", "project")]
    [InlineData("Cargo.toml", "package")]
    public void An_oversized_version_is_omitted_while_other_metadata_survives(string path, string table)
    {
        using var repo = new ProducerFixture.TempDir();
        File.WriteAllText(Path.Combine(repo.Path, path), $"[{table}]\nname = 'valid'\nversion = '{new string('x', 129)}'");

        var snapshot = new RepositoryScanner().Scan(repo.Path);
        Assert.Equal("valid", Assert.Single(snapshot.Packages).Name);
        Assert.DoesNotContain(new ConceptGenerator().Generate(snapshot), c => c.Document.Body.Contains("Version:", StringComparison.Ordinal));
    }
}
