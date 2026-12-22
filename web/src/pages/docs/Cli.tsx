// SPDX-License-Identifier: LGPL-3.0-or-later
import { Link } from 'react-router-dom'
import DocsLayout from '../../layouts/DocsLayout'
import { PageDoc, Chapter, MapTable, Next } from '../../components/doc'

// Whitespace-significant code samples (blank lines are part of the displayed
// code) mixing inline syntax-highlighting spans with literal text — kept as
// verbatim HTML strings per the technique established in Home.tsx, since JSX
// would collapse the blank lines.
const versionHtml = `$ okf --version
okf ${__OKF4NET_VERSION__} (OKF spec v0.3)`

const validateHtml = `$ okf validate bundles/acme_retail --as-of 2026-12-18
[warning] bundles/acme_retail/metrics/gross-margin-legacy.md: missing recommended frontmatter field \`resource\`
[warning] bundles/acme_retail/metrics/gross-margin.md: missing recommended frontmatter field \`resource\`
[warning] bundles/acme_retail/metrics/revenue.md: missing recommended frontmatter field \`resource\`
[warning] bundles/acme_retail/skills/run-on-bq.md: missing recommended frontmatter field \`resource\`

9 concept(s); 0 error(s), 4 warning(s), 0 info.
<span class="ok">✓ conformant with OKF v0.3</span>`

const auditHtml = `$ okf audit bundles/acme_retail --as-of 2027-06-01
bundle:     bundles/acme_retail
as of:      2027-06-01
concepts:   9

trust:
     8  human-reviewed
     0  machine-confirmed
     1  unverified

status:
     0  draft
     8  stable
     1  deprecated

stale:      7 of 9 past stale_after

needs attention (7):
  computations/gross-margin-period  stale 2026-12-31  human-reviewed  stable
  computations/revenue-ytd  stale 2026-12-31  human-reviewed  stable
  metrics/gross-margin  stale 2026-12-31  human-reviewed  stable
  metrics/revenue  stale 2026-12-31  human-reviewed  stable
  policies/margin-standard  stale 2026-12-31  human-reviewed  stable
  policies/revenue-recognition  stale 2026-12-31  human-reviewed  stable
  tables/orders  stale 2026-12-31  human-reviewed  stable`

const auditQueryHtml = `<span class="c"># filter flags produce one line per matching concept</span>
$ okf audit acme_retail --trust unverified --as-of 2026-12-18
skills/run-on-bq  no-stale-after  unverified  stable`

const verifyHtml = `$ okf verify acme_retail metrics/revenue --by human:ada --at 2026-12-18T09:00:00Z
recorded metrics/revenue  human:ada  2026-12-18T09:00:00Z

<span class="c"># a later review appends a second event for the same actor</span>
$ okf verify acme_retail metrics/revenue --by human:ada --at 2026-12-18T10:00:00Z
recorded metrics/revenue  human:ada  2026-12-18T10:00:00Z`

const verifyLoopHtml = `$ okf audit acme_retail --trust unverified --as-of 2026-12-18 | cut -d' ' -f1 | okf verify acme_retail --by human:ada --at 2026-12-18T10:00:00Z -
recorded skills/run-on-bq  human:ada  2026-12-18T10:00:00Z`

const verifyDryRunHtml = `$ okf verify acme_retail metrics/gross-margin --by human:ada --at 2026-12-18T10:00:00Z --dry-run
would record metrics/gross-margin  human:ada  2026-12-18T10:00:00Z`

const infoHtml = `$ okf info tests/fixtures/appendix_a
bundle:     tests/fixtures/appendix_a
concepts:   4
index.md:   0
log.md:     1

types:
     1  BigQuery Dataset
     3  BigQuery Table

links:      5 internal (0 broken)`

const validateJsonHtml = `$ okf validate tests/fixtures/appendix_a --json
{"bundle":"tests/fixtures/appendix_a","conformant":true,"conceptCount":4,"errorCount":0,"warningCount":2,"infoCount":0,"diagnostics":[{"severity":"warning","code":"MissingRecommendedField","path":"tests/fixtures/appendix_a/tables/users.md","conceptId":"tables/users","field":"description","message":"missing recommended frontmatter field \`description\`"}, …]}`

