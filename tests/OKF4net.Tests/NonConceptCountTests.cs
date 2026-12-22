// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Text.Json;
using OKF4net.Agents;
using OKF4net.Cli;

namespace OKF4net.Tests;

/// <summary>Lot 3 §8.2: bundle-wide skipped-file counts, omitted when zero.</summary>
public class NonConceptCountTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Info_and_audit_count_non_concepts_without_changing_filtered_findings(int count)
    {
        using var root = new TempDir();
        root.Write("a.md", "---\ntype: Note\n---\n");
        root.Write("index.md", "# Index\n");
        root.Write("log.md", "# Log\n");
        if (count > 0)
        {
            root.Write("README.md", "Read me.");
            root.Write("AGENTS.md", "---\ntype: null\n---\n");
            File.WriteAllBytes(root.Write("SKILL.md", ""), [0xff]);
        }

        foreach (var verb in new[] { "info", "audit" })
        {
            string[] filter = verb == "audit" ? ["--type", "Absent"] : [];
            var text = Cli([verb, root.Path]);
            Assert.Equal(count > 0, text.Contains("non-concepts: 3", StringComparison.Ordinal));
            using var json = JsonDocument.Parse(Cli([verb, root.Path, .. filter, "--json"]));
            Assert.Equal(count > 0, json.RootElement.TryGetProperty("nonConceptFileCount", out var number));
            if (count > 0)
            {
                Assert.Equal(3, number.GetInt32());
            }

            Assert.Equal(1, json.RootElement.GetProperty("conceptCount").GetInt32());
            if (verb == "audit")
            {
                Assert.Empty(json.RootElement.GetProperty("findings").EnumerateArray());
                Assert.Equal("", Cli([verb, root.Path, .. filter]));
            }
        }

        var tool = await new OkfBundleTools(root.Path).AuditAsync(type: "Absent");
        Assert.Equal(count > 0, tool.Contains("non-concepts: 3", StringComparison.Ordinal));
    }

    private static string Cli(string[] args)
    {
        using var output = new StringWriter();
        Assert.Equal(0, OkfCli.Run(args, TextReader.Null, output, TextWriter.Null));
        return output.ToString();
    }
}
