// SPDX-License-Identifier: LGPL-3.0-or-later
#pragma warning disable CS0618 // pins the obsolete path-based projections (lot D): the strings they always were, until their removal
using OKF4net.Cli;

namespace OKF4net.Tests;

/// <summary>
/// Spec §8's display rule, pinned without the path-separator normalisation the
/// golden tests apply: on Windows a concept path must still be printed with
/// backslashes, byte for byte what <c>Path.Combine(root, …)</c> produced before
/// the provider seam.
/// </summary>
public class CliDisplayPathTests
{
    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter { NewLine = "\n" };
        var stderr = new StringWriter { NewLine = "\n" };
        var code = OkfCli.Run(args, TextReader.Null, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Validate_and_info_print_concept_paths_with_the_os_separator_unnormalised()
    {
        using var tmp = new TempDir();
        tmp.Write("tables/orders.md", "---\ntype: Table\ntitle: Orders\ndescription: d\nresource: missing.sql\n---\n");
        tmp.Write("tables/broken.md", "---\ntype: Note\nk: *a\n---\nbody\n"); // an alias with no anchor: the reader rejects it, so it lands in ParseErrors
        var expectedOrders = Path.Combine(tmp.Path, "tables", "orders.md");
        var expectedBroken = Path.Combine(tmp.Path, "tables", "broken.md");

        var validate = Run("validate", tmp.Path);
        Assert.Contains(expectedOrders + ": frontmatter path 'resource'", validate.Out);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains('\\', expectedOrders);
            Assert.DoesNotContain(tmp.Path.Replace('\\', '/') + "/tables/orders.md", validate.Out);
        }

        var info = Run("info", tmp.Path);
        Assert.Contains("unparseable files:\n  " + expectedBroken + ": ", info.Out);

        // `okf audit` prints ids, not paths (the .out golden has no path); `audit --json`
        // carries `"path"`, which the golden compares after `\\\\` → `/` normalisation.
        // Without a filter, audit lists only stale concepts and this fixture has none
        // (`"findings":[]`), so filter by type to get a finding with a path. The
        // JSON-escaped display path must appear verbatim: on Windows that is the
        // backslash doubled.
        var audit = Run("audit", tmp.Path, "--json", "--type", "Table");
        Assert.Equal(0, audit.Code);
        var jsonEscaped = expectedOrders.Replace("\\", "\\\\");
        Assert.Contains("\"path\":\"" + jsonEscaped + "\"", audit.Out);
    }

    /// <summary>
    /// The readers that moved from the path-based members to the keys (lot D): <c>okf info</c>
    /// and <c>info --json</c> count <c>IndexKeys</c>/<c>LogKeys</c> and print each load problem
    /// under <see cref="Bundle.DisplayPath"/>; <c>validate</c> prints an <c>index.md</c> and a
    /// <c>log.md</c> finding under the §8 display path composed from the key. All unnormalised:
    /// the OS separator, byte for byte what the path-based members projected.
    /// </summary>
    [Fact]
    public void Info_json_and_the_reserved_file_findings_print_the_display_path_composed_from_the_key()
    {
        using var tmp = new TempDir();
        tmp.Write("index.md", "# Index\n\n- [sub](sub/index.md)\n");
        tmp.Write("sub/index.md", "---\nokf_version: 0.2\n---\n# Sub\n");
        tmp.Write("sub/log.md", "## not-a-date\n\n- x\n");
        tmp.Write("sub/broken.md", "---\ntype: Note\nk: *a\n---\nbody\n");
        tmp.Write("sub/a.md", "---\ntype: Note\ntitle: A\ndescription: d\n---\nA.\n");
        var expectedIndex = Path.Combine(tmp.Path, "sub", "index.md");
        var expectedLog = Path.Combine(tmp.Path, "sub", "log.md");
        var expectedBroken = Path.Combine(tmp.Path, "sub", "broken.md");

        var validate = Run("validate", tmp.Path);
        Assert.Contains("[error] " + expectedIndex + ": index.md must not contain frontmatter (§8)", validate.Out);
        Assert.Contains("[error] " + expectedLog + ": log date heading is not ISO-8601", validate.Out);
        Assert.Contains("[error] " + expectedBroken + ": unparseable concept document:", validate.Out);

        var info = Run("info", tmp.Path);
        Assert.Contains("index.md:   2\n", info.Out);
        Assert.Contains("log.md:     1\n", info.Out);
        Assert.Contains("unparseable files:\n  " + expectedBroken + ": ", info.Out);

        var json = Run("info", tmp.Path, "--json");
        Assert.Equal(0, json.Code);
        Assert.Contains("\"indexFileCount\":2", json.Out);
        Assert.Contains("\"logFileCount\":1", json.Out);
        Assert.Contains("\"path\":\"" + expectedBroken.Replace("\\", "\\\\") + "\"", json.Out);
    }

    /// <summary>
    /// The display path of a name the loader rejects is the one <c>dev</c> printed before the
    /// provider seam: <c>Path.Combine(root, …)</c> over the name as found on disk, unquoted —
    /// in <see cref="Bundle.ParseErrors"/>, in <see cref="Diagnostic.Path"/>, in
    /// <c>validate</c>'s text and in <c>validate --json</c>'s <c>path</c> (JSON-escaped by the
    /// writer, never pre-quoted). A decomposed <c>é</c> is an unparseable document on every
    /// OS, as on <c>dev</c>: its name is a key every native set holds, but no concept id (the
    /// id rule is ASCII). Under the default policy it is also a non-portable name, reported
    /// under the same display path.
    /// </summary>
    [Fact]
    public void A_rejected_name_keeps_its_unquoted_display_path_on_every_os()
    {
        using var tmp = new TempDir();
        var nfd = "cafe\u0301.md";
        tmp.Write(nfd, "---\ntype: Note\n---\n");
        tmp.Write("sub/cafe\u0301.md", "---\ntype: Note\n---\n");
        string[] expected = [Path.Combine(tmp.Path, nfd), Path.Combine(tmp.Path, "sub", nfd)];
        AssertRejectedDisplayPaths(tmp.Path, expected);
        AssertNotPortableDisplayPaths(tmp.Path, expected);
    }

