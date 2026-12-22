// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Globalization;
using System.Text;
using OKF4net.Internal;
using OKF4net.Yaml;

namespace OKF4net.Cli;

/// <summary>
/// The <c>okf</c> command-line tool. Nine subcommands (<c>validate</c>,
/// <c>audit</c>, <c>verify</c>, <c>info</c>, <c>index</c>, <c>graph</c>,
/// <c>passages</c>, <c>parse</c>, <c>fmt</c>) over hand-rolled argument parsing -- no
/// third-party dependencies. (The <c>render</c> verb — static HTML site
/// generation — lives in the separate <c>okf-render</c> binary,
/// <c>OKF4net.Render</c>, so this CI-facing validator does not carry the
/// vendored viewer JavaScript it never executes.)
///
/// <see cref="Run"/> is the sole public entry point so tests can drive the
/// CLI in-process (capturing stdout/stderr) without spawning a subprocess;
/// <see cref="Program.Main"/> wires it to the real console.
/// </summary>
public static class OkfCli
{
    /// <summary>
    /// The CLI version echoed by <c>-V</c>/<c>--version</c>, read from the
    /// assembly the build stamped rather than maintained by hand beside it.
    ///
    /// It was a <c>const</c>, which <c>-p:Version</c> — the property
    /// <c>release.yml</c> derives from the git tag and passes to
    /// <c>dotnet publish</c> — does not touch. So the tag, the NuGet package and
    /// the zip filename could all say one version while the binary inside said
    /// another; the winget package for 0.2.0 shipped a binary printing
    /// 0.1.0-alpha.1, caught by a Microsoft moderator rather than by CI. Reading
    /// the stamp removes the second place to drift instead of guarding it.
    ///
    /// AOT-safe: this reads an attribute on a statically-known assembly, not a
    /// dynamically-discovered one, so nothing here is trimmed away — CI's Native
    /// AOT job runs the published binary's <c>--version</c> to keep that honest.
    /// Read through <see cref="ProductVersion"/>, the one reader the library's
    /// own §7 producer actor uses too.
    /// </summary>
    private static readonly string CliVersion = ProductVersion.Of(typeof(OkfCli).Assembly);

    /// <summary>The <c>--help</c> / usage text.</summary>
    private const string Usage =
        "okf — Open Knowledge Format toolkit\n" +
        "\n" +
        "USAGE:\n" +
        "    okf <command> [args]\n" +
        "\n" +
        "COMMANDS:\n" +
        $"    validate <bundle>    Check a bundle against OKF v{OkfSpec.Version} conformance (§11)\n" +
        "    audit    <bundle>    Report trust, freshness and lifecycle across the bundle\n" +
        "    verify   <bundle> <id>…   Record a review of one or more concepts (--by <actor>)\n" +
        "    info     <bundle>    Summarize a bundle (concepts, types, links, version)\n" +
        "    index    <bundle>    (Re)generate every index.md in the bundle\n" +
        "    graph    <bundle>    Print the cross-link graph (--dot for Graphviz DOT)\n" +
        "    passages <bundle>    Export a bundle as JSONL passages for an embedding pipeline\n" +
        "    parse    <file>      Parse one concept document and print its structure\n" +
        "    fmt      <file>      Normalize a document by parse + re-serialize (-w writes)\n" +
        "    help                 Show this help (same as -h, --help)\n" +
        "    version              Show version (same as -V, --version)\n" +
        "\n" +
        "OPTIONS:\n" +
        "    -h, --help           Show this help\n" +
        "    -V, --version        Show version\n" +
        "        --json           Machine-readable output for validate/info/audit\n" +
        "        --as-of <date>   Pin today's date (YYYY-MM-DD) for validate/audit\n" +
        "        --by <actor>     Who is recording the review, for `verify` (required)\n" +
        "        --at <ts>        UTC timestamp yyyy-MM-ddTHH:mm:ssZ for `verify` (default: now)\n" +
        "        --dry-run        Show what `verify` would record, write nothing\n" +
        "        --max-chars <n>  Re-split sections whose embedText exceeds n characters\n" +
        "        --stale, --trust <tiers>, --status <s>, --type <t>, --review-outdated\n" +
        "                         Filter `audit`'s worklist";

    /// <summary>
    /// The prefix <c>BundleConceptWriter</c>'s own messages carry. The CLI
    /// writes its own lowercase <c>error: </c> prefix, so a writer-authored
    /// message it re-renders must shed this one first or arrive doubled.
    /// </summary>
    private const string WriterErrorPrefix = "Error: ";

    /// <summary>Accepted by every verb, so never part of a <see cref="VerbSpec"/>'s own flag lists.</summary>
    private static readonly string[] HelpFlags = ["-h", "--help"];

    // These three are declared BEFORE `Verbs`, which reads them: static field
    // initializers run in declaration order, so a later declaration would have
    // `Verbs` capture a null array.

    /// <summary>The flags that make <c>audit</c> a filtered query rather than a report.</summary>
    private static readonly string[] AuditFilterFlags = ["--stale", "--trust", "--status", "--type", "--review-outdated"];

    /// <summary>The flag that pins "today", shared by <c>validate</c> and <c>audit</c>.</summary>
    private const string AsOfFlag = "--as-of";

    private const string MaxCharsFlag = "--max-chars";

    /// <summary>Every <c>audit</c> flag that consumes the following token as its value.</summary>
    private static readonly string[] AuditValuedFlags = ["--trust", "--status", "--type", AsOfFlag];

