// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Diagnostics;

namespace OKF4net.Tests.Yaml;

/// <summary>
/// Hostile YAML, parsed in a CHILD process with a deadline. A stack overflow
/// cannot be caught: it kills the process it happens in, so a parser that
/// overflowed on one of these inputs inside the xunit host would take the
/// whole test run down rather than fail one test. Each case runs
/// <c>tests/YamlHostileProbe</c> (<c>dotnet YamlHostileProbe.dll &lt;case&gt;</c>),
/// which parses the input through the library's public entry points
/// (<c>YamlValue.Parse</c>, then <c>OkfDocument.Parse</c> with the input as
/// frontmatter) and prints what each one did. The assertion is a clean exit
/// reporting the expected refusal, answer or acceptance — never a crash, never
/// a timeout. The inputs themselves are described in the probe's <c>Program.cs</c>.
/// </summary>
public class YamlHostileInputTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    /// <remarks>
    /// <c>dash-lines</c> and <c>relaxed-sequence-under-key</c> were refused on line
    /// 1001 when their input was a run of <c>-</c> lines at one column, which YAML
    /// 1.2 reads as one flat sequence: the probe now nests them by compact dashes on
    /// one line, refused on that line (the probe's comments say why).
    /// </remarks>
    [Theory]
    [InlineData("flow-sequences", 1)]
    [InlineData("flow-mappings", 1)]
    [InlineData("dash-lines", 1)]
    [InlineData("block-then-flow", 999)]
    [InlineData("flow-root", 1)]
    [InlineData("flow-in-sequence-item", 1)]
    [InlineData("flow-under-compact-mapping", 1)]
    [InlineData("relaxed-sequence-under-key", 2)]
    public void A_hostile_input_is_refused_in_a_clean_exit(string name, int line)
    {
        var (code, stdout, stderr) = RunProbe(name);

        Assert.True(code == 0, $"probe exited with {code} (a crash, e.g. a stack overflow?)\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(
            [
                $"YamlParseException line={line}: YAML error at line {line}: nesting depth limit exceeded",
                $"DocumentParseException: Invalid YAML in frontmatter: YAML error at line {line}: nesting depth limit exceeded",
            ],
            lines);
    }

    /// <summary>
    /// The other bounds of design §6.1 on hostile inputs: aliases copying too many
    /// nodes or characters (a flat list reused, one long string reused, a long tag
    /// reused, ten levels of ten aliases), a deep anchor whose copies would be
    /// written with megabytes of indentation (ruling R21 c), an alias of the node
    /// that holds it, aliases nesting a value
    /// past 1000 collections while the text itself stays within it, a
    /// <c>%TAG</c> prefix copied into 30 000 tags, an integer of 10 000 digits, an
    /// implicit key of 100 000 characters, and 100 000 flow sequences opened one
    /// per line. Each is refused with the reader's own message, on the line that
    /// passes the bound, by <c>YamlValue.Parse</c> and as frontmatter alike.
    /// </summary>
    [Theory]
    [InlineData("alias-nodes", 102, AliasNodesMessage)]
    [InlineData("alias-text", 19, "alias expansion limit exceeded: more than 16777216 characters copied by aliases")]
    [InlineData("alias-tagged-text", 19, "alias expansion limit exceeded: more than 16777216 characters copied by aliases")]
    [InlineData("alias-indentation", 2, "alias expansion limit exceeded: more than 16777216 characters of indentation copied by aliases")]
    [InlineData("alias-chain", 5, AliasNodesMessage)]
    [InlineData("alias-recursive", 1, "alias *a refers to the node that contains it")]
    [InlineData("alias-nesting", 3, "nesting depth limit exceeded: this alias would nest the value more than 1000 collections deep")]
    [InlineData("tag-expansion", 170, "tag expansion limit exceeded: more than 16777216 characters of resolved tags")]
    [InlineData("int-huge", 1, "integer out of the signed 64-bit range; quote the value if it is an identifier")]
    [InlineData("long-implicit-key", 1, "an implicit mapping key is longer than 1024 characters; write it as an explicit key after '? '")]
    [InlineData("flow-deep-multiline", 1001, "nesting depth limit exceeded")]
    public void A_hostile_input_passing_a_bound_is_refused_with_its_message(string name, int line, string message)
    {
        var (code, stdout, stderr) = RunProbe(name);

        Assert.True(code == 0, $"probe exited with {code} (a crash, e.g. a stack overflow?)\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(
            [
                $"YamlParseException line={line}: YAML error at line {line}: {message}",
                $"DocumentParseException: Invalid YAML in frontmatter: YAML error at line {line}: {message}",
            ],
            lines);
    }

    private const string AliasNodesMessage = "alias expansion limit exceeded: more than 100000 nodes copied by aliases";

    /// <summary>
    /// Large inputs the reader accepts, read within the deadline: 2 000 sequence
    /// keys that share 500 items and differ only in the last (the duplicate check
    /// must not be quadratic in them), 50 000 anchors each aliased once, and, on a
    /// 256 KB thread, a 1 000-item list aliased 99 times (99 099 copied nodes, the
    /// most that shape can copy within the bound).
    /// </summary>
    [Theory]
    [InlineData("complex-keys-shared-prefix")]
    [InlineData("many-anchors")]
    [InlineData("small-stack-aliases")]
    public void A_large_input_within_the_bounds_is_accepted(string name)
    {
        var (code, stdout, stderr) = RunProbe(name);

        Assert.True(code == 0, $"probe exited with {code} (a crash, e.g. a stack overflow?)\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(["accepted", "accepted"], lines);
    }

    /// <summary>
    /// The limit itself fits on a fresh process's main thread: 1000 block
    /// mappings, the block shape with the most stack frames per level, parse
    /// rather than overflow. A guard that refused at 1001 but crashed at 1000
    /// would be no guard.
    /// </summary>
    [Fact]
    public void The_deepest_accepted_block_document_fits_on_the_stack()
    {
        var (code, stdout, stderr) = RunProbe("limit-block-mappings");

        Assert.True(code == 0, $"probe exited with {code}\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(["accepted", "accepted"], lines);
    }

    /// <summary>
    /// On a host thread with a 256 KB stack, smaller than a 1000-deep block
    /// document needed when the parser recursed, a document or value WITHIN the
    /// 1000 rule must still not crash the process. The YAML 1.2 reader never
    /// recurses, so it reads such a document on any stack; the emitter checks
    /// <c>RuntimeHelpers.TryEnsureSufficientExecutionStack</c> at every
    /// counted point and refuses with its usual exception type. The test
    /// accepts either a refusal naming the limit or success (should the stack
    /// suffice on some runtime); what it rules out is a crash. A document whose
    /// root is a sequence (<c>small-stack-block-sequences</c>) is then refused as
    /// a frontmatter because its root is not a mapping: the old parser refused it
    /// earlier, for the stack, so the test never met that line (porting rule (i)).
    /// </summary>
    [Theory]
    [InlineData("small-stack-block-mappings", 2)]
    [InlineData("small-stack-block-sequences", 2)]
    [InlineData("small-stack-flow", 2)]
    [InlineData("small-stack-emit", 1)]
    public void A_small_stack_thread_gets_a_refusal_not_a_crash(string name, int steps)
    {
        var (code, stdout, stderr) = RunProbe(name);

        Assert.True(code == 0, $"probe exited with {code} (a crash, e.g. a stack overflow?)\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(steps, lines.Length);
        Assert.All(lines, l => Assert.True(
            l is "accepted" or "emitted"
            || (name == "small-stack-block-sequences" && l == "DocumentParseException: Frontmatter must be a YAML mapping")
            || (l.StartsWith("YamlParseException line=", StringComparison.Ordinal)
                || l.StartsWith("DocumentParseException: Invalid YAML in frontmatter: YAML error at line ", StringComparison.Ordinal)
                || l.StartsWith("YamlEmitException: YAML emit error: ", StringComparison.Ordinal))
                && l.Contains("nesting depth limit exceeded", StringComparison.Ordinal),
            l));
    }

    /// <summary>
    /// Structural equality and hashing on values built in code (#158), where
    /// the parser's 1000 rule does not reach: 100 000 collections deep, cyclic
    /// (a <c>YamlMapping</c> can hold itself), or sharing one subtree under
    /// two keys at each of 60 levels. Each question gets its answer in a clean
    /// exit, so <c>Equals</c> and <c>GetHashCode</c> neither recurse (a stack
    /// overflow kills the process) nor walk every path of a shared structure
    /// (2^60 of them; the deadline turns that hang into a failure). Two values
    /// with the same unfolding are equal however their cycles are laid out,
    /// and equal values hash equally.
    /// </summary>
    [Theory]
    [InlineData("value-deep-built", new[]
    {
        "do equal copies compare equal: True",
        "does a copy with another leaf compare equal: False",
        "do equal copies hash alike: True",
    })]
    [InlineData("value-cycles", new[]
    {
        "does a cycle equal an identical cycle: True",
        "does it equal a longer cycle with the same unfolding: True",
        "do all three hash alike: True",
        "does it equal a cycle with another key: False",
        "does it equal a tree: False",
        "does it equal a longer cycle that differs only in its second node: False",
        "does that cycle equal it: False",
    })]
    [InlineData("value-diamonds", new[]
    {
        "do equal diamond chains compare equal: True",
        "does a copy with another leaf compare equal: False",
        "do equal diamond chains hash alike: True",
    })]
    public void Equality_and_hashing_of_a_built_value_answer_in_a_clean_exit(string name, string[] expected)
    {
        var (code, stdout, stderr) = RunProbe(name);

        Assert.True(code == 0, $"probe exited with {code} (a crash, e.g. a stack overflow?)\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(expected, lines);
    }

    /// <summary>
    /// Emitting a value built in code whose text would be out of proportion to
    /// the value (#189). The emitter writes no anchors or aliases, so a
    /// reuse can only be written in full: a chain of 60 mappings each holding
    /// the next one under two keys unfolds into 2^60 leaves, one 10 000-entry
    /// mapping held 100 000 times by a sequence into a billion lines, and one
    /// 1 000 000-character string held 3 000 times (through one
    /// <c>YamlString</c>, through 3 000 sharing the .NET string, or as the key
    /// of 3 000 mappings) into 3 billion characters. All are refused by the
    /// sharing limit; a short string reused 300 000 times, which that limit
    /// lets through, is refused by the total output limit. Each refusal is the
    /// emitter's own exception in a clean exit, instead of writing until the
    /// deadline (a hang) or memory runs out (an "unexpected"
    /// OutOfMemoryException or ArgumentOutOfRangeException, neither of them an
    /// <c>OkfException</c>). A mapping that holds itself still gets the
    /// nesting refusal, which it reaches first.
    /// </summary>
    [Theory]
    [InlineData("emit-diamonds", "YamlEmitException: YAML emit error: " + SharedOutputMessage)]
    [InlineData("emit-wide-reuse", "YamlEmitException: YAML emit error: " + SharedOutputMessage)]
    [InlineData("emit-reused-string", "YamlEmitException: YAML emit error: " + SharedOutputMessage)]
    [InlineData("emit-shared-string-instance", "YamlEmitException: YAML emit error: " + SharedOutputMessage)]
    [InlineData("emit-reused-key", "YamlEmitException: YAML emit error: " + SharedOutputMessage)]
    [InlineData("emit-total-size", "YamlEmitException: YAML emit error: " + TotalOutputMessage)]
    [InlineData("emit-cycle", "YamlEmitException: YAML emit error: nesting depth limit exceeded")]
    public void Emitting_a_value_that_would_write_too_much_is_refused_in_a_clean_exit(string name, string expected)
    {
        var (code, stdout, stderr) = RunProbe(name);

        Assert.True(code == 0, $"probe exited with {code} (a crash, e.g. a stack overflow?)\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal([expected], lines);
    }

    private const string SharedOutputMessage =
        "shared value limit exceeded: the emitter writes no anchors or aliases, so every reuse of a collection "
        + "or of a string of 1024 characters or more is written in full, and the reuses would write more than 16777216 characters";

    private const string TotalOutputMessage = "output size limit exceeded: the text would be longer than 268435456 characters";

    /// <summary>
    /// Runs the probe on <paramref name="name"/>, killing it at the deadline.
    /// The probe is built next to this test project in the same configuration
    /// and target framework (the test project's <c>ProjectReference</c> to it,
    /// with <c>ReferenceOutputAssembly="false"</c>, guarantees the build): this
    /// assembly runs from <c>tests/OKF4net.Tests/bin/&lt;config&gt;/&lt;tfm&gt;/</c>,
    /// so the probe is at <c>tests/YamlHostileProbe/bin/&lt;config&gt;/&lt;tfm&gt;/</c>.
    /// </summary>
    private static (int Code, string Stdout, string Stderr) RunProbe(string name)
    {
        var testBin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var tfm = testBin.Name;
        var config = testBin.Parent!.Name;
        var probe = Path.Combine(TestPaths.RepoRoot(), "tests", "YamlHostileProbe", "bin", config, tfm, "YamlHostileProbe.dll");
        Assert.True(File.Exists(probe), $"probe not built at {probe}");

        // The SDK sets DOTNET_HOST_PATH for the processes it starts, the test
        // host included; outside it, the dotnet on PATH.
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h ? h : "dotnet";
        var start = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(probe);
        start.ArgumentList.Add(name);

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Deadline))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"probe '{name}' did not finish within {Deadline.TotalSeconds} s");
        }

        process.WaitForExit();
        return (process.ExitCode, stdout.Result, stderr.Result);
    }
}