const infoJsonHtml = `$ okf info tests/fixtures/appendix_a --json
{"bundle":"tests/fixtures/appendix_a","okfVersion":null,"conceptCount":4,"indexFileCount":0,"logFileCount":1,"types":{"BigQuery Dataset":1,"BigQuery Table":3},"linkCount":5,"brokenLinkCount":0,"parseErrors":[]}`

const indexHtml = `$ okf index ./my_bundle
wrote my_bundle/index.md
wrote my_bundle/tables/index.md

2 index file(s) regenerated.`

const graphHtml = `$ okf graph tests/fixtures/appendix_a
datasets/sales
  -&gt; tables/orders
  -&gt; tables/customers
tables/customers
  -&gt; tables/orders
tables/orders
  -&gt; datasets/sales
  -&gt; tables/customers`

const graphDotHtml = `$ okf graph tests/fixtures/appendix_a --dot
digraph okf {
  rankdir=LR; node [shape=box, fontsize=10];
  <span class="s">"datasets/sales"</span> -&gt; <span class="s">"tables/orders"</span>;
  <span class="s">"datasets/sales"</span> -&gt; <span class="s">"tables/customers"</span>;
  <span class="s">"tables/customers"</span> -&gt; <span class="s">"tables/orders"</span>;
  <span class="s">"tables/orders"</span> -&gt; <span class="s">"datasets/sales"</span>;
  <span class="s">"tables/orders"</span> -&gt; <span class="s">"tables/customers"</span>;
}

$ okf graph ./my_bundle --dot | dot -Tsvg &gt; graph.svg`

const parseHtml = `$ okf parse tests/fixtures/appendix_a/tables/orders.md
frontmatter (6 key(s)):
  type: BigQuery Table
  title: Orders
  description: One row per completed customer order.
  resource: https://console.cloud.google.com/bigquery?…
  tags: [sales, orders]
  timestamp: 2026-05-28T00:00:00Z

has non-empty \`type\`: true
body: 99 byte(s)

links (2):
  [Absolute] sales dataset -&gt; /datasets/sales.md
  [Absolute] customers -&gt; /tables/customers.md`

const fmtHtml = `$ okf fmt tests/fixtures/appendix_a/tables/orders.md
---
type: BigQuery Table
title: Orders
description: One row per completed customer order.
resource: https://console.cloud.google.com/bigquery?p=acme&amp;d=sales&amp;t=orders
tags:
  - sales
  - orders
timestamp: 2026-05-28T00:00:00Z
---

# Schema

Part of the [sales dataset](/datasets/sales.md). FK to [customers](/tables/customers.md).`

const ciSnippetHtml = `<span class="c"># any pipeline — fail the build on non-conformant knowledge</span>
okf validate ./bundles/ga4`

const wingetInstallHtml = `$ winget install Coderise.OKF4net`

const toolCiHtml = `<span class="c"># once, in the repository — then commit dotnet-tools.json</span>
$ dotnet new tool-manifest
$ dotnet tool install OKF4net.Cli

<span class="c"># in CI</span>
$ dotnet tool restore
$ dotnet okf validate ./knowledge`

const toolInstallHtml = `$ dotnet tool install -g OKF4net.Cli        <span class="c"># global</span>
$ dnx OKF4net.Cli validate ./bundle         <span class="c"># once, nothing installed</span>
$ dnx OKF4net.Cli --yes validate ./bundle   <span class="c"># same, no prompt (.NET 11 SDK)</span>`

const curlInstallHtml = `$ curl -sSL https://raw.githubusercontent.com/jchable/okf4net/main/packaging/install.sh | sh`

const buildHtml = `$ git clone https://github.com/jchable/okf4net
$ dotnet publish src/OKF4net.Cli -c Release   <span class="c"># self-contained okf binary</span>`

