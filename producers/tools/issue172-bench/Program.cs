// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OkfProducer.CodeGraph.Roslyn;
using OkfProducer.Core.Generation;

var coldOnly = args.Contains("--cold-only", StringComparer.Ordinal);
var degrees = args.Where(arg => arg != "--cold-only").Select(arg => int.Parse(arg, CultureInfo.InvariantCulture)).ToArray();
if (degrees.Length == 0 || degrees[0] != 1 || degrees.Any(degree => degree < 1))
{
    Console.Error.WriteLine("Supply positive degrees starting with 1 to establish the sequential baseline.");
    return 1;
}

var work = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"fixture-{Guid.NewGuid():N}")).FullName;
var root = Directory.CreateDirectory(Path.Combine(work, "repo")).FullName;
var scratchRoot = Path.Combine(work, "scratch");
var projects = CreateFixture(work, root);
var restore = BoundedProcess.Run(MsBuildProjectQuery.ResolveDotnet(),
    ["restore", Path.Combine(work, "RestoreFixture.csproj"), "-p:NuGetAudit=false"],
    work, TimeSpan.FromMinutes(2), 32_000, 32_000);
if (restore is not { Outcome: BoundedOutcome.Completed, ExitCode: 0 })
{
    Console.Error.WriteLine($"Fixture restore failed ({restore.Outcome}, {restore.ExitCode}).\n{restore.Stdout}\n{restore.Stderr}");
    return 1;
}

Console.WriteLine($"fixture={root}");
Console.WriteLine($"projects={projects.Length} processors={Environment.ProcessorCount} os={Environment.OSVersion}");
byte[]? baseline = null;
var allIdentical = true;
foreach (var degree in degrees)
{
    foreach (var project in projects)
    {
        var bin = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, "bin"));
        if (Directory.Exists(bin))
        {
            if (!BundlePaths.TryGetPathUnderRoot(root, bin, out var relative) || relative == "."
                || BundlePaths.HasLinkAncestorUnderRoot(root, bin))
            {
                throw new InvalidOperationException($"Unsafe fixture output directory: {bin}");
            }

            Directory.Delete(bin, recursive: true);
        }
    }

    using var scratch = new MsBuildQueryScratch(scratchRoot);
    foreach (var phase in coldOnly ? new[] { "cold" } : new[] { "cold", "warm" })
    {
        var all = new ProjectInputs[projects.Length];
        var beforeFiles = FileHashes(root);
        var beforeDirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Length;
        var watch = Stopwatch.StartNew();
        if (degree == 1)
        {
            for (var i = 0; i < projects.Length; i++)
            {
                all[i] = MsBuildProjectQuery.Query(projects[i], scratch);
            }
        }
        else
        {
            Parallel.For(0, projects.Length, new ParallelOptions { MaxDegreeOfParallelism = degree },
                i => all[i] = MsBuildProjectQuery.Query(projects[i], scratch));
        }

        watch.Stop();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { Inputs = all, Generated = FileHashes(scratchRoot, "*.cs") });
        baseline ??= bytes;
        var identical = bytes.AsSpan().SequenceEqual(baseline);
        var filesIdentical = beforeFiles.SequenceEqual(FileHashes(root));
        var afterDirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Length;
        allIdentical &= identical && filesIdentical;
        Console.WriteLine(FormattableString.Invariant(
            $"{phase} {degree}: {watch.Elapsed.TotalSeconds:F3}s, byte-identical={identical}, files-identical={filesIdentical}, directories-added={afterDirs - beforeDirs}"));
    }
}

return allIdentical ? 0 : 1;

static string[] CreateFixture(string work, string root)
{
    File.WriteAllText(Path.Combine(work, "Directory.Build.props"), """
        <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>
        """);
    File.WriteAllText(Path.Combine(work, "NuGet.Config"), """
        <configuration><packageSources><clear /></packageSources></configuration>
        """);

    var projects = new string[24];
    for (var i = 0; i < projects.Length; i++)
    {
        var name = $"P{i:D2}";
        var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        var references = i < 6 ? "" : $"<ProjectReference Include=\"../P{i - 6:D2}/P{i - 6:D2}.csproj\" />";
        if (i >= 6 && i % 6 != 0)
        {
            references += """<ProjectReference Include="../P00/P00.csproj" />""";
        }

        projects[i] = Path.Combine(folder, $"{name}.csproj");
        File.WriteAllText(projects[i], $"<Project Sdk='Microsoft.NET.Sdk'><ItemGroup>{references}</ItemGroup></Project>");
        File.WriteAllText(Path.Combine(folder, $"{name}.cs"), $"namespace QueryBench; public class {name} {{}}");
    }

    var restoreReferences = string.Concat(projects.Select(path => $"<ProjectReference Include='{Path.GetRelativePath(work, path)}' />"));
    File.WriteAllText(Path.Combine(work, "RestoreFixture.csproj"), $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>
          <ItemGroup>{restoreReferences}</ItemGroup>
        </Project>
        """);
    return projects;
}

static KeyValuePair<string, string>[] FileHashes(string root, string pattern = "*") =>
    Directory.GetFiles(root, pattern, SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => KeyValuePair.Create(path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))))
        .ToArray();
