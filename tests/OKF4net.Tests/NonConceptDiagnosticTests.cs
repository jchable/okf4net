// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using OKF4net.Cli;

namespace OKF4net.Tests;

/// <summary>Lot 3 §8.3: encoding failures are distinct from a missing type.</summary>
public class NonConceptDiagnosticTests
{
    [Fact]
    public void Non_utf8_has_its_own_warning_code_and_no_field_including_json()
    {
        using var root = new TempDir();
        File.WriteAllBytes(root.Write("README.md", ""), [0xff]);
        var diagnostic = Assert.Single(BundleValidator.Validate(Bundle.Load(root.Path)).Diagnostics);
        Assert.Equal("NotUtf8", diagnostic.Code.ToString());
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Null(diagnostic.Field);
        Assert.Null(diagnostic.Concept);
        Assert.Equal("README.md", diagnostic.Key!.ToString());
        using var output = new StringWriter();
        Assert.Equal(0, OkfCli.Run(["validate", root.Path, "--json"], TextReader.Null, output, TextWriter.Null));
        using var json = JsonDocument.Parse(output.ToString());
        var item = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("NotUtf8", item.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("field").ValueKind);
    }
}
