// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using OKF4net.Providers;
using OKF4net.Tests.Providers;
using OKF4net.Viewer;

namespace OKF4net.Tests.Viewer;

/// <summary>Generated viewer image payloads and copies for OKF v0.3 §3.2 and §6.</summary>
public class ViewerImageTests
{
    private const string Frontmatter = "---\ntype: Note\n---\n";

    [Fact]
    public void An_image_inside_the_bundle_is_copied_and_rewired()
    {
        using var source = new TempDir();
        using var output = new TempDir();
        source.Write("notes/page.md", Frontmatter
            + "![inline](../media/caf%C3%A9%20pic.png?size=2#part)\n\n"
            + "[![ref][diagram]](/target.md) Claim[^note].\n\n[diagram]: /media/caf%C3%A9%20pic.png\n\n"
            + "[^note]: Image in a continuation.\n\n    ![note](/media/caf%C3%A9%20pic.png?note)\n");
        source.Write("media/café pic.png", "image bytes");
        source.Write("target.md", Frontmatter);

        var bundle = Bundle.Load(source.Path);
        var written = HtmlWriter.Write(SiteModel.Build(bundle), output.Path);

        using var payload = ReadPayload(output, "notes/page.html");
        var images = payload.RootElement.GetProperty("images");
        var src = images.GetProperty("../media/caf%C3%A9%20pic.png?size=2#part").GetProperty("src").GetString()!;
        Assert.StartsWith("../", src, StringComparison.Ordinal);
        Assert.Equal(src, images.GetProperty("/media/caf%C3%A9%20pic.png").GetProperty("src").GetString());
        Assert.Equal(src, images.GetProperty("/media/caf%C3%A9%20pic.png?note").GetProperty("src").GetString());
        Assert.Contains(src[3..], written);
        Assert.Equal("image bytes", File.ReadAllText(Path.Combine(output.Path, src[3..])));
        Assert.Single(bundle.LinksFrom(ConceptId.Parse("notes/page")));
    }

    [Fact]
    public void An_image_outside_the_root_has_no_src()
    {
        using var parent = new TempDir();
        using var output = new TempDir();
        parent.Write("outside.png", "outside bytes");
        var targets = new[] { "../outside.png", "%2e%2e/outside.png", "%2F", "%00", "%", "%zz", "%C3%28",
            "..%2f..", "//host", "C:/x", "urn:x", "a:b.md", "file:///outside.png", "mailto:x",
            "absent.png", "CON.png", new string('a', 2000) + ".png",
            string.Concat(Enumerable.Repeat("../", 10_000)) + "outside.png" };
        parent.Write("bundle/page.md", Frontmatter + string.Join('\n', targets.Select(src => $"![image]({src})")));

        HtmlWriter.Write(SiteModel.Build(Bundle.Load(Path.Combine(parent.Path, "bundle"))), output.Path);

        using var payload = ReadPayload(output, "page.html");
        var images = payload.RootElement.GetProperty("images");
        foreach (var target in targets)
        {
            Assert.False(images.GetProperty(target).TryGetProperty("src", out _), target);
        }
    }

    [Fact]
    public void Raw_image_tags_use_bundle_paths_and_code_samples_do_not_copy_assets()
    {
        using var source = new TempDir();
        using var output = new TempDir();
        source.Write("page.md", Frontmatter
            + "An inline <img alt='Diagram' SRC='inline.png'>.\n\n"
            + "<figure>\n<img\n src=block.png>\n</figure>\n\n"
            + "```html\n<img src='example.png'>\n```\n");
        source.Write("inline.png", "inline bytes");
        source.Write("block.png", "block bytes");
        source.Write("example.png", "example bytes");

        HtmlWriter.Write(SiteModel.Build(Bundle.Load(source.Path)), output.Path);

        using var payload = ReadPayload(output, "page.html");
        var images = payload.RootElement.GetProperty("images");
        Assert.False(images.TryGetProperty("example.png", out _));
        foreach (var name in new[] { "inline", "block" })
        {
            var src = images.GetProperty(name + ".png").GetProperty("src").GetString()!;
            Assert.Equal(name + " bytes", File.ReadAllText(Path.Combine(output.Path, src)));
        }
    }