    /// <summary>
    /// One verb's contract: what it takes and what it accepts. Declaring this
    /// is what lets <see cref="CliArgs.Scan"/> reject an option no verb defines
    /// -- before, any <c>-</c>-prefixed token was kept as a valueless flag, so a
    /// typo ran the command with silently different behaviour than asked for
    /// (<c>okf validate b --jsonn</c> printed the human report and exited 0).
    ///
    /// <paramref name="ValuedFlags"/> consume the following token;
    /// <paramref name="ValuelessFlags"/> stand alone. A flag in neither list is
    /// an error for THIS verb even when another verb defines it -- the
    /// allowlist is per-verb, not global, so <c>okf validate b --dot</c> is
    /// rejected rather than quietly ignored.
    ///
    /// <paramref name="Variadic"/> says the verb takes more than one
    /// positional. It defaults to false so the one-positional rule stays the
    /// default rather than something each verb must remember to ask for, and
    /// only <c>verify</c> sets it: <c>verify &lt;bundle&gt; &lt;id&gt;…</c>
    /// names a bundle and then any number of concepts. Making arity part of
    /// the declared contract keeps that rule enforced per verb rather than
    /// relaxed globally for the one verb that needs it.
    /// </summary>
    private sealed record VerbSpec(
        string UsageLine,
        string Summary,
        string[] ValuedFlags,
        string[] ValuelessFlags,
        string[] OptionLines,
        Func<CliArgs, TextReader, TextWriter, TextWriter, int> Run,
        bool Variadic = false);

    /// <summary>
    /// Every subcommand, keyed by name — genuinely the single source for
    /// dispatch, scanning and per-verb help, since each spec carries its own
    /// handler in <see cref="VerbSpec.Run"/>.
    ///
    /// The dispatch used to be a separate <c>switch</c> in <see cref="Run"/>
    /// beside this table, so a verb added here and forgotten there would fall
    /// through to "unknown subcommand" despite being fully declared — the exact
    /// drift this table exists to prevent (caught in review).
    /// </summary>
    private static readonly Dictionary<string, VerbSpec> Verbs = new(StringComparer.Ordinal)
    {
        ["validate"] = new(
            "okf validate <bundle> [--as-of <date>] [--json]",
            $"Check a bundle against OKF v{OkfSpec.Version} conformance (§11).",
            [AsOfFlag], ["--json"],
            ["    --as-of <date>   Evaluate staleness (§5.5) as of YYYY-MM-DD, not today",
             "    --json           Machine-readable output"],
            CmdValidate),
        ["audit"] = new(
            "okf audit <bundle> [filters] [--as-of <date>] [--json]",
            "Report trust, freshness and lifecycle across the bundle (§5.3–§5.5).",
            AuditValuedFlags, ["--stale", "--review-outdated", "--json"],
            ["    --stale           Concepts past stale_after or with an unreadable deadline",
             "    --trust <tiers>   Filter by trust tier (comma-separated)",
             "    --status <s>      Filter by draft, stable, deprecated or unknown status",
             "    --type <t>        Filter by concept type",
             "    --review-outdated Only concepts with verification events but none current",
             "    --as-of <date>    Evaluate staleness as of YYYY-MM-DD, not today",
             "    --json            Machine-readable output"],
            CmdAudit),
        ["verify"] = new(
            "okf verify <bundle> <id>… | - [--by <actor>] [--at <ts>] [--dry-run]",
            "Record a review of one or more concepts (§5.2).",
            ["--by", "--at"], ["--dry-run"],
            ["    --by <actor>     Who is recording the review (required)",
             "                     <scheme>:<id> or <producer>/<version> (§7); only human: gives human-reviewed trust",
             "    --at <ts>        UTC timestamp yyyy-MM-ddTHH:mm:ssZ (default: now)",
             "    --dry-run        Show what would be recorded, write nothing"],
            CmdVerify,
            // The one variadic verb: a bundle followed by any number of concept
            // ids, or `-` to read them from stdin one per line.
            Variadic: true),
        ["info"] = new(
            "okf info <bundle> [--json]",
            "Summarize a bundle (concepts, types, links, version).",
            [], ["--json"],
            ["    --json           Machine-readable output"],
            CmdInfo),
        ["index"] = new(
            "okf index <bundle>",
            "(Re)generate every index.md in the bundle (§8).",
            [], [], [],
            CmdIndex),
        ["graph"] = new(
            "okf graph <bundle> [--dot]",
            "Print the cross-link graph (§6).",
            [], ["--dot"],
            ["    --dot            Emit Graphviz DOT instead of plain text"],
            CmdGraph),
        ["passages"] = new(
            "okf passages <bundle> [--max-chars <n>]",
            "Export a bundle as JSONL passages for an embedding pipeline.",
            [MaxCharsFlag], [],
            ["    --max-chars <n>  Re-split sections whose embedText exceeds n characters"],
            CmdPassages),
        ["parse"] = new(
            "okf parse <file>",
            "Parse one concept document and print its structure.",
            [], [], [],
            CmdParse),
        ["fmt"] = new(
            "okf fmt <file> [-w]",
            "Normalize a document by parse + re-serialize.\n\n"
                + "The whole document is rewritten. Lost: comments, aliases (each one is written\n"
                + "out in full), %YAML and %TAG directives, number spellings (0.30 becomes 0.3),\n"
                + "the digits a double cannot hold, line endings (CRLF becomes LF where there is a\n"
                + "frontmatter) and one trailing blank line per run. A file without frontmatter\n"
                + "gets an empty {} frontmatter in front of it and loses a leading byte-order mark.\n"
                + "No value or tag changes: the output is read back first, and if it differs in\n"
                + "anything else, nothing is written and the command fails. So does a file whose\n"
                + "first line only looks like a `---` fence, or whose `---` after blank lines\n"
                + "opens, up to a closing `---`, lines shaped like YAML keys.",
            [], ["-w", "--write"],
            ["    -w, --write      Rewrite the file in place instead of printing to stdout"],
            CmdFmt),
    };

    /// <summary>Renders one verb's help: usage line, summary, then its own options plus the universal help flags.</summary>
    private static string HelpFor(VerbSpec spec)
    {
        var sb = new StringBuilder();
        sb.Append("USAGE:\n    ").Append(spec.UsageLine).Append("\n\n");
        sb.Append(spec.Summary).Append("\n\nOPTIONS:\n");
        foreach (var line in spec.OptionLines)
        {
            sb.Append(line).Append('\n');
        }

        sb.Append("    -h, --help       Print this help\n");
        return sb.ToString();
    }

