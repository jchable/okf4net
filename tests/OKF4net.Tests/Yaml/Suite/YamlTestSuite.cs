// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text;

namespace OKF4net.Tests.Yaml.Suite;

/// <summary>One case of the vendored <c>yaml-test-suite</c>.</summary>
/// <param name="Id">The <c>/</c>-separated path of the case directory under <c>data/</c> (<c>229Q</c>, <c>2G84/00</c>).</param>
/// <param name="InYaml">The content of <c>in.yaml</c>.</param>
/// <param name="Events">The content of <c>test.event</c>, or null when the case has none.</param>
/// <param name="InJson">The content of <c>in.json</c>, or null when the case has none.</param>
/// <param name="IsError">Whether the case has an <c>error</c> file: <c>in.yaml</c> must be refused.</param>
internal sealed record SuiteCase(string Id, string InYaml, string? Events, string? InJson, bool IsError);

/// <summary>
/// The <c>yaml-test-suite</c> data vendored under <c>tests/yaml-test-suite/</c>
/// (provenance in its README, checked by <see cref="YamlTestSuiteProvenanceTests"/>).
/// </summary>
internal static class YamlTestSuite
{
    // GetString keeps a leading BOM as U+FEFF, which several cases are about; File.ReadAllText
    // would swallow it. Strict, so bytes that are not UTF-8 fail instead of becoming U+FFFD.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The directory holding the suite's README, licence and <c>data/</c>.</summary>
    internal static string Root => Path.Combine(TestPaths.RepoRoot(), "tests", "yaml-test-suite");

    /// <summary>The directory holding the case directories.</summary>
    internal static string DataRoot => Path.Combine(Root, "data");

    /// <summary>Every directory under <c>data/</c> that holds an <c>in.yaml</c>, in ordinal order of its id.</summary>
    internal static IEnumerable<SuiteCase> All() =>
        Directory.EnumerateFiles(DataRoot, "in.yaml", SearchOption.AllDirectories)
            .Select(file => Path.GetDirectoryName(file)!)
            .Select(directory => (Id: RelativeToData(directory), Directory: directory))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => new SuiteCase(
                c.Id,
                Read(c.Directory, "in.yaml")!,
                Read(c.Directory, "test.event"),
                Read(c.Directory, "in.json"),
                File.Exists(Path.Combine(c.Directory, "error"))));

    /// <summary>The <c>/</c>-separated path of <paramref name="path"/> relative to <see cref="DataRoot"/>.</summary>
    internal static string RelativeToData(string path) =>
        Path.GetRelativePath(DataRoot, path).Replace(Path.DirectorySeparatorChar, '/');

    private static string? Read(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        return File.Exists(path) ? Utf8.GetString(File.ReadAllBytes(path)) : null;
    }
}