    [Fact]
    public void The_asset_budget_is_bounded()
    {
        const int fileLimit = 8 * 1024 * 1024;
        using var source = new TempDir();
        using var output = new TempDir();
        source.Write("page.md", Frontmatter
            + "![oversized](big.png)\n![1](one.png)\n![1 again](/one.png)\n"
            + "![2](two.png)\n![3](three.png)\n![4](four.png)\n![5](five.png)\n");
        foreach (var name in new[] { "big", "one", "two", "three", "four", "five" })
        {
            using var file = File.Create(Path.Combine(source.Path, name + ".png"));
            file.SetLength(name == "big" ? fileLimit + 1 : fileLimit);
        }

        var written = HtmlWriter.Write(SiteModel.Build(Bundle.Load(source.Path)), output.Path);

        using var payload = ReadPayload(output, "page.html");
        var images = payload.RootElement.GetProperty("images");
        var copied = new[] { "one.png", "two.png", "three.png", "four.png" }
            .Select(name => images.GetProperty(name).GetProperty("src").GetString()!).ToArray();
        Assert.Equal(4, copied.Distinct().Count());
        Assert.Equal(copied[0], images.GetProperty("/one.png").GetProperty("src").GetString());
        Assert.All(copied, path => Assert.Contains(path, written));
        foreach (var refused in new[] { "big.png", "five.png" })
        {
            var image = images.GetProperty(refused);
            Assert.False(image.TryGetProperty("src", out _));
            Assert.Contains("budget", image.GetProperty("note").GetString());
        }
    }

    [Fact]
    public void Case_and_unicode_twins_copy_distinct_bytes_under_native_policy()
    {
        using var output = new TempDir();
        var files = new[] { "Chart.png", "chart.png", "café.png", "cafe\u0301.png", "CON.png", "a:b.png" };
        var targets = files.Select(Uri.EscapeDataString).ToArray();
        var provider = new InMemoryBundleProvider(BundleKeyConstraintSets.Linux)
            .Add("page.md", Frontmatter + string.Join('\n', targets.Select(src => $"![image]({src})")));
        foreach (var file in files)
        {
            provider.Add(file, file);
        }

        HtmlWriter.Write(SiteModel.Build(Bundle.Load(provider)), output.Path);

        using var payload = ReadPayload(output, "page.html");
        var images = payload.RootElement.GetProperty("images");
        for (var i = 0; i < files.Length; i++)
        {
            var src = images.GetProperty(targets[i]).GetProperty("src").GetString()!;
            Assert.Equal(files[i], File.ReadAllText(Path.Combine(output.Path, src)));
        }
    }

    [Fact]
    public async Task Writing_a_site_does_not_wait_on_a_gated_image_provider()
    {
        using var output = new TempDir();
        var provider = new GatedProvider(new InMemoryBundleProvider()
            .Add("page.md", Frontmatter + "![image](plot.png)")
            .Add("plot.png", "image bytes"));
        provider.Gate.SetResult();
        var site = SiteModel.Build(await Bundle.LoadAsync(provider));
        provider.Close();
        var calls = provider.Calls;
        var write = Task.Run(() => HtmlWriter.Write(site, output.Path));
        try
        {
            var written = await write.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(calls, provider.Calls);
            Assert.DoesNotContain(written, path => path.StartsWith("~okf-images/", StringComparison.Ordinal));
            using var payload = ReadPayload(output, "page.html");
            var image = payload.RootElement.GetProperty("images").GetProperty("plot.png");
            Assert.False(image.TryGetProperty("src", out _));
            Assert.False(string.IsNullOrEmpty(image.GetProperty("note").GetString()));
        }
        finally
        {
            provider.Gate.TrySetResult();
            await write;
        }
    }

    private static JsonDocument ReadPayload(TempDir output, string page)
    {
        const string marker = "id=\"okf-payload\">";
        var html = File.ReadAllText(Path.Combine(output.Path, page));
        var start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return JsonDocument.Parse(html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
    }
}