    /// <summary>
    /// Internal control-flow signal for a command failure: caught once at the
    /// top of <see cref="Run"/> and rendered as <c>error: {msg}</c> on stderr
    /// with exit code 1. <see cref="Run"/> never lets it out; it is internal only
    /// so a test can call <see cref="FormatChecked"/>.
    /// </summary>
    internal sealed class CliOperationException(string message) : Exception(message);

    /// <summary>
    /// Runs the CLI against <paramref name="args"/> (excluding the program
    /// name), writing to the given writers, and returns the process exit code.
    /// Forces "\n"-only line endings on both writers regardless of platform:
    /// LF is the tool's canonical output.
    /// </summary>
    /// <param name="args">The command-line arguments, excluding the program name.</param>
    /// <param name="stdin">
    /// Standard input. Only a verb that documents reading it (today, <c>verify</c>)
    /// ever touches this reader; every other verb never reads from it, so no
    /// blocking read is introduced for the rest of the CLI.
    /// </param>
    /// <param name="stdout">Standard output.</param>
    /// <param name="stderr">Standard error.</param>
    public static int Run(string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        stdout.NewLine = "\n";
        stderr.NewLine = "\n";

        if (args.Length == 0)
        {
            // A bare invocation is the same request as `okf help`: usage on
            // stdout, exit 0. Not a usage error. It used to be (stderr, exit 1),
            // inherited from the reference CLI rather than decided, and it cost
            // every release a manual unblock: winget's validator runs a portable
            // exe with no argument and flags any non-zero exit
            // (Validation-Executable-Error), which only a Microsoft
            // administrator can clear. A missing BUNDLE argument to a verb is
            // still an error; only "no arguments at all" changed.
            stdout.Write(Usage);
            stdout.Write("\n");
            return 0;
        }

        var cmd = args[0];
        var rest = args[1..];

        switch (cmd)
        {
            case "-h" or "--help" or "help":
                stdout.Write(Usage);
                stdout.Write("\n");
                return 0;
            case "-V" or "--version" or "version":
                stdout.Write($"okf {CliVersion} (OKF spec v{OkfSpec.Version})\n");
                return 0;
        }

        if (!Verbs.TryGetValue(cmd, out var spec))
        {
            return UnknownSubcommand(cmd, stderr);
        }

        try
        {
            // Scanned once, centrally, so the verb's declared contract is
            // enforced before any command body runs. Help is answered here,
            // BEFORE dispatch: each command body opens by demanding its
            // positional, so `okf validate --help` used to answer
            // "error: missing <bundle>" -- the one question a user asks when
            // they do not know what that argument is.
            var parsed = CliArgs.Scan(rest, spec.ValuedFlags, spec.ValuelessFlags, spec.Variadic, HelpFlags);
            if (parsed.WantsHelp)
            {
                stdout.Write(HelpFor(spec));
                return 0;
            }

            return spec.Run(parsed, stdin, stdout, stderr);
        }
        catch (CliOperationException e)
        {
            stderr.Write($"error: {e.Message}\n");
            return 1;
        }
        catch (CliArgumentException e)
        {
            stderr.Write($"error: {e.Message}\n");
            return 1;
        }
        catch (OkfException e)
        {
            // The safety net for every verb, not a substitute for the targeted
            // catches below: those exist to phrase a better message (naming the
            // file, the flag, the concept) and still run first. This one only
            // catches a library failure no verb anticipated — a YAML emit
            // failure on a document that parsed, say — and turns it into the
            // same `error: …`/exit 1 shape as everything else, instead of a
            // stack trace and exit 127. Deliberately narrow: `OkfException` is
            // this library's own expected-error base, so an unexpected BCL
            // exception still crashes loudly rather than being reported as a
            // routine failure.
            stderr.Write($"error: {e.Message}\n");
            return 1;
        }
    }

    /// <summary>Handles an unknown subcommand: writes the message and usage directly, bypassing the <c>error: </c> prefix.</summary>
    private static int UnknownSubcommand(string other, TextWriter stderr)
    {
        stderr.Write($"unknown subcommand: {other}\n\n{Usage}\n");
        return 1;
    }

    /// <summary>Loads a bundle, converting a failure into the CLI's error arm.</summary>
    private static Bundle Load(string path)
    {
        try
        {
            return Bundle.Load(path);
        }
        catch (BundleLoadException e)
        {
            throw new CliOperationException(e.Message);
        }
    }

    /// <summary>Implements the <c>passages</c> subcommand.</summary>
    private static int CmdPassages(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        PassageBudget? budget = null;
        if (parsed.Value(MaxCharsFlag) is { } value)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0)
            {
                throw new CliArgumentException($"{MaxCharsFlag} expects a positive integer, got '{value}'");
            }