/**
 * Reference for the nine `okf` subcommands: synopsis,
 * per-command reference with real captured output, exit codes, build.
 */
export default function Cli() {
  return (
    <DocsLayout
      title="CLI reference — OKF4net docs"
      description="Arguments, flags, examples and exit codes for the nine okf commands."
      current="cli"
    >
      <PageDoc
        path={
          <>
            docs/<b>cli.md</b>
          </>
        }
        type="Reference"
        title={
          <>
            The <em>okf</em> command line.
          </>
        }
        lede={
          <>
            Nine subcommands over a bundle or a file, a self-contained <strong>Native AOT binary</strong> with no
            runtime to install. <code>validate</code> exits non-zero on a non-conformant bundle, so the whole tool
            drops into CI as one line.
          </>
        }
      />

      <div className="docbody">
        <Chapter id="synopsis" title="Synopsis" refText="okf <command> [args]">
          <table className="map">
            <thead>
              <tr>
                <th>Command</th>
                <th>Argument</th>
                <th>Does</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td>
                  <a href="#validate">validate</a>
                </td>
                <td>&lt;bundle&gt;</td>
                <td>Check a bundle against OKF v0.3 conformance (§11)</td>
              </tr>
              <tr>
                <td>
                  <a href="#audit">audit</a>
                </td>
                <td>&lt;bundle&gt;</td>
                <td>Report trust, freshness and lifecycle across the bundle (§5.3–§5.5)</td>
              </tr>
              <tr>
                <td>
                  <a href="#verify">verify</a>
                </td>
                <td>&lt;bundle&gt; &lt;id&gt;…</td>
                <td>
                  Record a review (§5.2) with <code>--by &lt;actor&gt;</code>; clears the unverified worklist,
                  not staleness
                </td>
              </tr>
              <tr>
                <td>
                  <a href="#info">info</a>
                </td>
                <td>&lt;bundle&gt;</td>
                <td>Summarize concepts, types, links and version</td>
              </tr>
              <tr>
                <td>
                  <a href="#index">index</a>
                </td>
                <td>&lt;bundle&gt;</td>
                <td>(Re)generate every index.md (§8)</td>
              </tr>
              <tr>
                <td>
                  <a href="#graph">graph</a>
                </td>
                <td>&lt;bundle&gt;</td>
                <td>
                  Print the cross-link graph; <code>--dot</code> for Graphviz
                </td>
              </tr>
              <tr>
                <td>
                  <a href="#passages">passages</a>
                </td>
                <td>&lt;bundle&gt;</td>
                <td>Export JSONL passages for embedding pipelines</td>
              </tr>
              <tr>
                <td>
                  <a href="#parse">parse</a>
                </td>
                <td>&lt;file&gt;</td>
                <td>Parse one document and print its structure</td>
              </tr>
              <tr>
                <td>
                  <a href="#fmt">fmt</a>
                </td>
                <td>&lt;file&gt;</td>
                <td>
                  Normalize by parse + re-serialize (<code>-w</code> writes)
                </td>
              </tr>
            </tbody>
          </table>
          <p>
            Static HTML site generation lives in a separate{' '}
            <a href="https://github.com/jchable/okf4net/releases">okf-render</a> binary, not in <code>okf</code>{' '}
            itself: <code>okf</code> is meant to stay small and dependency-free for CI, and the site generator pulls
            in a vendored copy of <a href="https://github.com/markedjs/marked">marked</a> and three embedded fonts
            that a CI job running <code>validate</code> never needs. What the site it writes contains, and how to read
            it, is in <Link to="/docs/viewer">docs/viewer.md</Link>.
          </p>
          <p>
            Global options: <code>-h</code>/<code>--help</code> prints usage; <code>-V</code>/<code>--version</code>{' '}
            prints the build and spec version; <code>--as-of &lt;YYYY-MM-DD&gt;</code> pins today's date for{' '}
            <a href="#validate">validate</a> and <a href="#audit">audit</a>.
          </p>
          <p>
            Everything after a <code>--</code> separator is an argument, never an option — which is how a path
            beginning with <code>-</code> is passed. The rule holds for every verb and every flag, so{' '}
            <code>okf fmt -- notes.md -w</code> treats <code>-w</code> as a second filename rather than as the
            write-in-place flag; write it as <code>okf fmt -w -- notes.md</code> if that is what you meant. A value
            belonging to an option is likewise only ever a value: in <code>okf audit b --type --stale</code>,{' '}
            <code>--stale</code> is the type being searched for, not a filter. A lone <code>-</code> is never a
            flag — it is POSIX's "read standard input" argument, which is what lets{' '}
            <a href="#verify">verify</a>'s <code>&lt;id&gt;…</code> read concept ids from a pipe.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: versionHtml }} />
        </Chapter>

        <Chapter id="validate" title="validate <bundle>" refText="§11 — exit code is the interface">
          <p>
            Loads the bundle, runs the §11 conformance check, and prints every diagnostic followed by a tally. Exits{' '}
            <code>0</code> when conformant, <code>1</code> otherwise. <strong>Warnings never break conformance</strong>{' '}
            — only errors do — so recommended-but-missing fields are surfaced without failing the build. A failure of the
            storage while the bundle is read is not a diagnostic: <code>validate</code> prints <code>error: …</code> and
            exits <code>1</code>.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: validateHtml }} />
          <p>
            <code>--json</code> emits the same diagnostics as machine-readable, camelCase JSON — one object per line,
            no pretty-printing. Each diagnostic carries a stable <code>code</code> (<code>DiagnosticCode</code>) and,
            where relevant, a <code>field</code> naming the frontmatter key involved, so a caller can branch on the
            finding without parsing prose.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: validateJsonHtml }} />
          <p>
            <code>--as-of &lt;YYYY-MM-DD&gt;</code> pins the date the §5.5 staleness warning is evaluated against.
            Without it that one diagnostic depends on the day the command runs, so a pipeline asserting on
            validate's output should pin it rather than let the calendar move underneath.
          </p>
        </Chapter>

        <Chapter id="audit" title="audit <bundle>" refText="§5.3–§5.5 — the corpus, not the concept">
          <p>
            Answers questions about the bundle <em>as a whole</em>: how much of it is human-reviewed, what has passed
            its <code>stale_after</code> instant, what is deprecated. Counts always describe the whole bundle while the
            worklist describes the selection — <code>audit</code> is a worklist, not an inventory. Always exits{' '}
            <code>0</code>: a stale concept is editorial hygiene, not a conformance failure.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: auditHtml }} />
          <p>
            With no filter flag it selects exactly what <code>--stale</code> selects and prints the summary above.
            With any of <code>--stale</code>, <code>--trust</code>, <code>--status</code>, <code>--type</code> or{' '}
            <code>--review-outdated</code> it
            prints one line per matching concept and nothing else, so the output pipes. <code>--as-of</code> pins the
            observation date to midnight UTC on that day (it never changes the mode), and <code>--json</code> always
            emits the full document.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: auditQueryHtml }} />
          <p>
            The question this exists for — <em>which concepts are past their <code>stale_after</code> instant and have
            never been verified by a human?</em> — is <code>--stale --trust unverified,machine-confirmed</code>: both
            tiers, because &ldquo;machine-confirmed&rdquo; also means no human ever looked.
          </p>
          <p>
            A <code>verified</code> stamp attests a moment, not a version. <code>--review-outdated</code> selects the
            concepts whose content changed after their latest review: <code>generated.at</code> (or the legacy{' '}
            <code>timestamp</code>) strictly later than the latest <code>verified[].at</code>. It is a signal for a
            reviewer and leaves the trust tier alone. Each <code>--json</code> finding carries the two instants
            compared (<code>lastVerifiedAt</code>, <code>lastChangedAt</code>) and the verdict
            (<code>reviewOutdated</code>). Only the frontmatter is read: to compare with the file&rsquo;s git history
            instead, pair <code>lastVerifiedAt</code> with <code>git log -1 --format=%cI -- &lt;path&gt;</code>.
          </p>
        </Chapter>

        <Chapter id="verify" title="verify <bundle> <id>… --by <actor>" refText="§5.2 — the verb that answers audit">
          <p>
            In these commands, <code>acme_retail</code> is a writable copy of <code>bundles/acme_retail</code>.
            The command appends a{' '}
            <code>{'{by, at}'}</code> entry to each named concept's <code>verified</code> history. Every id is checked
            for existence and concept eligibility (§3.2) <strong>before anything is written</strong>, so a batch with one bad id
            is rejected as a whole at that stage; a failure partway through the write phase (I/O, permissions) can
            still leave the concepts already written stamped, and the output says exactly what landed. Exits{' '}
            <code>0</code> on success, <code>1</code> otherwise.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: verifyHtml }} />
          <p>
            <code>&lt;id&gt;…</code> also accepts a single <code>-</code>, reading one concept id per line from
            standard input — which is what lets <code>okf audit</code>'s worklist feed <code>okf verify</code>
            directly, closing the loop in one line:
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: verifyLoopHtml }} />
          <p>
            An empty stream there is <em>nothing to do</em>, not an error: <code>okf audit</code> exits{' '}
            <code>0</code> printing nothing when the worklist is empty, and <code>okf verify -</code> on that stream
            writes nothing and exits <code>0</code> too — so the loop is idempotent and safe under{' '}
            <code>set -e</code> on a healthy bundle. Naming no concept at all (<code>okf verify &lt;bundle&gt;</code>)
            is still an error.
          </p>
          <p>
            With a current stamp, the concept leaves the <code>--trust unverified</code> worklist. <code>--dry-run</code> shows what would be recorded without writing;{' '}
            <code>--at &lt;yyyy-MM-ddTHH:mm:ssZ&gt;</code> overrides the default of "now" for reproducible scripting.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: verifyDryRunHtml }} />
          <p>
            <strong>A stamp is a dated declaration, not a proof.</strong> It guarantees the entry is well-formed,
            dated, and attached to the concepts named — it does not, and cannot, guarantee the signer's identity or
            that anyone read the concept: no zero-dependency tool can authenticate <code>--by</code>, and{' '}
            <code>okf_write_concept</code> can write the same field with no ceremony at all. What makes a stamp
            credible is where it lands — in a diff a human reviewed — never a stamp inferred from a PR approval; see
            the <a href="https://github.com/jchable/okf4net#as-a-cli">project README</a> for the full reasoning.
          </p>
        </Chapter>

        <Chapter id="info" title="info <bundle>" refText="a summary, no mutation">
          <p>
            Reports the bundle root, declared OKF version (if any), concept count, reserved-file counts, a breakdown
            by <code>type</code>, and the internal link total with broken-link count. Unparseable files are listed at
            the end. Always exits <code>0</code>.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: infoHtml }} />
          <p>
            <code>--json</code> works here too, for scripting against the same summary.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: infoJsonHtml }} />
        </Chapter>

        <Chapter id="index" title="index <bundle>" refText="§8 — progressive disclosure">
          <p>
            Regenerates every <code>index.md</code> directory listing in the bundle and prints each path written,
            then a total. On an empty bundle it prints <code>no index files written (empty bundle?)</code>. Exits{' '}
            <code>0</code>. This command <strong>writes files</strong> — run it after adding or renaming concepts.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: indexHtml }} />
        </Chapter>

        <Chapter id="graph" title="graph <bundle> [--dot]" refText="§6 — cross-links">
          <p>
            Prints each concept's outgoing links. Resolved links use <code>-&gt;</code>, broken ones{' '}
            <code>-x</code>. Pass <code>--dot</code> to emit Graphviz DOT (broken edges dashed and red) — pipe it
            straight into <code>dot</code>.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: graphHtml }} />
          <pre className="block" dangerouslySetInnerHTML={{ __html: graphDotHtml }} />
        </Chapter>

        <Chapter id="passages" title="passages <bundle> [--max-chars <n>]" refText="okf-passages/1">
          <p>
            Export each concept's Markdown sections to stdout as JSONL with passage IDs, embedding hashes, and
            OKF v0.3 trust and lifecycle metadata (§3.2, §4.2, §5.2–§5.5). The export uses the OKF4net
            <code> okf-passages/1</code> format. <code>--max-chars</code> counts Unicode code points in the
            complete embedding text and splits oversized sections at block boundaries.
          </p>
          <pre className="block">{'okf passages ./my_bundle --max-chars 1200 > passages.jsonl.tmp && mv passages.jsonl.tmp passages.jsonl'}</pre>
          <p>
            Publish the export after exit code <code>0</code>. A recoverable parse problem returns code <code>1</code>
            and can leave valid rows on stdout.
          </p>
        </Chapter>

        <Chapter id="parse" title="parse <file>" refText="§4 — one document">
          <p>
            Parses a single concept document (strict UTF-8) and prints its frontmatter keys, whether it has a
            non-empty <code>type</code>, the body size in bytes, and any links and citations. Exits <code>0</code> if
            the document is conformant, <code>1</code> if not.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: parseHtml }} />
        </Chapter>

        <Chapter id="fmt" title="fmt <file> [-w]" refText="the round-trip, made tangible">
          <p>
            Parses the document and re-serializes it — normalizing frontmatter and block structure while{' '}
            <strong>preserving unknown keys byte for byte</strong>. Prints to stdout by default; <code>-w</code> (or{' '}
            <code>--write</code>) writes back in place. Exits <code>0</code>.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: fmtHtml }} />
        </Chapter>

        <Chapter id="ci" title="Exit codes & CI" refText="copy the file, run it">
          <MapTable
            head={['Code', 'Meaning']}
            rows={[
              [
                '0',
                <>
                  Success — or, for <code>validate</code>/<code>parse</code>, conformant
                </>,
              ],
              ['1', 'Non-conformant, missing argument, unknown subcommand, or I/O error'],
            ]}
          />
          <p>Because the binary is self-contained, a CI image needs no .NET runtime, no SDK, no restore:</p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: ciSnippetHtml }} />
          <p>
            In a repository that already builds with the .NET SDK, pin <code>okf</code> in the tool manifest instead,
            so every clone and every CI run restores the same version:
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: toolCiHtml }} />
          <Next>
            → <Link to="/library">library.md</Link> — the same engine, as a C# API · <Link to="/docs/getting-started">getting-started.md</Link>
          </Next>
        </Chapter>

        <Chapter id="install" title="Install it" refText="winget on Windows, install.sh on Linux/macOS, a dotnet tool, or Native AOT publish">
          <p>
            On Windows, install via <a href="https://github.com/microsoft/winget-pkgs">winget</a>:
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: wingetInstallHtml }} />
          <p>On Linux or macOS, install a release binary with the install script:</p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: curlInstallHtml }} />
          <p>
            It detects your OS/architecture, downloads the matching archive from the latest{' '}
            <a href="https://github.com/jchable/okf4net/releases">GitHub Release</a>, verifies its SHA-256
            checksum, and installs to <code>/usr/local/bin</code> (falling back to <code>~/.local/bin</code> when
            that isn't writable — it never calls <code>sudo</code>). Pass <code>--bin okf-render</code> to install
            the site generator instead, <code>--version &lt;tag&gt;</code> to pin a release, or <code>--dry-run</code>{' '}
            to see what it would do first; <code>-h</code> lists every option.
          </p>
          <p>
            With the .NET SDK, <code>okf</code> is also the <code>OKF4net.Cli</code> dotnet tool — portable, on the
            .NET 10 runtime or later, same source and same verdicts as the native binary. <code>dnx</code> asks before
            it downloads; <code>--yes</code> answers in advance for a non-interactive run, and needs the .NET 11 SDK:
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: toolInstallHtml }} />
          <p>On any OS, you can also build it from source:</p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: buildHtml }} />
        </Chapter>
      </div>
    </DocsLayout>
  )
}
