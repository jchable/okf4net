// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;
using OKF4net.Tests.Providers;

namespace OKF4net.Tests;

/// <summary>
/// Index regeneration leaves every name that starts with a dot alone (OKF v0.3 §3.2: such
/// files and directories are not part of a bundle). Without this, regenerating a git working
/// tree writes <c>index.md</c> files under <c>.git/</c>; one beside a ref makes
/// <c>git fsck</c> fail.
/// </summary>
public class IndexGeneratorDotPathTests
{
    private const string Ref = "0123456789012345678901234567890123456789\n";

    private static string Doc(string title) =>
        $"---\ntype: Note\ntitle: {title}\ndescription: {title}.\n---\n\n# {title}\n";

    private static BundleKey K(string s) => BundleKey.Parse(s);

    [Fact]
    public void Nothing_is_written_inside_a_dot_directory_and_none_is_listed()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc("A"));
        tmp.Write("sub/b.md", Doc("B"));
        // a branch named like a markdown file: the case that broke `git fsck`
        tmp.Write(".git/refs/heads/notes.md", Ref);
        tmp.Write(".git/HEAD", "ref: refs/heads/main\n");
        tmp.Write(".github/PULL_REQUEST_TEMPLATE.md", Doc("Template"));
        tmp.Write("sub/.drafts/d.md", Doc("Draft"));
        // a dot directory with no markdown at all must not be referenced either
        tmp.Write(".assets/logo.svg", "<svg/>");

        var written = IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal(
            [Path.Combine(tmp.Path, "sub", "index.md"), Path.Combine(tmp.Path, "index.md")],
            written);
        Assert.Equal(
            ["index.md", Path.Combine("sub", "index.md")],
            Directory.GetFiles(tmp.Path, "index.md", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(tmp.Path, p))
                .Order(StringComparer.Ordinal));
        var root = File.ReadAllText(Path.Combine(tmp.Path, "index.md"));
        Assert.Contains("(a.md)", root, StringComparison.Ordinal);
        Assert.Contains("(sub/index.md)", root, StringComparison.Ordinal);
        Assert.DoesNotContain("(.", root, StringComparison.Ordinal);
        Assert.DoesNotContain(".drafts", File.ReadAllText(Path.Combine(tmp.Path, "sub", "index.md")), StringComparison.Ordinal);
        Assert.Equal(Ref, File.ReadAllText(Path.Combine(tmp.Path, ".git", "refs", "heads", "notes.md")));
    }

    [Fact]
    public void A_dot_file_is_not_listed_and_does_not_make_its_directory_one_to_index()
    {
        var storage = new InMemoryBundleProvider(canWrite: true);
        storage.Add("a.md", Doc("A"));
        storage.Add(".hidden.md", Doc("Hidden"));
        storage.Add("only-hidden/.secret.md", Doc("Secret"));
        storage.Add("docs/.cache/x.md", Doc("Cached"));

        var report = IndexGenerator.RegenerateIndexes(storage);

        Assert.True(report.Succeeded);
        Assert.Equal([K("index.md")], report.Written);
        using var obj = storage.Read(K("index.md"));
        var root = new StreamReader(obj.Content).ReadToEnd();
        Assert.Equal("# Note\n\n* [A](a.md) - A.\n", root);
    }

    [Fact]
    public void An_index_already_inside_a_dot_directory_is_left_as_it_is()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", Doc("A"));
        tmp.Write(".notes/index.md", "hand written\n");
        tmp.Write(".notes/n.md", Doc("N"));

        IndexGenerator.RegenerateIndexes(tmp.Path);

        Assert.Equal("hand written\n", File.ReadAllText(Path.Combine(tmp.Path, ".notes", "index.md")));
    }

    /// <summary>
    /// A guard on the fix, not on the bug: the rule is about names <em>inside</em> the bundle,
    /// so a bundle whose own root is a dot directory is indexed like any other.
    /// </summary>
    [Fact]
    public void A_bundle_whose_root_is_a_dot_directory_is_still_indexed()
    {
        using var tmp = new TempDir();
        tmp.Write(".okf/a.md", Doc("A"));
        var root = Path.Combine(tmp.Path, ".okf");

        var written = IndexGenerator.RegenerateIndexes(root);

        Assert.Equal([Path.Combine(root, "index.md")], written);
    }
}