            budget = new PassageBudget(n);
        }

        var bundle = Load(parsed.Positional("<bundle>"));
        foreach (var passage in PassageExport.Enumerate(bundle, budget))
        {
            JsonOutput.WritePassage(stdout, passage);
        }

        foreach (var problem in bundle.ParseProblems)
        {
            // With an opening frontmatter fence, invalid UTF-8 is a §4/§11.1 error.
            var severity = problem.Code == DiagnosticCode.NotUtf8 ? "error" : "warning";
            stderr.Write($"{severity}: skipped {bundle.DisplayPath(problem)}: {problem.Error}\n");
        }

        return bundle.ParseProblems.Count > 0 ? 1 : 0;
    }

    /// <summary>
    /// Fails into the CLI's error arm when <paramref name="path"/> is not an
    /// existing directory.
    ///
    /// <c>index</c> and <c>verify</c> need this explicitly; every other bundle
    /// verb goes through <see cref="Load"/> and so inherits the identical
    /// check <see cref="Bundle.Load(string)"/> performs. <c>index</c> hands its path
    /// straight to <see cref="IndexGenerator.RegenerateIndexesWith(string, IndexGenerator.Synthesize)"/>, whose
    /// documented contract is to return an empty list rather than throw —
    /// which the CLI used to render as "no index files written (empty
    /// bundle?)" and exit 0, making <c>index</c> the one verb that reported
    /// success for a target that does not exist. <c>verify</c> stopped
    /// calling <see cref="Load"/> at all (it reads only the concept files
    /// named on the command line via <see cref="BundleConceptWriter.CheckVerificationTargets"/>,
    /// not the whole bundle), so it needs this same guard for the same
    /// reason. The wording is deliberately identical to <see cref="Bundle.Load(string)"/>'s;
    /// <c>CliTests</c> asserts all three verbs emit the same stderr so this
    /// copy cannot drift from it.
    /// </summary>
    private static void RequireBundleRoot(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new CliOperationException($"bundle root is not a directory: {path}");
        }
    }

    /// <summary>
    /// Reads a file as strict UTF-8, converting I/O and decode failures into
    /// the CLI's error arm. Shared by the <c>parse</c> and <c>fmt</c> commands.
    /// </summary>
    private static string ReadFileStrict(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Every filesystem failure must funnel into the same
            // `error: {msg}` exit-1 path. .NET rejects garbage paths
            // (embedded NUL, reserved device names, ...) with ArgumentException
            // or NotSupportedException rather than an I/O exception, so both
            // must be caught here too or they escape as unhandled exceptions
            // instead of a clean CLI error. CliArgScanning.UserMessage strips
            // ArgumentException's " (Parameter 'x')" framework-noise suffix,
            // shared with okf-render's identical need.
            throw new CliOperationException(CliArgScanning.UserMessage(e));
        }

        try
        {
            return OkfEncodings.Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new CliOperationException("stream did not contain valid UTF-8");
        }
    }

    /// <summary>Writes a file as strict UTF-8 (no BOM), converting I/O failures into the CLI's error arm.</summary>
    private static void WriteFileStrict(string path, string content)
    {
        try
        {
            File.WriteAllText(path, content, OkfEncodings.NoBom);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // See ReadFileStrict above: same funnel, same rationale.
            throw new CliOperationException(CliArgScanning.UserMessage(e));
        }
    }

    /// <summary>True if the document has conformant frontmatter, without relying on exceptions for control flow at the call site.</summary>
    private static bool IsConformant(OkfDocument doc)
    {
        try
        {
            doc.ValidateConformance();
            return true;
        }
        catch (DocumentValidationException)
        {
            return false;
        }
    }

    // ----------------------------------------------------------------
    // Commands.
    // ----------------------------------------------------------------

    /// <summary>Implements the <c>validate</c> subcommand.</summary>
    private static int CmdValidate(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {

        // --as-of is parsed before the positional, so an unvalued flag names
        // itself rather than surfacing as "missing <bundle>".
        var clock = ParseAsOf(parsed) ?? new SystemClock();
        // ONE read: the instant staleness is evaluated at is the instant the
        // report says it evaluated at. Two reads straddling midnight produced an
        // asOf that omitted a concept stale on that very date.
        var evaluatedAt = clock.Now;
        var pinned = new FixedClock(evaluatedAt);
        var path = parsed.Positional("<bundle>");
        var bundle = Load(path);
        var report = BundleValidator.Validate(bundle, pinned);

        if (parsed.Has("--json"))
        {
            JsonOutput.WriteValidate(stdout, path, evaluatedAt, bundle, report);
            return report.IsConformant ? 0 : 1;
        }

        foreach (var d in report.Diagnostics)
        {
            stdout.Write(d.ToString());
            stdout.Write("\n");
        }

        var errors = report.ErrorCount;
        var warnings = report.WarningCount;
        var infos = report.Of(Severity.Info).Count();
        stdout.Write($"\n{bundle.Count} concept(s); {errors} error(s), {warnings} warning(s), {infos} info.\n");

        if (report.IsConformant)
        {
            stdout.Write($"✓ conformant with OKF v{OkfSpec.Version}\n");
            return 0;
        }

        stdout.Write($"✗ not conformant with OKF v{OkfSpec.Version}\n");
        return 1;
    }

    /// <summary>Implements the <c>audit</c> subcommand.</summary>
    private static int CmdAudit(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        // Flag values are read BEFORE the positional is asked for. An unvalued
        // flag is the more specific diagnosis, so `okf audit --as-of` -- the
        // flag as the only argument -- must name that flag rather than report
        // "missing <bundle>", which is what the scan would otherwise leave as
        // the only visible symptom.
        var clock = ParseAsOf(parsed);

        // Report mode selects exactly what --stale selects; only the
        // presentation differs. --as-of and --json never switch modes.
        var filtered = AuditFilterFlags.Any(parsed.Has);
        var query = filtered ? ParseAuditQuery(parsed) : new AuditQuery(StaleOnly: true);

        var path = parsed.Positional("<bundle>");
        var bundle = Load(path);
        var report = ConceptAudit.Run(bundle, query, clock);

        if (parsed.Has("--json"))
        {
            JsonOutput.WriteAudit(stdout, path, query, report);
            return 0;
        }

        if (filtered)
        {
            foreach (var finding in report.Findings)
            {
                stdout.Write(AuditText.FormatFinding(finding));
                stdout.Write("\n");
            }

            return 0;
        }

        WriteAuditReport(stdout, path, report);
        return 0;
    }

    /// <summary>Parses <c>--as-of</c>; null when absent (the audit then uses the system clock).</summary>
    private static IOkfClock? ParseAsOf(CliArgs args)
    {
        var raw = args.Value(AsOfFlag);
        if (raw is null)
        {
            return null;
        }

        // --as-of accepts exactly one spelling, a bare YYYY-MM-DD, which is what
        // the flag's own help text and error message promise. It is NOT the §5
        // timestamp grammar: `stale_after` and the other five §5 keys go through
        // OkfTimestamp, which also reads a datetime with an offset. Deliberately
        // narrower -- this is a CLI argument pinning the report's date stamp, not
        // bundle data being read back, so there is nothing here to stay
        // bug-compatible with. (DateOnly has no (s, format, provider, out)
        // overload; the five-argument form is the only one that takes a culture.)
        if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var asOf))
        {
            throw new CliOperationException($"--as-of is not a valid YYYY-MM-DD date: \"{raw}\"");
        }

        return new FixedClock(asOf);
    }

    /// <summary>Builds the query from the filter flags. Throws <see cref="CliOperationException"/> on an unknown vocabulary value.</summary>
    private static AuditQuery ParseAuditQuery(CliArgs args)
    {
        HashSet<TrustTier>? tiers = null;
        var trustRaw = args.Value("--trust");
        if (trustRaw is not null)
        {
            if (!AuditVocabulary.TryParseTrustTiers(trustRaw, out var parsed, out var badEntry))
            {
                throw new CliOperationException(
                    $"unknown trust tier \"{badEntry}\"; expected unverified, machine-confirmed or human-reviewed");
            }

            tiers = parsed;
        }

        ConceptStatus? status = null;
        var statusRaw = args.Value("--status");
        if (statusRaw is not null)
        {
            if (!AuditVocabulary.TryParseStatus(statusRaw.Trim(), out var parsed))
            {
                throw new CliOperationException(
                    $"unknown status \"{statusRaw.Trim()}\"; expected draft, stable, deprecated or unknown");
            }

            status = parsed;
        }

        return new AuditQuery(
            args.Has("--stale"),
            tiers,
            status,
            args.Value("--type"),
            args.Has("--review-outdated"));
    }

    /// <summary>Renders the report form: summary counters over the whole bundle, then the worklist.</summary>
    private static void WriteAuditReport(TextWriter stdout, string bundlePath, AuditReport report)
    {
        stdout.Write($"bundle:     {bundlePath}\n");
        AuditText.WriteSummary(stdout, report);

        if (report.Findings.Count == 0)
        {
            stdout.Write("\nneeds attention: none\n");
            return;
        }

        stdout.Write($"\nneeds attention ({report.Findings.Count}):\n");
        foreach (var finding in report.Findings)
        {
            stdout.Write("  ");
            stdout.Write(AuditText.FormatFinding(finding));
            stdout.Write("\n");
        }
    }

    /// <summary>Implements the <c>verify</c> subcommand.</summary>
    private static void WarnForVerification(VerificationRecord record, TextWriter stderr, bool dryRun = false)
    {
        foreach (var warning in AuditText.VerificationWarnings(record, dryRun))
        {
            stderr.Write($"warning: {DebugQuote.Quote(record.ConceptId)}: {warning}\n");
        }
    }

    private static int CmdVerify(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        // Both values are READ first, so a flag present without a value names
        // itself ("--by requires a value") rather than surfacing later as a
        // missing argument. They are VALIDATED after the ids, so that the most
        // structural mistake — no concept named at all — is reported first.
        var by = parsed.Value("--by");
        var at = parsed.Value("--at");

        var positionals = parsed.Positionals;
        var path = positionals.Count > 0 ? positionals[0] : throw new CliOperationException("missing <bundle>");
        var ids = positionals.Skip(1).ToList();
        if (ids.Count == 0)
        {
            throw new CliOperationException("missing <concept-id>");
        }

        // Decided from the ARGUMENTS, before anything reads the pipe.
        var readFromStdin = ids is ["-"];
        if (!readFromStdin && ids.Contains("-"))
        {
            throw new CliOperationException("\"-\" (stdin) cannot be combined with explicit concept ids");
        }

        // Validated only now: an invocation naming no concept at all is the
        // more structural mistake, and its message must come first.
        if (by is null)
        {
            throw new CliOperationException("verify requires --by <actor>");
        }

        // Checked BEFORE the well-formedness message below, which echoes `by`:
        // a newline in an echoed value forges a line in the caller's error
        // output. The write gate (BundleConceptWriter.RecordVerifications) is
        // what actually stops the value from being stored — see
        // LineSafeText.ContainsControlCharacter; this call site exists only so
        // the message names the flag instead of arriving unattributed from the
        // writer, which is why it shares that one predicate rather than
        // spelling out its own character test.
        if (LineSafeText.ContainsControlCharacter(by))
        {
            throw new CliOperationException("--by must not contain control, bidirectional or invisible format characters");
        }

        if (!VerificationActor.IsValid(by))
        {
            throw new CliOperationException($"--by is not a well-formed §7 actor: \"{by}\"");
        }

        // Same reason as `by` above, and the arm below is why: it QUOTES `at`.
        // Rejecting a malformed timestamp keeps it out of the bundle but not
        // out of stderr, so `--at $'bad\nrecorded …'` forged a line on a run
        // that wrote nothing. Refused before it is quoted.
        if (at is not null && LineSafeText.ContainsControlCharacter(at))
        {
            throw new CliOperationException("--at must not contain control, bidirectional or invisible format characters");
        }

        // The writer applies the same strict UTC rule; checking here too turns a
        // generic write error into a message naming the flag. Deliberately NOT
        // BundleValidator.IsIso8601DateTime, which only validates the date part.
        if (at is not null && !OkfTimestamp.IsEmittedUtcForm(at))
        {
            throw new CliOperationException($"--at is not a UTC timestamp of the form yyyy-MM-ddTHH:mm:ssZ: \"{at}\"");
        }

        // Read LAST of this invocation's inputs, once every flag value is
        // known to be usable. Draining the pipe first made an already-doomed
        // invocation (`okf verify b -` with no --by) wait behind a slow
        // producer, or hang on a terminal until the user found Ctrl-D, before
        // printing an error it could have printed immediately. The message
        // ordering above is unchanged — every one of those errors is decided
        // from the argument list alone.
        if (readFromStdin)
        {
            ids = ReadIdsFrom(stdin);

            // An empty stream is "nothing to do", not an error. This is the
            // documented `okf audit … --trust unverified | cut … | okf verify
            // … -` pipeline, and `audit` deliberately exits 0 printing nothing
            // when the bundle needs no attention; failing here made the
            // headline pipeline non-idempotent and broke it under `set -e`
            // exactly when the bundle was healthy. The cheapest workaround for
            // that, `|| true`, would also swallow a genuine partial-write
            // failure — the one outcome the Records-before-throw design exists
            // to surface — so this is a correctness fix, not a cosmetic one.
            //
            // Every other empty/missing-id case stays an error: `okf verify
            // <bundle>` naming no concept at all is still `missing
            // <concept-id>` above, which is what keeps a mistyped `okf verify
            // mybundle` (for `validate`) loud.
            if (ids.Count == 0)
            {
                return 0;
            }
        }

        // Replaces the old Load(path): verify never needed the WHOLE bundle,
        // only to check that the root itself exists (the writer's own check
        // below reads just the k concept files actually named).
        RequireBundleRoot(path);

        // Refused here as well as in the writer, so the message reads like its
        // siblings (the writer's ends with a period; the CLI's do not).
        var duplicate = ids.GroupBy(id => id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new CliOperationException($"concept {DebugQuote.Quote(duplicate.Key)} is named more than once");
        }

        // Constructed here rather than after the dry-run check below: the
        // writer's own CheckVerificationTargets (immediately below) is what
        // gives the CLI its nicer message, and it must run before --dry-run
        // decides anything — otherwise `--dry-run` on an unknown id would
        // print "would record" for a concept the batch was never going to
        // write. Constructing a BundleConceptWriter performs no I/O of its
        // own (see its constructor) and writes nothing.
        var writer = new BundleConceptWriter(path);

        // The shared concept eligibility check (§3.2) (BundleConceptWriter.CheckVerificationTargets,
        // also called first thing inside RecordVerifications itself) — this
        // call does not exist to prevent a half-stamped batch, since the real
        // write below refuses the whole batch atomically on its own. What it
        // buys is message quality: naming the offending id directly
        // ("unknown concept \"x\"" / "concept \"x\" has no `type`...") BEFORE
        // the dry-run branch, instead of the writer's own message shape.
        // Checked BEFORE --dry-run below, not after: a batch containing a
        // resolved-path duplicate together with a genuinely unknown id (e.g.
        // `verify b metrics/dau metrics//dau metrics/nope --dry-run`) must
        // still refuse and exit 1, not silently print "would record" for
        // every id including the unknown one.
        //
        // DuplicateName is spelled here EXACTLY as the raw-string check above
        // spells it (no trailing period, the CLI's house style): the two
        // checks catch different shapes of the same mistake -- a concept named
        // once per spelling, where two DIFFERENT spellings resolve to the SAME
        // file, is what the raw-string check does not catch and this layer
        // does -- and a caller should not be able to tell which one fired from
        // a stray period (see
        // Verify_reports_a_writer_failure_without_doubling_the_error_prefix).
        var problem = writer.CheckVerificationTargets(ids);
        if (problem is { } p)
        {
            throw new CliOperationException(p.Kind switch
            {
                VerificationTargetProblemKind.NotConformant =>
                    $"concept {DebugQuote.Quote(p.ConceptId)} has no `type` and does not qualify as a concept (§3.2)",
                VerificationTargetProblemKind.DuplicateName =>
                    $"concept {DebugQuote.Quote(p.ConceptId)} is named more than once",
                // The file exists and names its own parse error: falling
                // through to "unknown concept" (which this did until now) sent
                // the caller looking for a missing file instead of at the YAML
                // they had just broken. The detail is the parser's own message
                // -- library-authored, never bundle text.
                VerificationTargetProblemKind.ParseFailure =>
                    $"concept {DebugQuote.Quote(p.ConceptId)} could not be parsed as a valid OKF document: {p.Detail}",
                VerificationTargetProblemKind.Unreadable =>
                    p.HasStorageDiagnostic ? p.Detail! : $"concept {DebugQuote.Quote(p.ConceptId)} could not be read: {p.Detail}",
                // Already a complete sentence naming the id (ValidateConceptTarget's
                // own return value, captured once by CheckVerificationTargets), so
                // it is rendered as-is minus the "Error: " prefix the CLI supplies
                // itself. Only a LEADING prefix is stripped, not every occurrence
                // the way the RecordVerifications message below is treated: this
                // detail embeds the caller's own id (DebugQuote-escaped), and an id
                // that literally contains "Error: " must come back echoed intact.
                VerificationTargetProblemKind.InvalidId =>
                    p.Detail!.StartsWith(WriterErrorPrefix, StringComparison.Ordinal)
                        ? p.Detail![WriterErrorPrefix.Length..]
                        : p.Detail!,
                VerificationTargetProblemKind.NotFound =>
                    $"unknown concept {DebugQuote.Quote(p.ConceptId)}",
                // Deliberately NOT "unknown concept": a kind added to the enum
                // later must not be misdiagnosed as a missing file, which is
                // exactly what happened to ParseFailure and InvalidId while
                // this switch ended at a catch-all "unknown concept" arm.
                _ => $"concept {DebugQuote.Quote(p.ConceptId)} cannot be verified",
            });
        }

        if (parsed.Has("--dry-run"))
        {
            var preview = new List<VerificationRecord>(ids.Count);
            if (writer.PreviewVerifications(ids, by, at, preview) is { } refusal)
            {
                throw new CliOperationException(AuditText.FormatVerificationRefusal(refusal, dryRun: true));
            }

            foreach (var record in preview)
            {
                WarnForVerification(record, stderr, dryRun: true);
                stdout.Write(AuditText.FormatDryRunRecord(record.ConceptId, by, at));
                stdout.Write("\n");
            }

            return 0;
        }

        // One batch call: the writer prepares every concept before writing any,
        // so nothing is half-stamped if a later one turns out unwritable.
        var outcome = writer.RecordVerifications(ids, by, at);
        // Printed BEFORE deciding the exit code: a batch can fail part-way
        // through the write phase, and the concepts that did land must be
        // reported. Staying silent about them would repeat, one layer up, the
        // very thing the writer was fixed not to do.
        foreach (var record in outcome.Records)
        {
            // record.At is the timestamp the writer actually used — the CLI
            // reports it rather than recomputing one that could differ.
            WarnForVerification(record, stderr);

            stdout.Write(AuditText.FormatVerificationRecord(record, by));
            stdout.Write("\n");
        }

        if (!outcome.Recorded)
        {
            throw new CliOperationException(AuditText.FormatVerificationRefusal(outcome.Message));
        }

        return 0;
    }

    /// <summary>Reads concept ids from <paramref name="stdin"/>, one per line, ignoring blank lines.</summary>
    private static List<string> ReadIdsFrom(TextReader stdin)
    {
        var ids = new List<string>();
        while (stdin.ReadLine() is { } line)
        {
            // Console.In (and a redirected file/pipe generally) does not
            // strip a UTF-8 BOM preamble the way File.ReadAllText does, and
            // U+FEFF is not Unicode whitespace, so Trim() below leaves it
            // stuck to the first id. Stripped only from the very first line
            // read, matching where a BOM can actually occur.
            if (ids.Count == 0 && line.StartsWith('\uFEFF'))
            {
                line = line[1..];
            }

            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                ids.Add(trimmed);
            }
        }

        return ids;
    }

    /// <summary>Implements the <c>info</c> subcommand.</summary>
    private static int CmdInfo(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        var path = parsed.Positional("<bundle>");
        var bundle = Load(path);

        if (parsed.Has("--json"))
        {
            JsonOutput.WriteInfo(stdout, path, bundle);
            return 0;
        }

        stdout.Write($"bundle:     {bundle.Location}\n");
        var metadata = bundle.Metadata;
        WriteMetadataField("okf_version", metadata.OkfVersion);
        WriteMetadataField("title", metadata.Title);
        WriteMetadataField("description", metadata.Description);
        WriteMetadataField("license", metadata.License);
        if (JsonOutput.FormatExtensions(metadata) is { } extensions)
        {
            stdout.Write("extensions:\n");
            foreach (var line in LfLines.Split(extensions))
            {
                stdout.Write($"  {line}\n");
            }
        }

        void WriteMetadataField(string name, string? value)
        {
            if (value is not null)
            {
                stdout.Write($"{name}: {(LineSafeText.ContainsControlCharacter(value) ? DebugQuote.Quote(value) : value)}\n");
            }
        }

        stdout.Write($"concepts:   {bundle.Count}\n");
        if (bundle.NonConceptFiles.Count > 0)
        {
            stdout.Write($"non-concepts: {bundle.NonConceptFiles.Count}\n");
        }

        stdout.Write($"index.md:   {bundle.IndexKeys.Count}\n");
        stdout.Write($"log.md:     {bundle.LogKeys.Count}\n");

        var byType = JsonOutput.BuildTypeHistogram(bundle);

        if (byType.Count > 0)
        {
            stdout.Write("\ntypes:\n");
            foreach (var (t, n) in byType)
            {
                stdout.Write($"  {n,4}  {t}\n");
            }
        }

        var broken = bundle.BrokenLinks();
        var totalLinks = 0;
        foreach (var c in bundle.Concepts)
        {
            totalLinks += bundle.LinksFrom(c.Id).Count;
        }

        stdout.Write($"\nlinks:      {totalLinks} internal ({broken.Count} broken)\n");

        if (bundle.ParseProblems.Count > 0)
        {
            stdout.Write("\nunparseable files:\n");
            foreach (var problem in bundle.ParseProblems)
            {
                stdout.Write($"  {bundle.DisplayPath(problem)}: {problem.Error}\n");
            }
        }

        return 0;
    }

    /// <summary>Implements the <c>index</c> subcommand.</summary>
    private static int CmdIndex(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        var path = parsed.Positional("<bundle>");
        RequireBundleRoot(path);

        IReadOnlyList<string> written;
        string? rootLeft;
        try
        {
            written = IndexGenerator.RegenerateIndexesWith(path, IndexGenerator.DefaultSynthesize, out rootLeft);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new CliOperationException(e.Message);
        }

        if (written.Count == 0 && rootLeft is not null)
        {
            // The only index left as it is, rather than an empty bundle: the reason names
            // index.md and its cause (read, parse, fence or edit refusal), never the file's content.
            stdout.Write($"no index files written: {rootLeft}\n");
        }
        else if (written.Count == 0)
        {
            stdout.Write("no index files written (empty bundle?)\n");
        }
        else
        {
            foreach (var p in written)
            {
                stdout.Write($"wrote {p}\n");
            }

            stdout.Write($"\n{written.Count} index file(s) regenerated.\n");
            if (rootLeft is not null)
            {
                stdout.Write($"{rootLeft}\n");
            }
        }

        return 0;
    }

    /// <summary>
    /// Implements the <c>graph</c> subcommand: two independent renderers over
    /// the same §6 link graph, selected by <c>--dot</c>. They are separate
    /// methods because they share nothing but the bundle — the shape that was
    /// obscured while both loop nests sat inline in one <c>if/else</c>.
    /// </summary>
    private static int CmdGraph(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        var bundle = Load(parsed.Positional("<bundle>"));

        if (parsed.Has("--dot"))
        {
            WriteGraphDot(bundle, stdout);
        }
        else
        {
            WriteGraphText(bundle, stdout);
        }

        return 0;
    }

    /// <summary>
    /// Renders the link graph as Graphviz DOT, broken links dashed and red.
    /// The grammar (header, one edge statement per link, closing brace), the
    /// edge set and determinism are pinned by <c>MachineOutputTests</c>; the
    /// exact bytes are snapshotted in <c>tests/fixtures/golden/graph.dot</c>
    /// under the regimes in <c>tests/fixtures/README.md</c>.
    /// </summary>
    private static void WriteGraphDot(Bundle bundle, TextWriter stdout)
    {
        stdout.Write("digraph okf {\n");
        stdout.Write("  rankdir=LR; node [shape=box, fontsize=10];\n");
        foreach (var c in bundle.Concepts)
        {
            foreach (var link in bundle.LinksFrom(c.Id))
            {
                if (link.GraphTarget is not { } target)
                {
                    continue;
                }

                var style = link.Exists ? "" : " [style=dashed, color=red]";
                stdout.Write($"  {DebugQuote.Quote(c.Id.ToString())} -> {DebugQuote.Quote(target.ToString())}{style};\n");
            }
        }

        stdout.Write("}\n");
    }

    /// <summary>
    /// Renders the link graph as indented plain text: one block per concept
    /// that has outgoing links, each link marked <c>-&gt;</c> when its target
    /// resolves and <c>-x</c> when it does not. Concepts with no outgoing links
    /// are skipped entirely.
    /// </summary>
    private static void WriteGraphText(Bundle bundle, TextWriter stdout)
    {
        foreach (var c in bundle.Concepts)
        {
            var links = bundle.LinksFrom(c.Id).Where(l => l.GraphTarget is not null).ToList();
            if (links.Count == 0)
            {
                continue;
            }

            stdout.Write($"{c.Id}\n");
            foreach (var link in links)
            {
                var mark = link.Exists ? "->" : "-x";
                var field = link.Field is { } name ? $" ({name})" : string.Empty;
                stdout.Write($"  {mark} {link.Target}{field}\n");
            }
        }
    }

    /// <summary>Implements the <c>parse</c> subcommand.</summary>
    private static int CmdParse(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        var path = parsed.Positional("<file>");
        var text = ReadFileStrict(path);
        OkfDocument doc;
        try
        {
            doc = OkfDocument.Parse(text);
        }
        catch (DocumentParseException e)
        {
            throw new CliOperationException(e.Message);
        }

        var mapping = doc.Frontmatter.AsMapping();
        stdout.Write($"frontmatter ({mapping.Count} key(s)):\n");
        foreach (var (k, v) in mapping.Entries)
        {
            // Note: both k.ToYamlString() and v.ToYamlString() already end in
            // "\n" (the emitter always terminates its output that way), and
            // the line itself adds another. Mapping keys are typed raw Values
            // (whose Display rendering is the YAML text), not plain strings, so
            // this output carries that embedded-newline quirk deliberately.
            stdout.Write($"  {k.ToYamlString()}: {v.ToYamlString()}\n");
        }

        var conformant = IsConformant(doc);
        stdout.Write($"\nhas non-empty `type`: {(conformant ? "true" : "false")}\n");
        stdout.Write($"body: {Encoding.UTF8.GetByteCount(doc.Body)} byte(s)\n");

        var links = doc.Links();
        if (links.Count > 0)
        {
            stdout.Write($"\nlinks ({links.Count}):\n");
            foreach (var l in links)
            {
                stdout.Write($"  [{l.Kind}] {l.Text} -> {l.Target}\n");
            }
        }

        var citations = doc.Citations();
        if (citations.Count > 0)
        {
            stdout.Write($"\ncitations ({citations.Count}):\n");
            foreach (var cit in citations)
            {
                stdout.Write($"  [{cit.Number}] {cit.Raw}\n");
            }
        }

        return conformant ? 0 : 1;
    }

    /// <summary>Implements the <c>fmt</c> subcommand.</summary>
    private static int CmdFmt(CliArgs parsed, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        var path = parsed.Positional("<file>");
        var write = parsed.Has("-w") || parsed.Has("--write");
        var text = ReadFileStrict(path);
        OkfDocument doc;
        try
        {
            doc = OkfDocument.Parse(text);
        }
        catch (DocumentParseException e)
        {
            throw new CliOperationException(e.Message);
        }

        // A frontmatter demoted by a first line that only looks like a fence, or by blank lines
        // before a fenced block of YAML-key-shaped lines (ruling R39): formatting would put an empty
        // frontmatter in front of the file and turn the author's own into body text, which the
        // re-read below cannot see, the library reading that file as all body already.
        if (doc.DemotedFrontmatterProblem() is { } lookalike)
        {
            throw new CliOperationException(lookalike + " (nothing was written)");
        }

        // A byte-order mark leading a file without frontmatter is an encoding mark, like its line
        // endings (ruling R34): kept, it would follow the added {} block into the middle of the file.
        // A file with frontmatter cannot have one: a mark before its fence makes it a lookalike.
        if (!doc.HasFrontmatterBlock && doc.Body.StartsWith((char)0xFEFF))
        {
            doc = new OkfDocument(doc.Frontmatter, doc.Body[1..]);
        }

        // Checked before either mode: nothing is written, to the file or to stdout, on a refusal.
        BundleConceptWriter.ApplyContentChange(doc.Frontmatter.AsMapping(), ContentChange.Trivial);
        var outText = FormatChecked(doc, d => d.Serialize());

        if (write)
        {
            WriteFileStrict(path, outText);
            stdout.Write($"formatted {path}\n");
        }
        else
        {
            stdout.Write(outText);
        }

        return 0;
    }

    /// <summary>
    /// The text <paramref name="serialize"/> writes for <paramref name="document"/>, once
    /// read back: <c>fmt</c> may change how a document is spelled, never what it holds
    /// (design §6.6). The frontmatter must read back equal, tags included, a <c>NaN</c>
    /// counting as equal to a <c>NaN</c>; the body must read back as the same text, line
    /// endings and the line breaks ending it aside. "Same line endings aside" means in the
    /// form <see cref="OkfDocument.Parse"/> gives the body of a document with frontmatter:
    /// that body is compared as it is (a CRLF still in it is a lone CR before a line
    /// break, a character of the body), while the raw body of a document without
    /// frontmatter has its CRLFs folded to LF once.
    /// </summary>
    /// <exception cref="CliOperationException">
    /// The text does not parse, or reads back as a different document.
    /// </exception>
    internal static string FormatChecked(OkfDocument document, Func<OkfDocument, string> serialize)
    {
        var text = serialize(document);
        if (!OkfDocument.TryParse(text, out var reread, out _)
            || !YamlValue.EqualsTreatingNaNAsEqual(document.Frontmatter.AsMapping(), reread.Frontmatter.AsMapping())
            || !ComparableBody(document).SequenceEqual(ComparableBody(reread)))
        {
            throw new CliOperationException("fmt would change a value; nothing was written");
        }

        return text;

        static ReadOnlySpan<char> ComparableBody(OkfDocument d)
        {
            var body = d.HasFrontmatterBlock ? d.Body : d.Body.Replace("\r\n", "\n", StringComparison.Ordinal);
            return body.AsSpan().TrimEnd('\n');
        }
    }
}