    /// <summary>
    /// The same for a Windows reserved name (<c>con.md</c>), which <c>dev</c> loaded and
    /// printed as <c>root\con.md</c>. It still loads on every OS, Windows included (Windows 11
    /// creates and opens such names through ordinary APIs; only the portable profile refuses
    /// them), with a non-portable-name warning under the same path string. A name the Windows
    /// native set still refuses keeps its rejected display path in the two tests around this
    /// one (a decomposed name on every OS, the U+0085 name on Windows included). Skipped on a
    /// Windows that maps reserved names to devices, where the file cannot be created.
    /// </summary>
    [SkippableFact]
    public void A_reserved_name_keeps_its_unquoted_display_path()
    {
        using var tmp = new TempDir();
        string[] names = ["con.md", Path.Combine("sub", "nul.txt.md")];
        Directory.CreateDirectory(Path.Combine(tmp.Path, "sub"));
        foreach (var name in names)
        {
            var path = Path.Combine(tmp.Path, name);
            File.WriteAllText(path, "---\ntype: Note\n---\n");
            Skip.IfNot(File.Exists(path), "this Windows maps a reserved name to a device: the file cannot be created");
        }

        string[] expected = [.. names.Select(n => Path.Combine(tmp.Path, n))];
        Assert.Equal(2, Bundle.Load(tmp.Path).Count);
        AssertNotPortableDisplayPaths(tmp.Path, expected);
    }

    /// <summary>
    /// A name that is not even a key (a control character): <c>dev</c> sent it through
    /// <c>ConceptId.FromPath</c>'s failure into <see cref="Bundle.ParseErrors"/> with its raw
    /// path; the CLI prints that path as is. U+0085 is a layer-1 control character that NTFS
    /// still accepts in a file name, so this runs on every OS.
    /// </summary>
    [Fact]
    public void A_name_that_is_not_a_key_keeps_its_raw_display_path()
    {
        using var tmp = new TempDir();
        var raw = "a\u0085b.md";
        tmp.Write(raw, "---\ntype: Note\n---\n");
        AssertRejectedDisplayPaths(tmp.Path, [Path.Combine(tmp.Path, raw)]);
    }

    /// <summary>The same with a C0 control character, which only Linux and macOS allow in a name.</summary>
    [SkippableFact]
    public void A_name_with_a_c0_control_character_keeps_its_raw_display_path()
    {
        Skip.If(OperatingSystem.IsWindows(), "Windows file names cannot hold a C0 control character");
        using var tmp = new TempDir();
        var raw = "a\u0001b.md";
        tmp.Write(raw, "---\ntype: Note\n---\n");
        AssertRejectedDisplayPaths(tmp.Path, [Path.Combine(tmp.Path, raw)]);
    }

    private static void AssertRejectedDisplayPaths(string root, string[] expected)
    {
        var bundle = Bundle.Load(root);
        Assert.Equal(expected.Order(StringComparer.Ordinal), bundle.ParseErrors.Select(e => e.Path).Order(StringComparer.Ordinal));
        var diagnostics = BundleValidator.Validate(bundle).Diagnostics.Where(d => d.Code == DiagnosticCode.UnparseableDocument);
        Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(d => d.Path!).Order(StringComparer.Ordinal));

        var text = Run("validate", root).Out;
        foreach (var path in expected)
        {
            Assert.Contains("[error] " + path + ": unparseable concept document: ", text, StringComparison.Ordinal);
        }

        using var json = System.Text.Json.JsonDocument.Parse(Run("validate", root, "--json").Out);
        var jsonPaths = json.RootElement.GetProperty("diagnostics").EnumerateArray()
            .Where(d => d.GetProperty("code").GetString() == "UnparseableDocument")
            .Select(d => d.GetProperty("path").GetString()!);
        Assert.Equal(expected.Order(StringComparer.Ordinal), jsonPaths.Order(StringComparer.Ordinal));
    }

    /// <summary>The same display-path checks for the <see cref="DiagnosticCode.KeyNotPortable"/> warnings.</summary>
    private static void AssertNotPortableDisplayPaths(string root, string[] expected)
    {
        var bundle = Bundle.Load(root);
        var diagnostics = BundleValidator.Validate(bundle).Diagnostics.Where(d => d.Code == DiagnosticCode.KeyNotPortable);
        Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(d => d.Path!).Order(StringComparer.Ordinal));

        var text = Run("validate", root).Out;
        foreach (var path in expected)
        {
            Assert.Contains("[warning] " + path + ": the name is not portable: ", text, StringComparison.Ordinal);
        }

        using var json = System.Text.Json.JsonDocument.Parse(Run("validate", root, "--json").Out);
        var jsonPaths = json.RootElement.GetProperty("diagnostics").EnumerateArray()
            .Where(d => d.GetProperty("code").GetString() == "KeyNotPortable")
            .Select(d => d.GetProperty("path").GetString()!);
        Assert.Equal(expected.Order(StringComparer.Ordinal), jsonPaths.Order(StringComparer.Ordinal));
    }
}
