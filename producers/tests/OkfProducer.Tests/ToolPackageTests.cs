// SPDX-License-Identifier: LGPL-3.0-or-later
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using OkfProducer.Cli;
using OkfProducer.CodeGraph.Roslyn;
using OkfProducer.Core.Generation;
using OkfProducer.Tests.Generation;

namespace OkfProducer.Tests;

/// <summary>Checks the assets in the tool NuGet actually packs.</summary>
[Collection(ProcessEnvironmentCollectionDefinition.Name)]
public sealed class ToolPackageTests
{
    [Fact]
    public void The_RID_package_and_deps_list_only_registered_grammars()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "OKF4net.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Could not locate OKF4net.sln.");
        }

        using var output = new ProducerFixture.TempDir();
        var rid = RuntimeInformation.RuntimeIdentifier is "linux-x64" or "osx-arm64"
            ? RuntimeInformation.RuntimeIdentifier
            : "win-x64";
        var pack = BoundedProcess.Run(MsBuildProjectQuery.ResolveDotnet(),
            ["pack", "producers/src/OkfProducer.Cli", "-c", "Release", "--no-restore",
                "-o", output.Path, $"-p:ToolPackageRuntimeIdentifiers={rid}", "-nodeReuse:false"],
            root.FullName, TimeSpan.FromMinutes(2), 32_000, 32_000);
        Assert.True(pack is { Outcome: BoundedOutcome.Completed, ExitCode: 0 },
            $"{pack.Outcome} ({pack.ExitCode})\n{pack.Stdout}\n{pack.Stderr}\n{pack.Exception}");

        using var archive = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(output.Path, $"OkfProducer.Cli.{rid}.*.nupkg")));
        Assert.Contains(GenerateRun.CodeProfiles, profile => profile.GrammarName == "typescript");
        var expected = GenerateRun.CodeProfiles.Select(profile => $"tree-sitter-{profile.GrammarName}")
            .Append("tree-sitter").Order(StringComparer.Ordinal).ToArray();
        var packaged = archive.Entries.Select(entry => NativeName(entry.Name))
            .OfType<string>().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, packaged);

        var depsEntry = Assert.Single(archive.Entries, entry => entry.Name == "OkfProducer.Cli.deps.json");
        using var depsStream = depsEntry.Open();
        using var deps = JsonDocument.Parse(depsStream);
        var declared = deps.RootElement.GetProperty("targets").EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .Where(library => library.Name.StartsWith("TreeSitter.DotNet/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(library => library.Value.EnumerateObject())
            .Where(group => group.Name is "native" or "runtimeTargets")
            .SelectMany(group => group.Value.EnumerateObject())
            .Select(asset => NativeName(Path.GetFileName(asset.Name)))
            .OfType<string>().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, declared);
    }

    private static string? NativeName(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.StartsWith("libtree-sitter", StringComparison.Ordinal))
        {
            stem = stem[3..];
        }

        return stem.StartsWith("tree-sitter", StringComparison.Ordinal) ? stem : null;
    }
}
