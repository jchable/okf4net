// SPDX-License-Identifier: LGPL-3.0-or-later
import { Link } from 'react-router-dom'
import Layout from '../layouts/Layout'
import { PageDoc, Chapter, MapTable, Next } from '../components/doc'

// Whitespace-significant code samples (blank lines are part of the displayed
// code) mixing inline syntax-highlighting spans with literal text — kept as
// verbatim HTML strings per the technique established in Home.tsx.
const sessionHtml = `$ okf validate ./bundles/ga4

9 concept(s); 0 error(s), 0 warning(s), 0 info.
<span class="ok">✓ conformant with OKF v0.3</span>

$ okf info ./bundles/ga4
bundle:     ./bundles/ga4
okf_version: 0.3
title: GA4 Google Merchandise Store (BigQuery public data)
description: The obfuscated GA4 e-commerce export of the Google Merchandise Store in BigQuery, with audience metrics. Use it for questions about GA4 event data.
concepts:   9
index.md:   5
log.md:     0

types:
     1  BigQuery Dataset
     1  BigQuery Table
     7  Reference

links:      9 internal (0 broken)

$ okf graph ./bundles/ga4 --dot | dot -Tsvg &gt; graph.svg`

const ciSnippetHtml = `<span class="c"># .github/workflows/knowledge.yml — or any CI</span>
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

const buildSnippetHtml = `$ git clone https://github.com/jchable/okf4net
$ dotnet publish src/OKF4net.Cli -c Release   <span class="c"># Native AOT, self-contained okf binary</span>`

export default function Cli() {
  return (
    <Layout
      title="The okf CLI — OKF4net"
      description="The okf command-line tool for validating, auditing and exporting knowledge bundles."
      current="cli"
    >
      <PageDoc
        path={
          <>
            my_bundle/<b>cli.md</b>
          </>
        }
        type="Reference"
        title={
          <>
            Nine commands, <em>one binary.</em>
          </>
        }
        lede={
          <>
            <code>okf</code> is published as a <strong>self-contained, Native AOT single-file binary</strong> — no
            .NET runtime installation required on the target machine — and, for repositories that already have the
            .NET SDK, as the <code>OKF4net.Cli</code> dotnet tool.
          </>
        }
      />

      <div className="docbody">
        <Chapter id="commands" title="Commands" refText="§8–§11 — the whole surface">
          <MapTable
            head={['Command', 'Does']}
            rows={[
              ['okf validate <bundle>', 'Check a bundle against OKF v0.3 conformance (§11). Exits non-zero on failure.'],
              [
                'okf audit <bundle>',
                <>
                  Report trust (§5.3), lifecycle (§5.4) and staleness (§5.5) across the bundle; filter with{' '}
                  <code>--stale</code>, <code>--trust</code>, <code>--status</code>, <code>--type</code>
                </>,
              ],
              [
                'okf verify <bundle> <id>…',
                <>
                  Record a review (§5.2) — adds or replaces a <code>{'{by, at}'}</code> stamp; clears the
                  unverified worklist, not staleness
                </>,
              ],
              ['okf info <bundle>', 'Summarize a bundle — concepts, types, links, version'],
              ['okf index <bundle>', '(Re)generate every index.md in the bundle (§8)'],
              [
                'okf graph <bundle>',
                <>
                  Print the cross-link graph; <code>--dot</code> emits Graphviz DOT
                </>,
              ],
              ['okf passages <bundle>', 'Export JSONL passages for embedding pipelines'],
              ['okf parse <file>', 'Parse one concept document and print its structure'],
              [
                'okf fmt <file>',
                <>
                  Normalize a document by parse + re-serialize (<code>-w</code> writes in place)
                </>,
              ],
            ]}
          />
          <p>
            Static HTML site generation moved to a separate binary,{' '}
            <a href="https://github.com/jchable/okf4net/releases">okf-render</a> — <code>okf</code> is meant to stay
            small and dependency-free for CI, and the site generator pulls in a vendored copy of{' '}
            <a href="https://github.com/markedjs/marked">marked</a> and three embedded fonts that a CI job running{' '}
            <code>okf validate</code> never needs. The pages it writes — explorer, <em>Jump to</em> palette, trust
            and staleness badges, link graphs — are described in <Link to="/docs/viewer">docs/viewer.md</Link>.
          </p>
        </Chapter>

        <Chapter id="session" title="A session" refText="what it looks like">
          <pre className="block" dangerouslySetInnerHTML={{ __html: sessionHtml }} />
          <p>
            Everything the library exposes — permissive loading, broken-link tracking, byte-exact serialization — is
            the same engine underneath. <code>okf fmt</code> is the round-trip guarantee made tangible: parse +
            re-serialize, and unknown frontmatter keys come out untouched.
          </p>
        </Chapter>

        <Chapter id="ci" title="In CI" refText="§11 — exit codes are the interface">
          <p>
            <code>okf validate</code> exits non-zero when a bundle is not conformant, so validating knowledge is one
            line in any pipeline:
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: ciSnippetHtml }} />
          <p>Because the binary is self-contained, the CI image needs no .NET runtime, no SDK, no package restore — copy the file, run it.</p>
          <p>
            In a repository that already builds with the .NET SDK, pin <code>okf</code> in the tool manifest instead:
            every clone and every CI run then restores the same version.
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: toolCiHtml }} />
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
            .NET 10 runtime or later, same source and same verdicts as the native binary:
          </p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: toolInstallHtml }} />
          <p>On any OS, you can also build it from source:</p>
          <pre className="block" dangerouslySetInnerHTML={{ __html: buildSnippetHtml }} />
          <Next>
            → <Link to="/contributing">contributing.md</Link> — build, test, and submit changes
          </Next>
        </Chapter>
      </div>
    </Layout>
  )
}
